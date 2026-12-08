[CmdletBinding()]
param([switch] $SkipArm64)

. (Join-Path $PSScriptRoot 'Packaging.Common.ps1')
. (Join-Path $PSScriptRoot 'Set-BuildEnvironment.ps1')
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCommand) { throw '.NET 10 SDK not found on PATH.' }
$dotnet = $dotnetCommand.Source
$sdkVersion = (& $dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $sdkVersion -notmatch '^10\.') { throw ".NET 10 SDK required; found $sdkVersion" }
Stop-ForestRoute
Write-UnsignedNotice
$project = Join-Path $script:SourceRoot 'src\ForestRoute\ForestRoute.csproj'
$runStamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$successful = @()
$runtimes = @('win-x64')
if (-not $SkipArm64) { $runtimes += 'win-arm64' }
foreach ($runtime in $runtimes) {
    $destination = Join-Path $script:PublishRoot $runtime
    $log = Join-Path $script:EvidenceRoot "publish-$runtime-$runStamp.log"
    try {
        # Only this exact version/RID output is cleared; never source or a live copy.
        $safeRoot = [IO.Path]::GetFullPath((Join-Path $script:SourceRoot 'publish')).TrimEnd('\') + '\'
        $resolvedDestination = [IO.Path]::GetFullPath($destination)
        if (-not $resolvedDestination.StartsWith($safeRoot, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Publish output is outside the allowed root: $resolvedDestination"
        }
        $ancestor = $resolvedDestination
        while ($ancestor -ne $script:SourceRoot) {
            if ((Test-Path -LiteralPath $ancestor) -and
                ((Get-Item -LiteralPath $ancestor).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Refusing linked publish directory: $ancestor"
            }
            $ancestor = Split-Path $ancestor -Parent
        }
        if (Test-Path -LiteralPath $resolvedDestination) { Remove-Item -LiteralPath $resolvedDestination -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $destination | Out-Null
        $platform = if ($runtime -eq 'win-x64') { 'x64' } else { 'ARM64' }
        $publishArgs = @('publish', $project, '--configuration', 'Release', '--runtime', $runtime,
            '--self-contained', 'true', '--output', $destination, '--source', 'https://api.nuget.org/v3/index.json',
            "-p:Platform=$platform", "-p:Version=$script:ReleaseVersion", '-p:PublishReadyToRun=true',
            '-p:WindowsAppSDKSelfContained=true', '-p:WindowsPackageType=None',
            '-p:PublishSingleFile=false', '-p:PublishTrimmed=false',
            '-p:WarningsAsErrors=NU1605')
        Write-Host "Publishing ForestRoute $script:ReleaseVersion for $runtime with .NET $sdkVersion..."
        & $dotnet @publishArgs 2>&1 | Tee-Object -FilePath $log | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE); see $log" }
        if (Select-String -LiteralPath $log -Pattern '\bNU1605\b' -Quiet) { throw "Package downgrade detected; see $log" }
        foreach ($file in @('Read Me First.txt', 'Fix & Open ForestRoute.cmd', 'Fix & Open ForestRoute.ps1')) {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Installer\$file") -Destination $destination
        }
        Copy-Item -LiteralPath (Join-Path $script:SourceRoot 'VERSION') -Destination $destination
        Assert-Payload $destination $runtime
        $files = @(Get-PayloadFiles $destination)
        [ordered]@{
            Version = $script:ReleaseVersion; Runtime = $runtime; Configuration = 'Release'
            SelfContained = $true; ReadyToRun = $true; Signed = $false
            DotnetSdk = $sdkVersion; PublishedUtc = [DateTime]::UtcNow.ToString('o'); Files = $files
        } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $destination 'publish-manifest.json') -Encoding UTF8
        $successful += $runtime
        Write-Host "Published: $destination ($($files.Count) files; $(($files | Measure-Object Bytes -Sum).Sum) bytes)"
    } catch {
        if ($runtime -eq 'win-x64') { throw }
        Write-Warning "Optional ARM64 publish was not accepted: $($_.Exception.Message)"
        # No valid manifest means make-installer.ps1 cannot package this partial payload.
        $failedManifest = Join-Path $destination 'publish-manifest.json'
        if (Test-Path -LiteralPath $failedManifest) { Remove-Item -LiteralPath $failedManifest -Force }
    }
}
Write-Host "Successful publish targets: $($successful -join ', ')"
