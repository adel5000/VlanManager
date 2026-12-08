using System.Net.NetworkInformation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.ViewModels;

public sealed record Notice(InfoBarSeverity Severity, string Title, string Message);

/// <summary>Shared by every page: the services, the latest network snapshot, and the one-at-a-time operation runner.</summary>
public sealed partial class AppState : Bindable
{
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _poll;
    private bool _polling;
    private bool _isBusy;
    private string _busyText = "";
    private NetworkSnapshot? _snapshot;

    public AppState(DispatcherQueue ui)
    {
        _ui = ui;
        var shell = new PowerShellRunner(Log);
        Network = new NetworkManagerService(shell, new WmiAdapterReader(), Log);
        PortGuard = new PortGuardService(shell);
        Profiles = new ProfileService(Network, Log, ProfileService.DefaultFolder);
        Pauses = new AddressPauseService(Network, AddressPauseService.DefaultFile);

        // Windows announces most changes; the timer catches the rest, such as a cable on an adapter with no address.
        _poll = ui.CreateTimer();
        _poll.Interval = TimeSpan.FromSeconds(3);
        _poll.Tick += (_, _) => _ = PollAsync();
        NetworkChange.NetworkAddressChanged += (_, _) => _ui.TryEnqueue(() => _ = PollAsync());
    }

    public CommandLog Log { get; } = new();
    public NetworkManagerService Network { get; }
    public PortGuardService PortGuard { get; }
    public ProfileService Profiles { get; }
    public AddressPauseService Pauses { get; }

    /// <summary>Raised on the UI thread after <see cref="Snapshot"/> changes.</summary>
    public event Action? SnapshotChanged;

    public event Action<Notice>? Notified;

    public NetworkSnapshot? Snapshot => _snapshot;

    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) Raise(nameof(IsIdle)); } }

    public bool IsIdle => !_isBusy;

    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }

    /// <summary>Adapters whose IPv4 settings can be edited: plain ports, and the virtual adapters of trunked ones.</summary>
    public IEnumerable<(AdapterInfo Adapter, VlanNic? Nic)> EditableAdapters => _snapshot is not { } s ? [] :
        s.Adapters.Where(a => a.Kind == AdapterKind.PhysicalEthernet ? s.TrunkFor(a.Id) is null : s.NicFor(a.Id) is not null).Select(a => (a, s.NicFor(a.Id)));

    /// <summary>What to call an adapter: the switch's own untagged adapter is simply the host network.</summary>
    public string NameOf(AdapterInfo adapter, VlanNic? nic) => nic is null ? adapter.Name
        : _snapshot?.IsHostNetwork(nic) == true ? T("HostNetwork") : nic.Label;

    public void SetLive(bool live)
    {
        if (live) _poll.Start(); else _poll.Stop();
    }

    public Task RefreshAsync() => RunAsync(T("ReadingAdapters"), null, _ => Task.CompletedTask);

    /// <summary>
    /// Runs one operation at a time with progress, then re-reads the network whether or not it worked, and reports
    /// the outcome. Returns false if it failed or another operation is still running.
    /// </summary>
    public async Task<bool> RunAsync(string busyText, string? successText, Func<IProgress<string>, Task> operation, bool readHyperV = true)
    {
        if (IsBusy) return false;
        IsBusy = true;
        BusyText = busyText;
        Exception? failure = null;
        try
        {
            await operation(new Progress<string>(text => { if (IsBusy) BusyText = Isolate(text); }));
        }
        catch (Exception e)
        {
            failure = e;
        }
        try
        {
            Publish(readHyperV || _snapshot is null ? await Network.GetSnapshotAsync() : _snapshot with { Adapters = await Network.GetAdaptersAsync() });
        }
        catch (Exception e)
        {
            failure ??= e;
        }
        IsBusy = false;
        BusyText = "";

        if (failure is NetworkOperationException) Notify(InfoBarSeverity.Error, T("Failed"), failure.Message);
        else if (failure is not null) ReportUnexpected(failure);
        else if (successText is not null) Notify(InfoBarSeverity.Success, successText, "");
        return failure is null;
    }

    public void Notify(InfoBarSeverity severity, string title, string message) => Notified?.Invoke(new Notice(severity, title, message));

    public void ReportUnexpected(Exception e)
    {
        Log.Write(LogLevel.Error, e.ToString());
        Notify(InfoBarSeverity.Error, T("Unexpected"), e.Message);
    }

    private async Task PollAsync()
    {
        if (_polling || IsBusy || _snapshot is null) return;
        _polling = true;
        try
        {
            var adapters = await Network.GetAdaptersAsync();
            if (!IsBusy) Publish(_snapshot with { Adapters = adapters });
        }
        catch (NetworkOperationException)
        {
            // Transient while adapters come and go; the next tick tries again.
        }
        finally
        {
            _polling = false;
        }
    }

    private void Publish(NetworkSnapshot snapshot)
    {
        _snapshot = snapshot;
        SnapshotChanged?.Invoke();
    }
}
