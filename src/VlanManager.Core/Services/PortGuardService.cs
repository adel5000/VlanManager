using System.Text.Json;
using VlanManager.Core.Models;

namespace VlanManager.Core.Services;

/// <summary>Blocks ports with Windows Firewall rules. Only rules this app created are ever listed or changed.</summary>
public sealed class PortGuardService(IPowerShellRunner shell)
{
    private const string NamePrefix = "VlanManager.PortGuard.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record RuleRow(string Name, bool Enabled, bool Inbound, string Protocol, string Ports, string? InterfaceAlias);

    private sealed record GuardData(List<RuleRow> Rules, List<string> DisabledProfiles);

    public async Task<PortGuardStatus> GetAsync()
    {
        var data = (await shell.RunAsync("GetPortGuard", new { })).Deserialize<GuardData>(Json)!;
        var rules = data.Rules.GroupBy(r => r.Name[NamePrefix.Length..].Split('.')[0]).Select(group =>
        {
            static bool IsTcp(RuleRow r) => r.Protocol.Equals("TCP", StringComparison.OrdinalIgnoreCase);
            var first = group.First();
            return new PortGuardRule(group.Key, first.Ports,
                !group.Any(IsTcp) ? GuardProtocol.Udp : group.All(IsTcp) ? GuardProtocol.Tcp : GuardProtocol.Both,
                !group.Any(r => r.Inbound) ? GuardDirection.Outbound : group.All(r => r.Inbound) ? GuardDirection.Inbound : GuardDirection.Both,
                first.InterfaceAlias is null or "" or "Any" ? null : first.InterfaceAlias,
                group.All(r => r.Enabled));
        });
        return new PortGuardStatus([.. rules.OrderBy(r => int.TryParse(r.Ports.Split(',', '-')[0], out var port) ? port : int.MaxValue)], data.DisabledProfiles);
    }

    public async Task AddAsync(string ports, GuardProtocol protocol, GuardDirection direction, string? interfaceAlias, IProgress<string>? progress = null)
    {
        NetworkOperationException.ThrowIf(Validation.CheckPorts(ports, out var normalized));
        await shell.RunAsync("AddPortGuard", new
        {
            key = Guid.NewGuid().ToString("N"),
            ports = normalized,
            protocols = protocol == GuardProtocol.Both ? new[] { "TCP", "UDP" } : [protocol.ToString().ToUpperInvariant()],
            directions = direction == GuardDirection.Both ? new[] { "Inbound", "Outbound" } : [direction.ToString()],
            interfaceAlias,
        }, progress);
    }

    public Task SetEnabledAsync(string key, bool enabled, IProgress<string>? progress = null) =>
        shell.RunAsync("SetPortGuard", new { key, action = enabled ? "enable" : "disable" }, progress);

    public Task RemoveAsync(string key, IProgress<string>? progress = null) =>
        shell.RunAsync("SetPortGuard", new { key, action = "remove" }, progress);
}
