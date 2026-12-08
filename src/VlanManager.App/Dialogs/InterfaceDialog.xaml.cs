using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Dialogs;

/// <summary>Every setting of one interface, for adding or editing it. A plain physical port only offers IPv4 and DNS.</summary>
public sealed partial class InterfaceDialog : ContentDialog
{
    private readonly NetworkSnapshot _snapshot;
    private readonly Guid _switchId;
    private readonly AdapterInfo? _port;
    private readonly AdapterInfo? _adapter;
    private readonly VlanNic? _nic;

    private InterfaceDialog(NetworkSnapshot snapshot, Guid switchId, AdapterInfo? adapter, VlanNic? nic)
    {
        InitializeComponent();
        (_snapshot, _switchId, _adapter, _nic) = (snapshot, switchId, adapter, nic);
        _port = snapshot.HyperV.Trunks.Where(t => t.SwitchId == switchId).SelectMany(t => t.PhysicalAdapterIds).Select(snapshot.Find).FirstOrDefault(a => a is not null);
        CopyMac.IsEnabled = _port is { CurrentMac.Length: > 0 };
        if (adapter is not null) Fill(adapter, nic);
        ShowFields();
    }

    internal InterfaceSettings Result { get; private set; } = new() { Label = "" };

    private bool IsPort => _adapter is not null && _nic is null;

    public static async Task AddAsync(Guid switchId)
    {
        if (App.State.Snapshot is not { } snapshot) return;
        var dialog = new InterfaceDialog(snapshot, switchId, null, null);
        if (await Dialog.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        await App.State.RunAsync(T("CreatingName", dialog.Result.Label), T("CreatedName", dialog.Result.Label), p => App.State.Network.CreateInterfaceAsync(switchId, dialog.Result, p));
    }

    /// <summary>Returns the interface's ID afterwards, which changes along with its MAC.</summary>
    public static async Task<Guid> EditAsync(Guid adapterId)
    {
        var state = App.State;
        if (state.Snapshot is not { } snapshot || snapshot.Find(adapterId) is not { } adapter) return adapterId;
        var nic = snapshot.NicFor(adapterId);
        var name = state.NameOf(adapter, nic);
        if (!adapter.IsEnabled)
        {
            state.Notify(InfoBarSeverity.Warning, T("DisabledName", name), T("EnableToEdit"));
            return adapterId;
        }
        var dialog = new InterfaceDialog(snapshot, nic?.SwitchId ?? Guid.Empty, adapter, nic) { Title = T("EditName", name) };
        if (await Dialog.ShowAsync(dialog) != ContentDialogResult.Primary) return adapterId;
        await state.RunAsync(T("UpdatingName", name), T("SavedName", name), async p =>
        {
            if (nic is null) await state.Network.ChangeIpv4Async(adapterId, Ipv4Planner.Diff(adapter, dialog.Result.Ipv4), p);
            else adapterId = await state.Network.UpdateInterfaceAsync(adapterId, dialog.Result, p);
        });
        return adapterId;
    }

    private void Fill(AdapterInfo adapter, VlanNic? nic)
    {
        PrimaryButtonText = T("Save");
        VirtualSection.Visibility = nic is null ? Visibility.Collapsed : Visibility.Visible;
        if (nic is not null)
        {
            NameBox.Text = nic.Label;
            VlanMode.SelectedIndex = nic.VlanId is null ? 0 : 1;
            IdBox.Text = nic.VlanId?.ToString() ?? "";
            MacMode.SelectedIndex = nic.CustomMac ? 1 : 0;
            MacBox.Text = nic.CustomMac ? nic.Mac : "";
            MacNote.Visibility = Visibility.Visible;
            if (_snapshot.IsHostNetwork(nic)) NameBox.Visibility = VlanSection.Visibility = Visibility.Collapsed;
        }
        IpMode.SelectedIndex = adapter.Dhcp ? 0 : 1;
        if (!adapter.Dhcp)
        {
            AddressBox.Text = string.Join('\r', adapter.StaticAddresses);
            GatewayBox.Text = string.Join(", ", adapter.Gateways);
        }
        DnsMode.SelectedIndex = adapter.CustomDns.Count > 0 ? 1 : 0;
        PrimaryDnsBox.Text = adapter.CustomDns.FirstOrDefault() ?? "";
        SecondaryDnsBox.Text = string.Join(", ", adapter.CustomDns.Skip(1));
    }

    private void OnModeChanged(object sender, SelectionChangedEventArgs e) => ShowFields();

    private void ShowFields()
    {
        // Also runs while the XAML is still loading.
        if (DnsFields is null) return;
        static Visibility When(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        IdBox.Visibility = When(VlanMode.SelectedIndex == 1);
        MacFields.Visibility = When(MacMode.SelectedIndex == 1);
        StaticFields.Visibility = When(IpMode.SelectedIndex == 1);
        DnsFields.Visibility = When(DnsMode.SelectedIndex == 1);
        DnsAutomatic.Content = IpMode.SelectedIndex == 1 ? T("None") : T("AutomaticFromDhcp");
    }

    private void OnRandomMac(object sender, RoutedEventArgs e) => MacBox.Text = Validation.RandomMac();

    private void OnCopyMac(object sender, RoutedEventArgs e) => MacBox.Text = _port?.CurrentMac ?? "";

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var error = Validate();
        args.Cancel = error is not null;
        Error.Message = error ?? "";
        Error.IsOpen = error is not null;
    }

    private string? Validate()
    {
        var ipv4 = new Ipv4Config { Dhcp = true };
        if (IpMode.SelectedIndex == 1)
        {
            var parsed = BulkImportParser.Parse(AddressBox.Text);
            if (parsed.Errors.Count > 0) return parsed.Errors[0];
            // An interface that already runs without an address may stay that way.
            if (parsed.Addresses.Count == 0 && !(_adapter is { Dhcp: false } && !_adapter.StaticAddresses.Any())) return T("AddressesEmpty", Validation.ExampleAddress);
            ipv4 = new Ipv4Config { Addresses = parsed.Addresses, Gateways = [.. Split(GatewayBox.Text).Union(parsed.Gateways)] };
        }
        List<string> dns = DnsMode.SelectedIndex == 1 ? [.. Split(PrimaryDnsBox.Text), .. Split(SecondaryDnsBox.Text)] : [];
        if (DnsMode.SelectedIndex == 1 && dns.Count == 0) return T("DnsEmpty", Validation.ExampleDns);
        ipv4 = ipv4 with { Dns = dns };
        if (IsPort)
        {
            Result = Result with { Ipv4 = ipv4 };
            return Validation.CheckConfig(ipv4);
        }

        string? mac = null;
        if (MacMode.SelectedIndex == 1)
        {
            if (Validation.CheckMac(MacBox.Text, out var typed) is { } macError) return macError;
            mac = typed;
        }
        int? vlanId = VlanMode.SelectedIndex == 0 ? null : int.TryParse(IdBox.Text.Trim(), System.Globalization.NumberStyles.None, null, out var id) ? id : 0;
        Result = new InterfaceSettings { Label = NameBox.Text.Trim(), VlanId = vlanId, Mac = mac, Ipv4 = ipv4 };
        return Validation.CheckInterface(Result) ?? Validation.CheckConflicts(_snapshot, _switchId, Result, _adapter?.Id);
    }

    private static string[] Split(string text) => text.Split([' ', ',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
}
