$sw = Get-TrunkSwitch $p.switchId
Assert-LabelFree $p.label
$vnic = New-HostNic $sw $p.label $p.vlanId $p.mac
Write-Result @{ adapterId = ([guid]$vnic.DeviceId).ToString() }
