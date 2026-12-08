using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.Core.Services;

/// <param name="Label">What the address is, ready for display.</param>
public sealed record PingSuggestion(string Address, string Label);

/// <summary>The ping dialog's suggestions and wording.</summary>
public static class PingHelper
{
    private static readonly string[] PublicServers = ["1.1.1.1", "8.8.8.8"];

    /// <summary>
    /// Likely targets, most useful first: the adapter's gateways, the two ends of the subnet where routers usually sit,
    /// then its DNS servers, or public ones if it has none.
    /// </summary>
    public static IReadOnlyList<PingSuggestion> Suggest(AdapterInfo adapter, Ipv4Assignment source)
    {
        var all = adapter.Gateways.OrderByDescending(g => Validation.InSubnet(g, source)).Select(g => new PingSuggestion(g, T("GatewayValue", g)))
            .Concat(Validation.SubnetEnds(source).Select(a => new PingSuggestion(a, Isolate(a))))
            .Concat(adapter.Dns.Count > 0 ? adapter.Dns.Select(d => new PingSuggestion(d, T("DnsValue", d))) : PublicServers.Select(p => new PingSuggestion(p, T("PingInternet", p))));
        return [.. all.Where(s => adapter.Addresses.All(a => a.Address != s.Address)).DistinctBy(s => s.Address)];
    }

    public static string Describe(PingReply reply) => reply.Status switch
    {
        PingStatus.Success => T("PingReceived", PingSummary.Format(reply.RoundtripMs!.Value)),
        PingStatus.TimedOut => T("PingTimedOut"),
        PingStatus.DestinationHostUnreachable => T("PingHostUnreachable"),
        PingStatus.DestinationNetworkUnreachable => T("PingNetworkUnreachable"),
        PingStatus.TtlExpired => T("PingTtlExpired"),
        PingStatus.NoRoute => T("PingNoRoute"),
        PingStatus.SourceUnavailable => T("PingSourceUnavailable"),
        PingStatus.Blocked => T("PingBlocked"),
        _ => T("PingFailed", reply.Code),
    };

    public static string Describe(PingSummary summary) => summary.AverageMs is { } ms
        ? T("PingSummary", summary.Sent, summary.Received, $"{summary.LossPercent}%", PingSummary.Format(ms))
        : T("PingSummaryLost", summary.Sent, summary.Received, $"{summary.LossPercent}%");
}
