using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.App.ViewModels;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        LanguageChoice.ItemsSource = Languages.All.Select(l => l.Name).ToList();
        LanguageChoice.SelectedIndex = Array.FindIndex(Languages.All, l => l.Tag == Languages.Current);
        // ElementTheme is declared in the same order as the choices.
        ThemeChoice.SelectedIndex = (int)MainWindow.Theme;
        About.Text = T("AboutVersion", typeof(App).Assembly.GetName().Version?.ToString(3));
    }

    public AppState State => App.State;

    private void OnLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageChoice.SelectedIndex < 0 || Languages.All[LanguageChoice.SelectedIndex].Tag is var tag && tag == Languages.Current) return;
        // Not from inside this event: the window that raised it is about to be replaced.
        DispatcherQueue.TryEnqueue(() => App.ChangeLanguage(tag));
    }

    private void OnTheme(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeChoice.SelectedIndex >= 0 && ThemeChoice.SelectedIndex != (int)MainWindow.Theme) App.Window.ChangeTheme((ElementTheme)ThemeChoice.SelectedIndex);
    }
}
