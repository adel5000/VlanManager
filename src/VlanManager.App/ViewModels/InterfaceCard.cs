using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VlanManager.Core.Models;
using static VlanManager.Core.Services.Localizer;

namespace VlanManager.App.ViewModels;

/// <summary>One adapter on the dashboard: a physical port or one of its virtual adapters.</summary>
public sealed partial class InterfaceCard(Guid id) : Bindable
{
    private string _signature = "";

    public Guid Id { get; } = id;
    public AppState State => App.State;

    public string Title { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string Badge { get; private set; } = "";
    public string StatusText { get; private set; } = "";
    public bool IsUp { get; private set; }
    public bool IsDisconnected { get; private set; }
    public bool IsOff { get; private set; }
    public bool IsOn { get; private set; }
    public bool IsHost { get; private set; }
    public bool CanEdit { get; private set; }
    public bool CanPing { get; private set; }
    public bool CanDelete { get; private set; }
    public bool HasSwitch { get; private set; }
    public IReadOnlyList<string> Chips { get; private set; } = [];
    public string ToggleName => T("EnableName", Title);
    public string Summary => string.Join(T("ListSeparator"), [StatusText, .. Chips]);
    public string PingName => T("PingName", Title);
    public string EditName => T("EditName", Title);
    public string DeleteName => T("DeleteName", Title);

    public void Update(AdapterInfo adapter, VlanNic? nic, bool isTrunkPort)
    {
        Title = State.NameOf(adapter, nic);
        IsHost = nic is not null && State.Snapshot?.IsHostNetwork(nic) == true;
        // A trunked port has no settings of its own; they live on the interfaces below it.
        CanEdit = !isTrunkPort && nic is null or { IsManaged: true };
        CanPing = !isTrunkPort && adapter.Link == LinkState.Up && PrimaryAddress(adapter) is not null;
        CanDelete = nic is { IsManaged: true };
        Badge = nic is null ? (isTrunkPort ? T("Trunk") : "") : nic.VlanId is { } vlan ? T("VlanTag", vlan) : nic.IsManaged ? T("Untagged") : nic.Mode;
        // Virtual adapters have no meaningful speed or hardware of their own.
        Detail = nic is null ? string.Join("  ·  ", new[] { adapter.Description, FormatSpeed(adapter) }.Where(s => s.Length > 0).Select(Isolate)) : Isolate(adapter.Name);
        IsUp = adapter.Link == LinkState.Up;
        IsDisconnected = adapter.Link == LinkState.Disconnected;
        IsOff = !IsUp && !IsDisconnected;
        IsOn = adapter.IsEnabled;
        HasSwitch = adapter.Link != LinkState.NotPresent;
        StatusText = adapter.Link switch
        {
            LinkState.Up => T("Connected"),
            LinkState.Disconnected => T("Disconnected"),
            LinkState.Disabled => T("Disabled"),
            _ => T("NotPresent"),
        };
        var mac = nic is { Mac.Length: > 0 } ? nic.Mac : adapter.CurrentMac;
        Chips = [.. mac.Length == 0 ? [] : new[] { T(nic?.CustomMac == true ? "MacChipCustom" : "MacChip", mac) }, .. isTrunkPort ? [] : Describe(adapter)];

        var signature = string.Join('|', [Title, Detail, Badge, StatusText, IsOn.ToString(), CanPing.ToString(), CanEdit.ToString(), CanDelete.ToString(), .. Chips]);
        if (signature == _signature) return;
        _signature = signature;
        Raise();
    }

    /// <summary>Also fires when the binding moves the switch, hence the comparison.</summary>
    public async void OnToggled(object sender, RoutedEventArgs e)
    {
        var on = ((ToggleSwitch)sender).IsOn;
        if (on == IsOn) return;
        await State.RunAsync(T(on ? "EnablingName" : "DisablingName", Title), T(on ? "EnabledName" : "DisabledName", Title),
            progress => State.Network.SetAdapterEnabledAsync(Id, on, progress), readHyperV: false);
        // Puts the switch back if the change did not happen.
        Raise(nameof(IsOn));
    }

    /// <summary>The address to ping from. Self-assigned ones lead nowhere.</summary>
    public static Ipv4Assignment? PrimaryAddress(AdapterInfo a) => a.Addresses.FirstOrDefault(x => x.Origin != AddressOrigin.LinkLocal)?.Assignment;

    public static string FormatSpeed(AdapterInfo a) => a.Link != LinkState.Up || a.LinkSpeed == 0 ? ""
        : a.LinkSpeed >= 1_000_000_000 ? $"{a.LinkSpeed / 1e9:0.#} Gbps" : $"{a.LinkSpeed / 1e6:0.#} Mbps";

    private static List<string> Describe(AdapterInfo a)
    {
        List<string> chips = [.. a.Addresses.Where(x => x.Origin != AddressOrigin.LinkLocal).Select(x => Isolate(x.Assignment.ToString()))];
        if (chips.Count == 0 && (!a.Dhcp || a.Link == LinkState.Up)) chips.Add(a.Dhcp ? T("NoAddressReceived") : T("NoIpv4"));
        chips.Insert(0, a.Dhcp ? T("Dhcp") : T("Static"));
        if (a.Gateways.Count > 0) chips.AddRange(a.Gateways.Select(g => T("GatewayValue", g)));
        else if (!a.Dhcp) chips.Add(T("NoGateway"));
        if (a.Dns.Count > 0) chips.Add(T(a.Dhcp && a.CustomDns.Count > 0 ? "DnsValueCustom" : "DnsValue", string.Join(", ", a.Dns)));
        else if (!a.Dhcp) chips.Add(T("NoDns"));
        return chips;
    }
}

/// <summary>A physical port together with everything that rides on it.</summary>
public sealed partial class PortGroup(Guid id) : Bindable
{
    private bool _isTrunk, _canInitialize;

    public Guid Id { get; } = id;
    public AppState State => App.State;
    public InterfaceCard Port { get; } = new(id);
    public ObservableCollection<InterfaceCard> Nics { get; } = [];
    public Guid SwitchId { get; private set; }
    public bool IsTrunk { get => _isTrunk; private set => Set(ref _isTrunk, value); }
    public bool CanInitialize { get => _canInitialize; private set => Set(ref _canInitialize, value); }

    public void Update(AdapterInfo port, NetworkSnapshot snapshot)
    {
        var trunk = snapshot.TrunkFor(port.Id);
        SwitchId = trunk?.SwitchId ?? Guid.Empty;
        IsTrunk = trunk is not null;
        // With Hyper-V off, the same button starts by turning it on.
        CanInitialize = trunk is not { AllowManagementOS: true } && snapshot.HyperV.State is (HyperVState.Ready or HyperVState.Disabled);
        Port.Update(port, null, IsTrunk);
        var nics = from nic in trunk is null ? [] : snapshot.NicsOn(trunk)
                   let adapter = snapshot.Find(nic.AdapterId)
                   where adapter is not null
                   orderby nic.VlanId ?? 0, nic.Label
                   select (nic, adapter);
        Nics.Sync(nics, x => x.adapter.Id, vm => vm.Id, x => new InterfaceCard(x.adapter.Id), (vm, x) => vm.Update(x.adapter, x.nic, false));
    }
}

public static class CollectionExtensions
{
    /// <summary>Makes the collection mirror the source while keeping existing items, so open controls and focus survive refreshes.</summary>
    public static void Sync<TItem, TSource, TKey>(this ObservableCollection<TItem> target, IEnumerable<TSource> source,
        Func<TSource, TKey> sourceKey, Func<TItem, TKey> itemKey, Func<TSource, TItem> create, Action<TItem, TSource> update) where TKey : notnull
    {
        var wanted = source.ToList();
        var keys = wanted.Select(sourceKey).ToHashSet();
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keys.Contains(itemKey(target[i]))) target.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var key = sourceKey(wanted[i]);
            var at = i;
            while (at < target.Count && !itemKey(target[at]).Equals(key)) at++;
            if (at == target.Count)
            {
                var item = create(wanted[i]);
                update(item, wanted[i]);
                target.Insert(i, item);
                continue;
            }
            if (at != i) target.Move(at, i);
            update(target[i], wanted[i]);
        }
    }
}
