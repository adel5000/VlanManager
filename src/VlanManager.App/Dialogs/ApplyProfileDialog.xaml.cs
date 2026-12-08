using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using VlanManager.Core.Services;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.Dialogs;

/// <summary>Shows exactly what applying a profile would change before anything happens.</summary>
public sealed partial class ApplyProfileDialog : ContentDialog
{
    private readonly NetworkProfile _profile;
    private readonly NetworkSnapshot _snapshot;

    public ApplyProfileDialog(NetworkProfile profile, NetworkSnapshot snapshot)
    {
        InitializeComponent();
        _profile = profile;
        _snapshot = snapshot;
        Title = T("ApplyName", profile.Name);
        var ports = snapshot.PhysicalAdapters.ToList();
        PortBox.ItemsSource = ports;
        PortBox.SelectedItem = ports.FirstOrDefault(p => p.Mac == profile.Port.Mac) ?? ports.FirstOrDefault();
        Preview();
    }

    internal AdapterInfo? Port => PortBox.SelectedItem as AdapterInfo;
    internal IReadOnlyList<ProfileStep> Plan { get; private set; } = [];

    private void OnPortChanged(object sender, SelectionChangedEventArgs e) => Preview();

    private void OnDeleteOthersChanged(object sender, RoutedEventArgs e) => Preview();

    private void Preview()
    {
        if (_profile is null) return;
        Plan = Port is null ? [] : ProfileService.Plan(_profile, _snapshot, Port, DeleteOthers.IsChecked == true);
        Steps.ItemsSource = Plan.Select((s, i) => $"{i + 1}.  {s.Description}").ToList();
        Heading.Text = Port is null ? T("NoPorts") : Plan.Count == 0 ? T("ProfileMatches") : T("WhatWillChange");
        IsPrimaryButtonEnabled = Plan.Count > 0;
    }
}
