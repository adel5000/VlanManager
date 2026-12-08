using System.Text.Json;
using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

/// <summary>
/// Runs the shipped scripts in real Windows PowerShell with every system-changing command replaced by a stub that
/// only records its call. Functions win over cmdlets, so nothing here can reach a real adapter.
/// </summary>
public class ScriptTests
{
    private const string Id = "11111111-2222-3333-4444-555555555555";

    private const string NewId = "99999999-2222-3333-4444-555555555555";

    private const string Stubs = """
        $global:calls = New-Object Collections.ArrayList
        function Note($text) { $null = $global:calls.Add($text); Say "CALL $text" }
        function Get-NetAdapter {
            [pscustomobject]@{ Name = 'Fake'; InterfaceIndex = 999999; InterfaceAdminStatus = 1; InterfaceGuid = '{11111111-2222-3333-4444-555555555555}' }
            if (-not $p.test.neverAppears) { [pscustomobject]@{ Name = 'New'; InterfaceIndex = 999998; InterfaceAdminStatus = 1; InterfaceGuid = '{99999999-2222-3333-4444-555555555555}' } }
        }
        function Get-NetIPInterface { [pscustomobject]@{ Dhcp = $p.test.dhcp } }
        function Set-NetIPInterface { Note 'dhcp-off' }
        function Get-NetIPAddress { if ($p.test.dhcp -eq 'Enabled') { [pscustomobject]@{ IPAddress = '10.9.9.9'; PrefixOrigin = 'Dhcp' } } }
        function Get-NetRoute { }
        function New-NetIPAddress { param($InterfaceIndex, $AddressFamily, $IPAddress, $PrefixLength) Note "add $IPAddress/$PrefixLength"; if (@($p.test.fail) -contains $IPAddress) { throw 'refused' } }
        function Set-NetIPAddress { param($InterfaceIndex, $IPAddress, $PrefixLength) Note "resize $IPAddress/$PrefixLength" }
        function Remove-NetIPAddress { param($InterfaceIndex, $IPAddress, [switch]$Confirm) Note "remove $IPAddress" }
        function New-NetRoute { param($InterfaceIndex, $AddressFamily, $DestinationPrefix, $NextHop) Note "gw+ $NextHop" }
        function Remove-NetRoute { param($InterfaceIndex, $DestinationPrefix, $NextHop, [switch]$Confirm) Note "gw- $NextHop" }
        function netsh.exe { Note "netsh $($args -join ' ')"; $global:LASTEXITCODE = $(if ($p.test.netshFails -and "$args" -notmatch 'dhcp') { 1 } else { 0 }); if ($global:LASTEXITCODE) { 'netsh refused' } }
        function Get-VMSwitch { [pscustomobject]@{ Id = [guid]'11111111-2222-3333-4444-555555555555'; Name = 'Trunk'; AllowManagementOS = $true; NetAdapterInterfaceGuid = [guid[]]@($(if (-not $p.test.unbound) { '11111111-2222-3333-4444-555555555555' })) } }
        function Get-VMNetworkAdapter { param([switch]$ManagementOS) [pscustomobject]@{ Name = 'Existing'; DeviceId = '{11111111-2222-3333-4444-555555555555}'; SwitchId = [guid]'11111111-2222-3333-4444-555555555555'; MacAddress = '021a2b3c4d5e'; MacAddressSpoofing = 'On' } }
        function Get-VMNetworkAdapterVlan { [pscustomobject]@{ OperationMode = $p.test.mode; AccessVlanId = 42 } }
        function Add-VMNetworkAdapter { param([switch]$ManagementOS, $SwitchName, $Name, $StaticMacAddress, [switch]$Passthru) Note "vnic+ $Name on $SwitchName$(if ($StaticMacAddress) { " mac $StaticMacAddress" })"; [pscustomobject]@{ Name = $Name; DeviceId = '{99999999-2222-3333-4444-555555555555}' } }
        function Set-VMNetworkAdapterVlan { param($VMNetworkAdapter, [switch]$Access, [switch]$Untagged, $VlanId) Note "tag $($VMNetworkAdapter.Name) $(if ($Untagged) { 'none' } else { $VlanId })"; if ($p.test.tagFails) { throw 'tag refused' } }
        function Remove-VMNetworkAdapter { param($VMNetworkAdapter) Note "vnic- $($VMNetworkAdapter.Name)"; if ($p.test.removeFails -and $VMNetworkAdapter.Name -eq 'Existing') { throw 'remove refused' } }
        function Set-VMNetworkAdapter { param($VMNetworkAdapter, $MacAddressSpoofing) Note "spoofing $($VMNetworkAdapter.Name) $MacAddressSpoofing" }
        function Rename-VMNetworkAdapter { param($VMNetworkAdapter, $NewName) Note "rename $($VMNetworkAdapter.Name) to $NewName" }
        function Rename-NetAdapter { param($NewName) Note "connection $(@($input)[0].Name) to $NewName" }
        function Restart-NetAdapter { param([switch]$Confirm) Note "restart $(@($input)[0].Name)" }
        function Get-NetFirewallRule { 'Any', 'Fake' | ForEach-Object { [pscustomobject]@{ DisplayName = "rule $_"; Alias = $_ } } }
        function Get-NetFirewallInterfaceFilter { [pscustomobject]@{ InterfaceAlias = @($input)[0].Alias } }
        function Set-NetFirewallRule { param($InterfaceAlias) Note "$(@($input)[0].DisplayName) to $InterfaceAlias" }
        function Set-DnsClientServerAddress { param($InterfaceIndex, $ServerAddresses, [switch]$ResetServerAddresses) Note $(if ($ResetServerAddresses) { 'dns-auto' } else { "dns $($ServerAddresses -join ',')" }) }
        function Start-Sleep { }
        function Get-NetAdapterAdvancedProperty { if ($p.test.driverVlan) { [pscustomobject]@{ RegistryKeyword = 'RegVlanid'; RegistryValue = [string[]]@($p.test.driverVlan) } } }
        function Set-NetAdapterAdvancedProperty { param($Name, $RegistryKeyword, $RegistryValue) Note "$RegistryKeyword=$RegistryValue" }
        function New-VMSwitch { Note 'switch+'; throw 'no switch' }
        function Set-VMSwitch { Note 'switch=' }
        """;

    private readonly CommandLog _log = new();

    private async Task<(JsonElement? Result, string? Error, List<string> Calls)> Run(string script, object args)
    {
        JsonElement? result = null;
        string? error = null;
        var text = string.Join('\n', PowerShellRunner.LoadScript("Common"), Stubs, PowerShellRunner.LoadScript(script));
        try { result = await new PowerShellRunner(_log).RunTextAsync(text, args); }
        catch (NetworkOperationException e) { error = e.Message; }
        return (result, error, [.. _log.Snapshot().Where(l => l.Text.StartsWith("CALL ")).Select(l => l.Text[5..])]);
    }

    private static object Change(object test, string[]? add = null, string[]? remove = null, string[]? addGw = null, string[]? removeGw = null, bool useDhcp = false, string[]? dns = null) => new
    {
        adapterId = Id, useDhcp, disableDhcp = false, resizeAddresses = Array.Empty<object>(),
        addAddresses = (add ?? []).Select(a => new { address = a, prefixLength = 24, mask = "255.255.255.0" }),
        removeAddresses = remove ?? [], addGateways = addGw ?? [], removeGateways = removeGw ?? [], dns, test,
    };

    private static int Errors(JsonElement? r) => r!.Value.GetProperty("errors").GetArrayLength();

    [Fact]
    public async Task Text_survives_the_round_trip_and_is_never_executed()
    {
        const string hostile = "إدارة “x” '; $(throw 'ran') `\" & calc #";
        var result = await new PowerShellRunner(_log).RunTextAsync(PowerShellRunner.LoadScript("Common") + "\nSay $p.v; Write-Result @{ v = $p.v }", new { v = hostile });
        Assert.Equal(hostile, result.GetProperty("v").GetString());
        Assert.Contains(_log.Snapshot(), e => e.Text == hostile);
    }

    [Fact]
    public async Task Every_script_parses()
    {
        foreach (var name in typeof(PowerShellRunner).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Scripts.")))
            await new PowerShellRunner(_log).RunTextAsync(PowerShellRunner.LoadScript("Common") + "\n$null = [scriptblock]::Create($p.text); Write-Result @{}", new { text = PowerShellRunner.LoadScript(name[8..]) });
    }

    [Fact]
    public async Task A_hung_script_is_stopped()
    {
        var run = new PowerShellRunner(_log).RunTextAsync("Start-Sleep 60", new { }, timeout: TimeSpan.FromSeconds(3));
        Assert.Contains(Localizer.T("TimedOut"), (await Assert.ThrowsAsync<NetworkOperationException>(() => run)).Message);
    }

    [Fact]
    public async Task Replacing_an_address_adds_the_new_one_before_removing_the_old()
    {
        var (r, _, calls) = await Run("SetIpv4", Change(new { dhcp = "Disabled" }, ["10.0.0.6"], ["10.0.0.5"], ["10.0.0.2"], ["10.0.0.1"]));
        Assert.Equal(0, Errors(r));
        Assert.Equal(["add 10.0.0.6/24", "gw- 10.0.0.1", "remove 10.0.0.5", "gw+ 10.0.0.2"], calls);
    }

    [Fact]
    public async Task Failed_add_keeps_the_old_address()
    {
        var (r, _, calls) = await Run("SetIpv4", Change(new { dhcp = "Disabled", fail = new[] { "10.0.0.6" }, netshFails = true }, ["10.0.0.6"], ["10.0.0.5"], ["10.0.0.2"], ["10.0.0.1"]));
        Assert.Equal(1, Errors(r));
        Assert.DoesNotContain(calls, c => c.StartsWith("remove") || c.StartsWith("gw"));
    }

    [Fact]
    public async Task Unplugged_port_falls_back_to_netsh_for_the_first_static_address()
    {
        var (r, _, calls) = await Run("SetIpv4", Change(new { dhcp = "Enabled", fail = new[] { "10.0.0.5" } }, ["10.0.0.5", "10.0.0.6"]));
        Assert.Equal(0, Errors(r));
        Assert.Equal(["dhcp-off", "remove 10.9.9.9", "add 10.0.0.5/24",
            "netsh interface ipv4 set address name=999999 source=static address=10.0.0.5 mask=255.255.255.0 gateway=none", "add 10.0.0.6/24"], calls);
    }

    [Fact]
    public async Task Dhcp_is_restored_when_no_static_address_could_be_added()
    {
        var (r, _, calls) = await Run("SetIpv4", Change(new { dhcp = "Enabled", fail = new[] { "10.0.0.5" }, netshFails = true }, ["10.0.0.5"], addGw: ["10.0.0.1"], dns: ["1.1.1.1"]));
        Assert.Equal(1, Errors(r));
        Assert.Equal("netsh interface ipv4 set address name=999999 source=dhcp", calls[^1]);
    }

    [Fact]
    public async Task Create_vlan_tags_the_adapter()
    {
        var (r, _, calls) = await Run("CreateVlan", new { switchId = Id, label = "Lab's $x", vlanId = 20, test = new { } });
        Assert.Equal(NewId, r!.Value.GetProperty("adapterId").GetString());
        Assert.Equal(["vnic+ Lab's $x on Trunk", "tag Lab's $x 20"], calls);
    }

    [Fact]
    public async Task Create_untagged_with_a_custom_mac()
    {
        var (_, _, calls) = await Run("CreateVlan", new { switchId = Id, label = "Net", vlanId = (int?)null, mac = "021A2B3C4D5E", test = new { } });
        Assert.Equal(["vnic+ Net on Trunk mac 021A2B3C4D5E", "spoofing Net On"], calls);
    }

    [Fact]
    public async Task Changing_the_mac_swaps_the_adapter_and_carries_its_firewall_rule_along()
    {
        var (r, _, calls) = await Run("ReplaceNic", new { adapterId = Id, label = "Existing", vlanId = 10, mac = "022222222222", test = new { } });
        Assert.Equal(NewId, r!.Value.GetProperty("adapterId").GetString());
        Assert.Equal(["vnic+ Existing on Trunk mac 022222222222", "tag Existing 10", "spoofing Existing On", "vnic- Existing",
            "connection New to vEthernet (Existing)", "rule Fake to New"], calls);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_failed_swap_keeps_the_old_adapter(bool neverAppears, bool removeFails)
    {
        var (_, error, calls) = await Run("ReplaceNic", new { adapterId = Id, label = "Renamed", vlanId = 10, test = new { neverAppears, removeFails } });
        Assert.NotNull(error);
        Assert.Equal("vnic- Renamed", calls[^1]);
        Assert.Equal(removeFails, calls.Contains("vnic- Existing"));
    }

    [Fact]
    public async Task Moving_to_untagged_and_renaming_keep_the_adapter()
    {
        var (_, _, calls) = await Run("UpdateNic", new { adapterId = Id, setLabel = true, label = "Net", setVlan = true, vlanId = (int?)null, renewLease = true, test = new { } });
        Assert.Equal(["tag Existing none", "rename Existing to Net", "connection Fake to vEthernet (Net)", "restart Fake"], calls);
    }

    [Fact]
    public async Task Create_vlan_removes_the_adapter_when_tagging_fails()
    {
        var (_, error, calls) = await Run("CreateVlan", new { switchId = Id, label = "Lab", vlanId = 20, test = new { tagFails = true } });
        Assert.Equal("tag refused", error);
        Assert.Equal("vnic- Lab", calls[^1]);
    }

    [Fact]
    public async Task Duplicate_label_is_refused_before_anything_is_created()
    {
        var (_, error, calls) = await Run("CreateVlan", new { switchId = Id, label = "existing", vlanId = 20, test = new { } });
        Assert.Contains(Localizer.T("NameInUse", "existing"), error);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Adapters_in_other_modes_are_not_deleted()
    {
        var (_, error, calls) = await Run("RemoveVlan", new { adapterId = Id, test = new { mode = "Trunk" } });
        Assert.NotNull(error);
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData(true, "Disabled", new string[0], new[] { "netsh interface ipv4 set address name=999999 source=dhcp", "dns-auto" })]
    [InlineData(true, "Enabled", new[] { "1.1.1.1", "8.8.8.8" }, new[] { "dns 1.1.1.1,8.8.8.8" })]
    [InlineData(false, "Enabled", new[] { "1.1.1.1" }, new[] { "dns 1.1.1.1" })] // overriding DNS must leave DHCP on
    [InlineData(false, "Disabled", new[] { "192.168.10.1" }, new[] { "dns 192.168.10.1" })]
    [InlineData(false, "Disabled", new string[0], new[] { "dns-auto" })]
    public async Task Dns_is_set_independently_of_dhcp(bool useDhcp, string before, string[] dns, string[] expected)
    {
        var (r, _, calls) = await Run("SetIpv4", Change(new { dhcp = before }, useDhcp: useDhcp, dns: dns));
        Assert.Equal(0, Errors(r));
        Assert.Equal(expected, calls);
    }

    [Fact]
    public async Task Driver_vlan_is_cleared_for_a_trunk_and_put_back_if_the_switch_fails()
    {
        var (_, error, calls) = await Run("InitializeTrunk", new { adapterId = Id, switchName = "T", test = new { unbound = true, driverVlan = "30" } });
        Assert.Equal("no switch", error);
        Assert.Equal(["RegVlanid=0", "switch+", "RegVlanid=30"], calls);
    }

    [Fact]
    public async Task Existing_trunk_is_reused()
    {
        var (r, _, calls) = await Run("InitializeTrunk", new { adapterId = Id, switchName = "T", test = new { } });
        Assert.Equal(Id, r!.Value.GetProperty("switchId").GetString());
        Assert.Empty(calls);
    }

    [Fact]
    public async Task HyperV_state_deserializes()
    {
        var (r, _, _) = await Run("GetHyperV", new { test = new { mode = "Access" } });
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Equal(Guid.Parse(Id), r!.Value.GetProperty("trunks").Deserialize<List<TrunkInfo>>(json)!.Single().PhysicalAdapterIds.Single());
        var nic = r.Value.GetProperty("nics").Deserialize<List<VlanNic>>(json)!.Single();
        Assert.Equal((42, "02:1A:2B:3C:4D:5E", true), (nic.VlanId, nic.Mac, nic.CustomMac));
    }
}
