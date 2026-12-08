using System.Text.Json;
using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.Core.Services;

/// <summary>Stores profiles as JSON files and applies them to a port.</summary>
public sealed class ProfileService(INetworkManagerService network, CommandLog log, string folder)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VlanManager", "Profiles");

    /// <summary>Pause after enabling an adapter, so its stored addresses are active again before they are compared.</summary>
    internal TimeSpan EnableDelay { get; init; } = TimeSpan.FromSeconds(2);

    public IReadOnlyList<NetworkProfile> List()
    {
        if (!Directory.Exists(folder)) return [];
        var profiles = new List<NetworkProfile>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            // The file name is the identity, even if the file was renamed or copied by hand.
            try { profiles.Add(Read(file) with { Name = Path.GetFileNameWithoutExtension(file) }); }
            catch (NetworkOperationException e) { log.Write(LogLevel.Error, $"{Path.GetFileName(file)}: {e.Message}"); }
        }
        return [.. profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    public void Save(NetworkProfile profile)
    {
        NetworkOperationException.ThrowIf(Check(profile));
        FileAccess("ProfileNotSaved", () =>
        {
            Directory.CreateDirectory(folder);
            return Write(profile, PathFor(profile.Name));
        });
    }

    public void Export(NetworkProfile profile, string path) => FileAccess("ProfileNotExported", () => Write(profile, path));

    public void Delete(string name) => FileAccess("ProfileNotDeleted", () => { File.Delete(PathFor(name)); return 0; });

    public NetworkProfile Read(string path)
    {
        var text = FileAccess("ProfileNotRead", () => File.ReadAllText(path));
        try
        {
            var profile = JsonSerializer.Deserialize<NetworkProfile>(text, Json) ?? throw new NetworkOperationException(T("ProfileInvalid"));
            NetworkOperationException.ThrowIf(Check(profile));
            return profile;
        }
        catch (JsonException e)
        {
            throw new NetworkOperationException(T("ProfileInvalid"), e);
        }
    }

    /// <summary>Profile files can come from anywhere, so they pass the same rules as typed input.</summary>
    public static string? Check(NetworkProfile profile)
    {
        static bool Broken(Ipv4Config? c) => c?.Addresses is null || c.Gateways is null || c.Addresses.Contains(null!) || c.Gateways.Contains(null!) || c.Dns?.Contains(null!) == true;

        if (profile.Version is < 1 or > NetworkProfile.CurrentVersion) return T("ProfileVersion", profile.Version);
        if (profile.Port is null || profile.Vlans is null || profile.Vlans.Any(v => v?.VlanId is null || Broken(v.Ipv4)) || (profile.Port.Ipv4 is not null && Broken(profile.Port.Ipv4)))
            return T("ProfileIncomplete");
        if (Validation.CheckLabel(profile.Name) is { } nameError) return T("ProfileNameError", nameError);
        if (profile.Port.Ipv4 is not null && Validation.CheckConfig(profile.Port.Ipv4) is { } portError) return T("ProfilePortError", portError);
        if (CheckMac(profile.Port.HostMac) is { } macError) return T("ProfilePortError", macError);
        foreach (var vlan in profile.Vlans)
            if ((Validation.CheckLabel(vlan.Label) ?? (vlan.Tag is { } tag ? Validation.CheckVlanId(tag) : null) ?? CheckMac(vlan.Mac) ?? Validation.CheckConfig(vlan.Ipv4)) is { } error)
                return T("ProfileInterfaceError", vlan.Label, error);
        if (profile.Vlans.Select(v => (v.Tag, Mac: CustomMac(v.Mac))).Append((Tag: null, Mac: CustomMac(profile.Port.HostMac)))
            .Where(x => x.Mac is not null).GroupBy(x => x).FirstOrDefault(g => g.Count() > 1) is { } twins)
            return T("ProfileMacTwice", twins.Key.Mac);
        return profile.Vlans.GroupBy(v => v.Label, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup
            ? T("ProfileNameTwice", dup.Key) : null;

        static string? CheckMac(string? mac) => mac is null or ProfileVlan.DynamicMac ? null : Validation.CheckMac(mac, out _);
    }

    /// <summary>The address in a profile's MAC field, or null when it says "dynamic" or nothing.</summary>
    private static string? CustomMac(string? mac) => mac is not (null or ProfileVlan.DynamicMac) && Validation.CheckMac(mac, out var clean) is null ? clean : null;

    private static bool NeedsMac(string? wanted, VlanNic nic) => CustomMac(wanted) is { } mac ? !nic.CustomMac || nic.Mac != mac : wanted is not null && nic.CustomMac;

    private static string DescribeMac(string? mac) => CustomMac(mac) is { } custom ? T("MacValue", custom) : T("MacAutomatic");

    private static string DescribeTag(int? vlanId) => vlanId is { } id ? T("VlanTag", id) : T("Untagged");

    public static NetworkProfile Capture(string name, NetworkSnapshot snapshot, AdapterInfo port)
    {
        var trunk = snapshot.TrunkFor(port.Id);
        var host = trunk is null ? null : snapshot.HostNicOn(trunk);
        var vlans = from nic in trunk is null ? [] : snapshot.InterfacesOn(trunk)
                    let adapter = snapshot.Find(nic.AdapterId)
                    where adapter is not null
                    select new ProfileVlan { Label = nic.Label, VlanId = nic.VlanId ?? 0, Mac = MacOf(nic), Enabled = adapter.IsEnabled, Ipv4 = adapter.ToConfig() };
        return new NetworkProfile
        {
            Name = name,
            SavedAt = DateTimeOffset.Now,
            Port = new ProfilePort
            {
                Name = port.Name,
                Mac = port.Mac,
                HostMac = host is null ? null : MacOf(host),
                IsTrunk = trunk is not null,
                Enabled = port.IsEnabled,
                Ipv4 = snapshot.UntaggedAdapterFor(port.Id)?.ToConfig(),
            },
            Vlans = [.. vlans],
        };

        static string MacOf(VlanNic nic) => nic.CustomMac ? nic.Mac : ProfileVlan.DynamicMac;
    }

    /// <summary>The ordered list of changes applying the profile would make. Empty when the port already matches.</summary>
    public static IReadOnlyList<ProfileStep> Plan(NetworkProfile profile, NetworkSnapshot snapshot, AdapterInfo port, bool deleteOthers)
    {
        var trunk = snapshot.TrunkFor(port.Id);
        var nics = trunk is null ? [] : snapshot.InterfacesOn(trunk).ToList();
        var steps = new List<ProfileStep>();

        if (trunk is null && (profile.Port.IsTrunk || profile.Vlans.Count > 0))
            steps.Add(new(ProfileStepKind.InitializeTrunk, T("StepTrunk", port.Name)));

        // Deletions go first so that a freed address can be reused by another interface.
        if (deleteOthers)
            foreach (var nic in nics.Where(n => !profile.Vlans.Any(v => Same(v.Label, n.Label))))
                steps.Add(new(ProfileStepKind.DeleteVlan, T("StepDelete", nic.Label, DescribeTag(nic.VlanId)), nic.Label));

        // A switch that does not exist yet brings a host network with an automatic MAC.
        var host = trunk is null ? null : snapshot.HostNicOn(trunk);
        if (host is null ? trunk is null && CustomMac(profile.Port.HostMac) is not null : NeedsMac(profile.Port.HostMac, host))
            steps.Add(new(ProfileStepKind.SetHostMac, T("StepConfigure", T("HostNetwork"), DescribeMac(profile.Port.HostMac)), Mac: profile.Port.HostMac));

        if (profile.Port.Ipv4 is { } portIp && snapshot.UntaggedAdapterFor(port.Id) is { } untagged && !Ipv4Planner.Diff(untagged, portIp).IsEmpty)
            steps.Add(new(ProfileStepKind.ConfigurePortIpv4, T("StepConfigure", port.Name, Describe(portIp)), Ipv4: portIp));

        foreach (var vlan in profile.Vlans)
        {
            var nic = nics.FirstOrDefault(n => Same(n.Label, vlan.Label));
            if (nic is null || snapshot.Find(nic.AdapterId) is not { } adapter)
            {
                steps.Add(new(ProfileStepKind.CreateVlan, T("StepCreate", vlan.Label, DescribeTag(vlan.Tag), Describe(vlan.Ipv4), DescribeMac(vlan.Mac)),
                    vlan.Label, vlan.Tag, vlan.Ipv4, Mac: vlan.Mac));
                if (!vlan.Enabled) steps.Add(Toggle(vlan.Label, false));
                continue;
            }
            var readdress = !Ipv4Planner.Diff(adapter, vlan.Ipv4).IsEmpty;
            var retag = nic.VlanId != vlan.Tag;
            var remac = NeedsMac(vlan.Mac, nic);
            // A disabled adapter has to come up before its settings can be edited.
            var enabled = adapter.IsEnabled;
            if (!enabled && (vlan.Enabled || readdress || remac))
            {
                // Retag before enabling, so it never comes up on the VLAN it is leaving.
                if (retag) steps.Add(Retag());
                steps.Add(Toggle(vlan.Label, true));
                enabled = true;
            }
            else if (retag) steps.Add(Retag());
            if (remac) steps.Add(new(ProfileStepKind.SetVlanMac, T("StepConfigure", vlan.Label, DescribeMac(vlan.Mac)), vlan.Label, Mac: vlan.Mac));
            if (readdress) steps.Add(new(ProfileStepKind.ConfigureVlanIpv4, T("StepConfigure", vlan.Label, Describe(vlan.Ipv4)), vlan.Label, Ipv4: vlan.Ipv4));
            if (enabled && !vlan.Enabled) steps.Add(Toggle(vlan.Label, false));

            ProfileStep Retag() => new(ProfileStepKind.SetVlanId, T("StepMove", vlan.Label, DescribeTag(nic.VlanId), DescribeTag(vlan.Tag)), vlan.Label, vlan.Tag);
        }

        if (!port.IsEnabled && (profile.Port.Enabled || steps.Count > 0)) steps.Insert(0, new(ProfileStepKind.EnablePort, T("EnableName", port.Name)));
        if (!profile.Port.Enabled && (port.IsEnabled || steps.Count > 0)) steps.Add(new(ProfileStepKind.DisablePort, T("DisableName", port.Name), Enabled: false));
        return steps;

        static ProfileStep Toggle(string label, bool on) => new(ProfileStepKind.SetVlanEnabled, T(on ? "EnableName" : "DisableName", label), label, Enabled: on);
    }

    /// <summary>
    /// Runs the steps in order and returns what went wrong. A failed interface does not stop the others, but nothing
    /// runs after the port or trunk itself fails.
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<ProfileStep> steps, Guid portId, IProgress<string>? progress = null)
    {
        var errors = new List<string>();
        foreach (var step in steps)
        {
            progress?.Report(step.Description);
            log.Write(LogLevel.Info, step.Description);
            try
            {
                await RunStepAsync(step, portId);
            }
            catch (NetworkOperationException e)
            {
                errors.Add(T("StepError", step.Description, e.Message));
                if (step.Kind is ProfileStepKind.InitializeTrunk or ProfileStepKind.EnablePort) break;
            }
        }
        return errors;
    }

    private async Task RunStepAsync(ProfileStep step, Guid portId)
    {
        if (step.Kind is ProfileStepKind.EnablePort or ProfileStepKind.DisablePort)
        {
            await SetEnabledAsync(portId, step.Enabled);
            return;
        }
        if (step.Kind == ProfileStepKind.InitializeTrunk)
        {
            // Keep what the port has: the plan only lists an IPv4 step when the profile differs from it.
            await network.InitializeTrunkAsync(portId, keepIpv4: true);
            return;
        }

        // Earlier steps may have created or replaced adapters, so look everything up again.
        var snapshot = await network.GetSnapshotAsync();
        if (step.Kind == ProfileStepKind.ConfigurePortIpv4)
        {
            var target = snapshot.UntaggedAdapterFor(portId) ?? throw new NetworkOperationException(T("NoHostNetwork"));
            await network.ChangeIpv4Async(target.Id, Ipv4Planner.Diff(target, step.Ipv4!));
            return;
        }

        var trunk = snapshot.TrunkFor(portId) ?? throw new NetworkOperationException(T("TrunkGone"));
        if (step.Kind == ProfileStepKind.CreateVlan)
        {
            await network.CreateInterfaceAsync(trunk.SwitchId, new InterfaceSettings { Label = step.Label!, VlanId = step.VlanId, Mac = CustomMac(step.Mac), Ipv4 = step.Ipv4! });
            return;
        }

        var nic = (step.Kind == ProfileStepKind.SetHostMac ? snapshot.HostNicOn(trunk) : snapshot.InterfacesOn(trunk).FirstOrDefault(n => Same(n.Label, step.Label!)))
            ?? throw new NetworkOperationException(T("NicNotListed"));
        var adapter = snapshot.Find(nic.AdapterId) ?? throw new NetworkOperationException(T("AdapterGone"));
        switch (step.Kind)
        {
            case ProfileStepKind.DeleteVlan:
                await network.RemoveInterfaceAsync(nic.AdapterId);
                break;
            case ProfileStepKind.SetVlanId:
                await network.UpdateInterfaceAsync(nic.AdapterId, InterfaceSettings.Of(adapter, nic) with { VlanId = step.VlanId });
                break;
            case ProfileStepKind.SetHostMac or ProfileStepKind.SetVlanMac:
                await network.UpdateInterfaceAsync(nic.AdapterId, InterfaceSettings.Of(adapter, nic) with { Mac = CustomMac(step.Mac) });
                break;
            case ProfileStepKind.SetVlanEnabled:
                await SetEnabledAsync(nic.AdapterId, step.Enabled);
                break;
            case ProfileStepKind.ConfigureVlanIpv4:
                await network.ChangeIpv4Async(nic.AdapterId, Ipv4Planner.Diff(adapter, step.Ipv4!));
                break;
        }
    }

    private async Task SetEnabledAsync(Guid adapterId, bool enabled)
    {
        await network.SetAdapterEnabledAsync(adapterId, enabled);
        if (enabled) await Task.Delay(EnableDelay);
    }

    public static string Describe(Ipv4Config config) => string.Join(T("ListSeparator"),
    [
        config.Dhcp ? T("Dhcp") : config.Addresses.Count == 0 ? T("NoIpv4") : Isolate(string.Join(", ", config.Addresses)),
        .. config.Dhcp || config.Gateways.Count == 0 ? [] : new[] { T("GatewayValue", string.Join(", ", config.Gateways)) },
        .. config.Dns is { Count: > 0 } ? new[] { T("DnsValue", string.Join(", ", config.Dns)) } : [],
    ]);

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static int Write(NetworkProfile profile, string path)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(profile, Json));
        return 0;
    }

    private static TResult FileAccess<TResult>(string failure, Func<TResult> action)
    {
        try { return action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NetworkOperationException(T(failure, e.Message), e);
        }
    }

    private string PathFor(string name)
    {
        NetworkOperationException.ThrowIf(Validation.CheckLabel(name));
        return Path.Combine(folder, name + ".json");
    }
}
