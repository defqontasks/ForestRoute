Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
try {
    $appDirectory = $PSScriptRoot
    $executable = Join-Path $appDirectory 'ForestRoute.exe'
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw 'ForestRoute.exe is missing. Run this helper from the installed ForestRoute folder.'
    }
    # Walk only ordinary directories/files below this installation, never link targets.
    $directories = New-Object 'System.Collections.Generic.Stack[string]'
    $directories.Push($appDirectory)
    while ($directories.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $directories.Pop() -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            if ($item.PSIsContainer) { $directories.Push($item.FullName) }
            else { Unblock-File -LiteralPath $item.FullName }
        }
    }
    Start-Process -FilePath $executable -WorkingDirectory $appDirectory -WindowStyle Hidden
} catch {
    Write-Error "Unable to unblock and open ForestRoute: $($_.Exception.Message)" -ErrorAction Continue
    exit 1
}
