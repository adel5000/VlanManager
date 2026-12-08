using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using VlanManager.App.Dialogs;
using VlanManager.App.ViewModels;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using Windows.ApplicationModel.DataTransfer;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Pages;

public sealed record ProfileRow(NetworkProfile Profile)
{
    public string Name => Profile.Name;
    // Screen readers announce list rows by ToString.
    public override string ToString() => Name;
    public string ApplyName => T("ApplyName", Name);
    public string MenuName => T("MoreOptions", Name);
    public string Detail => string.Join("  ·  ", Isolate(Profile.Port.Name),
        T("AddedInterfaces", Profile.Vlans.Count), T("SavedOn", Profile.SavedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
}

// Get-only properties throughout: the XAML compiler cannot handle a record's init setters on bound types.
public sealed record LogRow(string Text, bool IsError)
{
    public string Text { get; } = Text;
    public bool IsError { get; } = IsError;
    public override string ToString() => Text;
    public bool IsNormal => !IsError;
}

public sealed partial class ProfilesPage : Page
{
    public ProfilesPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            foreach (var entry in State.Log.Snapshot()) Entries.Add(ToRow(entry));
            State.Log.Added += OnLogged;
            LoadProfiles();
            if (OpenLogOnArrival) OpenLog();
        };
        Unloaded += (_, _) => State.Log.Added -= OnLogged;
    }

    /// <summary>Set by the "Show log" button on error messages.</summary>
    public static bool OpenLogOnArrival { get; set; }

    public AppState State => App.State;
    public ObservableCollection<LogRow> Entries { get; } = [];

    public void OpenLog()
    {
        OpenLogOnArrival = false;
        LogDrawer.IsExpanded = true;
        LogDrawer.StartBringIntoView();
        if (Entries.Count > 0) LogList.ScrollIntoView(Entries[^1]);
    }

    private static LogRow ToRow(LogEntry e) => new(e.ToString(), e.Level == LogLevel.Error);

    private void OnLogged(LogEntry entry) => DispatcherQueue.TryEnqueue(() => Entries.Add(ToRow(entry)));

    private void LoadProfiles()
    {
        var rows = State.Profiles.List().Select(p => new ProfileRow(p)).ToList();
        List.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (State.Snapshot is not { } snapshot) return;
        var ports = snapshot.PhysicalAdapters.ToList();
        if (ports.Count == 0) { State.Notify(InfoBarSeverity.Warning, T("NoPorts"), ""); return; }
        var name = new TextBox { Header = T("Name"), PlaceholderText = T("ProfileExample"), MaxLength = 64 };
        var port = new ComboBox { Header = T("EthernetPort"), ItemsSource = ports, DisplayMemberPath = nameof(AdapterInfo.Name), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var dialog = new ContentDialog
        {
            Title = T("SaveSetup"),
            PrimaryButtonText = T("Save"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 16, Width = 380, Children = { name, port, error } },
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var problem = Validation.CheckLabel(name.Text.Trim()) ?? (State.Profiles.Exists(name.Text.Trim()) ? T("ProfileExists") : null);
            args.Cancel = problem is not null;
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
        };
        if (await Dialog.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        Try(() => State.Profiles.Save(ProfileService.Capture(name.Text.Trim(), snapshot, (AdapterInfo)port.SelectedItem)), T("ProfileSaved"));
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (State.IsBusy || State.Snapshot is not { } snapshot) return;
        var profile = Row(sender).Profile;
        if (profile.Vlans.Count > 0 && snapshot.HyperV.State != HyperVState.Ready)
        {
            State.Notify(InfoBarSeverity.Warning, T("ProfileNeedsHyperV"), T("ProfileNeedsHyperVMessage"));
            return;
        }
        var dialog = new ApplyProfileDialog(profile, snapshot);
        if (await Dialog.ShowAsync(dialog) != ContentDialogResult.Primary || dialog.Port is not { } port) return;
        await State.RunAsync(T("ApplyingName", profile.Name), T("AppliedName", profile.Name), async progress =>
        {
            var errors = await State.Profiles.ApplyAsync(dialog.Plan, port.Id, progress);
            if (errors.Count > 0) throw new NetworkOperationException(T("AppliedPartly", profile.Name) + "\n" + string.Join('\n', errors));
        });
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var name = Row(sender).Name;
        if (await Dialog.ConfirmAsync(T("DeleteTitle", name), T("DeleteProfileMessage"), T("Delete"))) Try(() => State.Profiles.Delete(name), T("DeletedName", name));
    }

    // These pickers, unlike the older Windows.Storage ones, work in an elevated app.
    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(App.Window.AppWindow.Id);
        picker.FileTypeFilter.Add(".json");
        if (await picker.PickSingleFileAsync() is not { } file) return;
        Try(() =>
        {
            var profile = State.Profiles.Read(file.Path);
            var name = profile.Name;
            for (var n = 2; State.Profiles.Exists(name); n++) name = $"{profile.Name[..Math.Min(profile.Name.Length, 58)].TrimEnd()} ({n})";
            State.Profiles.Save(profile with { Name = name });
        }, T("ProfileImported"));
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var profile = Row(sender).Profile;
        var picker = new FileSavePicker(App.Window.AppWindow.Id) { SuggestedFileName = profile.Name, DefaultFileExtension = ".json" };
        picker.FileTypeChoices.Add(T("ProfileFileType"), [".json"]);
        if (await picker.PickSaveFileAsync() is { } file) Try(() => State.Profiles.Export(profile, file.Path), T("ProfileExported"));
    }

    private void Try(Action action, string success)
    {
        try
        {
            action();
            State.Notify(InfoBarSeverity.Success, success, "");
        }
        catch (NetworkOperationException e)
        {
            State.Notify(InfoBarSeverity.Error, T("Failed"), e.Message);
        }
        LoadProfiles();
    }

    private void OnCopyLog(object sender, RoutedEventArgs e)
    {
        var data = new DataPackage();
        data.SetText(string.Join(Environment.NewLine, State.Log.Snapshot()));
        Clipboard.SetContent(data);
    }

    private void OnClearLog(object sender, RoutedEventArgs e)
    {
        State.Log.Clear();
        Entries.Clear();
    }

    private static ProfileRow Row(object sender) => (ProfileRow)((FrameworkElement)sender).Tag;
}
