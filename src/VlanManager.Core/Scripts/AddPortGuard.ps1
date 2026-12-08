$prefix = "VlanManager.PortGuard.$($p.key)"
$ports = @("$($p.ports)".Split(','))
try {
    foreach ($direction in @($p.directions)) {
        foreach ($protocol in @($p.protocols)) {
            $rule = @{
                Name = "$prefix.$protocol.$direction"; Group = 'VLAN Manager Port Guard'; Action = 'Block'; Enabled = 'True'; Profile = 'Any'
                DisplayName = "Port Guard: block $protocol $($p.ports) ($direction)"; Direction = $direction; Protocol = $protocol
            }
            # Inbound means "to this PC's port"; outbound means "to that port on another machine".
            if ($direction -eq 'Inbound') { $rule.LocalPort = $ports } else { $rule.RemotePort = $ports }
            if ($p.interfaceAlias) { $rule.InterfaceAlias = $p.interfaceAlias }
            Say "> New-NetFirewallRule -Direction $direction -Action Block -Protocol $protocol -Port $($p.ports) -InterfaceAlias $(if ($p.interfaceAlias) { $p.interfaceAlias } else { 'Any' })"
            $null = New-NetFirewallRule @rule
        }
    }
} catch {
    Get-NetFirewallRule -Name "$prefix.*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    throw
}
Write-Result @{}
