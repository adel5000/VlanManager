using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

public class PingTests
{
    private const string Source = "192.168.10.10", Target = "192.168.10.1";

    private readonly CommandLog _log = new();

    private NetworkManagerService Service(Func<string, string?, int, EchoAnswer> send) =>
        new(null!, null!, _log) { SendEcho = send, PingInterval = TimeSpan.Zero };

    [Theory]
    [InlineData(0u, PingStatus.Success)]
    [InlineData(11002u, PingStatus.DestinationNetworkUnreachable)]
    [InlineData(11003u, PingStatus.DestinationHostUnreachable)]
    [InlineData(1232u, PingStatus.DestinationHostUnreachable)]
    [InlineData(11010u, PingStatus.TimedOut)]
    [InlineData(11013u, PingStatus.TtlExpired)]
    [InlineData(1231u, PingStatus.NoRoute)]
    [InlineData(1214u, PingStatus.SourceUnavailable)]
    [InlineData(11050u, PingStatus.Blocked)]
    [InlineData(11018u, PingStatus.Failed)]
    public void Windows_codes_become_a_status_with_its_own_text(uint code, PingStatus status)
    {
        var reply = PingReply.Parse(2, Target, Source, new EchoAnswer(code, 7, 64));
        Assert.Equal((2, Target, Source, status, code), (reply.Number, reply.Target, reply.Source, reply.Status, reply.Code));
        // Only a real reply has a time and a TTL.
        Assert.Equal(status == PingStatus.Success ? (7, 64) : ((long?)null, (int?)null), (reply.RoundtripMs, reply.Ttl));
        var text = PingHelper.Describe(reply);
        Assert.All(Enum.GetValues<PingStatus>().Where(s => s != status), other => Assert.NotEqual(text, PingHelper.Describe(reply with { Status = other, RoundtripMs = 1 })));
    }

    [Fact]
    public async Task Results_are_counted_and_logged_and_every_packet_uses_the_source()
    {
        var answers = new Queue<EchoAnswer>([new(0, 10, 64), new(11010), new(0, 21, 64), new(11003)]);
        var seen = new List<PingReply>();
        var result = await Service((target, source, timeout) =>
        {
            Assert.Equal((Target, Source, 1500), (target, source, timeout));
            return answers.Dequeue();
        }).PingTargetAsync(Target, Source, onReply: seen.Add);

        Assert.Equal((4, 2, 50, 16L), (result.Summary.Sent, result.Summary.Received, result.Summary.LossPercent, result.Summary.AverageMs));
        Assert.Equal([1, 2, 3, 4], result.Replies.Select(r => r.Number));
        Assert.Equal(result.Replies, seen);
        Assert.Equal([$"Ping {Target} from {Source}", "  #1: 10 ms, TTL 64", "  #2: TimedOut (code 11010)", "  #3: 21 ms, TTL 64", "  #4: DestinationHostUnreachable (code 11003)",
            "  Sent 4, received 2, loss 50%, average 16 ms"], _log.Snapshot().Select(e => e.Text));
    }

    [Fact]
    public async Task Continuous_ping_stops_on_request_and_logs_only_changes()
    {
        using var stop = new CancellationTokenSource();
        var sent = 0;
        var result = await Service((_, _, _) => new EchoAnswer(++sent <= 10 ? 0u : 11010u, 1, 64)).PingTargetAsync(Target, Source, count: 0, onReply: r => { if (r.Number == 20) stop.Cancel(); }, cancel: stop.Token);
        Assert.Equal((20, 10, 50), (result.Summary.Sent, result.Summary.Received, result.Summary.LossPercent));
        Assert.Equal(4, _log.Snapshot().Count);
    }

    [Fact]
    public async Task Stopping_does_not_wait_for_the_timeout()
    {
        using var stop = new CancellationTokenSource(50);
        using var release = new ManualResetEventSlim();
        var ping = Service((_, _, _) => { release.Wait(); return default; }).PingTargetAsync(Target, cancel: stop.Token);
        Assert.Same(ping, await Task.WhenAny(ping, Task.Delay(5000)));
        release.Set();
        Assert.Equal(0, (await ping).Summary.Sent);
    }

    [Theory]
    [InlineData("192.0.2.10", true)]
    [InlineData("router", true)]
    [InlineData("one.one.one.one", true)]
    [InlineData("", false)]
    [InlineData("10.1", false)]
    [InlineData("192.0.2.256", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("192.0.2.10 -t", false)]
    [InlineData("http://example.com", false)]
    public async Task Target_must_be_an_address_or_host_name(string target, bool valid)
    {
        Assert.Equal(valid, Validation.CheckPingTarget(target) is null);
        if (!valid) await Assert.ThrowsAsync<NetworkOperationException>(() => Service((_, _, _) => throw new InvalidOperationException()).PingTargetAsync(target));
    }

    [Fact]
    public void Suggestions_start_with_the_gateway_and_skip_own_and_repeated_addresses()
    {
        Assert.Equal(["192.168.10.1", "192.168.10.254", "1.1.1.1", "8.8.8.8"], Suggest(new(Source, 24)));
        Assert.Equal(["192.168.10.254", "192.168.10.1", "198.51.100.10"], Suggest(new(Source, 24), ["192.168.10.254"], ["192.168.10.1", "198.51.100.10"]));
        Assert.Equal(["192.168.10.254", "8.8.8.8"], Suggest(new(Target, 24), dns: ["8.8.8.8"]));
        Assert.Equal(["172.16.0.1", "172.16.255.254", "8.8.8.8"], Suggest(new("172.16.30.10", 16), dns: ["8.8.8.8"]));
        Assert.Equal(["8.8.8.8"], Suggest(new(Source, 32), dns: ["8.8.8.8"]));
        Assert.Equal(["8.8.8.8"], Suggest(new("169.254.10.10", 16), dns: ["8.8.8.8"]));
    }

    /// <summary>Real requests that never leave this PC.</summary>
    [Fact]
    public async Task Windows_answers_on_loopback_and_rejects_a_source_it_does_not_have()
    {
        var service = new NetworkManagerService(null!, null!, _log) { PingInterval = TimeSpan.Zero };
        var result = await service.PingTargetAsync("127.0.0.1", "127.0.0.1", count: 2);
        Assert.All(result.Replies, r => Assert.Equal((PingStatus.Success, 128), (r.Status, r.Ttl)));
        Assert.Equal(PingStatus.SourceUnavailable, (await service.PingTargetAsync("127.0.0.1", "192.0.2.10", count: 1)).Replies[0].Status);
    }

    private static IEnumerable<string> Suggest(Ipv4Assignment source, string[]? gateways = null, string[]? dns = null) => PingHelper.Suggest(new AdapterInfo
    {
        Id = Guid.NewGuid(), InterfaceIndex = 1, Name = "Lab", Kind = AdapterKind.HyperVVirtual, Link = LinkState.Up,
        Addresses = [new(source.Address, source.PrefixLength, AddressOrigin.Static)], Gateways = gateways ?? [], Dns = dns ?? [],
    }, source).Select(s => s.Address);
}
