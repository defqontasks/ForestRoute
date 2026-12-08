Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:SourceRoot = Split-Path $PSScriptRoot -Parent
$script:WorkspaceRoot = $script:SourceRoot
$script:ReleaseVersion = [IO.File]::ReadAllText((Join-Path $script:SourceRoot 'VERSION')).Trim()
if ($script:ReleaseVersion -notmatch '^\d+\.\d+(\.\d+)?(\.\d+)?$') {
    throw 'VERSION must contain a numeric release version, for example 1.0.'
}
$script:PublishRoot = Join-Path $script:SourceRoot "publish\$script:ReleaseVersion"
$script:EvidenceRoot = Join-Path $script:WorkspaceRoot "dist\evidence\Release-$script:ReleaseVersion"
New-Item -ItemType Directory -Force -Path $script:EvidenceRoot | Out-Null

function Stop-ForestRoute {
    foreach ($appProcess in @(Get-Process -Name ForestRoute -ErrorAction SilentlyContinue)) {
        Write-Host "Closing ForestRoute (PID $($appProcess.Id)) before packaging."
        if ($appProcess.CloseMainWindow()) { $null = $appProcess.WaitForExit(10000) }
        if (-not $appProcess.HasExited) {
            Stop-Process -Id $appProcess.Id -Force -ErrorAction Stop
            $appProcess.WaitForExit()
        }
    }
}

function Write-UnsignedNotice {
    # Reserved names only: this release deliberately implements no signing.
    $signingNames = @('SIGN_THUMBPRINT', 'ARTIFACT_SIGNING_ENDPOINT',
        'ARTIFACT_SIGNING_ACCOUNT_NAME', 'ARTIFACT_SIGNING_CERTIFICATE_PROFILE_NAME')
    foreach ($name in $signingNames) {
        if ([Environment]::GetEnvironmentVariable($name)) {
            Write-Warning "$name is set but ignored: signing is not implemented."
        }
    }
    Write-Host 'Unsigned build. No signing service, certificate, or signing command is used.'
}

function Get-PeMachine([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = New-Object IO.BinaryReader($stream)
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw "Not a PE file: $Path" }
        $stream.Position = 0x3C
        $offset = $reader.ReadInt32()
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE signature: $Path" }
        return $reader.ReadUInt16()
    } finally { $reader.Dispose() }
}

function Assert-Payload([string] $Directory, [string] $Runtime) {
    $expectedMachine = if ($Runtime -eq 'win-x64') { 0x8664 } else { 0xAA64 }
    foreach ($file in @('ForestRoute.exe', 'coreclr.dll', 'Microsoft.UI.Xaml.dll')) {
        $path = Join-Path $Directory $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing payload: $path" }
        if ((Get-PeMachine $path) -ne $expectedMachine) { throw "Wrong architecture: $path ($Runtime expected)" }
    }
    foreach ($file in @('ForestRoute.dll', 'ForestRoute.Core.dll', 'ForestRoute.runtimeconfig.json',
        'ForestRoute.pri', 'App.xbf', 'MainWindow.xbf', 'Themes\ForestRouteTheme.xbf',
        'brand\ForestRoute.ico', 'Read Me First.txt', 'Fix & Open ForestRoute.cmd',
        'Fix & Open ForestRoute.ps1', 'VERSION', 'LibreHardwareMonitorLib.dll', 'THIRD-PARTY-NOTICES.txt',
        'third-party-licenses\MPL-2.0.txt', 'third-party-licenses\PawnIO.Modules-LGPL-2.1.txt',
        'third-party-sources\PawnIO.Modules-0.2.2.zip')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $file) -PathType Leaf)) {
            throw "Missing payload file: $file"
        }
    }
    if ((Get-PeMachine (Join-Path $Directory 'LibreHardwareMonitorLib.dll')) -ne $expectedMachine) {
        throw "LibreHardwareMonitor runtime architecture does not match $Runtime."
    }
    $forbiddenDrivers = @(Get-ChildItem -LiteralPath $Directory -Recurse -File |
        Where-Object { $_.Extension -eq '.sys' -or $_.Name -match 'WinRing0' })
    if ($forbiddenDrivers.Count -ne 0) { throw 'Published payload contains a forbidden kernel driver or WinRing0 file.' }
    $xamlRoot = Join-Path $script:SourceRoot 'src\ForestRoute'
    foreach ($xaml in @(Get-ChildItem -LiteralPath $xamlRoot -Recurse -File -Filter '*.xaml' |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })) {
        $relativeXbf = [IO.Path]::ChangeExtension($xaml.FullName.Substring($xamlRoot.Length + 1), '.xbf')
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $relativeXbf))) {
            throw "Compiled XAML missing from payload: $relativeXbf"
        }
    }
    if ([IO.File]::ReadAllText((Join-Path $Directory 'VERSION')).Trim() -ne $script:ReleaseVersion) {
        throw "Payload VERSION does not match $script:ReleaseVersion."
    }
    $actualVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Directory 'ForestRoute.exe')).ProductVersion
    if ($actualVersion -ne $script:ReleaseVersion) { throw "Executable version mismatch: $actualVersion" }
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $Directory 'ForestRoute.runtimeconfig.json') -Raw | ConvertFrom-Json
    if ($runtimeConfig.runtimeOptions.PSObject.Properties.Name -contains 'framework') {
        throw 'Payload unexpectedly requires an installed .NET framework.'
    }
}

function Get-PayloadFiles([string] $Directory) {
    $prefix = [IO.Path]::GetFullPath($Directory).TrimEnd('\') + '\'
    @(Get-ChildItem -LiteralPath $Directory -Recurse -File | Where-Object Name -ne 'publish-manifest.json' |
        Sort-Object FullName | ForEach-Object {
            [pscustomobject]@{
                Path = $_.FullName.Substring($prefix.Length)
                Bytes = $_.Length
                SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            }
        })
}

function Assert-PublishManifest([string] $Directory, [string] $Runtime) {
    Assert-Payload $Directory $Runtime
    $manifest = Get-Content -LiteralPath (Join-Path $Directory 'publish-manifest.json') -Raw | ConvertFrom-Json
    if ($manifest.Version -ne $script:ReleaseVersion -or $manifest.Runtime -ne $Runtime -or
        -not $manifest.SelfContained -or -not $manifest.ReadyToRun -or $manifest.Configuration -ne 'Release') {
        throw "Invalid publish manifest: $Directory"
    }
    $actualFiles = @(Get-PayloadFiles $Directory)
    if ($actualFiles.Count -ne @($manifest.Files).Count) { throw "Payload file count changed: $Directory" }
    $expected = @{}
    foreach ($file in $manifest.Files) { $expected[$file.Path] = $file }
    foreach ($file in $actualFiles) {
        if (-not $expected.ContainsKey($file.Path) -or $expected[$file.Path].SHA256 -ne $file.SHA256) {
            throw "Payload hash mismatch: $($file.Path)"
        }
    }
}
