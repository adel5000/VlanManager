$sw = Get-TrunkSwitch $p.switchId
$users = @(Get-VM | Get-VMNetworkAdapter | Where-Object { $_.SwitchId -eq $sw.Id } | ForEach-Object { $_.VMName } | Select-Object -Unique)
if ($users.Count) { throw (Message 'TrunkInUse' ($users -join ', ')) }
Say "> Remove-VMSwitch '$($sw.Name)' -Force"
Remove-VMSwitch -VMSwitch $sw -Force
Write-Result @{}
