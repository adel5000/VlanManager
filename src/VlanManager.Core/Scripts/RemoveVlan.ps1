$vnic = Get-HostNic $p.adapterId
if (@('Access', 'Untagged') -notcontains "$((Get-VMNetworkAdapterVlan -VMNetworkAdapter $vnic).OperationMode)") { throw (Message 'NotManaged' $vnic.Name) }
Say "> Remove-VMNetworkAdapter -ManagementOS '$($vnic.Name)'"
Remove-VMNetworkAdapter -VMNetworkAdapter $vnic
Write-Result @{}
