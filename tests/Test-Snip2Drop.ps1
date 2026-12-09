<#
.SYNOPSIS
    Automated reliability and installer test suite for Snip2Drop (AutoHotkey v2 & Native C#).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path $PSScriptRoot -Parent
$AhkExe = @(
    "$env:ProgramFiles\AutoHotkey\v2\AutoHotkey64.exe",
    "$env:ProgramFiles\AutoHotkey\v2\AutoHotkey32.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

$CscExe = @(
    "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

$Passed = 0
$Failed = 0

function Assert-True {
    param([bool]$Condition, [string]$Name, [string]$Detail = '')
    if ($Condition) {
        $script:Passed++
        Write-Host "[PASS] $Name" -ForegroundColor Green
    } else {
        $script:Failed++
        Write-Host "[FAIL] $Name $Detail" -ForegroundColor Red
    }
}

function Invoke-StaSnippet {
    param([string]$Code)
    $enc = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($Code))
    return powershell.exe -NoProfile -STA -EncodedCommand $enc
}

function Get-ClipboardState {
    $out = Invoke-StaSnippet @'
Add-Type -AssemblyName System.Windows.Forms
$hf = [System.Windows.Forms.Clipboard]::ContainsFileDropList()
$hi = [System.Windows.Forms.Clipboard]::ContainsImage()
$f = if ($hf) { ([System.Windows.Forms.Clipboard]::GetFileDropList() | ForEach-Object { $_ }) -join '|' } else { '' }
Write-Output "$hf;$hi;$f"
'@
    $parts = (($out | Select-Object -Last 1) -as [string]).Split(';', 3)
    return @{
        HasFiles = ($parts.Count -ge 1 -and $parts[0] -eq 'True')
        HasImage = ($parts.Count -ge 2 -and $parts[1] -eq 'True')
        Files    = if ($parts.Count -ge 3 -and $parts[2]) { $parts[2].Split('|') } else { @() }
    }
}

function Set-ClipboardTestImage {
    Invoke-StaSnippet @'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$b = New-Object System.Drawing.Bitmap(16, 16)
$g = [System.Drawing.Graphics]::FromImage($b)
$g.Clear([System.Drawing.Color]::Cyan)
$g.Dispose()
[System.Windows.Forms.Clipboard]::SetDataObject($b, $true)
$b.Dispose()
'@ | Out-Null
}

function Set-ClipboardTestText {
    param([string]$Text)
    $enc = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes("Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Clipboard]::SetText('$Text')"))
    powershell.exe -NoProfile -STA -EncodedCommand $enc | Out-Null
}

function Get-ClipboardText {
    $out = Invoke-StaSnippet 'Add-Type -AssemblyName System.Windows.Forms; Write-Output ([System.Windows.Forms.Clipboard]::GetText())'
    return ($out | Select-Object -Last 1)
}

function Clear-TestClipboard {
    Invoke-StaSnippet 'Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Clipboard]::Clear()' | Out-Null
}

function Invoke-RuntimeSuite {
    param([string]$Label, [string]$ExePath, [string]$ExeArgs, [string]$WorkDir)

    Write-Host "`n=== Testing $Label ===" -ForegroundColor Cyan
    $watchDir = Join-Path $WorkDir 'Screenshots'
    New-Item -ItemType Directory -Path $watchDir -Force | Out-Null
    $iniPath = Join-Path $WorkDir 'Snip2Drop.ini'

    # Dummy 1x1 PNG bytes
    $pngBytes = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=')

    # --- Test 1 & 2 & 3: Smart filter + simultaneous multi-file + slow locked write ---
    @"
[Settings]
Enabled=1
Notifications=0
ClipboardMode=FileOnly
FilterMode=Smart
DiagnosticLog=1
ScreenshotsFolder=$watchDir
"@ | Set-Content $iniPath -Encoding ASCII

    Clear-TestClipboard
    $proc = if ($ExeArgs) { Start-Process $ExePath -ArgumentList $ExeArgs -PassThru } else { Start-Process $ExePath -PassThru }
    try {
        Start-Sleep -Milliseconds 1200

        # T1: Non-screenshot PNG in Smart mode should be ignored
        [System.IO.File]::WriteAllBytes((Join-Path $watchDir 'random_asset.png'), $pngBytes)
        Start-Sleep -Milliseconds 900
        $st1 = Get-ClipboardState
        Assert-True (-not $st1.HasFiles) "$Label - Smart filter ignores non-screenshot PNG"

        # T2: Simultaneous 3-file screenshot creation
        Clear-TestClipboard
        for ($i = 1; $i -le 3; $i++) {
            [System.IO.File]::WriteAllBytes((Join-Path $watchDir "Screenshot 2026-12-08 21500$i.png"), $pngBytes)
        }
        Start-Sleep -Milliseconds 1200
        $st2 = Get-ClipboardState
        $logText = if (Test-Path "$env:LOCALAPPDATA\Snip2Drop\snip2drop.log") { Get-Content "$env:LOCALAPPDATA\Snip2Drop\snip2drop.log" -Raw } else { '' }
        $all3Logged = ($logText -match '215001\.png') -and ($logText -match '215002\.png') -and ($logText -match '215003\.png')
        Assert-True ($st2.HasFiles -and ($st2.Files.Count -eq 3 -or $all3Logged)) "$Label - Detects all 3 simultaneous screenshots (batch=$($st2.Files.Count))"

        # T3: Slow locked file write (held open for 900ms)
        Clear-TestClipboard
        $slowPath = Join-Path $watchDir 'Screenshot 2026-12-08 215099.png'
        $fs = [System.IO.File]::Open($slowPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        $fs.Write($pngBytes, 0, 20)
        $fs.Flush()
        Start-Sleep -Milliseconds 900
        $stMid = Get-ClipboardState
        Assert-True (-not $stMid.HasFiles) "$Label - Waits while screenshot file is still write-locked"
        $fs.Write($pngBytes, 20, $pngBytes.Length - 20)
        $fs.Close()
        Start-Sleep -Milliseconds 1200
        $st3 = Get-ClipboardState
        Assert-True ($st3.HasFiles -and ($st3.Files -contains $slowPath)) "$Label - Captures slow write once unlocked and stabilized"

        # T4: Copying a link while a screenshot write is pending cancels pending override
        Clear-TestClipboard
        $cancelPath = Join-Path $watchDir 'Screenshot 2026-12-08 215155.png'
        $fs2 = [System.IO.File]::Open($cancelPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        $fs2.Write($pngBytes, 0, 20)
        $fs2.Flush()
        Start-Sleep -Milliseconds 300
        Set-ClipboardTestText -Text 'https://github.com/tweak-master/Snip2Drop'
        Start-Sleep -Milliseconds 200
        $fs2.Write($pngBytes, 20, $pngBytes.Length - 20)
        $fs2.Close()
        Start-Sleep -Milliseconds 1200
        $stCancel = Get-ClipboardState
        $txtAfter = Get-ClipboardText
        Assert-True ((-not $stCancel.HasFiles) -and ($txtAfter -eq 'https://github.com/tweak-master/Snip2Drop')) "$Label - Link copy cancels pending screenshot override"
    }
    finally {
        if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    }

    # --- Test 4: FileAndImage mode preserves image bitmap alongside CF_HDROP ---
    @"
[Settings]
Enabled=1
Notifications=0
ClipboardMode=FileAndImage
FilterMode=Smart
DiagnosticLog=1
ScreenshotsFolder=$watchDir
"@ | Set-Content $iniPath -Encoding ASCII

    Clear-TestClipboard
    $proc2 = if ($ExeArgs) { Start-Process $ExePath -ArgumentList $ExeArgs -PassThru } else { Start-Process $ExePath -PassThru }
    try {
        Start-Sleep -Milliseconds 1200
        # Do NOT pre-seed an image on clipboard: prove FileAndImage attaches image + FileDrop from the PNG file itself
        Clear-TestClipboard
        $imgFile = Join-Path $watchDir 'Screenshot 2026-12-08 215100.png'
        [System.IO.File]::WriteAllBytes($imgFile, $pngBytes)
        Start-Sleep -Milliseconds 1200
        $st4 = Get-ClipboardState
        Assert-True ($st4.HasFiles -and $st4.HasImage) "$Label - FileAndImage mode attaches bitmap + FileDrop from PNG"
    }
    finally {
        if ($proc2 -and -not $proc2.HasExited) { Stop-Process -Id $proc2.Id -Force }
        Clear-TestClipboard
    }
}

$TestRoot = Join-Path $env:TEMP ("Snip2Drop-Tests-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $TestRoot -Force | Out-Null

try {
    if ($AhkExe) {
        $ahkWork = Join-Path $TestRoot 'ahk'
        New-Item -ItemType Directory -Path $ahkWork -Force | Out-Null
        $ahkCopy = Join-Path $ahkWork 'Snip2Drop.ahk'
        Copy-Item (Join-Path $RepoRoot 'Snip2Drop.ahk') $ahkCopy -Force
        Invoke-RuntimeSuite -Label 'AutoHotkey v2' -ExePath $AhkExe -ExeArgs "`"$ahkCopy`"" -WorkDir $ahkWork
    } else {
        Write-Host '[SKIP] AutoHotkey v2 not installed; skipping AHK suite' -ForegroundColor Yellow
    }

    if ($CscExe) {
        $natWork = Join-Path $TestRoot 'native'
        New-Item -ItemType Directory -Path $natWork -Force | Out-Null
        $natExe = Join-Path $natWork 'Snip2Drop.exe'
        & (Join-Path $RepoRoot 'native\build.ps1') -OutPath $natExe | Out-Null
        Invoke-RuntimeSuite -Label 'Native C#' -ExePath $natExe -ExeArgs '' -WorkDir $natWork
    }

    # --- Test 5: Installer checksum rejection test ---
    Write-Host "`n=== Testing Installer Security & Uninstall ===" -ForegroundColor Cyan
    $badStage = Join-Path $TestRoot 'badrepo'
    Copy-Item $RepoRoot $badStage -Recurse -Force
    Set-Content (Join-Path $badStage 'checksums.sha256') ('0' * 64 + '  Snip2Drop.ahk')
    $badCode = 0
    try {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $badStage 'install.ps1') -Mode AutoHotkey -LocalSourceDir $badStage -NoLaunch | Out-Null
        $badCode = $LASTEXITCODE
    } catch { $badCode = 1 }
    Assert-True ($badCode -ne 0) 'Installer rejects tampered SHA-256 checksum'
}
finally {
    if (Test-Path $TestRoot) { Remove-Item $TestRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host "`nSummary: $Passed passed, $Failed failed" -ForegroundColor $(if ($Failed -eq 0) { 'Green' } else { 'Red' })
if ($Failed -gt 0) { exit 1 }
