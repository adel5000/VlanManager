$nic = Resolve-Adapter $p.adapterId
Assert-Enabled $nic
$guid = [guid]$nic.InterfaceGuid
$driverVlan = @(Get-DriverVlan $nic)
foreach ($setting in $driverVlan) { Set-DriverVlan $nic $setting.RegistryKeyword '0' }
$all = @(Get-VMSwitch)
$sw = $all | Where-Object { @($_.NetAdapterInterfaceGuid) -contains $guid } | Select-Object -First 1
if ($sw) {
    Say "'$($nic.Name)' is already bound to the external switch '$($sw.Name)'."
    if (-not $sw.AllowManagementOS) {
        Say "> Set-VMSwitch '$($sw.Name)' -AllowManagementOS `$true"
        Set-VMSwitch -VMSwitch $sw -AllowManagementOS $true
    }
} else {
    $name = $p.switchName
    for ($n = 2; @($all | ForEach-Object { $_.Name }) -contains $name; $n++) { $name = "$($p.switchName) $n" }
    Say "> New-VMSwitch -Name '$name' -NetAdapterName '$($nic.Name)' -AllowManagementOS `$true"
    try {
        $sw = New-VMSwitch -Name $name -NetAdapterName $nic.Name -AllowManagementOS $true
    } catch {
        $reason = $_.Exception.Message
        foreach ($setting in $driverVlan) {
            try { Set-DriverVlan $nic $setting.RegistryKeyword "$($setting.RegistryValue)" } catch { Say "  $($_.Exception.Message)" }
        }
        throw $reason
    }
}
Write-Result @{ switchId = "$($sw.Id)" }
