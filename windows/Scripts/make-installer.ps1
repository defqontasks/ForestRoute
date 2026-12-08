[CmdletBinding()]
param([switch] $SkipArm64, [switch] $CopyToLive)

. (Join-Path $PSScriptRoot 'Packaging.Common.ps1')
. (Join-Path $PSScriptRoot 'Set-BuildEnvironment.ps1')
Stop-ForestRoute
Write-UnsignedNotice
$compiler = @((Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')) |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) { throw 'Inno Setup 6 compiler (ISCC.exe) not found.' }
$packageRoot = Join-Path $script:WorkspaceRoot 'dist'
New-Item -ItemType Directory -Force -Path $packageRoot | Out-Null
$installerScript = Join-Path $PSScriptRoot 'Installer\ForestRoute.iss'
$runtimes = @('win-x64')
$armManifest = Join-Path $script:PublishRoot 'win-arm64\publish-manifest.json'
if (-not $SkipArm64 -and (Test-Path -LiteralPath $armManifest)) { $runtimes += 'win-arm64' }
$built = @()
foreach ($runtime in $runtimes) {
    $payload = Join-Path $script:PublishRoot $runtime
    Assert-PublishManifest $payload $runtime
    $architecture = if ($runtime -eq 'win-x64') { 'x64' } else { 'arm64' }
    $baseName = "ForestRoute-Setup-$script:ReleaseVersion"
    if ($architecture -eq 'arm64') { $baseName += '-arm64' }
    $log = Join-Path $script:EvidenceRoot ("inno-$runtime-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
    $compilerArgs = @('/Qp', "/DAppVersion=$script:ReleaseVersion", "/DTargetArchitecture=$architecture",
        "/DPublishDir=$payload", "/DPackageDir=$packageRoot", "/DOutputName=$baseName",
        "/DAppIcon=$(Join-Path $script:SourceRoot 'brand\ForestRoute.ico')", $installerScript)
    & $compiler @compilerArgs 2>&1 | Tee-Object -FilePath $log | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Inno compilation failed ($LASTEXITCODE); see $log" }
    $installer = Get-Item -LiteralPath (Join-Path $packageRoot "$baseName.exe")
    if ((Get-AuthenticodeSignature -LiteralPath $installer.FullName).Status -ne 'NotSigned') {
        throw "Expected an unsigned installer: $($installer.FullName)"
    }
    $built += $installer
    Write-Host "Installer: $($installer.FullName) ($($installer.Length) bytes)"
}
$checksums = Join-Path $packageRoot "SHA256SUMS-$script:ReleaseVersion.txt"
$built | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash, $_.Name } |
    Set-Content -LiteralPath $checksums -Encoding ASCII

if ($CopyToLive) {
    $liveDestination = Join-Path $script:WorkspaceRoot "dist\live\$script:ReleaseVersion"
    if (Test-Path -LiteralPath $liveDestination) {
        throw "Live release already exists and was preserved: $liveDestination. Installer outputs are ready in $packageRoot."
    }
    $x64Payload = Join-Path $script:PublishRoot 'win-x64'
    New-Item -ItemType Directory -Path $liveDestination | Out-Null
    Get-ChildItem -LiteralPath $x64Payload -Force | Copy-Item -Destination $liveDestination -Recurse -Force
    Assert-PublishManifest $liveDestination 'win-x64'
    $liveInstallers = Join-Path $liveDestination 'Installer'
    New-Item -ItemType Directory -Path $liveInstallers | Out-Null
    foreach ($installer in $built) {
        $liveInstaller = Join-Path $liveInstallers $installer.Name
        Copy-Item -LiteralPath $installer.FullName -Destination $liveInstaller
        if ((Get-FileHash -LiteralPath $liveInstaller).Hash -ne (Get-FileHash -LiteralPath $installer.FullName).Hash) {
            throw "Live installer copy mismatch: $liveInstaller"
        }
    }
    Copy-Item -LiteralPath $checksums -Destination $liveInstallers
    Write-Host "Verified x64 live release: $liveDestination"
}
