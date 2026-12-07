param(
    [Parameter(Mandatory)][string]$HostPackageDirectory,
    [Parameter(Mandatory)][string]$MoonlightArchive,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$')][string]$VersionName
)
$ErrorActionPreference = 'Stop'
$expected = '6F91D268B41ED5CA8066D9D7578DC403B8DB190991FF48F00B1700465F8F7EBF'
if ((Get-FileHash -LiteralPath $MoonlightArchive -Algorithm SHA256).Hash -ne $expected) {
    throw 'Expected the original Moonlight Qt 6.2.0 Windows x64 portable distribution.'
}
$folder = Join-Path $OutputDirectory "controller-$VersionName"
if (Test-Path $folder) { throw "Controller staging already exists: $folder" }
$null = New-Item -ItemType Directory -Path $folder
foreach ($name in 'easytier-core.exe','easytier-cli.exe','wintun.dll','WinDivert64.sys','Packet.dll','LICENSE','PrivateNetwork.psm1','version.txt') {
    Copy-Item -LiteralPath (Join-Path $HostPackageDirectory $name) -Destination $folder
}
Copy-Item -LiteralPath (Join-Path $HostPackageDirectory 'Private-Network.exe') -Destination (Join-Path $folder 'Private-Network-Controller.exe')
$moonlight = Join-Path $folder 'Moonlight'
Expand-Archive -LiteralPath $MoonlightArchive -DestinationPath $moonlight
if (-not (Test-Path -LiteralPath (Join-Path $moonlight 'Moonlight.exe'))) { throw 'Moonlight not found in the official archive.' }
$zip = Join-Path $OutputDirectory "Private-Network-Controller-x64-$VersionName.zip"
Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $zip
Get-FileHash -LiteralPath $zip -Algorithm SHA256
