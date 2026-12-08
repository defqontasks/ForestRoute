$ErrorActionPreference = 'Stop'
# Optional helper dot-sourced by publish.ps1 / make-installer.ps1.
# Opts out of dotnet telemetry and falls back to a per-user .NET SDK install.
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
}
