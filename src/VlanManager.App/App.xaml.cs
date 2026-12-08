using Microsoft.UI.Xaml;
using VlanManager.App.ViewModels;

namespace VlanManager.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        // A stray UI bug must not take the window down halfway through a network change.
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            State?.ReportUnexpected(e.Exception);
        };
    }

    public static AppState State { get; private set; } = null!;

    public static MainWindow Window { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Languages.Start();
        State = new AppState(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        Window = new MainWindow();
        Window.Activate();
    }

    /// <summary>Reopens the window in the same place, because text and direction are set while it is built.</summary>
    public static void ChangeLanguage(string tag)
    {
        Languages.Switch(tag);
        var old = Window;
        Window = new MainWindow(old);
        Window.Activate();
        old.Close();
    }
}
