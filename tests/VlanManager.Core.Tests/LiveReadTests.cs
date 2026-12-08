using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

/// <summary>Read-only checks against this PC's real WMI and firewall providers.</summary>
public class LiveReadTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task Reads_this_pc()
    {
        var log = new CommandLog();
        var shell = new PowerShellRunner(log);
        var service = new NetworkManagerService(shell, new WmiAdapterReader(), log);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var a in await service.GetAdaptersAsync())
            output.WriteLine($"{a.Kind} {a.Name} | {a.Description} | {a.Mac} now {a.CurrentMac} | driver VLAN {a.DriverVlanId} | {a.LinkSpeed} | {a.Link} | {ProfileService.Describe(a.ToConfig())} | DNS {string.Join(",", a.Dns)}");
        output.WriteLine($"adapters: {watch.ElapsedMilliseconds} ms");
        watch.Restart();
        await service.GetAdaptersAsync();
        output.WriteLine($"adapters again: {watch.ElapsedMilliseconds} ms");
        var hyperV = await service.GetHyperVAsync();
        output.WriteLine($"Hyper-V: {hyperV.State} {hyperV.Error}");
        Assert.True(hyperV.State != HyperVState.Error || hyperV.Error is not null);
        var guard = await new PortGuardService(shell).GetAsync();
        output.WriteLine($"guard rules: {guard.Rules.Count}, firewall off for: {string.Join(',', guard.DisabledFirewallProfiles)}");
    }
}
