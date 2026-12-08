using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.App.Dialogs;
using VlanManager.App.ViewModels;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Pages;

/// <summary>An address, or a gateway that belongs to none of the adapter's subnets (then <see cref="Assignment"/> is null).</summary>
public sealed record AddressRow(Ipv4Assignment? Assignment, string Gateway, string Source, bool IsStatic, bool CanChange, bool IsActive = true, bool CanToggle = true)
{
    // Get-only: the XAML compiler cannot handle a record's init setters on bound types.
    public string Gateway { get; } = Gateway;
    public string Source { get; } = Source;
    public bool IsStatic { get; } = IsStatic;
    public bool CanChange { get; } = CanChange;
    public bool IsActive { get; } = IsActive;
    public bool CanToggle { get; } = CanToggle && CanChange;
    public string Address => Assignment?.ToString() ?? "–";
    public string Mask => Assignment is null ? "–" : Validation.PrefixToMaskString(Assignment.PrefixLength);
    public bool HasAddress => Assignment is not null;
    public bool HasToggle => IsStatic && Assignment is not null;
    public bool IsFixed => !HasToggle;
    public bool CanEdit => CanChange && IsActive;
    public bool CanRemove => CanChange;
    // Screen readers announce list rows by ToString.
    public override string ToString() => Address;
    public string PingName => T("PingName", Address);
    public string EditName => T("EditName", Address);
    public string RemoveName => T("RemoveName", Assignment is null ? Gateway : Address);
    public string ToggleName => T("UseAddress", Address);
}

public sealed record AdapterChoice(Guid Id, string Name);

public sealed partial class AddressesPage : Page
{
    private string _signature = "";
    private bool _filling;

    public AddressesPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.State.SnapshotChanged += Render;
            App.State.PropertyChanged += OnStateChanged;
            Render();
        };
        Unloaded += (_, _) =>
        {
            App.State.SnapshotChanged -= Render;
            App.State.PropertyChanged -= OnStateChanged;
        };
    }

    /// <summary>Remembered between visits.</summary>
    private static Guid SelectedAdapterId { get; set; }

    private static AppState State => App.State;

    private AdapterInfo? Current => State.Snapshot?.Find(SelectedAdapterId);

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.IsBusy)) UpdateCommands();
    }

    private void Render()
    {
        if (State.Snapshot is null) return;
        var choices = State.EditableAdapters.Select(x => new AdapterChoice(x.Adapter.Id,
            State.NameOf(x.Adapter, x.Nic) + (x.Nic is null ? "" : $" ({(x.Nic.VlanId is { } id ? T("VlanTag", id) : T("Untagged"))})"))).ToList();
        if (choices.All(c => c.Id != SelectedAdapterId)) SelectedAdapterId = choices.FirstOrDefault()?.Id ?? Guid.Empty;
        _filling = true;
        if (Picker.ItemsSource is not List<AdapterChoice> shown || !shown.SequenceEqual(choices)) Picker.ItemsSource = choices;
        Picker.SelectedItem = choices.FirstOrDefault(c => c.Id == SelectedAdapterId);
        _filling = false;
        RenderRows();
    }

    private void RenderRows()
    {
        var a = Current;
        var rows = new List<AddressRow>();
        if (a is not null)
        {
            var orphans = a.Gateways.Where(g => !a.Addresses.Any(x => Validation.InSubnet(g, x.Assignment)));
            rows.AddRange(a.Addresses.Select(x => new AddressRow(x.Assignment, string.Join(", ", a.Gateways.Where(g => Validation.InSubnet(g, x.Assignment))) is { Length: > 0 } g ? g : "–",
                x.Origin switch { AddressOrigin.Static => T("Static"), AddressOrigin.Dhcp => T("Dhcp"), AddressOrigin.LinkLocal => T("SelfAssigned"), _ => T("Other") },
                x.Origin == AddressOrigin.Static && !a.Dhcp, x.Origin == AddressOrigin.Static && !a.Dhcp && a.IsEnabled)));
            rows.AddRange(orphans.Select(g => new AddressRow(null, g, a.Dhcp ? T("Dhcp") : T("Static"), !a.Dhcp, !a.Dhcp && a.IsEnabled)));
            rows.AddRange(State.Pauses.For(a).Select(p => new AddressRow(p.Assignment, p.Gateways.Count > 0 ? string.Join(", ", p.Gateways) : "–", T("Static"), true, a.IsEnabled, IsActive: false, CanToggle: !a.Dhcp)));
        }
        var signature = SelectedAdapterId + string.Join('|', rows.Select(r => (r.Address, r.Gateway, r.Source, r.CanChange, r.IsActive, r.CanToggle)));
        if (signature != _signature) Rows.ItemsSource = rows;
        _signature = signature;

        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = a is null ? T("NoPorts") : a.Dhcp ? T("WaitingForDhcp") : T("NoIpv4");
        var dns = a is null ? "" : a.Dns.Count == 0 ? T("NoDns") : T(a.CustomDns.Count > 0 ? "DnsValueCustom" : "DnsValue", string.Join(", ", a.Dns));
        var mac = State.Snapshot?.NicFor(SelectedAdapterId) is { Mac.Length: > 0 } nic ? nic.Mac : a?.CurrentMac;
        Summary.Text = a is null ? "" : $"{Isolate(dns)}    {Isolate(T("MacChip", mac))}";
        DisabledBar.IsOpen = a is { IsEnabled: false };
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        var ready = State.IsIdle && Current is { IsEnabled: true };
        Commands.IsEnabled = ready;
        Rows.IsEnabled = ready;
        Mode.IsEnabled = ready;
        Mode.SelectedIndex = Current is null ? -1 : Current.Dhcp ? 0 : 1;
    }

    private void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Picker.SelectedItem is not AdapterChoice choice) return;
        SelectedAdapterId = choice.Id;
        RenderRows();
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        if (Current is not { } adapter) return;
        var dialog = new AddressDialog(adapter);
        if (await Dialog.ShowAsync(dialog) == ContentDialogResult.Primary) await ApplyAsync(adapter, dialog.Result, T("AddressAdded"));
    }

    private async void OnPing(object sender, RoutedEventArgs e)
    {
        if (Current is { } adapter && Row(sender).Assignment is { } source) await PingDialog.ShowAsync(adapter, source);
    }

    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Current is not { } adapter) return;
        // A stray gateway has no address to edit, so offer a new address instead.
        var dialog = new AddressDialog(adapter, Row(sender).Assignment);
        if (await Dialog.ShowAsync(dialog) == ContentDialogResult.Primary) await ApplyAsync(adapter, dialog.Result, T("AddressSaved"));
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Current is not { } adapter) return;
        var row = Row(sender);
        if (!row.IsActive)
        {
            TryForget(adapter.Id, row.Assignment!.Address);
            return;
        }
        var config = adapter.ToConfig();
        await ApplyAsync(adapter,
            row.Assignment is null ? config with { Gateways = [.. config.Gateways.Where(g => g != row.Gateway)] } : Ipv4Planner.Remove(adapter, row.Assignment.Address),
            T("RemovedName", row.Assignment is null ? row.Gateway : row.Address));
    }

    private void TryForget(Guid adapterId, string address)
    {
        try { State.Pauses.Forget(adapterId, address); }
        catch (NetworkOperationException e) { State.Notify(InfoBarSeverity.Error, T("Failed"), e.Message); }
        RenderRows();
    }

    private async void OnToggled(object sender, RoutedEventArgs e)
    {
        // Also fires while the row is being filled, hence the comparison.
        if (Current is not { } adapter || ((ToggleSwitch)sender).Tag is not AddressRow { Assignment: { } assignment } row || ((ToggleSwitch)sender).IsOn == row.IsActive) return;
        await State.RunAsync(T("UpdatingIpv4"), T(row.IsActive ? "PausedName" : "ResumedName", assignment),
            p => row.IsActive ? State.Pauses.PauseAsync(adapter, assignment.Address, p) : State.Pauses.ResumeAsync(adapter, assignment.Address, p), readHyperV: false);
        // Rebuild even if nothing changed, which puts the switch back.
        _signature = "";
        RenderRows();
    }

    private async void OnEditInterface(object sender, RoutedEventArgs e)
    {
        var id = await InterfaceDialog.EditAsync(SelectedAdapterId);
        if (id == SelectedAdapterId) return;
        SelectedAdapterId = id;
        Render();
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (Current is not { } adapter) return;
        var dialog = new BulkImportDialog(adapter);
        if (await Dialog.ShowAsync(dialog) == ContentDialogResult.Primary) await ApplyAsync(adapter, dialog.Result, T("AddressesImported", dialog.Count));
    }

    /// <summary>Also fires when the page itself moves the selection to match the adapter, hence the comparison.</summary>
    private async void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Mode.SelectedIndex < 0 || Current is not { } adapter || adapter.Dhcp == (Mode.SelectedIndex == 0)) return;
        if (adapter.Dhcp)
        {
            // Manual mode needs an address to start from.
            var dialog = new AddressDialog(adapter);
            if (await Dialog.ShowAsync(dialog) == ContentDialogResult.Primary) await ApplyAsync(adapter, dialog.Result, T("AddressAdded"));
        }
        else if (await Dialog.ConfirmAsync(T("SwitchToDhcpTitle"), T("SwitchToDhcpMessage"), T("SwitchAction")))
        {
            await ApplyAsync(adapter, new Ipv4Config { Dhcp = true, Dns = [] }, T("NowDhcp"));
        }
        // Puts the selection back if nothing changed.
        UpdateCommands();
    }

    private static Task ApplyAsync(AdapterInfo adapter, Ipv4Config config, string success) =>
        State.RunAsync(T("UpdatingIpv4"), success, p => State.Network.ChangeIpv4Async(adapter.Id, Ipv4Planner.Diff(adapter, config), p), readHyperV: false);

    private static AddressRow Row(object sender) => (AddressRow)((FrameworkElement)sender).Tag;
}
