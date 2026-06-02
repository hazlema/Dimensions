# Builds Dimensions.exe using the in-box .NET Framework C# compiler (no SDK / VS needed).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "Could not find the in-box C# compiler (csc.exe)." }

$sources = @(
    (Join-Path $here 'Dimensions.cs'),
    (Join-Path $here 'VirtualDesktop11-24H2.cs')   # swap for your Windows build if needed
)
$out  = Join-Path $here 'Dimensions.exe'
$icon = Join-Path $here 'VirtualDesktop.ico'

$args = @(
    '/nologo',
    '/target:winexe',          # GUI app -> no console window
    '/codepage:65001',         # source files are UTF-8
    '/optimize+',
    '/main:Dimensions.Program', # the wrapper ships its own Main; pick ours
    "/out:$out"
)
if (Test-Path $icon) { $args += "/win32icon:$icon" }
$args += $sources

Write-Host "Compiling Dimensions.exe ..." -ForegroundColor Cyan
& $csc @args
if ($LASTEXITCODE -ne 0) { throw "Build failed (csc exit $LASTEXITCODE)." }
Write-Host "Built: $out" -ForegroundColor Green
