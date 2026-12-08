# Changes that keep the adapter: its name, its VLAN, and marking its present MAC as custom.
$vnic = Get-HostNic $p.adapterId
if ($p.setLabel) { Assert-LabelFree $p.label $p.adapterId }
if ($p.setVlan) { Set-HostNicVlan $vnic $p.vlanId }
if ($p.markMac) { Enable-Spoofing $vnic }
if ($p.setLabel) {
    Say "> Rename-VMNetworkAdapter '$($vnic.Name)' -NewName '$($p.label)'"
    Rename-VMNetworkAdapter -VMNetworkAdapter $vnic -NewName $p.label
    Sync-ConnectionName $p.adapterId $p.label
}
if ($p.renewLease) {
    # The lease belongs to the VLAN it left. Restarting this one adapter makes it ask again.
    $nic = Resolve-Adapter $p.adapterId
    Say "> Restart-NetAdapter '$($nic.Name)'"
    $nic | Restart-NetAdapter -Confirm:$false
    Wait-Enabled $p.adapterId
}
Write-Result @{}
