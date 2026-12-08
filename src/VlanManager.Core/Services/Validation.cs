using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.Core.Services;

/// <summary>Input rules shared by the dialogs, bulk import, profile files and the services themselves.</summary>
public static class Validation
{
    // Illegal in adapter names, or wildcards to the Hyper-V and firewall cmdlets.
    private const string ForbiddenLabelChars = "\\/:*?\"<>|[]`";

    public const string ExampleMac = "02:1A:2B:3C:4D:5E", ExampleAddress = "192.168.10.10/24", ExampleDns = "1.1.1.1";

    public static string? CheckLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return T("LabelEmpty");
        if (label != label.Trim()) return T("LabelSpaces");
        if (label.Length > 64) return T("LabelLong", 64);
        if (label.Any(char.IsControl) || label.IndexOfAny(ForbiddenLabelChars.ToCharArray()) >= 0)
            return T("LabelCharacters", string.Join(' ', ForbiddenLabelChars.ToCharArray()));
        return null;
    }

    public static string? CheckVlanId(int id) => id is >= 1 and <= 4094 ? null : T("VlanRange", 1, 4094);

    /// <summary>Accepts 02:1A:2B:3C:4D:5E, 02-1A-2B-3C-4D-5E or plain hex. Returns the colon form in capitals.</summary>
    public static string? CheckMac(string? text, out string mac)
    {
        text = (text ?? "").Trim().ToUpperInvariant();
        mac = "";
        var separator = text.Length == 17 && text[2] is ':' or '-' ? text[2] : '\0';
        var parts = separator != '\0' ? text.Split(separator) : text.Length == 12 ? [.. text.Chunk(2).Select(c => new string(c))] : [];
        if (parts.Length != 6 || parts.Any(p => p.Length != 2 || !p.All(char.IsAsciiHexDigit)))
            return T("MacFormat", ExampleMac);
        // The lowest bit of the first byte marks group addresses, including broadcast.
        if ((Convert.ToByte(parts[0], 16) & 1) == 1) return T("MacMulticast");
        if (parts.All(p => p == "00")) return T("MacZero");
        mac = string.Join(':', parts);
        return null;
    }

    /// <summary>A random unicast address with the locally-administered bit set, so it can't match real hardware.</summary>
    public static string RandomMac()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(6);
        bytes[0] = (byte)((bytes[0] & 0xFC) | 2);
        return string.Join(':', bytes.Select(b => b.ToString("X2")));
    }

    public static string? CheckDns(IEnumerable<string> servers)
    {
        var seen = new HashSet<string>();
        foreach (var server in servers)
        {
            if (!TryParseIpv4(server, out var ip) || ip >> 24 is 0 or >= 224) return T("DnsInvalid", server);
            if (!seen.Add(server)) return T("DnsTwice", server);
        }
        return null;
    }

    public static string? CheckInterface(InterfaceSettings s) =>
        CheckLabel(s.Label) ?? (s.VlanId is { } id ? CheckVlanId(id) : null) ?? (s.Mac is null ? null : CheckMac(s.Mac, out _)) ?? CheckConfig(s.Ipv4);

    /// <summary>Two interfaces may share a MAC only on different VLANs; on one network, replies would reach the wrong one.</summary>
    public static string? CheckConflicts(NetworkSnapshot snapshot, Guid switchId, InterfaceSettings s, Guid? except = null)
    {
        var others = snapshot.HyperV.Nics.Where(n => n.AdapterId != except).ToList();
        if (others.Any(n => n.Label.Equals(s.Label, StringComparison.OrdinalIgnoreCase))) return T("NameInUse", s.Label);
        return s.Mac is not null && others.FirstOrDefault(n => n.SwitchId == switchId && n.IsManaged && n.VlanId == s.VlanId && n.Mac == s.Mac) is { } twin
            ? T("MacInUse", snapshot.IsHostNetwork(twin) ? T("HostNetwork") : twin.Label, s.Mac, s.VlanId is { } id ? T("VlanTag", id) : T("Untagged")) : null;
    }

    /// <summary>Strict dotted-quad parse. IPAddress.Parse alone also accepts "10.1" and reads "010" as octal.</summary>
    public static bool TryParseIpv4(string? text, out uint value)
    {
        value = 0;
        var parts = (text ?? "").Split('.');
        if (parts.Length != 4) return false;
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || !part.All(char.IsAsciiDigit) || (part.Length > 1 && part[0] == '0')) return false;
            var octet = int.Parse(part);
            if (octet > 255) return false;
            value = (value << 8) | (uint)octet;
        }
        return true;
    }

    public static uint PrefixToMask(int prefix) => prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);

    public static string PrefixToMaskString(int prefix) => ToDotted(PrefixToMask(prefix));

    /// <summary>Accepts "24", "/24" or "255.255.255.0".</summary>
    public static bool TryParsePrefix(string? text, out int prefix)
    {
        text = (text ?? "").Trim().TrimStart('/');
        if (TryParseIpv4(text, out var mask))
        {
            prefix = System.Numerics.BitOperations.PopCount(mask);
            return prefix > 0 && PrefixToMask(prefix) == mask;
        }
        return int.TryParse(text, System.Globalization.NumberStyles.None, null, out prefix) && prefix is >= 1 and <= 32;
    }

    public static string? CheckAddress(string? address, int prefix)
    {
        if (prefix is < 1 or > 32) return T("PrefixRange", 1, 32);
        if (!TryParseIpv4(address, out var ip)) return T("AddressInvalid", address);
        var first = ip >> 24;
        if (first is 0 or 127 || first >= 224) return T("AddressReserved", address);
        if (prefix <= 30)
        {
            var host = ip & ~PrefixToMask(prefix);
            if (host == 0) return T("AddressIsNetwork", address, $"/{prefix}");
            if (host == ~PrefixToMask(prefix)) return T("AddressIsBroadcast", address, $"/{prefix}");
        }
        return null;
    }

    public static bool InSubnet(string address, Ipv4Assignment subnet) =>
        TryParseIpv4(address, out var a) && TryParseIpv4(subnet.Address, out var b)
        && (a & PrefixToMask(subnet.PrefixLength)) == (b & PrefixToMask(subnet.PrefixLength));

    /// <summary>The first and last usable addresses of a subnet. Empty for self-assigned addresses, where no router listens.</summary>
    public static IReadOnlyList<string> SubnetEnds(Ipv4Assignment subnet)
    {
        if (subnet.PrefixLength is < 1 or > 30 || !TryParseIpv4(subnet.Address, out var ip) || ip >> 16 == 0xA9FE) return [];
        var mask = PrefixToMask(subnet.PrefixLength);
        return [ToDotted((ip & mask) + 1), ToDotted((ip | ~mask) - 1)];
    }

    /// <summary>An IPv4 address of a single device, or a host name.</summary>
    public static string? CheckPingTarget(string? target)
    {
        if (TryParseIpv4(target, out var ip)) return ip >> 24 is 0 or >= 224 ? T("PingTargetInvalid", target) : null;
        // Windows would read "10.1" as 10.0.0.1, so anything made of digits and dots has to be a full address.
        return !string.IsNullOrEmpty(target) && !target.All(c => char.IsAsciiDigit(c) || c == '.') && Uri.CheckHostName(target) == UriHostNameType.Dns ? null : T("PingTargetInvalid", target);
    }

    /// <summary>A gateway must be reachable through at least one of the adapter's own subnets.</summary>
    public static string? CheckGateway(string? gateway, IEnumerable<Ipv4Assignment> addresses)
    {
        if (!TryParseIpv4(gateway, out _)) return T("GatewayInvalid", gateway);
        var list = addresses.ToList();
        if (list.Any(a => a.Address == gateway)) return T("GatewayIsOwn", gateway);
        var subnets = list.Where(a => InSubnet(gateway!, a)).ToList();
        if (subnets.Count == 0) return T("GatewayOutside", gateway);
        return subnets.Any(s => CheckAddress(gateway, s.PrefixLength) is null) ? null : T("GatewayUnusable", gateway);
    }

    public static string? CheckConfig(Ipv4Config config)
    {
        if (config.Dns is not null && CheckDns(config.Dns) is { } dnsError) return dnsError;
        if (config.Dhcp) return null;
        foreach (var a in config.Addresses)
            if (CheckAddress(a.Address, a.PrefixLength) is { } error) return error;
        if (config.Addresses.GroupBy(a => a.Address).FirstOrDefault(g => g.Count() > 1) is { } dup)
            return T("AddressTwice", dup.Key);
        foreach (var g in config.Gateways)
            if (CheckGateway(g, config.Addresses) is { } error) return error;
        return null;
    }

    /// <summary>Accepts single ports, lists and ranges: "445", "80,443", "8000-8100". Returns the normalised form.</summary>
    public static string? CheckPorts(string? text, out string normalized)
    {
        normalized = "";
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return T("PortsEmpty", 445);
        var result = new List<string>();
        foreach (var part in parts)
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            var numbers = new int[ends.Length];
            for (var i = 0; i < ends.Length; i++)
                if (!int.TryParse(ends[i], System.Globalization.NumberStyles.None, null, out numbers[i]) || numbers[i] is < 1 or > 65535)
                    return T("PortInvalid", part, 65535);
            if (ends.Length > 2 || (ends.Length == 2 && numbers[0] >= numbers[1])) return T("PortRangeInvalid", part);
            result.Add(string.Join('-', numbers));
        }
        normalized = string.Join(',', result.Distinct());
        return null;
    }

    private static string ToDotted(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";
}

public sealed record BulkImportResult(List<Ipv4Assignment> Addresses, List<string> Gateways, List<string> Errors);

public static class BulkImportParser
{
    /// <summary>
    /// One address per line: "IP/prefix [gateway]" or "IP mask [gateway]", separated by spaces, tabs, commas
    /// or semicolons. Blank lines and lines starting with # are ignored.
    /// </summary>
    public static BulkImportResult Parse(string text)
    {
        var result = new BulkImportResult([], [], []);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (ParseLine(line, result) is { } error) result.Errors.Add(T("ImportLine", i + 1, error));
        }
        return result;
    }

    private static string? ParseLine(string line, BulkImportResult result)
    {
        var fields = line.Split([' ', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (fields.Count == 0) return T("ImportNoAddress");
        if (fields[0].Split('/') is [var bare, var suffix])
        {
            fields[0] = bare;
            fields.Insert(1, suffix);
        }
        if (fields.Count < 2) return T("ImportNoPrefix", "/24");
        if (fields.Count > 3) return T("ImportTooMany");
        if (!Validation.TryParsePrefix(fields[1], out var prefix)) return T("ImportBadPrefix", fields[1]);
        if (Validation.CheckAddress(fields[0], prefix) is { } error) return error;
        if (result.Addresses.Any(a => a.Address == fields[0])) return T("AddressTwice", fields[0]);
        var assignment = new Ipv4Assignment(fields[0], prefix);
        if (fields.Count == 3)
        {
            if (Validation.CheckGateway(fields[2], [assignment]) is { } gatewayError) return gatewayError;
            if (!result.Gateways.Contains(fields[2])) result.Gateways.Add(fields[2]);
        }
        result.Addresses.Add(assignment);
        return null;
    }
}
