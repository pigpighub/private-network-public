$script:NetworkCli = Join-Path $PSScriptRoot 'easytier-cli.exe'

function Get-PrivateNetworkPeer {
    param([switch]$Test)
    $port = if ($Test) { 18649 } else { 18648 }
    $result = & $script:NetworkCli -p "127.0.0.1:$port" -n private-network -o json peer list
    if ($LASTEXITCODE) { throw 'The Private Network service is unavailable.' }
    $result -join "`n" | ConvertFrom-Json
}

function Open-PrivateNetworkForward {
    param(
        [Parameter(Mandatory)][ValidateSet('tcp','udp')][string]$Protocol,
        [Parameter(Mandatory)][ValidateRange(1,65535)][int]$LocalPort,
        [Parameter(Mandatory)][System.Net.IPAddress]$PeerAddress,
        [Parameter(Mandatory)][ValidateRange(1,65535)][int]$PeerPort,
        [switch]$Test
    )
    if ($PeerAddress.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) {
        throw 'This interface currently accepts an IPv4 peer address.'
    }
    $peer = Get-PrivateNetworkPeer -Test:$Test | Where-Object ipv4 -EQ $PeerAddress.IPAddressToString
    if (-not $peer -or $peer.cost -eq 'Local') { throw 'The destination is not an online peer in this network.' }
    $port = if ($Test) { 18649 } else { 18648 }
    & $script:NetworkCli -p "127.0.0.1:$port" -n private-network port-forward add $Protocol "127.0.0.1:$LocalPort" "${PeerAddress}:$PeerPort" | Out-Null
    if ($LASTEXITCODE) { throw 'The network could not open the requested forward.' }
    [pscustomobject]@{ Protocol = $Protocol; Address = '127.0.0.1'; Port = $LocalPort }
}

function Close-PrivateNetworkForward {
    param(
        [Parameter(Mandatory)][ValidateSet('tcp','udp')][string]$Protocol,
        [Parameter(Mandatory)][ValidateRange(1,65535)][int]$LocalPort,
        [Parameter(Mandatory)][System.Net.IPAddress]$PeerAddress,
        [Parameter(Mandatory)][ValidateRange(1,65535)][int]$PeerPort,
        [switch]$Test
    )
    $port = if ($Test) { 18649 } else { 18648 }
    & $script:NetworkCli -p "127.0.0.1:$port" -n private-network port-forward remove $Protocol "127.0.0.1:$LocalPort" "${PeerAddress}:$PeerPort" | Out-Null
    if ($LASTEXITCODE) { throw 'The network could not close the requested forward.' }
}

Export-ModuleMember -Function Get-PrivateNetworkPeer,Open-PrivateNetworkForward,Close-PrivateNetworkForward
