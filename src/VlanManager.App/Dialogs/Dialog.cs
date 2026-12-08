using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Dialogs;

public static class Dialog
{
    private static bool _open;

    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        // WinUI throws if a second dialog opens, which a fast double click can cause.
        if (_open) return ContentDialogResult.None;
        _open = true;
        try
        {
            var root = (FrameworkElement)App.Window.Content;
            dialog.XamlRoot = root.XamlRoot;
            dialog.RequestedTheme = root.ActualTheme;
            // Dialogs live outside the page, so they do not inherit this.
            dialog.FlowDirection = Languages.Direction;
            dialog.Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
            return await dialog.ShowAsync();
        }
        finally
        {
            _open = false;
        }
    }

    public static async Task<bool> ConfirmAsync(string title, string message, string action) => await ShowAsync(new ContentDialog
    {
        Title = title,
        Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
        PrimaryButtonText = action,
        CloseButtonText = T("Cancel"),
        DefaultButton = ContentDialogButton.Close,
    }) == ContentDialogResult.Primary;
}
