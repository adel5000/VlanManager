using System.Text.Json;
using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

/// <summary>Editing one interface: which scripts run, and that they only ever name that interface.</summary>
public class InterfaceTests : IPowerShellRunner, IAdapterReader
{
    private static readonly Guid Port = Guid.NewGuid(), Switch = Guid.NewGuid(), Host = Guid.NewGuid(), Lab = Guid.NewGuid(), Other = Guid.NewGuid(), New = Guid.NewGuid();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly InterfaceSettings Current = new() { Label = "Lab", VlanId = 10, Ipv4 = new() { Addresses = [new("192.168.10.10", 24)] } };

    private readonly List<(string Script, JsonElement Args)> _runs = [];
    private string _newMac = "02:00:00:00:00:01";

    private NetworkManagerService Service => new(this, this, new CommandLog());

    private IEnumerable<string> Scripts => _runs.Select(r => r.Script);

    [Fact]
    public async Task Saving_without_changes_does_nothing()
    {
        Assert.Equal(Lab, await Service.UpdateInterfaceAsync(Lab, Current));
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Vlan_and_dns_changes_keep_the_adapter()
    {
        Assert.Equal(Lab, await Service.UpdateInterfaceAsync(Lab, Current with { VlanId = 30, Ipv4 = Current.Ipv4 with { Dns = ["8.8.8.8"] } }));
        Assert.Equal(["UpdateNic", "SetIpv4"], Scripts);
        Assert.All(_runs, r => Assert.Equal(Lab, r.Args.GetProperty("adapterId").GetGuid()));
        Assert.Equal(30, _runs[0].Args.GetProperty("vlanId").GetInt32());
    }

    [Fact]
    public async Task New_mac_replaces_the_adapter_and_restores_its_addresses_and_dns()
    {
        Assert.Equal(New, await Service.UpdateInterfaceAsync(Lab, Current with { Mac = "020000000001" }));
        Assert.Equal(["ReplaceNic", "WaitAdapter", "SetIpv4"], Scripts);
        Assert.Equal("020000000001", _runs[0].Args.GetProperty("mac").GetString());
        Assert.Equal(New, _runs[2].Args.GetProperty("adapterId").GetGuid());
        Assert.Equal("192.168.10.10", _runs[2].Args.GetProperty("addAddresses")[0].GetProperty("address").GetString());
        Assert.Equal("1.1.1.1", _runs[2].Args.GetProperty("dns")[0].GetString());
    }

    [Fact]
    public async Task A_mac_that_did_not_take_is_reported()
    {
        _newMac = "00:15:5D:00:00:09";
        Assert.Contains("00:15:5D:00:00:09", (await Assert.ThrowsAsync<NetworkOperationException>(() => Service.CreateInterfaceAsync(Switch, new() { Label = "X", Mac = "02:00:00:00:00:01" }))).Message);
    }

    [Fact]
    public async Task Refused_changes_run_nothing()
    {
        await Assert.ThrowsAsync<NetworkOperationException>(() => Service.UpdateInterfaceAsync(Host, new() { Label = "T", VlanId = 5 }));
        await Assert.ThrowsAsync<NetworkOperationException>(() => Service.UpdateInterfaceAsync(Lab, Current with { Label = "Other" }));
        await Assert.ThrowsAsync<NetworkOperationException>(() => Service.UpdateInterfaceAsync(Other, new() { Label = "Other", VlanId = 20, Mac = "02:00:00:00:00:01" }));
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Paused_address_survives_a_restart_and_follows_the_interface_to_a_new_adapter()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "paused.json");
        try
        {
            var service = Service;
            var adapter = (await service.GetAdaptersAsync()).Single(a => a.Id == Lab);
            await new AddressPauseService(service, file).PauseAsync(adapter, "192.168.10.10");
            Assert.Equal("192.168.10.10", _runs.Single().Args.GetProperty("removeAddresses")[0].GetString());

            var pauses = new AddressPauseService(service, file);
            Assert.Empty(pauses.For(adapter)); // the fake adapter still has the address, so it is not shown twice
            var without = adapter with { Addresses = [] };
            Assert.Equal("192.168.10.10/24", pauses.For(without).Single().Assignment.ToString());
            await Assert.ThrowsAsync<NetworkOperationException>(() => pauses.ResumeAsync(without with { Dhcp = true }, "192.168.10.10"));

            await service.UpdateInterfaceAsync(Lab, Current with { Mac = "020000000001" });
            Assert.Empty(pauses.For(without));
            _runs.Clear();
            await pauses.ResumeAsync(without with { Id = New }, "192.168.10.10");
            Assert.Equal("192.168.10.10", _runs.Single().Args.GetProperty("addAddresses")[0].GetProperty("address").GetString());
            Assert.Empty(new AddressPauseService(service, file).For(without with { Id = New }));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    IReadOnlyList<AdapterInfo> IAdapterReader.ReadAdapters() =>
    [
        Nic(Port) with { Kind = AdapterKind.PhysicalEthernet }, Nic(Host), Nic(Other) with { Link = LinkState.Disabled },
        Nic(Lab) with { Dhcp = false, Addresses = [new("192.168.10.10", 24, AddressOrigin.Static)], CustomDns = ["1.1.1.1"] },
        Nic(New) with { CurrentMac = _newMac },
    ];

    private static AdapterInfo Nic(Guid id) => new() { Id = id, InterfaceIndex = 1, Name = "x", Kind = AdapterKind.HyperVVirtual, Link = LinkState.Up, Dhcp = true };

    HyperVState IAdapterReader.ReadHyperVState() => HyperVState.Ready;

    void IAdapterReader.SetEnabled(Guid adapterId, bool enabled) => throw new NotSupportedException();

    Task<JsonElement> IPowerShellRunner.RunAsync(string script, object arguments, IProgress<string>? progress, TimeSpan? timeout, CancellationToken ct)
    {
        if (script != "GetHyperV") _runs.Add((script, JsonSerializer.SerializeToElement(arguments, Json)));
        return Task.FromResult(JsonSerializer.SerializeToElement(script == "GetHyperV"
            ? new
            {
                trunks = new[] { new TrunkInfo(Switch, "T", true, [Port]) },
                nics = new VlanNic[] { new(Host, "T", Switch, "Untagged", null), new(Lab, "Lab", Switch, "Access", 10, "00:15:5D:00:00:01"), new(Other, "Other", Switch, "Access", 20, "00:15:5D:00:00:02") },
            }
            : (object)new { adapterId = New, errors = Array.Empty<string>() }, Json));
    }
}
