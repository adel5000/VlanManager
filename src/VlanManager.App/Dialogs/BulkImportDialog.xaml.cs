using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Dialogs;

public sealed partial class BulkImportDialog : ContentDialog
{
    private readonly AdapterInfo _adapter;

    public BulkImportDialog(AdapterInfo adapter)
    {
        InitializeComponent();
        _adapter = adapter;
        DhcpNote.IsOpen = adapter.Dhcp;
    }

    public Ipv4Config Result { get; private set; } = new();
    public int Count { get; private set; }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var parsed = BulkImportParser.Parse(Input.Text);
        Count = parsed.Addresses.Count;
        Summary.Text = Input.Text.Length == 0 ? "" : T("ImportSummary", Count, parsed.Errors.Count);
        Error.IsOpen = false;
    }

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var parsed = BulkImportParser.Parse(Input.Text);
        // Addresses the adapter already has are skipped, so the same list can be imported twice.
        var existing = _adapter.Dhcp ? [] : _adapter.StaticAddresses.Select(a => a.Address).ToHashSet();
        Result = Ipv4Planner.Add(_adapter, parsed.Addresses.Where(a => !existing.Contains(a.Address)), parsed.Gateways);
        var error = parsed.Errors.Count > 0 ? string.Join('\n', parsed.Errors.Take(6)) + (parsed.Errors.Count > 6 ? "\n" + T("AndMore", parsed.Errors.Count - 6) : "")
            : parsed.Addresses.Count == 0 ? T("AddressesEmpty", Validation.ExampleAddress) : Validation.CheckConfig(Result);
        args.Cancel = error is not null;
        Error.Message = error ?? "";
        Error.IsOpen = error is not null;
    }
}
