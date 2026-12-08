using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Dialogs;

/// <summary>Adds or edits one static address. <see cref="Result"/> is the adapter's complete new configuration.</summary>
public sealed partial class AddressDialog : ContentDialog
{
    private readonly AdapterInfo _adapter;
    private readonly Ipv4Assignment? _existing;

    public AddressDialog(AdapterInfo adapter, Ipv4Assignment? existing = null)
    {
        InitializeComponent();
        _adapter = adapter;
        _existing = existing;
        DhcpNote.IsOpen = adapter.Dhcp;
        if (existing is null) return;
        Title = T("EditAddressTitle");
        PrimaryButtonText = T("Save");
        AddressBox.Text = existing.Address;
        PrefixBox.Text = existing.PrefixLength.ToString();
        GatewayBox.Text = adapter.Gateways.FirstOrDefault(g => Validation.InSubnet(g, existing)) ?? "";
    }

    public Ipv4Config Result { get; private set; } = new();

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var error = Validate();
        args.Cancel = error is not null;
        Error.Message = error ?? "";
        Error.IsOpen = error is not null;
    }

    private string? Validate()
    {
        if (!Validation.TryParsePrefix(PrefixBox.Text, out var prefix)) return T("PrefixInvalid", 24);
        var updated = new Ipv4Assignment(AddressBox.Text.Trim(), prefix);
        if (Validation.CheckAddress(updated.Address, prefix) is { } addressError) return addressError;
        var gateway = GatewayBox.Text.Trim() is { Length: > 0 } text ? text : null;
        if (gateway is not null && Validation.CheckGateway(gateway, [updated]) is { } gatewayError) return gatewayError;
        Result = _existing is null
            ? Ipv4Planner.Add(_adapter, [updated], gateway is null ? [] : [gateway])
            : Ipv4Planner.Edit(_adapter, _existing.Address, updated, gateway);
        return Validation.CheckConfig(Result);
    }
}
