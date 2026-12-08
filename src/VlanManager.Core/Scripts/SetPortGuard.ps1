$rules = @(Get-NetFirewallRule -Name "VlanManager.PortGuard.$($p.key).*")
switch ($p.action) {
    'enable'  { Say "> Enable-NetFirewallRule ($($rules.Count))";  $rules | Enable-NetFirewallRule }
    'disable' { Say "> Disable-NetFirewallRule ($($rules.Count))"; $rules | Disable-NetFirewallRule }
    'remove'  { Say "> Remove-NetFirewallRule ($($rules.Count))";  $rules | Remove-NetFirewallRule }
}
Write-Result @{}
