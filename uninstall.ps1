# Clean uninstaller for Snip2Drop (both AutoHotkey and Native editions)
[CmdletBinding()]
param(
    [switch]$KeepSettings
)

$ErrorActionPreference = 'Stop'

$InstallDir = Join-Path $env:LOCALAPPDATA 'Snip2Drop'
$StartupDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'

Write-Host 'Uninstalling Snip2Drop...' -ForegroundColor Cyan

Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
    Where-Object {
        ($_.Name -eq 'Snip2Drop.exe') -or
        ($_.Name -like 'AutoHotkey*' -and $_.CommandLine -like '*Snip2Drop.ahk*')
    } |
    ForEach-Object {
        Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
        Write-Host "  Stopped process PID $($_.ProcessId)"
    }

foreach ($item in @(
    (Join-Path $StartupDir 'Snip2Drop.ahk'),
    (Join-Path $StartupDir 'Snip2Drop.lnk')
)) {
    if (Test-Path $item) {
        Remove-Item $item -Force
        Write-Host "  Removed $item"
    }
}

try {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (Get-ItemProperty -Path $runKey -Name 'Snip2Drop' -ErrorAction SilentlyContinue) {
        Remove-ItemProperty -Path $runKey -Name 'Snip2Drop' -ErrorAction SilentlyContinue
        Write-Host '  Removed HKCU Run entry'
    }
} catch { }

try {
    $uninstKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Snip2Drop'
    if (Test-Path $uninstKey) {
        Remove-Item $uninstKey -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host '  Removed Windows Apps / Uninstall registry entry'
    }
} catch { }

if (Test-Path $InstallDir) {
    if ($KeepSettings) {
        Get-ChildItem $InstallDir -Force | Where-Object { $_.Name -ne 'Snip2Drop.ini' } | Remove-Item -Recurse -Force
        Write-Host "  Cleaned $InstallDir (kept Snip2Drop.ini)"
    } else {
        Remove-Item $InstallDir -Recurse -Force
        Write-Host "  Removed $InstallDir"
    }
}

Write-Host 'Snip2Drop uninstalled cleanly.' -ForegroundColor Green
