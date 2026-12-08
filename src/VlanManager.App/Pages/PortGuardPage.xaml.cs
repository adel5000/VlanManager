using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.App.ViewModels;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Pages;

public sealed record InterfaceChoice(string Name, string? Alias);

public sealed partial class PortGuardPage : Page
{
    public PortGuardPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            State.SnapshotChanged += FillInterfaces;
            FillInterfaces();
            try { await LoadAsync(); }
            catch (NetworkOperationException e) { State.Notify(InfoBarSeverity.Error, T("GuardNotRead"), e.Message); }
        };
        Unloaded += (_, _) => State.SnapshotChanged -= FillInterfaces;
    }

    public AppState State => App.State;
    public ObservableCollection<GuardRow> Rules { get; } = [];

    private void FillInterfaces()
    {
        List<InterfaceChoice> choices = [new(T("AllInterfaces"), null), .. State.EditableAdapters.Select(x => new InterfaceChoice(State.NameOf(x.Adapter, x.Nic), x.Adapter.Name))];
        if (InterfaceBox.ItemsSource is List<InterfaceChoice> shown && shown.SequenceEqual(choices)) return;
        var selected = InterfaceBox.SelectedItem as InterfaceChoice;
        InterfaceBox.ItemsSource = choices;
        InterfaceBox.SelectedItem = choices.FirstOrDefault(c => c == selected) ?? choices[0];
    }

    private async Task LoadAsync()
    {
        var status = await State.PortGuard.GetAsync();
        static bool IsPlain(PortGuardRule r, string port) => r is { Protocol: GuardProtocol.Tcp, Direction: GuardDirection.Inbound, InterfaceAlias: null } && r.Ports == port;
        var rows = status.Rules.Select(r => (Rule: r, Exists: true))
            .Concat(GuardRow.CommonPorts.Where(p => !status.Rules.Any(r => IsPlain(r, p)))
                .Select(p => (Rule: new PortGuardRule("common-" + p, p, GuardProtocol.Tcp, GuardDirection.Inbound, null, false), Exists: false)));
        Rules.Sync(rows, x => x.Rule.Key, row => row.Key, x => new GuardRow(x.Rule.Key, RunAsync), (row, x) => row.Update(x.Rule, x.Exists));
        FirewallBar.IsOpen = status.DisabledFirewallProfiles.Count > 0;
        FirewallBar.Message = T("FirewallOffMessage", string.Join(", ", status.DisabledFirewallProfiles));
    }

    private Task RunAsync(string success, Func<IProgress<string>, Task> operation) => State.RunAsync(T("UpdatingFirewall"), success, async p =>
    {
        try { await operation(p); }
        finally { await LoadAsync(); }
    }, readHyperV: false);

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        var error = Validation.CheckPorts(PortsBox.Text, out var ports);
        Error.Message = error ?? "";
        Error.IsOpen = error is not null;
        if (error is not null) return;
        await RunAsync(T("PortBlocked", ports), p => State.PortGuard.AddAsync(ports, (GuardProtocol)ProtocolBox.SelectedIndex, (GuardDirection)DirectionBox.SelectedIndex,
            (InterfaceBox.SelectedItem as InterfaceChoice)?.Alias, p));
        PortsBox.Text = "";
    }
}
