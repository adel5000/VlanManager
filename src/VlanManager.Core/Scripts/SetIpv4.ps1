# Applies one Ipv4Change. Additions run first; if any addition fails nothing is removed.
$nic = Resolve-Adapter $p.adapterId
Assert-Enabled $nic
$if = [int]$nic.InterfaceIndex
$errors = New-Object Collections.ArrayList
$adds = @($p.addAddresses)
# TCP/IP binds a moment after an adapter is enabled.
for ($try = 0; $try -lt 20; $try++) {
    $ipInterface = Get-NetIPInterface -InterfaceIndex $if -AddressFamily IPv4 -ErrorAction SilentlyContinue
    if ($ipInterface) { break }
    Start-Sleep -Milliseconds 500
}
if (-not $ipInterface) { throw (Message 'Ipv4Inactive' $nic.Name) }
$wasDhcp = "$($ipInterface.Dhcp)" -eq 'Enabled'

# Some of the Net* cmdlets refuse to work on an unplugged port, where netsh still succeeds.
function Invoke-Step([string]$stepText, [scriptblock]$stepAction, [scriptblock]$stepFallback) {
    Say "> $stepText"
    try { $null = & $stepAction; return $true } catch { $stepError = $_.Exception.Message.Trim() }
    if ($stepFallback) {
        Say "  $stepError"
        try { $null = & $stepFallback; return $true } catch { Say "  $($_.Exception.Message)" }
    }
    $null = $errors.Add((Message 'StepError' $stepText $stepError))
    return $false
}

function Get-DefaultRoutes([string]$store) {
    Get-NetRoute -InterfaceIndex $if -DestinationPrefix '0.0.0.0/0' -PolicyStore $store -ErrorAction SilentlyContinue
}

function Set-Dns {
    if ($null -eq $p.dns) { return }
    $servers = @($p.dns)
    if ($servers.Count) {
        $null = Invoke-Step "Set-DnsClientServerAddress -InterfaceIndex $if -ServerAddresses $($servers -join ', ')" {
            Set-DnsClientServerAddress -InterfaceIndex $if -ServerAddresses $servers
        }
    } else {
        $null = Invoke-Step "Set-DnsClientServerAddress -InterfaceIndex $if -ResetServerAddresses" {
            Set-DnsClientServerAddress -InterfaceIndex $if -ResetServerAddresses
        }
    }
}

if ($p.useDhcp) {
    if (-not $wasDhcp) { Invoke-Netsh @('interface', 'ipv4', 'set', 'address', "name=$if", 'source=dhcp') }
    # Leftover manual gateways would override the one DHCP hands out.
    foreach ($route in @(Get-DefaultRoutes 'PersistentStore')) {
        Say "> Remove-NetRoute -InterfaceIndex $if 0.0.0.0/0 via $($route.NextHop)"
        Remove-NetRoute -InterfaceIndex $if -DestinationPrefix '0.0.0.0/0' -NextHop $route.NextHop -Confirm:$false -ErrorAction SilentlyContinue
    }
    Set-Dns
    Write-Result @{ errors = [object[]]@($errors) }
    return
}

$switchedFromDhcp = $wasDhcp -and ($adds.Count -gt 0 -or $p.disableDhcp)
if ($switchedFromDhcp) {
    Say "> Set-NetIPInterface -InterfaceIndex $if -AddressFamily IPv4 -Dhcp Disabled"
    try { Set-NetIPInterface -InterfaceIndex $if -AddressFamily IPv4 -Dhcp Disabled } catch { Say "  $($_.Exception.Message)" }
    # Drop the lease explicitly: its address or gateway can linger and collide with the new ones.
    Get-NetIPAddress -InterfaceIndex $if -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { "$($_.PrefixOrigin)" -eq 'Dhcp' } |
        ForEach-Object { Remove-NetIPAddress -InterfaceIndex $if -IPAddress $_.IPAddress -Confirm:$false -ErrorAction SilentlyContinue }
    Get-DefaultRoutes 'ActiveStore' |
        ForEach-Object { Remove-NetRoute -InterfaceIndex $if -DestinationPrefix '0.0.0.0/0' -NextHop $_.NextHop -Confirm:$false -ErrorAction SilentlyContinue }
}

$added = 0
foreach ($a in $adds) {
    $ok = Invoke-Step "New-NetIPAddress -InterfaceIndex $if -IPAddress $($a.address) -PrefixLength $($a.prefixLength)" {
        New-NetIPAddress -InterfaceIndex $if -AddressFamily IPv4 -IPAddress $a.address -PrefixLength $a.prefixLength
    } {
        if ($switchedFromDhcp -and $added -eq 0) {
            Invoke-Netsh @('interface', 'ipv4', 'set', 'address', "name=$if", 'source=static', "address=$($a.address)", "mask=$($a.mask)", 'gateway=none')
        } else {
            Invoke-Netsh @('interface', 'ipv4', 'add', 'address', "name=$if", "address=$($a.address)", "mask=$($a.mask)")
        }
    }
    if ($ok) { $added++ }
}

if ($adds.Count -gt 0 -and $added -eq 0 -and $switchedFromDhcp) {
    Say 'No address could be added, so DHCP is being turned back on.'
    try { Invoke-Netsh @('interface', 'ipv4', 'set', 'address', "name=$if", 'source=dhcp') } catch { $null = $errors.Add((Message 'DhcpNotRestored' $_.Exception.Message)) }
}

if ($added -lt $adds.Count) {
    if (@($p.removeAddresses).Count + @($p.removeGateways).Count -gt 0) { Say 'Existing addresses and gateways were kept because an addition failed.' }
} else {
    foreach ($a in @($p.resizeAddresses)) {
        $null = Invoke-Step "Set-NetIPAddress -InterfaceIndex $if -IPAddress $($a.address) -PrefixLength $($a.prefixLength)" {
            Set-NetIPAddress -InterfaceIndex $if -IPAddress $a.address -PrefixLength $a.prefixLength
        }
    }
    foreach ($gw in @($p.removeGateways)) {
        $null = Invoke-Step "Remove-NetRoute -InterfaceIndex $if 0.0.0.0/0 via $gw" {
            Remove-NetRoute -InterfaceIndex $if -DestinationPrefix '0.0.0.0/0' -NextHop $gw -Confirm:$false
        } { Invoke-Netsh @('interface', 'ipv4', 'delete', 'address', "name=$if", "gateway=$gw") }
    }
    foreach ($ip in @($p.removeAddresses)) {
        $null = Invoke-Step "Remove-NetIPAddress -InterfaceIndex $if -IPAddress $ip" {
            Remove-NetIPAddress -InterfaceIndex $if -IPAddress $ip -Confirm:$false
        } { Invoke-Netsh @('interface', 'ipv4', 'delete', 'address', "name=$if", "address=$ip") }
    }
}

if ($added -gt 0 -or $adds.Count -eq 0) {
    foreach ($gw in @($p.addGateways)) {
        $null = Invoke-Step "New-NetRoute -InterfaceIndex $if 0.0.0.0/0 via $gw" {
            New-NetRoute -InterfaceIndex $if -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -NextHop $gw
        } { Invoke-Netsh @('interface', 'ipv4', 'add', 'address', "name=$if", "gateway=$gw", 'gwmetric=256') }
    }
}
# After a failure the old setup may still be in place, and with it goes the old DNS.
if ($errors.Count -eq 0) { Set-Dns }
Write-Result @{ errors = [object[]]@($errors) }
