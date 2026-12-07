param(
    [Parameter(Mandatory)][string]$AndroidSdk,
    [Parameter(Mandatory)][string]$JavaHome,
    [Parameter(Mandatory)][string]$HapticsSource,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$VersionName,
    [Parameter(Mandatory)][int]$VersionCode
)
$ErrorActionPreference = 'Stop'
$env:ANDROID_HOME = $AndroidSdk
$env:ANDROID_SDK_ROOT = $AndroidSdk
$env:JAVA_HOME = $JavaHome
foreach ($key in 'KEYSTORE_PATH','KEYSTORE_PASSWORD','KEY_ALIAS','KEY_PASSWORD') {
    if (-not [Environment]::GetEnvironmentVariable($key)) { throw "$key is required for release signing" }
}
Push-Location (Join-Path (Split-Path $PSScriptRoot) 'android')
try {
    & .\gradlew.bat ':app:assembleNonRootRelease' "-PaudioHapticsSdkDir=$HapticsSource" "-PcnaVersionName=$VersionName" "-PcnaVersionCode=$VersionCode" '--max-workers=2'
    if ($LASTEXITCODE -ne 0) { throw 'Android build failed' }
    $apk = @(Get-ChildItem 'app/build/outputs/apk/nonRoot/release' -File -Filter '*.apk')
    if ($apk.Count -ne 1) { throw 'Expected one release APK' }
    $null = New-Item -ItemType Directory -Path $Output -Force
    $file = Join-Path $Output "Moonlight-VPlus-$VersionName.apk"
    Copy-Item -LiteralPath $apk[0].FullName -Destination $file -Force
    & (Join-Path $AndroidSdk 'build-tools/36.0.0/apksigner.bat') verify --print-certs $file
    if ($LASTEXITCODE -ne 0) { throw 'APK signature verification failed' }
    Get-FileHash -LiteralPath $file -Algorithm SHA256
} finally {
    Pop-Location
}
