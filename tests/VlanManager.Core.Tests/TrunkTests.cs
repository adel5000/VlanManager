using System.Text.Json;
using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

/// <summary>What happens to the port's IP settings when it becomes a trunk.</summary>
public class TrunkTests : IPowerShellRunner, IAdapterReader
{
    private static readonly Guid Port = Guid.NewGuid(), Host = Guid.NewGuid(), Switch = Guid.NewGuid();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private bool _bound;
    private JsonElement _ipv4;

    [Fact]
    public async Task Host_adapter_gets_dhcp_by_default()
    {
        await Service().InitializeTrunkAsync(Port);
        Assert.Equal(Host, _ipv4.GetProperty("adapterId").GetGuid());
        Assert.True(_ipv4.GetProperty("useDhcp").GetBoolean());
    }

    [Fact]
    public async Task Static_settings_move_over_when_asked()
    {
        await Service().InitializeTrunkAsync(Port, keepIpv4: true);
        Assert.False(_ipv4.GetProperty("useDhcp").GetBoolean());
        Assert.Equal("192.168.10.10", _ipv4.GetProperty("addAddresses")[0].GetProperty("address").GetString());
        Assert.Equal("192.168.10.1", _ipv4.GetProperty("addGateways")[0].GetString());
    }

    private NetworkManagerService Service() => new(this, this, new CommandLog()) { MigrationDelay = TimeSpan.Zero };

    IReadOnlyList<AdapterInfo> IAdapterReader.ReadAdapters() =>
    [
        new() { Id = Port, InterfaceIndex = 1, Name = "Ethernet", Kind = AdapterKind.PhysicalEthernet, Link = LinkState.Up, Addresses = [new("192.168.10.10", 24, AddressOrigin.Static)], Gateways = ["192.168.10.1"] },
        .. _bound ? new AdapterInfo[] { new() { Id = Host, InterfaceIndex = 2, Name = "vEthernet (T)", Kind = AdapterKind.HyperVVirtual, Link = LinkState.Up, Dhcp = true } } : [],
    ];

    HyperVState IAdapterReader.ReadHyperVState() => HyperVState.Ready;

    void IAdapterReader.SetEnabled(Guid adapterId, bool enabled) => throw new NotSupportedException();

    Task<JsonElement> IPowerShellRunner.RunAsync(string script, object arguments, IProgress<string>? progress, TimeSpan? timeout, CancellationToken ct)
    {
        if (script == "InitializeTrunk") _bound = true;
        if (script == "SetIpv4") _ipv4 = JsonSerializer.SerializeToElement(arguments, Json);
        return Task.FromResult(JsonSerializer.SerializeToElement(script == "GetHyperV"
            ? new { trunks = _bound ? new[] { new TrunkInfo(Switch, "T", true, [Port]) } : [], nics = _bound ? new[] { new VlanNic(Host, "T", Switch, "Untagged", null) } : [] }
            : (object)new { errors = Array.Empty<string>() }, Json));
    }
}
