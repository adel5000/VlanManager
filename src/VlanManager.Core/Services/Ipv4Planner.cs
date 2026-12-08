using VlanManager.Core.Models;

namespace VlanManager.Core.Services;

/// <summary>Works out the smallest set of edits for an IPv4 goal.</summary>
public static class Ipv4Planner
{
    /// <summary>Edits that turn the adapter's current settings into exactly <paramref name="desired"/>.</summary>
    public static Ipv4Change Diff(AdapterInfo current, Ipv4Config desired)
    {
        var dns = desired.Dns is null || desired.Dns.SequenceEqual(current.CustomDns) ? null : desired.Dns;
        // Leftover manual servers would override the ones DHCP hands out, so they go unless they were asked for.
        if (desired.Dhcp) return new Ipv4Change { UseDhcp = !current.Dhcp, Dns = !current.Dhcp && desired.Dns is null ? [] : dns };
        if (current.Dhcp) return new Ipv4Change { Dns = dns, DisableDhcp = true, AddAddresses = [.. desired.Addresses], AddGateways = [.. desired.Gateways] };

        var have = current.StaticAddresses.ToDictionary(a => a.Address);
        var want = desired.Addresses.Select(a => a.Address).ToHashSet();
        return new Ipv4Change
        {
            Dns = dns,
            AddAddresses = [.. desired.Addresses.Where(a => !have.ContainsKey(a.Address))],
            ResizeAddresses = [.. desired.Addresses.Where(a => have.TryGetValue(a.Address, out var old) && old.PrefixLength != a.PrefixLength)],
            RemoveAddresses = [.. have.Keys.Where(a => !want.Contains(a))],
            AddGateways = [.. desired.Gateways.Except(current.Gateways)],
            RemoveGateways = [.. current.Gateways.Except(desired.Gateways)],
        };
    }

    /// <summary>The current static settings plus more. On a DHCP adapter this starts from nothing, replacing the lease.</summary>
    public static Ipv4Config Add(AdapterInfo current, IEnumerable<Ipv4Assignment> addresses, IEnumerable<string> gateways)
    {
        var config = current.Dhcp ? new Ipv4Config() : current.ToConfig();
        return config with { Addresses = [.. config.Addresses, .. addresses], Gateways = [.. config.Gateways.Union(gateways)] };
    }

    /// <summary>The current settings without one address, and without any gateway only that address could reach.</summary>
    public static Ipv4Config Remove(AdapterInfo current, string address)
    {
        var config = current.ToConfig();
        var left = config.Addresses.Where(a => a.Address != address).ToList();
        var removed = config.Addresses.Where(a => a.Address == address).ToList();
        return config with
        {
            Addresses = left,
            Gateways = [.. config.Gateways.Where(g => !removed.Any(r => Validation.InSubnet(g, r)) || left.Any(l => Validation.InSubnet(g, l)))],
        };
    }

    /// <summary>Replaces one address. <paramref name="gateway"/> becomes the gateway for its subnet; null means none.</summary>
    public static Ipv4Config Edit(AdapterInfo current, string oldAddress, Ipv4Assignment updated, string? gateway)
    {
        var config = current.ToConfig();
        var old = config.Addresses.First(a => a.Address == oldAddress);
        var gateways = config.Gateways.Where(g => g == gateway || !Validation.InSubnet(g, old)).ToList();
        if (gateway is not null && !gateways.Contains(gateway)) gateways.Add(gateway);
        return config with { Addresses = [.. config.Addresses.Select(a => a.Address == oldAddress ? updated : a)], Gateways = gateways };
    }
}
