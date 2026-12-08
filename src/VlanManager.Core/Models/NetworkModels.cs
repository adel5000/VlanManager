namespace VlanManager.Core.Models;

public enum AdapterKind { PhysicalEthernet, HyperVVirtual }

public enum LinkState { Up, Disconnected, Disabled, NotPresent }

public enum AddressOrigin { Static, Dhcp, LinkLocal, Other }

public sealed record Ipv4Assignment(string Address, int PrefixLength)
{
    public override string ToString() => $"{Address}/{PrefixLength}";
}

public sealed record Ipv4Entry(string Address, int PrefixLength, AddressOrigin Origin)
{
    public Ipv4Assignment Assignment => new(Address, PrefixLength);
}

/// <summary>One Windows network adapter as seen by MSFT_NetAdapter plus its IPv4 settings.</summary>
public sealed record AdapterInfo
{
    public required Guid Id { get; init; }
    public required int InterfaceIndex { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    /// <summary>The MAC burned into the hardware, used to recognise the port in profiles.</summary>
    public string Mac { get; init; } = "";

    /// <summary>The MAC in use, which differs when the driver overrides it.</summary>
    public string CurrentMac { get; init; } = "";

    /// <summary>
    /// A VLAN ID set in the network card's own driver. The card then tags everything itself and drops all other
    /// VLANs, so untagged DHCP and a trunk cannot work.
    /// </summary>
    public int? DriverVlanId { get; init; }

    public ulong LinkSpeed { get; init; }
    public required AdapterKind Kind { get; init; }
    public required LinkState Link { get; init; }
    public bool Dhcp { get; init; }
    public IReadOnlyList<Ipv4Entry> Addresses { get; init; } = [];
    public IReadOnlyList<string> Gateways { get; init; } = [];

    /// <summary>The DNS servers in use, wherever they came from.</summary>
    public IReadOnlyList<string> Dns { get; init; } = [];

    /// <summary>Manually set DNS servers. Empty when they come from DHCP or there are none.</summary>
    public IReadOnlyList<string> CustomDns { get; init; } = [];

    public bool IsEnabled => Link is LinkState.Up or LinkState.Disconnected;

    public IEnumerable<Ipv4Assignment> StaticAddresses =>
        Addresses.Where(a => a.Origin == AddressOrigin.Static).Select(a => a.Assignment);

    /// <summary>The settings that are configured, as opposed to leased.</summary>
    public Ipv4Config ToConfig() => Dhcp
        ? new Ipv4Config { Dhcp = true, Dns = [.. CustomDns] }
        : new Ipv4Config { Addresses = [.. StaticAddresses], Gateways = [.. Gateways], Dns = [.. CustomDns] };
}

public enum HyperVState
{
    /// <summary>The feature does not exist on this edition of Windows (Home).</summary>
    Unsupported,
    Disabled,
    /// <summary>Turned on, but the management service is not running: normally a pending restart.</summary>
    RestartRequired,
    Ready,
    /// <summary>Installed, but its state could not be read (see <see cref="HyperVInfo.Error"/>).</summary>
    Error,
}

/// <summary>An external virtual switch bound to a physical port.</summary>
public sealed record TrunkInfo(Guid SwitchId, string Name, bool AllowManagementOS, IReadOnlyList<Guid> PhysicalAdapterIds);

/// <summary>A host virtual adapter on a trunk. <see cref="VlanId"/> is null when it is untagged.</summary>
/// <param name="CustomMac">
/// Whether the MAC was chosen by hand. Hyper-V does not record that for host adapters, so MAC spoofing, which is
/// turned on for custom MACs only, doubles as the marker.
/// </param>
public sealed record VlanNic(Guid AdapterId, string Label, Guid SwitchId, string Mode, int? VlanId, string Mac = "", bool CustomMac = false)
{
    /// <summary>False for modes this app does not handle, such as a trunk-mode adapter made elsewhere.</summary>
    public bool IsManaged => VlanId is not null || Mode == "Untagged";
}

/// <summary>Everything that can be chosen for one virtual interface.</summary>
public sealed record InterfaceSettings
{
    public required string Label { get; init; }

    /// <summary>Null is untagged.</summary>
    public int? VlanId { get; init; }

    /// <summary>Null lets Hyper-V generate one.</summary>
    public string? Mac { get; init; }

    public Ipv4Config Ipv4 { get; init; } = new() { Dhcp = true };

    public static InterfaceSettings Of(AdapterInfo adapter, VlanNic nic) =>
        new() { Label = nic.Label, VlanId = nic.VlanId, Mac = nic.CustomMac ? nic.Mac : null, Ipv4 = adapter.ToConfig() };
}

public sealed record HyperVInfo(HyperVState State, IReadOnlyList<TrunkInfo> Trunks, IReadOnlyList<VlanNic> Nics, string? Error = null)
{
    public static HyperVInfo Empty(HyperVState state, string? error = null) => new(state, [], [], error);
}

public sealed record NetworkSnapshot(IReadOnlyList<AdapterInfo> Adapters, HyperVInfo HyperV)
{
    public IEnumerable<AdapterInfo> PhysicalAdapters => Adapters.Where(a => a.Kind == AdapterKind.PhysicalEthernet);

    public AdapterInfo? Find(Guid id) => Adapters.FirstOrDefault(a => a.Id == id);

    public TrunkInfo? TrunkFor(Guid physicalId) => HyperV.Trunks.FirstOrDefault(t => t.PhysicalAdapterIds.Contains(physicalId));

    public VlanNic? NicFor(Guid adapterId) => HyperV.Nics.FirstOrDefault(n => n.AdapterId == adapterId);

    public IEnumerable<VlanNic> NicsOn(TrunkInfo trunk) => HyperV.Nics.Where(n => n.SwitchId == trunk.SwitchId);

    /// <summary>The host network: the untagged adapter Hyper-V creates with the switch and names after it.</summary>
    public VlanNic? HostNicOn(TrunkInfo trunk) => NicsOn(trunk).FirstOrDefault(n => n.Mode == "Untagged" && n.Label == trunk.Name);

    public bool IsHostNetwork(VlanNic nic) => HyperV.Trunks.Any(t => t.SwitchId == nic.SwitchId && HostNicOn(t)?.AdapterId == nic.AdapterId);

    /// <summary>The interfaces added to a trunk by hand, tagged or not.</summary>
    public IEnumerable<VlanNic> InterfacesOn(TrunkInfo trunk) => NicsOn(trunk).Where(n => n.IsManaged && !IsHostNetwork(n));

    /// <summary>The adapter that took over the port's own traffic: the port itself, or the host network once a switch owns the port.</summary>
    public AdapterInfo? UntaggedAdapterFor(Guid physicalId)
    {
        if (TrunkFor(physicalId) is not { } trunk) return Find(physicalId);
        return HostNicOn(trunk) is { } nic ? Find(nic.AdapterId) : null;
    }
}

public sealed record Ipv4Config
{
    public bool Dhcp { get; init; }
    public List<Ipv4Assignment> Addresses { get; init; } = [];
    public List<string> Gateways { get; init; } = [];

    /// <summary>Null leaves DNS alone. Empty means automatic with DHCP, and none with static addresses.</summary>
    public List<string>? Dns { get; init; }
}

/// <summary>A batch of IPv4 edits to one adapter, applied additions first so a failed add never strands the adapter.</summary>
public sealed record Ipv4Change
{
    public bool UseDhcp { get; init; }
    public bool DisableDhcp { get; init; }
    public List<Ipv4Assignment> AddAddresses { get; init; } = [];
    public List<Ipv4Assignment> ResizeAddresses { get; init; } = [];
    public List<string> RemoveAddresses { get; init; } = [];
    public List<string> AddGateways { get; init; } = [];
    public List<string> RemoveGateways { get; init; } = [];

    /// <summary>Null leaves DNS alone; empty clears manual servers.</summary>
    public List<string>? Dns { get; init; }

    public bool IsEmpty => !UseDhcp && !DisableDhcp && Dns is null && AddAddresses.Count + ResizeAddresses.Count + RemoveAddresses.Count
        + AddGateways.Count + RemoveGateways.Count == 0;
}

public enum GuardProtocol { Tcp, Udp, Both }

public enum GuardDirection { Inbound, Outbound, Both }

/// <summary>One Port Guard entry. It is backed by up to four Windows Firewall rules sharing <see cref="Key"/>.</summary>
public sealed record PortGuardRule(string Key, string Ports, GuardProtocol Protocol, GuardDirection Direction, string? InterfaceAlias, bool Enabled);

public sealed record PortGuardStatus(IReadOnlyList<PortGuardRule> Rules, IReadOnlyList<string> DisabledFirewallProfiles);
