$rules = @(Get-NetFirewallRule -Name 'VlanManager.PortGuard.*' -ErrorAction SilentlyContinue)
Write-Result @{
    rules = [object[]]@($rules | ForEach-Object {
        $port = $_ | Get-NetFirewallPortFilter
        $interface = $_ | Get-NetFirewallInterfaceFilter
        $inbound = "$($_.Direction)" -eq 'Inbound'
        @{
            name = $_.Name; enabled = "$($_.Enabled)" -eq 'True'; inbound = $inbound; protocol = "$($port.Protocol)"
            ports = (@($(if ($inbound) { $port.LocalPort } else { $port.RemotePort })) -join ',')
            interfaceAlias = (@($interface.InterfaceAlias) -join ',')
        }
    })
    disabledProfiles = [object[]]@(Get-NetFirewallProfile -PolicyStore ActiveStore | Where-Object { "$($_.Enabled)" -ne 'True' } | ForEach-Object { $_.Name })
}
