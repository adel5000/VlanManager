using Microsoft.UI.Xaml;

namespace VlanManager.App.ViewModels;

/// <summary>Functions for x:Bind.</summary>
public static class Show
{
    public static Visibility Text(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
}
