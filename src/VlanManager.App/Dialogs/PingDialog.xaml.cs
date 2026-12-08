using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using Windows.ApplicationModel.DataTransfer;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Dialogs;

public sealed class PingRow(PingReply reply)
{
    public string Number { get; } = Isolate($"#{reply.Number}");
    public string Text { get; } = PingHelper.Describe(reply);
    public string Ttl { get; } = reply.Ttl is { } ttl ? T("PingTtl", ttl) : "";
    public bool IsSuccess { get; } = reply.Status == PingStatus.Success;
    public bool IsTimeout { get; } = reply.Status == PingStatus.TimedOut;
    public bool IsFailure => !IsSuccess && !IsTimeout;
    // Screen readers announce list rows by ToString, and it is what gets copied.
    public override string ToString() => string.Join("  ", new[] { Number, Text, Ttl }.Where(s => s.Length > 0));
}

/// <summary>Pings from one of this PC's addresses, so the test goes through the adapter that owns it.</summary>
public sealed partial class PingDialog : ContentDialog
{
    private const int Packets = 4, KeptRows = 1000;

    private readonly string _source;
    private readonly ObservableCollection<PingRow> _rows = [];
    private CancellationTokenSource? _running;
    private PingSummary _summary;

    private PingDialog(AdapterInfo adapter, Ipv4Assignment source)
    {
        InitializeComponent();
        _source = source.Address;
        Source.Text = source.Address;
        SourceInterface.Text = Isolate(App.State.NameOf(adapter, App.State.Snapshot?.NicFor(adapter.Id)));
        var suggestions = PingHelper.Suggest(adapter, source);
        Suggestions.ItemsSource = suggestions;
        Target.Text = suggestions.FirstOrDefault()?.Address ?? "";
        Count.ItemsSource = new[] { T("PingPackets", Packets), T("PingContinuous") };
        Count.SelectedIndex = 0;
        Replies.ItemsSource = _rows;
    }

    public static Task ShowAsync(AdapterInfo adapter, Ipv4Assignment source) => Dialog.ShowAsync(new PingDialog(adapter, source));

    private void OnSuggestion(object sender, RoutedEventArgs e) => Target.Text = (string)((Button)sender).Tag;

    private async void OnStartStop(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_running is not null)
        {
            _running.Cancel();
            return;
        }
        var target = Target.Text.Trim();
        using var running = _running = new CancellationTokenSource();
        _rows.Clear();
        _summary = new PingSummary();
        Error.IsOpen = false;
        Results.Visibility = Visibility.Collapsed;
        SetRunning(true);
        try
        {
            await App.State.Network.PingTargetAsync(target, _source, Count.SelectedIndex == 1 ? 0 : Packets, onReply: reply => Show(target, reply), cancel: running.Token);
        }
        catch (Exception e)
        {
            if (e is not NetworkOperationException) App.State.Log.Write(LogLevel.Error, e.ToString());
            Error.Message = e.Message;
            Error.IsOpen = true;
        }
        _running = null;
        SetRunning(false);
    }

    private void Show(string target, PingReply reply)
    {
        Heading.Text = T("PingFrom", _source, target == reply.Target ? target : $"{target} ({reply.Target})");
        var row = new PingRow(reply);
        _rows.Add(row);
        if (_rows.Count > KeptRows) _rows.RemoveAt(0);
        _summary = _summary.Add(reply);
        Summary.Text = PingHelper.Describe(_summary);
        Results.Visibility = Visibility.Visible;
        IsSecondaryButtonEnabled = true;
        Replies.ScrollIntoView(row);
        // In a small window the results start out below the visible part.
        if (reply.Number == 1) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Summary.StartBringIntoView());
    }

    private void SetRunning(bool running)
    {
        PrimaryButtonText = T(running ? "PingStop" : "PingStart");
        SecondaryButtonText = T("PingCopy");
        IsSecondaryButtonEnabled = _rows.Count > 0;
        // Read-only rather than disabled, which would move the focus away.
        Target.IsReadOnly = running;
        Suggestions.IsEnabled = Count.IsEnabled = !running;
    }

    private void OnCopy(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var data = new DataPackage();
        data.SetText(string.Join(Environment.NewLine, [Heading.Text, .. _rows.Select(r => r.ToString()), Summary.Text]));
        Clipboard.SetContent(data);
        SecondaryButtonText = T("Copied");
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (!args.Cancel) _running?.Cancel();
    }
}
