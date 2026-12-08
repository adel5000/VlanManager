$switches = @(Get-VMSwitch -SwitchType External)
$ids = @($switches | ForEach-Object { $_.Id })
$nics = @(Get-VMNetworkAdapter -ManagementOS | Where-Object { $ids -contains $_.SwitchId })
Write-Result @{
    trunks = [object[]]@($switches | ForEach-Object {
        @{
            switchId = "$($_.Id)"; name = $_.Name; allowManagementOS = [bool]$_.AllowManagementOS
            physicalAdapterIds = [object[]]@($_.NetAdapterInterfaceGuid | Where-Object { $_ } | ForEach-Object { "$_" })
        }
    })
    nics = [object[]]@($nics | ForEach-Object {
        $vlan = Get-VMNetworkAdapterVlan -VMNetworkAdapter $_
        $mode = "$($vlan.OperationMode)"
        @{
            adapterId = ([guid]$_.DeviceId).ToString(); label = $_.Name; switchId = "$($_.SwitchId)"; mode = $mode
            vlanId = $(if ($mode -eq 'Access') { [int]$vlan.AccessVlanId } else { $null })
            mac = "$($_.MacAddress)".ToUpperInvariant() -replace '(..)(?!$)', '$1:'; customMac = "$($_.MacAddressSpoofing)" -eq 'On'
        }
    })
}
