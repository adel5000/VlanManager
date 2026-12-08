# A new host adapter takes a few seconds to surface, then a little longer for TCP/IP to bind.
$deadline = (Get-Date).AddSeconds(30)
do {
    $nic = Find-Adapter $p.adapterId
    if ($nic -and (Get-NetIPInterface -InterfaceIndex $nic.InterfaceIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue)) { Write-Result @{}; return }
    Start-Sleep -Milliseconds 500
} while ((Get-Date) -lt $deadline)
throw (Message 'AdapterSlow' 30)
