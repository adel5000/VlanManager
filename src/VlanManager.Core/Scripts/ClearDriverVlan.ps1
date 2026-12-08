$nic = Resolve-Adapter $p.adapterId
Assert-Enabled $nic
foreach ($setting in @(Get-DriverVlan $nic)) { Set-DriverVlan $nic $setting.RegistryKeyword '0' }
Write-Result @{}
