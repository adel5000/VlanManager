$nic = Resolve-Adapter $p.adapterId
if ($p.enabled) {
    Say "> Enable-NetAdapter '$($nic.Name)'"
    $nic | Enable-NetAdapter -Confirm:$false
} else {
    Say "> Disable-NetAdapter '$($nic.Name)'"
    $nic | Disable-NetAdapter -Confirm:$false
}
Write-Result @{}
