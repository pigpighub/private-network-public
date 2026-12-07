param(
    [Parameter(Mandatory)][string]$EasyTierDirectory,
    [Parameter(Mandatory)][string]$SunshineInstaller,
    [Parameter(Mandatory)][string]$SunshineCaptureBinary,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$')][string]$VersionName,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$VersionCode,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$inputs = @(
    @{ Path = $SunshineInstaller; Resource = 'PrivateNetwork.FoundationInstaller.exe';
       Hash = 'B7A5CA782B2154660501326BCC0721809182C7738908AB95863DE1FF58EF755E' },
    @{ Path = $SunshineCaptureBinary; Resource = 'PrivateNetwork.SunshineCapture.exe';
       Hash = 'F7F53B2E18830AE68E95A8CC682E35DBF6170BDA20B4443C3B57079C7872B4DE' }
)
foreach ($inputFile in $inputs) {
    if ((Get-FileHash -LiteralPath $inputFile.Path -Algorithm SHA256).Hash -ne $inputFile.Hash) {
        throw "Unexpected SHA-256 for $($inputFile.Resource)."
    }
}
$hostResources = $inputs | ForEach-Object { "/resource:$($_.Path),$($_.Resource)" }
$profile = Join-Path $PSScriptRoot 'SunshineDirectCapture.conf'
$files = @('Program.cs', 'MeshCore.cs', 'WindowsUpdate.cs', 'SunshineHost.cs', 'Controller.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$framework = Split-Path $compiler
$references = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
    'System.ServiceProcess.dll', 'System.Net.Http.dll', 'System.Web.Extensions.dll', 'System.Xml.dll', 'System.Management.dll',
    'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll') |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$folder = Join-Path $OutputDirectory "windows-$VersionName"
$null = New-Item -ItemType Directory -Path $folder -Force
$exe = Join-Path $folder 'Private-Network.exe'
$manifest = Join-Path $PSScriptRoot 'app.manifest'
& $compiler '/nologo' '/target:winexe' '/platform:x64' '/codepage:65001' "/out:$exe" "/win32manifest:$manifest" "/resource:$profile,PrivateNetwork.SunshineDirectCapture.conf" @hostResources @references @files
if ($LASTEXITCODE) { exit $LASTEXITCODE }
foreach ($name in 'easytier-core.exe','easytier-cli.exe','wintun.dll','WinDivert64.sys','Packet.dll','LICENSE') {
    Copy-Item -LiteralPath (Join-Path $EasyTierDirectory $name) -Destination (Join-Path $folder $name)
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'PrivateNetwork.psm1') -Destination $folder
$VersionCode | Set-Content -LiteralPath (Join-Path $folder 'version.txt') -Encoding ASCII
$zip = Join-Path $OutputDirectory "Private-Network-Windows-x64-$VersionName.zip"
Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $zip -Force
Get-FileHash -LiteralPath $zip -Algorithm SHA256
