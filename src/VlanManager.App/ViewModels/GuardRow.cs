using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.ViewModels;

/// <summary>A Port Guard switch: an existing rule, or a common port that gets its rule when first switched on.</summary>
public sealed partial class GuardRow(string key, Func<string, Func<IProgress<string>, Task>, Task> run) : Bindable
{
    private static readonly Dictionary<string, string> KnownPorts = new()
    {
        ["21"] = "FTP", ["22"] = "SSH", ["23"] = "Telnet", ["445"] = "SMB", ["3389"] = "RDP", ["5985"] = "WinRM", ["8080"] = "HTTP",
    };

    /// <summary>Always offered, so blocking them takes one click.</summary>
    public static readonly string[] CommonPorts = ["445", "3389", "8080"];

    private PortGuardRule _rule = new(key, "", GuardProtocol.Tcp, GuardDirection.Inbound, null, false);

    public string Key { get; } = key;
    public AppState State => App.State;
    public bool Exists { get; private set; }
    public bool IsOn => _rule.Enabled;
    public string Title => KnownPorts.TryGetValue(_rule.Ports, out var name) ? Isolate($"{_rule.Ports}  ·  {name}") : Isolate(_rule.Ports.Replace(",", ", "));
    /// <summary>What screen readers announce for the row.</summary>
    public override string ToString() => Title;

    public string ToggleName => T("BlockPort", _rule.Ports);
    public string RemoveName => T("DeletePortRule", _rule.Ports);

    public string Detail => string.Join("  ·  ",
        _rule.Protocol switch { GuardProtocol.Tcp => "TCP", GuardProtocol.Udp => "UDP", _ => T("TcpAndUdp") },
        _rule.Direction switch { GuardDirection.Inbound => T("Incoming"), GuardDirection.Outbound => T("Outgoing"), _ => T("BothDirections") },
        _rule.InterfaceAlias is { } alias ? Isolate(alias) : T("AllInterfaces"));

    public void Update(PortGuardRule rule, bool exists)
    {
        _rule = rule;
        Exists = exists;
        Raise();
    }

    public async void OnToggled(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleSwitch)sender).IsOn;
        if (on == IsOn) return;
        await run(T(on ? "PortBlocked" : "PortUnblocked", _rule.Ports), p => Exists
            ? State.PortGuard.SetEnabledAsync(Key, on, p)
            : State.PortGuard.AddAsync(_rule.Ports, _rule.Protocol, _rule.Direction, _rule.InterfaceAlias, p));
        Raise(nameof(IsOn));
    }

    public async void OnRemove(object sender, RoutedEventArgs e) => await run(T("PortRuleDeleted", _rule.Ports), p => State.PortGuard.RemoveAsync(Key, p));
}
