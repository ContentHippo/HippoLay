param(
    [string]$PreviousVersion = '2.14.0',
    [string]$ExpectedVersion = '2.15.0',
    [string]$ExpectedPublisherSubject = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path $env:RUNNER_TEMP 'hippolay-upgrade-smoke'
$target = Join-Path $testRoot 'installed'
$null = New-Item -ItemType Directory -Path $testRoot -Force
$oldSetup = Join-Path $testRoot "Hippolay-Setup-$PreviousVersion.exe"
$newSetup = Join-Path $root "dist\Hippolay-Setup-$ExpectedVersion.exe"
$exe = Join-Path $target 'Hippolay.exe'
function Invoke-Setup([string]$Setup, [string]$Log) {
    if (!(Test-Path -LiteralPath $Setup)) { throw "Missing installer: $Setup" }
    $args = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CLOSEAPPLICATIONS', '/TASKS=""', ('/DIR="' + $target + '"'), ('/LOG="' + $Log + '"'))
    $process = Start-Process -FilePath $Setup -ArgumentList $args -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Installer returned $($process.ExitCode): $Setup. See $Log" }
}
function Assert-Version([string]$Expected) {
    if (!(Test-Path -LiteralPath $exe)) { throw "Installed executable is missing: $exe" }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $actual = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
    if ($actual -ne $Expected) { throw "Expected version $Expected, got $actual" }
    "PASS installed version $actual"
}
if (!$env:GITHUB_ACTIONS) { throw 'This destructive installer smoke test is restricted to disposable GitHub Actions runners.' }
Invoke-WebRequest -Uri "https://github.com/ContentHippo/HippoLay/releases/download/v$PreviousVersion/Hippolay-Setup-$PreviousVersion.exe" -OutFile $oldSetup
Invoke-Setup $oldSetup (Join-Path $testRoot 'old-install.log')
Assert-Version $PreviousVersion
Invoke-Setup $newSetup (Join-Path $testRoot 'upgrade-install.log')
Assert-Version $ExpectedVersion
$expectedHash = (Get-FileHash -LiteralPath (Join-Path $root 'publish\win-x64\Hippolay.exe')).Hash
$actualHash = (Get-FileHash -LiteralPath $exe).Hash
if ($expectedHash -ne $actualHash) { throw 'Installed executable differs from the build artifact.' }
'PASS installer upgrade and executable integrity'
if ($ExpectedPublisherSubject) {
    $uninstall = @(Get-ChildItem -LiteralPath $target -Filter 'unins*.exe' -File)
    if ($uninstall.Count -ne 1) { throw 'Expected one installed uninstaller.' }
    ./docs/assert-code-signature.ps1 -Paths @($newSetup, $exe, $uninstall[0].FullName) -PublisherSubject $ExpectedPublisherSubject
}
