using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using VlanManager.App.Pages;
using VlanManager.App.ViewModels;

namespace VlanManager.App;

public sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    /// <param name="previous">The window this one replaces after a language change.</param>
    public MainWindow(MainWindow? previous = null)
    {
        InitializeComponent();
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        MirrorFrame(handle);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        Root.FlowDirection = Languages.Direction;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            var scale = GetDpiForWindow(handle) / 96.0;
            presenter.PreferredMinimumWidth = (int)(560 * scale);
            presenter.PreferredMinimumHeight = (int)(480 * scale);
            if (previous?.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized }) presenter.Maximize();
            else if (previous is not null) AppWindow.MoveAndResize(new(previous.AppWindow.Position.X, previous.AppWindow.Position.Y, previous.AppWindow.Size.Width, previous.AppWindow.Size.Height));
            else AppWindow.Resize(new((int)(1180 * scale), (int)(800 * scale)));
        }

        ApplyTheme(Enum.TryParse<ElementTheme>(Preferences.Read("theme"), out var saved) ? saved : ElementTheme.Default);

        _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); Notice.IsOpen = false; };
        State.Notified += OnNotified;
        VisibilityChanged += (_, e) => { if (App.Window == this) State.SetLive(e.Visible); };
        Closed += (_, _) =>
        {
            State.Notified -= OnNotified;
            if (App.Window == this) State.SetLive(false);
        };
        Nav.SelectedItem = previous is null ? Nav.MenuItems[0] : SettingsItem;
        State.SetLive(true);
        if (previous is null) _ = State.RefreshAsync();
    }

    public static ElementTheme Theme { get; private set; }

    public AppState State => App.State;

    private void OnNavigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var page = (args.SelectedItemContainer?.Tag as string) switch
        {
            "Addresses" => typeof(AddressesPage),
            "PortGuard" => typeof(PortGuardPage),
            "Profiles" => typeof(ProfilesPage),
            "Settings" => typeof(SettingsPage),
            _ => typeof(DashboardPage),
        };
        if (Pages.CurrentSourcePageType != page) Pages.Navigate(page, null, new EntranceNavigationTransitionInfo());
    }

    private void OnPaneToggle(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    private void OnNotified(Notice notice)
    {
        Notice.IsOpen = false;
        Notice.Severity = notice.Severity;
        Notice.Title = notice.Title;
        Notice.Message = notice.Message;
        ShowLog.Visibility = notice.Severity == InfoBarSeverity.Error ? Visibility.Visible : Visibility.Collapsed;
        Notice.IsOpen = true;
        // Successes fade away; errors stay until they are dismissed.
        _noticeTimer.Stop();
        if (notice.Severity == InfoBarSeverity.Success) _noticeTimer.Start();
    }

    private void OnShowLog(object sender, RoutedEventArgs e)
    {
        Notice.IsOpen = false;
        ProfilesPage.OpenLogOnArrival = true;
        if (Pages.Content is ProfilesPage page) page.OpenLog();
        else Nav.SelectedItem = ProfilesItem;
    }

    public void ChangeTheme(ElementTheme theme)
    {
        ApplyTheme(theme);
        Preferences.Write("theme", theme.ToString());
    }

    private void ApplyTheme(ElementTheme theme)
    {
        Theme = theme;
        Root.RequestedTheme = theme;
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    /// <summary>Moves the title bar's own buttons to the left for a right-to-left language.</summary>
    private void MirrorFrame(IntPtr handle)
    {
        const int ExtendedStyle = -20, LayoutRightToLeft = 0x400000;
        if (Languages.Direction == FlowDirection.RightToLeft) SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | LayoutRightToLeft);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
