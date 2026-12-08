using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.Core.Services;

public interface INetworkManagerService
{
    Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync();
    Task<HyperVInfo> GetHyperVAsync();
    Task<NetworkSnapshot> GetSnapshotAsync();
    Task EnableHyperVAsync(IProgress<string>? progress = null);
    Task ClearDriverVlanAsync(Guid physicalAdapterId, IProgress<string>? progress = null);
    Task InitializeTrunkAsync(Guid physicalAdapterId, bool keepIpv4 = false, IProgress<string>? progress = null);
    Task RemoveTrunkAsync(Guid switchId, IProgress<string>? progress = null);
    Task<Guid> CreateInterfaceAsync(Guid switchId, InterfaceSettings settings, IProgress<string>? progress = null);
    Task<Guid> UpdateInterfaceAsync(Guid adapterId, InterfaceSettings settings, IProgress<string>? progress = null);
    Task RemoveInterfaceAsync(Guid adapterId, IProgress<string>? progress = null);
    Task SetAdapterEnabledAsync(Guid adapterId, bool enabled, IProgress<string>? progress = null);
    Task ChangeIpv4Async(Guid adapterId, Ipv4Change change, IProgress<string>? progress = null);
    Task<PingResult> PingTargetAsync(string targetIp, string? sourceIp = null, int count = 4, int timeoutMs = 1500, Action<PingReply>? onReply = null, CancellationToken cancel = default);
}

/// <summary>
/// All adapter, interface and IPv4 operations. Status reads and the enable/disable switch go straight to WMI; Hyper-V
/// and IP changes go through PowerShell. Failures surface as <see cref="NetworkOperationException"/> with a
/// message fit for display.
/// </summary>
public sealed class NetworkManagerService(IPowerShellRunner shell, IAdapterReader reader, CommandLog log) : INetworkManagerService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>How long Windows gets to move a port's IP settings after a switch is created or removed.</summary>
    internal TimeSpan MigrationDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The time from one echo request to the next, as in ping.exe.</summary>
    internal TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Sends one echo request: target, source, timeout in milliseconds.</summary>
    internal Func<string, string?, int, EchoAnswer> SendEcho { get; init; } = Icmp.Send;

    private sealed record HyperVData(List<TrunkInfo> Trunks, List<VlanNic> Nics);

    /// <summary>An adapter's settings moved to another one: the old ID, then the new.</summary>
    public event Action<Guid, Guid>? AdapterReplaced;

    public Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync() => Wmi(reader.ReadAdapters);

    public async Task<HyperVInfo> GetHyperVAsync()
    {
        try
        {
            var state = await Wmi(reader.ReadHyperVState);
            if (state != HyperVState.Ready) return HyperVInfo.Empty(state);
            var data = (await shell.RunAsync("GetHyperV", new { })).Deserialize<HyperVData>(Json)!;
            return new HyperVInfo(state, data.Trunks, data.Nics);
        }
        catch (NetworkOperationException e)
        {
            return HyperVInfo.Empty(HyperVState.Error, e.Message);
        }
    }

    public async Task<NetworkSnapshot> GetSnapshotAsync()
    {
        var hyperV = await GetHyperVAsync();
        return new NetworkSnapshot(await GetAdaptersAsync(), hyperV);
    }

    public Task EnableHyperVAsync(IProgress<string>? progress = null) =>
        shell.RunAsync("EnableHyperV", new { }, progress, TimeSpan.FromMinutes(20));

    public Task ClearDriverVlanAsync(Guid physicalAdapterId, IProgress<string>? progress = null) =>
        shell.RunAsync("ClearDriverVlan", new { adapterId = physicalAdapterId }, progress);

    /// <summary>
    /// Binds an external switch to the port. The untagged host adapter that takes the port's place uses DHCP,
    /// unless <paramref name="keepIpv4"/> asks for the port's current settings to move over instead.
    /// </summary>
    public async Task InitializeTrunkAsync(Guid physicalAdapterId, bool keepIpv4 = false, IProgress<string>? progress = null)
    {
        var before = await RequireHyperVAsync();
        var port = before.Find(physicalAdapterId) ?? throw new NetworkOperationException(T("AdapterGone"));
        if (port.Kind != AdapterKind.PhysicalEthernet) throw new NetworkOperationException(T("TrunkNeedsPort"));

        var existing = before.TrunkFor(physicalAdapterId);
        await shell.RunAsync("InitializeTrunk", new { adapterId = physicalAdapterId, switchName = $"VLAN Trunk ({port.Name})" }, progress);
        if (existing is { AllowManagementOS: true }) return;
        // A port already owned by a switch only has stale settings of its own.
        var config = keepIpv4 && existing is null ? port.ToConfig() : new Ipv4Config { Dhcp = true };
        await ApplyAfterTrunkChangeAsync(config, s => s.UntaggedAdapterFor(physicalAdapterId)?.Id, forceDhcp: !keepIpv4, progress);
        if (keepIpv4 && (await GetSnapshotAsync()).UntaggedAdapterFor(physicalAdapterId) is { } host) AdapterReplaced?.Invoke(physicalAdapterId, host.Id);
    }

    public async Task RemoveTrunkAsync(Guid switchId, IProgress<string>? progress = null)
    {
        var before = await RequireHyperVAsync();
        var trunk = before.HyperV.Trunks.FirstOrDefault(t => t.SwitchId == switchId) ?? throw new NetworkOperationException(T("TrunkGone"));
        var portId = trunk.PhysicalAdapterIds.FirstOrDefault();
        var host = before.UntaggedAdapterFor(portId);
        var config = host?.ToConfig();
        var portEnabled = before.Find(portId)?.IsEnabled == true;

        await shell.RunAsync("RemoveTrunk", new { switchId }, progress);
        if (host is not null) AdapterReplaced?.Invoke(host.Id, portId);
        if (config is not null && portEnabled) await ApplyAfterTrunkChangeAsync(config, _ => portId, forceDhcp: false, progress);
    }

    /// <summary>Adds a virtual adapter of its own for one connection. Nothing else on the port changes.</summary>
    public async Task<Guid> CreateInterfaceAsync(Guid switchId, InterfaceSettings settings, IProgress<string>? progress = null)
    {
        settings = Normalize(settings);
        NetworkOperationException.ThrowIf(Validation.CheckConflicts(await RequireHyperVAsync(), switchId, settings));
        var id = (await shell.RunAsync("CreateVlan", new { switchId, settings.Label, settings.VlanId, mac = PlainMac(settings) }, progress)).GetProperty("adapterId").GetGuid();
        try
        {
            await SetUpNewAdapterAsync(id, settings, progress);
        }
        catch (NetworkOperationException e)
        {
            throw new NetworkOperationException(T("CreatedPartly", settings.Label, e.Message), e);
        }
        return id;
    }

    /// <summary>
    /// Makes one virtual adapter match <paramref name="settings"/>, touching only what differs. A new MAC needs a new
    /// adapter in its place, so the returned ID can differ from the one passed in.
    /// </summary>
    public async Task<Guid> UpdateInterfaceAsync(Guid adapterId, InterfaceSettings settings, IProgress<string>? progress = null)
    {
        settings = Normalize(settings);
        var snapshot = await RequireHyperVAsync();
        var adapter = snapshot.Find(adapterId);
        if (snapshot.NicFor(adapterId) is not { } nic || adapter is null) throw new NetworkOperationException(T("NicNotListed"));
        if (!nic.IsManaged) throw new NetworkOperationException(T("NotManaged", nic.Label));
        var rename = nic.Label != settings.Label;
        var retag = nic.VlanId != settings.VlanId;
        if ((rename || retag) && snapshot.IsHostNetwork(nic)) throw new NetworkOperationException(T("HostLocked"));
        NetworkOperationException.ThrowIf(Validation.CheckConflicts(snapshot, nic.SwitchId, settings, adapterId));

        var newMac = settings.Mac is null ? nic.CustomMac : settings.Mac != nic.Mac;
        var ipv4 = Ipv4Planner.Diff(adapter, settings.Ipv4);
        if ((newMac || !ipv4.IsEmpty) && !adapter.IsEnabled) throw new NetworkOperationException(T("AdapterDisabled", nic.Label));

        if (!newMac)
        {
            var markMac = settings.Mac is not null && !nic.CustomMac;
            if (rename || retag || markMac)
                await shell.RunAsync("UpdateNic", new
                {
                    adapterId, setLabel = rename, settings.Label, setVlan = retag, settings.VlanId, markMac,
                    renewLease = retag && adapter is { Dhcp: true, IsEnabled: true } && settings.Ipv4.Dhcp,
                }, progress);
            await ChangeIpv4Async(adapterId, ipv4, progress);
            return adapterId;
        }

        var result = await shell.RunAsync("ReplaceNic", new { adapterId, settings.Label, settings.VlanId, mac = PlainMac(settings) }, progress);
        var id = result.GetProperty("adapterId").GetGuid();
        AdapterReplaced?.Invoke(adapterId, id);
        // The new adapter starts empty, so "leave DNS alone" has to bring the old servers along.
        settings = settings with { Ipv4 = settings.Ipv4 with { Dns = settings.Ipv4.Dns ?? [.. adapter.CustomDns] } };
        try
        {
            await SetUpNewAdapterAsync(id, settings, progress);
            ThrowIfErrors(result);
        }
        catch (NetworkOperationException e)
        {
            throw new NetworkOperationException(T("ReplacedPartly", settings.Label, ProfileService.Describe(settings.Ipv4), e.Message), e);
        }
        return id;
    }

    public Task RemoveInterfaceAsync(Guid adapterId, IProgress<string>? progress = null) => shell.RunAsync("RemoveVlan", new { adapterId }, progress);

    private static InterfaceSettings Normalize(InterfaceSettings settings)
    {
        NetworkOperationException.ThrowIf(Validation.CheckInterface(settings));
        if (settings.Mac is null) return settings;
        Validation.CheckMac(settings.Mac, out var mac);
        return settings with { Mac = mac };
    }

    private static string? PlainMac(InterfaceSettings settings) => settings.Mac?.Replace(":", "");

    private async Task SetUpNewAdapterAsync(Guid id, InterfaceSettings settings, IProgress<string>? progress)
    {
        await shell.RunAsync("WaitAdapter", new { adapterId = id }, progress);
        var adapter = (await GetAdaptersAsync()).FirstOrDefault(a => a.Id == id) ?? throw new NetworkOperationException(T("AdapterNotShown"));
        await ChangeIpv4Async(id, Ipv4Planner.Diff(adapter, settings.Ipv4), progress);
        if (settings.Mac is not null && adapter.CurrentMac != settings.Mac)
            throw new NetworkOperationException(T("MacNotApplied", adapter.CurrentMac, settings.Mac));
    }

    public async Task SetAdapterEnabledAsync(Guid adapterId, bool enabled, IProgress<string>? progress = null)
    {
        log.Write(LogLevel.Command, $"> MSFT_NetAdapter.{(enabled ? "Enable" : "Disable")}() on {adapterId:B}");
        try
        {
            await Wmi(() => { reader.SetEnabled(adapterId, enabled); return 0; });
        }
        catch (NetworkOperationException e) when (e.InnerException is ManagementException { ErrorCode: not ManagementStatus.AccessDenied })
        {
            log.Write(LogLevel.Output, $"  {e.Message}");
            await shell.RunAsync("SetAdapterEnabled", new { adapterId, enabled }, progress);
        }

        if (await WaitForStateAsync(adapterId, enabled)) return;
        // WMI can report success without doing anything, so give PowerShell a try before giving up.
        await shell.RunAsync("SetAdapterEnabled", new { adapterId, enabled }, progress);
        if (!await WaitForStateAsync(adapterId, enabled))
            throw new NetworkOperationException(T(enabled ? "StillDisabled" : "StillEnabled"));
    }

    /// <summary>Both calls return before the driver has finished, so success is only reported once Windows agrees.</summary>
    private async Task<bool> WaitForStateAsync(Guid adapterId, bool enabled)
    {
        for (var attempt = 0; attempt < 24; attempt++)
        {
            if ((await GetAdaptersAsync()).FirstOrDefault(a => a.Id == adapterId)?.IsEnabled == enabled) return true;
            await Task.Delay(250);
        }
        return false;
    }

    public async Task ChangeIpv4Async(Guid adapterId, Ipv4Change change, IProgress<string>? progress = null)
    {
        if (change.IsEmpty) return;
        foreach (var a in change.AddAddresses.Concat(change.ResizeAddresses))
            NetworkOperationException.ThrowIf(Validation.CheckAddress(a.Address, a.PrefixLength));
        if (change.Dns is not null) NetworkOperationException.ThrowIf(Validation.CheckDns(change.Dns));
        foreach (var text in change.AddGateways.Concat(change.RemoveGateways).Concat(change.RemoveAddresses))
            if (!Validation.TryParseIpv4(text, out _)) throw new NetworkOperationException(T("AddressInvalid", text));

        var result = await shell.RunAsync("SetIpv4", new
        {
            adapterId,
            change.UseDhcp,
            change.DisableDhcp,
            addAddresses = change.AddAddresses.Select(a => new { a.Address, a.PrefixLength, mask = Validation.PrefixToMaskString(a.PrefixLength) }),
            change.ResizeAddresses,
            change.RemoveAddresses,
            change.AddGateways,
            change.RemoveGateways,
            change.Dns,
        }, progress);
        ThrowIfErrors(result);
    }

    private void ThrowIfErrors(JsonElement result)
    {
        var errors = result.GetProperty("errors").EnumerateArray().Select(e => TranslateScript(e.GetString()!)).ToList();
        if (errors.Count == 0) return;
        foreach (var error in errors) log.Write(LogLevel.Error, error);
        throw new NetworkOperationException(string.Join(Environment.NewLine, errors));
    }

    private async Task<NetworkSnapshot> RequireHyperVAsync()
    {
        var snapshot = await GetSnapshotAsync();
        return snapshot.HyperV.State switch
        {
            HyperVState.Ready => snapshot,
            HyperVState.Unsupported => throw new NetworkOperationException(T("HyperVUnsupported")),
            HyperVState.Disabled => throw new NetworkOperationException(T("HyperVOff")),
            HyperVState.RestartRequired => throw new NetworkOperationException(T("HyperVRestart")),
            _ => throw new NetworkOperationException(snapshot.HyperV.Error ?? T("HyperVError")),
        };
    }

    /// <summary>
    /// Windows moves a port's IP settings to and from a virtual switch by itself. Let it finish, then correct
    /// whatever differs from the wanted settings. <paramref name="forceDhcp"/> also clears moved-over DNS servers
    /// and gateways when the adapter already reports DHCP.
    /// </summary>
    private async Task ApplyAfterTrunkChangeAsync(Ipv4Config config, Func<NetworkSnapshot, Guid?> findTarget, bool forceDhcp, IProgress<string>? progress)
    {
        try
        {
            var id = findTarget(await GetSnapshotAsync()) ?? throw new NetworkOperationException(T("AdapterNotShown"));
            await shell.RunAsync("WaitAdapter", new { adapterId = id }, progress);
            await Task.Delay(MigrationDelay);
            var target = (await GetAdaptersAsync()).FirstOrDefault(a => a.Id == id) ?? throw new NetworkOperationException(T("AdapterNotShown"));
            await ChangeIpv4Async(id, config.Dhcp && forceDhcp ? new Ipv4Change { UseDhcp = true, Dns = [] } : Ipv4Planner.Diff(target, config), progress);
        }
        catch (NetworkOperationException e)
        {
            throw new NetworkOperationException(T("TrunkIpFailed", ProfileService.Describe(config), e.Message), e);
        }
    }

    /// <summary>
    /// Pings an address or host name. With <paramref name="sourceIp"/>, Windows sends from that address and therefore
    /// through the adapter that owns it, whatever the other adapters' routes say.
    /// </summary>
    /// <param name="count">0 continues until cancelled. Cancelling returns what was measured so far.</param>
    /// <param name="onReply">Called after each request, in the caller's context.</param>
    public async Task<PingResult> PingTargetAsync(string targetIp, string? sourceIp = null, int count = 4, int timeoutMs = 1500, Action<PingReply>? onReply = null, CancellationToken cancel = default)
    {
        const int Kept = 1000;
        NetworkOperationException.ThrowIf(Validation.CheckPingTarget(targetIp));
        if (sourceIp is not null && !Validation.TryParseIpv4(sourceIp, out _)) throw new NetworkOperationException(T("AddressInvalid", sourceIp));
        var replies = new Queue<PingReply>();
        var summary = new PingSummary();
        var target = targetIp;
        try
        {
            target = await ResolveAsync(targetIp, cancel);
            log.Write(LogLevel.Command, $"Ping {(target == targetIp ? target : $"{targetIp} ({target})")}{(sourceIp is null ? "" : $" from {sourceIp}")}{(count == 0 ? ", continuous" : "")}");
            PingStatus? last = null;
            for (var number = 1; count == 0 || number <= count; number++)
            {
                var next = Task.Delay(number == count ? TimeSpan.Zero : PingInterval, cancel);
                var reply = PingReply.Parse(number, target, sourceIp, await Task.Run(() => SendEcho(target, sourceIp, timeoutMs), cancel).WaitAsync(cancel));
                summary = summary.Add(reply);
                replies.Enqueue(reply);
                if (replies.Count > Kept) replies.Dequeue();
                // Every reply of a continuous ping would soon push everything else out of the log.
                if (count > 0 || reply.Status != last) log.Write(LogLevel.Output, $"  {reply}");
                last = reply.Status;
                onReply?.Invoke(reply);
                await next;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Stopped by the user; the summary below covers what was sent.
        }
        if (summary.Sent > 0) log.Write(LogLevel.Output, $"  {summary}");
        return new PingResult(target, sourceIp, [.. replies], summary);
    }

    private static async Task<string> ResolveAsync(string host, CancellationToken cancel)
    {
        if (Validation.TryParseIpv4(host, out _)) return host;
        try
        {
            if ((await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancel)).FirstOrDefault() is { } address) return address.ToString();
        }
        catch (SocketException)
        {
            // Reported below, like a name without an IPv4 address.
        }
        throw new NetworkOperationException(T("PingNoHost", host));
    }

    private static async Task<TResult> Wmi<TResult>(Func<TResult> action)
    {
        try
        {
            return await Task.Run(action);
        }
        catch (ManagementException e)
        {
            throw new NetworkOperationException(e.ErrorCode == ManagementStatus.AccessDenied ? T("AccessDenied") : T("WindowsReported", e.Message.Trim()), e);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            throw new NetworkOperationException(T("WindowsReported", e.Message.Trim()), e);
        }
    }
}
