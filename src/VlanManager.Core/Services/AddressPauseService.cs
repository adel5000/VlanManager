using System.Text.Json;
using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.Core.Services;

/// <summary>A static address taken off its adapter for now, with the gateways that went with it.</summary>
public sealed record PausedAddress(string Address, int PrefixLength, List<string> Gateways)
{
    public Ipv4Assignment Assignment => new(Address, PrefixLength);
}

/// <summary>
/// Windows can't switch off a single address, so pausing removes it and remembers it in a file, and resuming adds it back.
/// </summary>
public sealed class AddressPauseService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly NetworkManagerService _network;
    private readonly string _file;
    private readonly Dictionary<Guid, List<PausedAddress>> _paused;

    public AddressPauseService(NetworkManagerService network, string file)
    {
        _network = network;
        _file = file;
        _paused = Read(file);
        network.AdapterReplaced += Move;
    }

    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VlanManager", "paused.json");

    /// <summary>The adapter's paused addresses, except any that were added again by other means.</summary>
    public IReadOnlyList<PausedAddress> For(AdapterInfo adapter) =>
        [.. _paused.GetValueOrDefault(adapter.Id, []).Where(p => adapter.Addresses.All(a => a.Address != p.Address))];

    public async Task PauseAsync(AdapterInfo adapter, string address, IProgress<string>? progress = null)
    {
        var assignment = adapter.StaticAddresses.FirstOrDefault(a => a.Address == address) ?? throw new NetworkOperationException(T("AddressGone"));
        var left = Ipv4Planner.Remove(adapter, address);
        // Remembered first: if the app stops halfway, the address is not lost.
        Forget(adapter.Id, address, save: false);
        ListFor(adapter.Id).Add(new(address, assignment.PrefixLength, [.. adapter.Gateways.Except(left.Gateways)]));
        Save();
        try
        {
            await _network.ChangeIpv4Async(adapter.Id, Ipv4Planner.Diff(adapter, left), progress);
        }
        catch (NetworkOperationException)
        {
            // Keep the record if the address did go: For() hides it as long as the adapter still has it.
            if ((await _network.GetAdaptersAsync()).FirstOrDefault(a => a.Id == adapter.Id)?.Addresses.Any(a => a.Address == address) == true) Forget(adapter.Id, address);
            throw;
        }
    }

    public async Task ResumeAsync(AdapterInfo adapter, string address, IProgress<string>? progress = null)
    {
        // Adding a static address would silently end DHCP.
        if (adapter.Dhcp) throw new NetworkOperationException(T("ResumeNeedsStatic"));
        var paused = For(adapter).FirstOrDefault(p => p.Address == address) ?? throw new NetworkOperationException(T("AddressGone"));
        var config = Ipv4Planner.Add(adapter, [paused.Assignment], paused.Gateways);
        NetworkOperationException.ThrowIf(Validation.CheckConfig(config));
        await _network.ChangeIpv4Async(adapter.Id, Ipv4Planner.Diff(adapter, config), progress);
        Forget(adapter.Id, address);
    }

    /// <summary>Drops one paused address, or all of them when the interface itself is gone.</summary>
    public void Forget(Guid adapterId, string? address = null) => Forget(adapterId, address, save: true);

    private void Forget(Guid adapterId, string? address, bool save)
    {
        if (!_paused.TryGetValue(adapterId, out var list) || list.RemoveAll(p => address is null || p.Address == address) == 0) return;
        if (list.Count == 0) _paused.Remove(adapterId);
        if (save) Save();
    }

    private void Move(Guid from, Guid to)
    {
        if (!_paused.Remove(from, out var list)) return;
        var target = ListFor(to);
        target.AddRange(list.Where(p => target.All(t => t.Address != p.Address)));
        Save();
    }

    private List<PausedAddress> ListFor(Guid id) => _paused.TryGetValue(id, out var list) ? list : _paused[id] = [];

    private static Dictionary<Guid, List<PausedAddress>> Read(string file)
    {
        try
        {
            var data = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<Guid, List<PausedAddress>>>(File.ReadAllText(file), Json) : null;
            return (data ?? []).Where(x => x.Value is not null).ToDictionary(x => x.Key,
                x => x.Value.Where(p => p is { Address: not null, Gateways: not null } && Validation.CheckAddress(p.Address, p.PrefixLength) is null).ToList());
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_paused, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NetworkOperationException(T("PausedNotSaved", e.Message), e);
        }
    }
}
