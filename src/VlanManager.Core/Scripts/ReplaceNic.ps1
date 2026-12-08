# Gives an interface another MAC by putting a new adapter in its place. The old one goes only once the new one works.
$old = Get-HostNic $p.adapterId
$oldNic = Resolve-Adapter $p.adapterId
Assert-Enabled $oldNic
Assert-LabelFree $p.label $p.adapterId
$sw = Get-TrunkSwitch "$($old.SwitchId)"
# Port Guard rules for one interface follow its ID, which is about to change.
$rules = @(Get-NetFirewallRule -Name 'VlanManager.PortGuard.*' -ErrorAction SilentlyContinue |
    Where-Object { @(($_ | Get-NetFirewallInterfaceFilter).InterfaceAlias) -contains $oldNic.Name })
$errors = New-Object Collections.ArrayList

$vnic = New-HostNic $sw $p.label $p.vlanId $p.mac
$id = ([guid]$vnic.DeviceId).ToString()
try {
    for ($try = 0; $try -lt 60 -and -not (Find-Adapter $id); $try++) { Start-Sleep -Milliseconds 500 }
    if (-not (Find-Adapter $id)) { throw (Message 'AdapterNotShown') }
    Say "> Remove-VMNetworkAdapter '$($old.Name)' ($($p.adapterId))"
    try { Remove-VMNetworkAdapter -VMNetworkAdapter $old } catch {
        # An error after the old one is already gone must not take the new one with it.
        if (@(Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.DeviceId -eq $old.DeviceId }).Count) { throw }
        Say "  $($_.Exception.Message)"
    }
} catch {
    Say 'Keeping the existing adapter and removing the new one.'
    Remove-VMNetworkAdapter -VMNetworkAdapter $vnic
    throw
}

Sync-ConnectionName $id $p.label
foreach ($rule in $rules) {
    $alias = (Find-Adapter $id).Name
    Say "> Set-NetFirewallRule '$($rule.DisplayName)' -InterfaceAlias '$alias'"
    try { $rule | Set-NetFirewallRule -InterfaceAlias $alias } catch { $null = $errors.Add((Message 'GuardRuleLost' $rule.DisplayName $_.Exception.Message)) }
}
Write-Result @{ adapterId = $id; errors = [object[]]@($errors) }
