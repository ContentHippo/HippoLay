<#
.SYNOPSIS
    Builds HippoLay standalone win-x64 .exe and (if Inno Setup 6 is installed) Setup.exe.
#>
[CmdletBinding()]
param(
    [switch]$FrameworkDependent,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$publishDir = Join-Path $root 'publish\win-x64'
$issPath = Join-Path $root 'installer\HippoLay.iss'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue) -or -not (dotnet --list-sdks | Where-Object { $_ -match '^8\.' })) {
    throw 'dotnet SDK not found. Install .NET 8 SDK: winget install Microsoft.DotNet.SDK.8'
}

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }

Write-Host "==> Publishing HippoLay (win-x64, SelfContained=$selfContained)..." -ForegroundColor Cyan
dotnet publish (Join-Path $root 'HippoLay.csproj') `
    -f net8.0-windows `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed (exit code $LASTEXITCODE)."
}

$exePath = Join-Path $publishDir 'Hippolay.exe'
Write-Host "==> Standalone EXE built: $exePath" -ForegroundColor Green

if (-not $SkipInstaller) {
    $isccCandidates = @(
        (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    ) | Where-Object { $_ -and (Test-Path $_) }

    $iscc = $isccCandidates | Select-Object -First 1
    if ($iscc) {
        Write-Host "==> Compiling Inno Setup installer via $iscc..." -ForegroundColor Cyan
        & $iscc $issPath
        if ($LASTEXITCODE -ne 0) {
            throw "ISCC failed (exit code $LASTEXITCODE)."
        }
        Write-Host "==> Installer built in $(Join-Path $root 'dist')" -ForegroundColor Green
    }
    else {
        Write-Warning 'Inno Setup 6 (ISCC.exe) not found. Install via: winget install JRSoftware.InnoSetup'
    }
}
