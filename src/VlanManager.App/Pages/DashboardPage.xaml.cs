using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.App.Dialogs;
using VlanManager.App.ViewModels;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Pages;

public sealed partial class DashboardPage : Page
{
    public DashboardPage()
    {
        InitializeComponent();
        RemoteBar.IsOpen = GetSystemMetrics(0x1000 /* SM_REMOTESESSION */) != 0;
        Loaded += (_, _) => { State.SnapshotChanged += Render; Render(); };
        Unloaded += (_, _) => State.SnapshotChanged -= Render;
    }

    private AdapterInfo? _driverVlanPort;

    public AppState State => App.State;
    public ObservableCollection<PortGroup> Ports { get; } = [];
    public ObservableCollection<InterfaceCard> Loose { get; } = [];

    private void Render()
    {
        if (State.Snapshot is not { } s) return;
        Ports.Sync(s.PhysicalAdapters, a => a.Id, vm => vm.Id, a => new PortGroup(a.Id), (vm, a) => vm.Update(a, s));
        Empty.Visibility = Ports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Should Hyper-V stop listing an adapter while it is disabled, it still needs a switch to come back.
        Loose.Sync(s.Adapters.Where(a => a is { Kind: AdapterKind.HyperVVirtual, Link: LinkState.Disabled } && s.NicFor(a.Id) is null),
            a => a.Id, vm => vm.Id, a => new InterfaceCard(a.Id), (vm, a) => vm.Update(a, null, false));
        LooseSection.Visibility = Loose.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var active = State.EditableAdapters.Where(x => x.Adapter.Link == LinkState.Up).SelectMany(x => x.Adapter.Gateways.Select(g => T("GatewayOn", g, State.NameOf(x.Adapter, x.Nic)))).ToList();
        GatewayBar.IsOpen = active.Count > 1;
        GatewayBar.Message = T("GatewaysMessage", string.Join(T("ListSeparator"), active));

        _driverVlanPort = s.PhysicalAdapters.FirstOrDefault(a => a.DriverVlanId is not null);
        DriverVlanBar.IsOpen = _driverVlanPort is not null;
        DriverVlanBar.Title = T("DriverVlanTitle", _driverVlanPort?.Name, _driverVlanPort?.DriverVlanId);
        DriverVlanBar.Message = T("DriverVlanMessage", _driverVlanPort?.DriverVlanId);

        (HyperVBar.Severity, HyperVBar.Title, HyperVBar.Message) = s.HyperV.State switch
        {
            HyperVState.Disabled => (InfoBarSeverity.Informational, T("HyperVOffTitle"), T("HyperVOffMessage")),
            HyperVState.RestartRequired => (InfoBarSeverity.Warning, T("HyperVRestartTitle"), T("HyperVRestartMessage")),
            HyperVState.Unsupported => (InfoBarSeverity.Informational, T("HyperVUnsupportedTitle"), T("HyperVUnsupported")),
            _ => (InfoBarSeverity.Error, T("HyperVError"), s.HyperV.Error ?? ""),
        };
        EnableHyperV.Visibility = s.HyperV.State == HyperVState.Disabled ? Visibility.Visible : Visibility.Collapsed;
        HyperVBar.IsOpen = s.HyperV.State != HyperVState.Ready;
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await State.RefreshAsync();

    private async void OnEnableHyperV(object sender, RoutedEventArgs e)
    {
        if (!await Dialog.ConfirmAsync(T("HyperVTurnOnTitle"), T("HyperVTurnOnMessage"), T("TurnOn"))) return;
        await State.RunAsync(T("HyperVTurningOn"), T("HyperVTurnedOn"), p => State.Network.EnableHyperVAsync(p));
    }

    private async void OnClearDriverVlan(object sender, RoutedEventArgs e)
    {
        if (_driverVlanPort is not { } port) return;
        if (!await Dialog.ConfirmAsync(T("DriverVlanClearTitle", port.Name), T("DriverVlanClearMessage", port.DriverVlanId), T("SetToZero"))) return;
        await State.RunAsync(T("UpdatingName", port.Name), T("SavedName", port.Name), p => State.Network.ClearDriverVlanAsync(port.Id, p));
    }

    private async void OnInitializeTrunk(object sender, RoutedEventArgs e)
    {
        var group = Of<PortGroup>(sender);
        if (State.Snapshot is not { } snapshot || snapshot.Find(group.Id) is not { } port) return;
        if (snapshot.HyperV.State == HyperVState.Disabled)
        {
            OnEnableHyperV(sender, e);
            return;
        }

        var current = port.ToConfig();
        var offerKeep = !group.IsTrunk && !current.Dhcp && current.Addresses.Count > 0;
        var choice = new RadioButtons { Header = T("HostIpv4"), Items = { T("AutomaticDhcp"), T("KeepSettings", ProfileService.Describe(current)) }, SelectedIndex = 0 };
        var text = string.Join("\n\n", [T(offerKeep ? "TrunkIntro" : "TrunkIntroDhcp"), .. port.DriverVlanId is { } vlan ? new[] { T("TrunkDriverVlan", vlan) } : [], T("TrunkSwitchNote")]);
        var content = new StackPanel { Spacing = 16, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } } };
        if (offerKeep) content.Children.Add(choice);
        if (await Dialog.ShowAsync(new ContentDialog
        {
            Title = T("TrunkTitle", port.Name),
            Content = new ScrollViewer { Content = content },
            PrimaryButtonText = T("Initialize"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        }) != ContentDialogResult.Primary) return;
        await State.RunAsync(T("TrunkCreating"), T("TrunkCreated", port.Name), p => State.Network.InitializeTrunkAsync(port.Id, keepIpv4: offerKeep && choice.SelectedIndex == 1, p));
    }

    private async void OnRemoveTrunk(object sender, RoutedEventArgs e)
    {
        var port = Of<PortGroup>(sender);
        var others = port.Nics.Count(n => !n.IsHost);
        if (!await Dialog.ConfirmAsync(T("TrunkRemoveTitle", port.Port.Title),
            others == 0 ? T("TrunkRemoveMessage") : T("TrunkRemoveInterfaces", others) + "\n\n" + T("TrunkRemoveMessage"), T("RemoveTrunk"))) return;
        await State.RunAsync(T("TrunkRemoving"), T("TrunkRemoved", port.Port.Title), p => State.Network.RemoveTrunkAsync(port.SwitchId, p));
    }

    private async void OnAddInterface(object sender, RoutedEventArgs e) => await InterfaceDialog.AddAsync(Of<PortGroup>(sender).SwitchId);

    private async void OnPing(object sender, RoutedEventArgs e)
    {
        var card = Of<InterfaceCard>(sender);
        if (State.Snapshot?.Find(card.Id) is { } adapter && InterfaceCard.PrimaryAddress(adapter) is { } source) await PingDialog.ShowAsync(adapter, source);
    }

    private async void OnEdit(object sender, RoutedEventArgs e) => await InterfaceDialog.EditAsync(Of<InterfaceCard>(sender).Id);

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var card = Of<InterfaceCard>(sender);
        if (!await Dialog.ConfirmAsync(T("DeleteTitle", card.Title), T(card.IsHost ? "DeleteHostMessage" : "DeleteInterfaceMessage"), T("Delete"))) return;
        if (await State.RunAsync(T("DeletingName", card.Title), T("DeletedName", card.Title), p => State.Network.RemoveInterfaceAsync(card.Id, p))) State.Pauses.Forget(card.Id);
    }

    private static T Of<T>(object sender) => (T)((FrameworkElement)sender).Tag;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
