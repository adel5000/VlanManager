using System.Management;
using Microsoft.Win32;
using VlanManager.Core.Models;

namespace VlanManager.Core.Services;

public interface IAdapterReader
{
    IReadOnlyList<AdapterInfo> ReadAdapters();
    HyperVState ReadHyperVState();

    /// <summary>Enables or disables an adapter in-process, which avoids the wait for a PowerShell start.</summary>
    void SetEnabled(Guid adapterId, bool enabled);
}

/// <summary>Direct WMI access (root\StandardCimv2), cheap enough to poll for live status. Reading needs no elevation.</summary>
public sealed class WmiAdapterReader : IAdapterReader
{
    private const string Cim = @"root\StandardCimv2";

    public IReadOnlyList<AdapterInfo> ReadAdapters()
    {
        var addresses = Query(Cim, "SELECT * FROM MSFT_NetIPAddress WHERE AddressFamily = 2", o => (
            Index: ToInt(o["InterfaceIndex"]),
            Entry: new Ipv4Entry((string)o["IPAddress"], ToInt(o["PrefixLength"]), ToInt(o["PrefixOrigin"]) switch
            {
                1 => AddressOrigin.Static,
                2 => AddressOrigin.LinkLocal,
                3 => AddressOrigin.Dhcp,
                _ => AddressOrigin.Other,
            }))).ToLookup(x => x.Index, x => x.Entry);
        var gateways = Query(Cim, "SELECT * FROM MSFT_NetRoute WHERE DestinationPrefix = '0.0.0.0/0'",
            o => (Index: ToInt(o["InterfaceIndex"]), Hop: (string)o["NextHop"])).Where(x => x.Hop != "0.0.0.0").ToLookup(x => x.Index, x => x.Hop);
        var dhcp = Query(Cim, "SELECT * FROM MSFT_NetIPInterface WHERE AddressFamily = 2",
            o => (Index: ToInt(o["InterfaceIndex"]), On: ToInt(o["Dhcp"]) == 1)).GroupBy(x => x.Index).ToDictionary(g => g.Key, g => g.First().On);

        var dns = Query(Cim, "SELECT * FROM MSFT_DNSClientServerAddress WHERE AddressFamily = 2",
            o => (Index: ToInt(o["InterfaceIndex"]), Servers: o["ServerAddresses"] as string[] ?? [])).ToLookup(x => x.Index, x => x.Servers);

        // TCP/IP drops a disabled adapter entirely; its settings then only exist in the registry.
        return [.. Query(Cim, "SELECT * FROM MSFT_NetAdapter", ReadAdapter)
            .OfType<AdapterInfo>()
            .Select(a => a with { CustomDns = ReadCustomDns(a.Id) })
            .Select(a => dhcp.TryGetValue(a.InterfaceIndex, out var isDhcp)
                ? a with { Dhcp = isDhcp, Addresses = [.. addresses[a.InterfaceIndex]], Gateways = [.. gateways[a.InterfaceIndex].Distinct()], Dns = [.. dns[a.InterfaceIndex].SelectMany(s => s)] }
                : WithStoredIpv4(a))
            .OrderBy(a => a.Kind).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public HyperVState ReadHyperVState()
    {
        // InstallState: 1 enabled, 2 disabled, 3 absent.
        var features = Query(@"root\cimv2", "SELECT * FROM Win32_OptionalFeature WHERE Name = 'Microsoft-Hyper-V-Services' OR Name = 'Microsoft-Hyper-V-Management-PowerShell'",
            o => ToInt(o["InstallState"]));
        if (features.Count < 2 || features.Contains(3)) return HyperVState.Unsupported;
        if (features.Contains(2)) return HyperVState.Disabled;
        var running = Query(@"root\cimv2", "SELECT * FROM Win32_Service WHERE Name = 'vmms'", o => o["State"] as string).Contains("Running");
        return running ? HyperVState.Ready : HyperVState.RestartRequired;
    }

    public void SetEnabled(Guid adapterId, bool enabled)
    {
        using var searcher = new ManagementObjectSearcher(Cim, $"SELECT * FROM MSFT_NetAdapter WHERE DeviceID = '{adapterId:B}'");
        using var found = searcher.Get();
        using var adapter = found.Cast<ManagementObject>().FirstOrDefault() ?? throw new NetworkOperationException(Localizer.T("AdapterGone"));
        using var output = adapter.InvokeMethod(enabled ? "Enable" : "Disable", null, (InvokeMethodOptions?)null);
        var code = output is null ? 0u : Convert.ToUInt32(output["ReturnValue"]);
        if (code != 0) throw new ManagementException(Localizer.T("AdapterCode", code));
    }

    private static AdapterInfo? ReadAdapter(ManagementBaseObject o)
    {
        if (Classify(o) is not { } kind || !Guid.TryParse(o["DeviceID"] as string, out var id)) return null;
        var operational = ToInt(o["InterfaceOperationalStatus"]);
        return new AdapterInfo
        {
            Id = id,
            InterfaceIndex = ToInt(o["InterfaceIndex"]),
            Name = o["Name"] as string ?? "",
            Description = o["InterfaceDescription"] as string ?? "",
            Mac = FormatMac(o["PermanentAddress"] as string),
            CurrentMac = FormatMac((o["NetworkAddresses"] as string[])?.FirstOrDefault() ?? o["PermanentAddress"] as string),
            DriverVlanId = kind == AdapterKind.PhysicalEthernet ? ReadDriverVlan(id) : null,
            LinkSpeed = o["TransmitLinkSpeed"] is { } speed ? Convert.ToUInt64(speed) : 0,
            Kind = kind,
            Link = ToInt(o["State"]) == 3 ? LinkState.Disabled
                // Only hardware can be unplugged. A virtual adapter that looks absent is disabled and needs its switch.
                : operational == 6 && kind == AdapterKind.PhysicalEthernet ? LinkState.NotPresent
                : ToInt(o["InterfaceAdminStatus"]) == 2 ? LinkState.Disabled
                : operational == 1 ? LinkState.Up : LinkState.Disconnected,
        };
    }

    private static AdapterKind? Classify(ManagementBaseObject o)
    {
        if (o["Hidden"] is true) return null;
        // Host adapters of a virtual switch usually report no ComponentID, only this description.
        if (o["ComponentID"] is "vms_mp" || (o["Virtual"] is true && o["InterfaceDescription"] is string d && d.StartsWith("Hyper-V Virtual Ethernet Adapter", StringComparison.OrdinalIgnoreCase)))
            return AdapterKind.HyperVVirtual;
        // Ethernet interface type, real hardware, and not one of the wireless media (WLAN, WWAN, 802.11, Bluetooth).
        return ToInt(o["InterfaceType"]) == 6 && o["HardwareInterface"] is true && o["Virtual"] is not true
            && ToInt(o["NdisPhysicalMedium"]) is not (1 or 8 or 9 or 10) ? AdapterKind.PhysicalEthernet : null;
    }

    private static RegistryKey? OpenTcpip(Guid id) => Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id:B}");

    /// <summary>WMI does not say whether DNS servers were set by hand or leased; the registry keeps them apart.</summary>
    private static string[] ReadCustomDns(Guid id)
    {
        using var key = OpenTcpip(id);
        return (key?.GetValue("NameServer") as string ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
    }

    private static AdapterInfo WithStoredIpv4(AdapterInfo info)
    {
        info = info with { Dns = info.CustomDns };
        using var key = OpenTcpip(info.Id);
        if (key?.GetValue("EnableDHCP") is not 0) return info with { Dhcp = true };
        var addresses = new List<Ipv4Entry>();
        foreach (var (ip, mask) in (key.GetValue("IPAddress") as string[] ?? []).Zip(key.GetValue("SubnetMask") as string[] ?? []))
            if (ip is not ("" or "0.0.0.0") && Validation.TryParsePrefix(mask, out var prefix)) addresses.Add(new(ip, prefix, AddressOrigin.Static));
        return info with
        {
            Addresses = addresses,
            Gateways = [.. (key.GetValue("DefaultGateway") as string[] ?? []).Where(g => g is not ("" or "0.0.0.0"))],
        };
    }

    private static int? ReadDriverVlan(Guid id)
    {
        using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}");
        foreach (var name in adapters?.GetSubKeyNames().Where(n => n.All(char.IsAsciiDigit)) ?? [])
        {
            using var key = adapters!.OpenSubKey(name);
            if (!Guid.TryParse(key?.GetValue("NetCfgInstanceId") as string, out var found) || found != id) continue;
            // "VlanID" is the standard keyword; Realtek uses its own.
            foreach (var keyword in (string[])["VlanID", "*VlanID", "RegVlanid"])
                if (int.TryParse(key!.GetValue(keyword)?.ToString(), out var vlan) && vlan > 0) return vlan;
            return null;
        }
        return null;
    }

    private static string FormatMac(string? raw) =>
        raw is { Length: 12 } ? string.Join(':', raw.Chunk(2).Select(c => new string(c))) : raw ?? "";

    private static int ToInt(object? value) => value is null ? 0 : unchecked((int)Convert.ToInt64(value));

    private static List<T> Query<T>(string scope, string wql, Func<ManagementBaseObject, T> map)
    {
        using var searcher = new ManagementObjectSearcher(scope, wql);
        using var rows = searcher.Get();
        var list = new List<T>();
        foreach (var row in rows)
            using (row) list.Add(map(row));
        return list;
    }
}
