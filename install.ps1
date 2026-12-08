<#
.SYNOPSIS
    Safe, checksum-verified installer for Snip2Drop (AutoHotkey v2 or Native Windows C#).
.DESCRIPTION
    Inspect this script before running. Downloads into a temporary staging folder,
    verifies SHA-256 checksums against checksums.sha256, checks AutoHotkey v2.x version
    (or compiles Snip2Drop.cs with Windows' built-in csc.exe), and installs atomically.
#>
[CmdletBinding()]
param(
    [ValidateSet('Auto', 'AutoHotkey', 'Native')]
    [string]$Mode = 'Auto',

    [string]$Branch = 'main',

    [string]$LocalSourceDir = '',

    [switch]$SkipChecksum,

    [switch]$Uninstall,

    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

$RepoBaseUrl = "https://raw.githubusercontent.com/tweak-master/Snip2Drop/$Branch"
$InstallDir  = Join-Path $env:LOCALAPPDATA 'Snip2Drop'
$StartupDir  = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
$StagingDir  = Join-Path $env:TEMP ("Snip2Drop-Staging-" + [guid]::NewGuid().ToString('N'))

function Invoke-Uninstall {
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

    foreach ($path in @(
        (Join-Path $StartupDir 'Snip2Drop.ahk'),
        (Join-Path $StartupDir 'Snip2Drop.lnk')
    )) {
        if (Test-Path $path) {
            Remove-Item $path -Force
            Write-Host "  Removed $path"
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
        Remove-Item $InstallDir -Recurse -Force
        Write-Host "  Removed $InstallDir"
    }

    Write-Host 'Snip2Drop uninstalled cleanly.' -ForegroundColor Green
}

if ($Uninstall) {
    Invoke-Uninstall
    return
}

function Find-AutoHotkeyV2 {
    $candidates = @(
        "$env:ProgramFiles\AutoHotkey\v2\AutoHotkey64.exe",
        "$env:ProgramFiles\AutoHotkey\v2\AutoHotkey32.exe",
        "$env:ProgramFiles\AutoHotkey\v2\AutoHotkey.exe",
        "$env:LocalAppData\Programs\AutoHotkey\v2\AutoHotkey64.exe",
        "$env:LocalAppData\Programs\AutoHotkey\v2\AutoHotkey.exe"
    )
    foreach ($exe in $candidates) {
        if (-not (Test-Path $exe)) { continue }
        $rawVer = (Get-Item $exe).VersionInfo.ProductVersion
        if ($rawVer -match '^(\d+\.\d+\.\d+)') {
            $ver = [version]$Matches[1]
            if ($ver.Major -eq 2) {
                return @{ Path = $exe; Version = $ver.ToString() }
            }
        }
    }
    return $null
}

function Find-CscCompiler {
    foreach ($p in @(
        "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
        "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
    )) {
        if (Test-Path $p) { return $p }
    }
    return $null
}

function Get-SourceFile {
    param([string]$RelPath, [string]$DestPath)
    $parent = Split-Path $DestPath -Parent
    if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }

    if ($LocalSourceDir) {
        $src = Join-Path $LocalSourceDir $RelPath
        if (-not (Test-Path $src)) { throw "Missing local source file: $src" }
        Copy-Item $src $DestPath -Force
    } else {
        $url = "$RepoBaseUrl/$($RelPath -replace '\\', '/')"
        Invoke-WebRequest -Uri $url -OutFile $DestPath -UseBasicParsing
    }
    if (-not (Test-Path $DestPath) -or (Get-Item $DestPath).Length -eq 0) {
        throw "Downloaded file is empty or missing: $RelPath"
    }
}

function Assert-Checksum {
    param([string]$FilePath, [string]$RelPath, [hashtable]$ExpectedMap)
    if ($SkipChecksum) { return }
    $norm = $RelPath -replace '\\', '/'
    if (-not $ExpectedMap.ContainsKey($norm)) {
        throw "No SHA-256 checksum entry found for '$norm' in checksums.sha256."
    }
    $actual = (Get-FileHash -Path $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected = $ExpectedMap[$norm].ToLowerInvariant()
    if ($actual -ne $expected) {
        throw "SHA-256 mismatch for $norm! Expected $expected, got $actual."
    }
    Write-Host "  Verified SHA-256: $norm" -ForegroundColor DarkGray
}

try {
    New-Item -ItemType Directory -Path $StagingDir -Force | Out-Null

    $ahkInfo = Find-AutoHotkeyV2
    $cscExe  = Find-CscCompiler

    if ($Mode -eq 'Auto') {
        if ($ahkInfo) { $Mode = 'AutoHotkey' }
        elseif ($cscExe) { $Mode = 'Native' }
        else { throw 'Neither AutoHotkey v2.x nor Windows .NET csc.exe was found.' }
    } elseif ($Mode -eq 'AutoHotkey' -and -not $ahkInfo) {
        throw 'AutoHotkey v2.0+ is required for -Mode AutoHotkey. Install from https://www.autohotkey.com/v2/ or use -Mode Native.'
    } elseif ($Mode -eq 'Native' -and -not $cscExe) {
        throw 'Built-in Windows C# compiler (csc.exe) was not found.'
    }

    $checksumMap = @{}
    if (-not $SkipChecksum) {
        $csumFile = Join-Path $StagingDir 'checksums.sha256'
        Get-SourceFile -RelPath 'checksums.sha256' -DestPath $csumFile
        foreach ($line in (Get-Content $csumFile)) {
            if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') {
                $checksumMap[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant()
            }
        }
        if ($checksumMap.Count -eq 0) {
            throw 'checksums.sha256 is empty or malformed.'
        }
    }

    Write-Host "Installing Snip2Drop ($Mode mode)..." -ForegroundColor Cyan

    # Stop any running instance cleanly before replacing files
    Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object {
            ($_.Name -eq 'Snip2Drop.exe') -or
            ($_.Name -like 'AutoHotkey*' -and $_.CommandLine -like '*Snip2Drop.ahk*')
        } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

    if ($Mode -eq 'AutoHotkey') {
        Write-Host "  Found AutoHotkey v$($ahkInfo.Version)" -ForegroundColor DarkGray
        $stagedAhk = Join-Path $StagingDir 'Snip2Drop.ahk'
        Get-SourceFile -RelPath 'Snip2Drop.ahk' -DestPath $stagedAhk
        Assert-Checksum -FilePath $stagedAhk -RelPath 'Snip2Drop.ahk' -ExpectedMap $checksumMap

        $val = Start-Process $ahkInfo.Path -ArgumentList '/ErrorStdOut', '/validate', "`"$stagedAhk`"" -Wait -PassThru
        if ($val.ExitCode -ne 0) {
            throw "Snip2Drop.ahk syntax validation failed (exit $($val.ExitCode))."
        }

        if (-not (Test-Path $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null }
        if (-not (Test-Path $StartupDir)) { New-Item -ItemType Directory -Path $StartupDir -Force | Out-Null }

        $destAhk = Join-Path $InstallDir 'Snip2Drop.ahk'
        Copy-Item $stagedAhk $destAhk -Force

        # Place shortcut in Startup while keeping Snip2Drop.ahk + Snip2Drop.ini cleanly inside LocalAppData\Snip2Drop
        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut((Join-Path $StartupDir 'Snip2Drop.lnk'))
        $lnk.TargetPath = $ahkInfo.Path
        $lnk.Arguments = "`"$destAhk`""
        $lnk.WorkingDirectory = $InstallDir
        $lnk.Description = 'Snip2Drop Screenshot Helper'
        $lnk.Save()

        if (-not $NoLaunch) {
            Start-Process -FilePath $ahkInfo.Path -ArgumentList "`"$destAhk`""
        }
        Write-Host "Snip2Drop (AutoHotkey v$($ahkInfo.Version)) installed to $destAhk" -ForegroundColor Green
    } else {
        $stagedCs = Join-Path $StagingDir 'native\Snip2Drop.cs'
        Get-SourceFile -RelPath 'native/Snip2Drop.cs' -DestPath $stagedCs
        Assert-Checksum -FilePath $stagedCs -RelPath 'native/Snip2Drop.cs' -ExpectedMap $checksumMap

        $stagedExe = Join-Path $StagingDir 'Snip2Drop.exe'
        & $cscExe /nologo /optimize+ /platform:anycpu /target:winexe /out:$stagedExe $stagedCs
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $stagedExe)) {
            throw "Native compilation failed with exit code $LASTEXITCODE."
        }

        if (-not (Test-Path $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null }
        if (-not (Test-Path $StartupDir)) { New-Item -ItemType Directory -Path $StartupDir -Force | Out-Null }

        $destExe = Join-Path $InstallDir 'Snip2Drop.exe'
        Copy-Item $stagedExe $destExe -Force

        $uninstReg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Snip2Drop'
        New-Item -Path $uninstReg -Force | Out-Null
        Set-ItemProperty -Path $uninstReg -Name 'DisplayName' -Value 'Snip2Drop'
        Set-ItemProperty -Path $uninstReg -Name 'DisplayVersion' -Value '1.1.0'
        Set-ItemProperty -Path $uninstReg -Name 'Publisher' -Value 'Tweak Master'
        Set-ItemProperty -Path $uninstReg -Name 'URLInfoAbout' -Value 'https://github.com/tweak-master/Snip2Drop'
        Set-ItemProperty -Path $uninstReg -Name 'InstallLocation' -Value $InstallDir
        Set-ItemProperty -Path $uninstReg -Name 'DisplayIcon' -Value "$destExe,0"
        Set-ItemProperty -Path $uninstReg -Name 'UninstallString' -Value "`"$destExe`" --uninstall"
        Set-ItemProperty -Path $uninstReg -Name 'QuietUninstallString' -Value "`"$destExe`" --uninstall --silent"
        Set-ItemProperty -Path $uninstReg -Name 'NoModify' -Value 1 -Type DWord
        Set-ItemProperty -Path $uninstReg -Name 'NoRepair' -Value 1 -Type DWord
        Set-ItemProperty -Path $uninstReg -Name 'EstimatedSize' -Value 40 -Type DWord

        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut((Join-Path $StartupDir 'Snip2Drop.lnk'))
        $lnk.TargetPath = $destExe
        $lnk.Arguments = '--silent'
        $lnk.WorkingDirectory = $InstallDir
        $lnk.Description = 'Snip2Drop Native Screenshot Helper'
        $lnk.Save()

        if (-not $NoLaunch) {
            Start-Process -FilePath $destExe -ArgumentList '--silent'
        }
        Write-Host "Snip2Drop (Native C#) compiled & installed to $destExe" -ForegroundColor Green
    }
}
catch {
    Write-Host "Installation failed (no changes applied to Startup): $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    if (Test-Path $StagingDir) {
        Remove-Item $StagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
