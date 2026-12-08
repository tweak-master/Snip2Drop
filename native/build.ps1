# Build Snip2Drop.exe using the C# compiler built into Windows 10/11 (.NET Framework 4.x)
param(
    [string]$OutPath = (Join-Path $PSScriptRoot 'Snip2Drop.exe')
)

$ErrorActionPreference = 'Stop'

$cscCandidates = @(
    "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $csc) {
    throw 'Could not locate csc.exe (.NET Framework 4.x) on this machine.'
}

$src = Join-Path $PSScriptRoot 'Snip2Drop.cs'
$manifest = Join-Path $PSScriptRoot 'Snip2Drop.manifest'
if (-not (Test-Path $src)) {
    throw "Source file not found: $src"
}

$cscArgs = @('/nologo', '/optimize+', '/platform:anycpu', '/target:winexe', "/out:$OutPath")
if (Test-Path $manifest) {
    $cscArgs += "/win32manifest:$manifest"
}
$cscArgs += $src

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$hash = (Get-FileHash -Path $OutPath -Algorithm SHA256).Hash
Write-Host "Built: $OutPath ($((Get-Item $OutPath).Length) bytes)" -ForegroundColor Green
Write-Host "SHA256: $hash"
