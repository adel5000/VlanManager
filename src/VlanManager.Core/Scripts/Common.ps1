# Prepended to every script. $p holds the arguments, already parsed from JSON.
function Say([string]$text) { [Console]::Out.WriteLine($text) }

# An error the app shows in the user's language: a key from Strings/*/Resources.resw and its values.
function Message([string]$key) { "@@$key" + (@($args | ForEach-Object { "`t" + ("$_" -replace '\s+', ' ') }) -join '') }

function Write-Result($value) {
    $json = ConvertTo-Json -InputObject $value -Depth 8 -Compress
    [Console]::Out.WriteLine('##RESULT##' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json)))
}

# Adapters are always looked up by GUID: names can be renamed, duplicated or contain wildcards.
function Find-Adapter([string]$id) {
    $guid = ([guid]$id).ToString('B')
    Get-NetAdapter -IncludeHidden | Where-Object { $_.InterfaceGuid -eq $guid } | Select-Object -First 1
}

function Resolve-Adapter([string]$id) {
    $found = Find-Adapter $id
    if (-not $found) { throw (Message 'AdapterGone') }
    $found
}

function Assert-Enabled($nic) {
    if ($nic.InterfaceAdminStatus -eq 2) { throw (Message 'AdapterDisabled' $nic.Name) }
}

# A VLAN ID in the driver makes the card tag everything itself and drop every other VLAN.
function Get-DriverVlan($nic) {
    Get-NetAdapterAdvancedProperty -Name $nic.Name -AllProperties -ErrorAction SilentlyContinue |
        Where-Object { @('VlanID', '*VlanID', 'RegVlanid') -contains $_.RegistryKeyword -and @('', '0') -notcontains "$($_.RegistryValue)" }
}

function Wait-Enabled([string]$id) {
    for ($try = 0; $try -lt 20; $try++) {
        Start-Sleep -Seconds 1
        $now = Find-Adapter $id
        if ($now -and $now.InterfaceAdminStatus -eq 1) { break }
    }
}

function Set-DriverVlan($nic, [string]$keyword, [string]$value) {
    Say "> Set-NetAdapterAdvancedProperty '$($nic.Name)' -RegistryKeyword $keyword -RegistryValue $value"
    Set-NetAdapterAdvancedProperty -Name $nic.Name -RegistryKeyword $keyword -RegistryValue $value
    # The card restarts to pick up the change.
    Wait-Enabled $nic.InterfaceGuid
}

function Invoke-Netsh([string[]]$arguments) {
    Say ('> netsh ' + ($arguments -join ' '))
    $output = & netsh.exe @arguments
    if ($LASTEXITCODE -ne 0) { throw ((@($output) | Where-Object { "$_".Trim() }) -join ' ').Trim() }
}

function Get-TrunkSwitch([string]$id) {
    $sw = Get-VMSwitch -SwitchType External | Where-Object { $_.Id -eq [guid]$id } | Select-Object -First 1
    if (-not $sw) { throw (Message 'TrunkGone') }
    $sw
}

function Get-HostNic([string]$id) {
    $guid = ([guid]$id).ToString('B')
    $nic = Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.DeviceId -eq $guid } | Select-Object -First 1
    if (-not $nic) { throw (Message 'NicNotListed') }
    $nic
}

function Assert-LabelFree([string]$label, [string]$exceptId) {
    $except = $(if ($exceptId) { ([guid]$exceptId).ToString('B') })
    if (@(Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.Name -eq $label -and $_.DeviceId -ne $except }).Count) { throw (Message 'NameInUse' $label) }
}

function Set-HostNicVlan($vnic, $vlanId) {
    if ($vlanId) {
        Say "> Set-VMNetworkAdapterVlan '$($vnic.Name)' -Access -VlanId $vlanId"
        Set-VMNetworkAdapterVlan -VMNetworkAdapter $vnic -Access -VlanId $vlanId
    } else {
        Say "> Set-VMNetworkAdapterVlan '$($vnic.Name)' -Untagged"
        Set-VMNetworkAdapterVlan -VMNetworkAdapter $vnic -Untagged
    }
}

function Enable-Spoofing($vnic) {
    Say "> Set-VMNetworkAdapter '$($vnic.Name)' -MacAddressSpoofing On"
    Set-VMNetworkAdapter -VMNetworkAdapter $vnic -MacAddressSpoofing On
}

# Set-VMNetworkAdapter refuses -StaticMacAddress and -DynamicMacAddress for host adapters, so a MAC can only be given here.
function New-HostNic($sw, [string]$label, $vlanId, [string]$mac) {
    $options = @{ ManagementOS = $true; SwitchName = $sw.Name; Name = $label; Passthru = $true }
    if ($mac) { $options.StaticMacAddress = $mac }
    Say "> Add-VMNetworkAdapter -ManagementOS -SwitchName '$($sw.Name)' -Name '$label'$(if ($mac) { " -StaticMacAddress $mac" })"
    $created = Add-VMNetworkAdapter @options
    try {
        if ($vlanId) { $null = Set-HostNicVlan $created $vlanId }
        if ($mac) { $null = Enable-Spoofing $created }
    } catch {
        # Never leave it behind half set up: untagged, it would sit on the native network instead of its VLAN.
        Say 'Setup failed, removing the new adapter.'
        Remove-VMNetworkAdapter -VMNetworkAdapter $created
        throw
    }
    $created
}

# Windows names the connection once and does not follow later changes. Only cosmetic, so a failure is just logged.
function Sync-ConnectionName([string]$id, [string]$label) {
    $nic = Find-Adapter $id
    if (-not $nic -or $nic.Name -eq "vEthernet ($label)") { return }
    Say "> Rename-NetAdapter '$($nic.Name)' -NewName 'vEthernet ($label)'"
    try { $nic | Rename-NetAdapter -NewName "vEthernet ($label)" } catch { Say "  $($_.Exception.Message)" }
}
