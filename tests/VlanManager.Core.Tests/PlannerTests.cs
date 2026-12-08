using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

public class PlannerTests
{
    private static readonly Guid PortId = Guid.NewGuid(), SwitchId = Guid.NewGuid(), HostId = Guid.NewGuid(), MgmtId = Guid.NewGuid(), LabId = Guid.NewGuid(), NetId = Guid.NewGuid();

    private static AdapterInfo Adapter(Guid id, string name, LinkState link = LinkState.Up, bool dhcp = false, string[]? ips = null, string[]? gateways = null) => new()
    {
        Id = id, InterfaceIndex = 1, Name = name, Link = link, Dhcp = dhcp,
        Kind = id == PortId ? AdapterKind.PhysicalEthernet : AdapterKind.HyperVVirtual,
        Addresses = [.. (ips ?? []).Select(i => new Ipv4Entry(i.Split('/')[0], int.Parse(i.Split('/')[1]), AddressOrigin.Static))],
        Gateways = gateways ?? [],
    };

    private static Ipv4Config Static(params string[] ips) => new() { Addresses = [.. ips.Select(i => new Ipv4Assignment(i.Split('/')[0], int.Parse(i.Split('/')[1])))] };

    private static NetworkSnapshot Plain(LinkState link = LinkState.Up) =>
        new([Adapter(PortId, "Ethernet", link, ips: ["10.0.0.5/24"], gateways: ["10.0.0.1"])], HyperVInfo.Empty(HyperVState.Ready));

    private static NetworkSnapshot Trunked(LinkState lab = LinkState.Up) => new(
        [
            Adapter(PortId, "Ethernet", ips: ["9.9.9.9/24"]), // stale registry values on a bound port must be ignored
            Adapter(HostId, "vEthernet (T)", ips: ["10.0.0.5/24"], gateways: ["10.0.0.1"]),
            Adapter(MgmtId, "vEthernet (Mgmt)", ips: ["10.0.10.5/24"]),
            Adapter(LabId, "vEthernet (Lab)", lab, dhcp: true) with { CustomDns = ["1.1.1.1"] },
            Adapter(NetId, "vEthernet (Net)", dhcp: true),
        ],
        new HyperVInfo(HyperVState.Ready, [new(SwitchId, "T", true, [PortId])],
            [new(HostId, "T", SwitchId, "Untagged", null), new(MgmtId, "Mgmt", SwitchId, "Access", 10), new(LabId, "Lab", SwitchId, "Access", 20, "02:00:00:00:00:20", true), new(NetId, "Net", SwitchId, "Untagged", null, "00:15:5D:00:00:01")]));

    [Fact]
    public void Capturing_then_planning_the_same_network_needs_no_changes()
    {
        foreach (var s in (NetworkSnapshot[])[Plain(), Plain(LinkState.Disabled), Trunked(), Trunked(LinkState.Disabled)])
        {
            var port = s.Find(PortId)!;
            var profile = ProfileService.Capture("P", s, port);
            Assert.Equal("10.0.0.5/24", profile.Port.Ipv4!.Addresses.Single().ToString());
            Assert.Empty(ProfileService.Plan(profile, s, port, deleteOthers: true));
        }
    }

    [Fact]
    public void Trunk_profile_on_a_plain_port_builds_everything()
    {
        var s = Plain();
        var steps = ProfileService.Plan(ProfileService.Capture("P", Trunked(LinkState.Disabled), Trunked().Find(PortId)!), s, s.Find(PortId)!, false);
        Assert.Equal([ProfileStepKind.InitializeTrunk, ProfileStepKind.CreateVlan, ProfileStepKind.CreateVlan, ProfileStepKind.SetVlanEnabled, ProfileStepKind.CreateVlan], steps.Select(x => x.Kind));
    }

    [Fact]
    public void Disabled_vlan_is_retagged_before_it_is_briefly_enabled_for_an_ip_edit()
    {
        var s = Trunked(LinkState.Disabled);
        var profile = new NetworkProfile { Name = "P", Port = new() { IsTrunk = true }, Vlans = [new() { Label = "lab", VlanId = 30, Enabled = false, Ipv4 = Static("10.0.30.5/24") }] };
        var steps = ProfileService.Plan(profile, s, s.Find(PortId)!, deleteOthers: true);
        Assert.Equal(
            [ProfileStepKind.DeleteVlan, ProfileStepKind.DeleteVlan, ProfileStepKind.SetVlanId, ProfileStepKind.SetVlanEnabled, ProfileStepKind.ConfigureVlanIpv4, ProfileStepKind.SetVlanEnabled],
            steps.Select(x => x.Kind));
        Assert.DoesNotContain(ProfileService.Plan(profile, s, s.Find(PortId)!, deleteOthers: false), x => x.Kind == ProfileStepKind.DeleteVlan);
    }

    [Fact]
    public void Profile_restores_macs_dns_and_untagged_interfaces()
    {
        var s = Trunked();
        var saved = ProfileService.Capture("P", s, s.Find(PortId)!);
        Assert.Equal(("dynamic", "02:00:00:00:00:20", 0), (saved.Port.HostMac, saved.Vlans[1].Mac, saved.Vlans[2].VlanId));
        Assert.Equal(["1.1.1.1"], saved.Vlans[1].Ipv4.Dns);

        var wanted = saved with
        {
            Port = saved.Port with { HostMac = "02-1a-2b-3c-4d-5e" },
            Vlans = [saved.Vlans[0] with { Ipv4 = saved.Vlans[0].Ipv4 with { Dns = ["192.168.10.1"] } }, saved.Vlans[1] with { Mac = "dynamic", VlanId = 0 }, saved.Vlans[2] with { Mac = null }],
        };
        Assert.Equal([ProfileStepKind.SetHostMac, ProfileStepKind.ConfigureVlanIpv4, ProfileStepKind.SetVlanId, ProfileStepKind.SetVlanMac],
            ProfileService.Plan(wanted, s, s.Find(PortId)!, true).Select(x => x.Kind));
        Assert.Null(ProfileService.Check(wanted));
        Assert.NotNull(ProfileService.Check(wanted with { Vlans = [saved.Vlans[2] with { Mac = "02:1A:2B:3C:4D:5E" }] }));
    }

    [Fact]
    public void One_mac_may_repeat_only_on_another_vlan()
    {
        var wanted = new InterfaceSettings { Label = "New", VlanId = 20, Mac = "02:00:00:00:00:20" };
        Assert.NotNull(Validation.CheckConflicts(Trunked(), SwitchId, wanted));
        Assert.Null(Validation.CheckConflicts(Trunked(), SwitchId, wanted with { VlanId = 30 }));
        Assert.Null(Validation.CheckConflicts(Trunked(), SwitchId, wanted, except: LabId));
        Assert.NotNull(Validation.CheckConflicts(Trunked(), SwitchId, wanted with { Label = "MGMT", Mac = null }));
    }

    [Fact]
    public void Dns_changes_only_when_asked_or_when_turning_dhcp_on()
    {
        var a = Adapter(MgmtId, "x", ips: ["10.0.0.5/24"]) with { CustomDns = ["1.1.1.1"] };
        Assert.True(Ipv4Planner.Diff(a, Static("10.0.0.5/24")).IsEmpty);
        Assert.Equal([], Ipv4Planner.Diff(a, Static("10.0.0.5/24") with { Dns = [] }).Dns);
        Assert.Equal([], Ipv4Planner.Diff(a, new Ipv4Config { Dhcp = true }).Dns);
        Assert.Null(Ipv4Planner.Diff(a, new Ipv4Config { Dhcp = true, Dns = ["1.1.1.1"] }).Dns);
    }

    [Fact]
    public void Diff_is_minimal()
    {
        var a = Adapter(MgmtId, "x", ips: ["10.0.0.5/24", "10.0.0.6/24", "10.0.0.7/24"], gateways: ["10.0.0.1"]);
        var d = Ipv4Planner.Diff(a, Static("10.0.0.5/24", "10.0.0.6/25", "10.0.0.8/24") with { Gateways = ["10.0.0.2"] });
        Assert.Equal("10.0.0.8/24", d.AddAddresses.Single().ToString());
        Assert.Equal("10.0.0.6/25", d.ResizeAddresses.Single().ToString());
        Assert.Equal("10.0.0.7", d.RemoveAddresses.Single());
        Assert.Equal(("10.0.0.2", "10.0.0.1"), (d.AddGateways.Single(), d.RemoveGateways.Single()));
        Assert.False(d.DisableDhcp);
    }

    [Fact]
    public void Removing_an_address_drops_its_gateway_only_when_nothing_else_reaches_it()
    {
        var two = Adapter(MgmtId, "x", ips: ["10.0.0.5/24", "10.0.0.6/24"], gateways: ["10.0.0.1"]);
        Assert.Equal("10.0.0.1", Ipv4Planner.Remove(two, "10.0.0.5").Gateways.Single());
        var mixed = Adapter(MgmtId, "x", ips: ["10.0.0.5/24", "10.0.1.6/24"], gateways: ["10.0.0.1"]);
        Assert.Empty(Ipv4Planner.Remove(mixed, "10.0.0.5").Gateways);
    }

    [Fact]
    public void Profiles_round_trip_and_hostile_files_are_rejected()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var log = new CommandLog();
            var service = new ProfileService(null!, log, folder);
            var s = Trunked();
            service.Save(ProfileService.Capture("Office", s, s.Find(PortId)!));
            Assert.Empty(ProfileService.Plan(service.List().Single(), s, s.Find(PortId)!, true));

            foreach (var bad in (string[])["{", "null", "{}", """{"version":9,"name":"x"}""", """{"version":1,"name":"x","vlans":[null]}""", """{"version":2,"name":"x","vlans":[{"label":"a"}]}""",
                """{"version":2,"name":"x","vlans":[{"label":"a","vlanId":5,"mac":"x; calc"}]}""", """{"version":2,"name":"x","vlans":[{"label":"a","vlanId":5,"ipv4":{"dhcp":true,"dns":["x"]}}]}""",
                """{"version":1,"name":"x","vlans":[{"label":"*","vlanId":5}]}""", """{"version":1,"name":"x","vlans":[{"label":"a","vlanId":5000}]}""",
                """{"version":1,"name":"x","port":{"ipv4":{"addresses":[{"address":"1.1.1.1 & calc","prefixLength":24}]}}}""", """{"version":1,"name":"x","port":null}"""])
            {
                var path = Path.Combine(folder, "bad.txt");
                File.WriteAllText(path, bad);
                Assert.Throws<NetworkOperationException>(() => service.Read(path));
            }
            var old = Path.Combine(folder, "old.txt");
            File.WriteAllText(old, """{"version":1,"name":"x","vlans":[{"label":"a","vlanId":5}]}""");
            Assert.Null(service.Read(old).Vlans.Single().Mac);
            Assert.Throws<NetworkOperationException>(() => service.Delete("..\\x"));
        }
        finally { Directory.Delete(folder, true); }
    }
}
