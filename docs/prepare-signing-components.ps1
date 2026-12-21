param([Parameter(Mandatory)][string]$Version,
      [string]$Compiler = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $root 'signing-work'
$uninstallers = Join-Path $work 'uninstaller'
$components = Join-Path $work 'components'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version.' }
if (Test-Path $work) { throw 'Signing work directory must be new. Use a clean checkout.' }
New-Item -ItemType Directory -Path $uninstallers, $components | Out-Null
$app = Join-Path $root 'publish\win-x64\Hippolay.exe'
if (!(Test-Path -LiteralPath $app -PathType Leaf)) { throw 'Application build is missing.' }
# With SignedUninstaller=yes, the first compile writes the unique uninstaller
# binary and exits requesting a signature. Never publish this incomplete build.
$log = Join-Path $work 'prepare-compiler.log'
$oldPreference = $ErrorActionPreference
try {
    $ErrorActionPreference = 'Continue'
    & $Compiler '/DSignedRelease' (Join-Path $root 'installer\HippoLay.iss') 2>&1 | Tee-Object -FilePath $log
    $result = $LASTEXITCODE
} finally { $ErrorActionPreference = $oldPreference }
if ($result -eq 0) { throw 'First signed-uninstaller preparation should require a signature.' }
$uninstaller = @(Get-ChildItem -LiteralPath $uninstallers -File)
if ($uninstaller.Count -ne 1) { throw "Expected exactly one generated unsigned uninstaller, found $($uninstaller.Count). See $log" }
function Assert-Product([string]$Path) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    # Inno's generated PE version strings are space-padded to a fixed length.
    # Strip only padding; do not accept other product names or versions.
    if (($info.ProductName ?? '').TrimEnd(' ') -cne 'HippoLay' -or ($info.ProductVersion ?? '').TrimEnd(' ') -cne $Version) {
        throw "Unexpected product metadata: $Path ($($info.ProductName), $($info.ProductVersion))"
    }
}
Assert-Product $app
Assert-Product $uninstaller[0].FullName
Copy-Item -LiteralPath $app -Destination (Join-Path $components 'Hippolay.exe')
Copy-Item -LiteralPath $uninstaller[0].FullName -Destination (Join-Path $components 'HippoLay-Uninstaller.exe')
Set-Content -LiteralPath (Join-Path $work 'uninstaller-name.txt') -Value $uninstaller[0].Name -NoNewline
$global:LASTEXITCODE = 0
'PASS unsigned components prepared; not a releasable installer'
