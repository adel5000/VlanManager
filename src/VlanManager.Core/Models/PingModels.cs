namespace VlanManager.Core.Models;

public enum PingStatus
{
    Success,
    TimedOut,
    DestinationHostUnreachable,
    DestinationNetworkUnreachable,
    TtlExpired,
    /// <summary>The source address's adapter has no gateway or subnet that leads to the target.</summary>
    NoRoute,
    /// <summary>The source address is not in use, for example because the cable is unplugged.</summary>
    SourceUnavailable,
    /// <summary>Windows refused to send, which is what a VPN kill switch or an outbound firewall rule causes.</summary>
    Blocked,
    Failed,
}

/// <summary>What Windows returns for one echo request: an IP_STATUS or Win32 error code, then the reply's details.</summary>
public readonly record struct EchoAnswer(uint Code, uint RoundtripMs = 0, byte Ttl = 0);

/// <param name="RoundtripMs">Null unless a reply arrived, as is <paramref name="Ttl"/>.</param>
public sealed record PingReply(int Number, string Target, string? Source, PingStatus Status, uint Code, long? RoundtripMs = null, int? Ttl = null)
{
    public static PingReply Parse(int number, string target, string? source, EchoAnswer answer)
    {
        var status = answer.Code switch
        {
            0 => PingStatus.Success,
            11002 => PingStatus.DestinationNetworkUnreachable,
            11003 or 1232 => PingStatus.DestinationHostUnreachable,
            11010 => PingStatus.TimedOut,
            11013 => PingStatus.TtlExpired,
            1231 => PingStatus.NoRoute,
            1214 => PingStatus.SourceUnavailable,
            11050 => PingStatus.Blocked,
            _ => PingStatus.Failed,
        };
        return status == PingStatus.Success
            ? new(number, target, source, status, answer.Code, answer.RoundtripMs, answer.Ttl)
            : new(number, target, source, status, answer.Code);
    }

    /// <summary>For the command log, which is always in English.</summary>
    public override string ToString() => Status == PingStatus.Success ? $"#{Number}: {PingSummary.Format(RoundtripMs!.Value)}, TTL {Ttl}" : $"#{Number}: {Status} (code {Code})";
}

public readonly record struct PingSummary(int Sent, int Received, long TotalMs)
{
    public int LossPercent => Sent == 0 ? 0 : (int)Math.Round(100.0 * (Sent - Received) / Sent);

    public long? AverageMs => Received == 0 ? null : (long)Math.Round((double)TotalMs / Received);

    public PingSummary Add(PingReply reply) => new(Sent + 1, Received + (reply.Status == PingStatus.Success ? 1 : 0), TotalMs + (reply.RoundtripMs ?? 0));

    /// <summary>Windows measures whole milliseconds, so 0 means less than one.</summary>
    public static string Format(long ms) => ms == 0 ? "<1 ms" : $"{ms} ms";

    public override string ToString() => $"Sent {Sent}, received {Received}, loss {LossPercent}%" + (AverageMs is { } ms ? $", average {Format(ms)}" : "");
}

/// <param name="Target">The address that was pinged, also when a host name was asked for.</param>
/// <param name="Replies">The most recent replies; a continuous ping does not keep all of them.</param>
public sealed record PingResult(string Target, string? Source, IReadOnlyList<PingReply> Replies, PingSummary Summary);
