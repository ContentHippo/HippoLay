$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -TypeDefinition 'public class HippoLayCompilerProbe { }'
$errors = @()
foreach ($target in @('WINDOWS','LINUX')) {
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols([string[]]@($target))
    Get-ChildItem "$root/src" -Recurse -Filter *.cs | ForEach-Object {
        $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($_.FullName), $options)
        $errors += $tree.GetDiagnostics() | Where-Object Severity -eq 'Error' | ForEach-Object {"$target $($_.Location.GetLineSpan().StartLinePosition): $_"}
    }
}
if ($errors.Count) { throw ($errors -join "`n") }
'PASS C# syntax (Windows/Linux)'
$s = Get-Content "$root/src/Services/SettingsService.cs" -Raw
$helper = ([regex]::Match($s,'(?s)string script = \$\$"""\s*(.*?)\s*""";')).Groups[1].Value
if(-not $helper){throw 'Installer helper missing'}
$helper = [regex]::Replace($helper,'\{\{Q\([^}]+\)\}\}',"'C:\Temp\path with spaces.exe'")
$helper = [regex]::Replace($helper,'\{\{[^}]+\}\}','123')
$tokens = $null; $parseErr = $null
[void][System.Management.Automation.Language.Parser]::ParseInput($helper,[ref]$tokens,[ref]$parseErr)
if($parseErr.Count) {throw ($parseErr -join "`n")}
'PASS updater handoff script syntax'
$start = $s.IndexOf('    private static Version NormalizeVersion')
$end = $s.IndexOf('    private static bool IsTrustedResponse', $start)
$methods = $s.Substring($start,$end-$start).Replace('internal static bool TryGetInstallerVersion','public static bool TryGetInstallerVersion')
Add-Type -TypeDefinition ("#nullable enable`nusing System; using System.Text.RegularExpressions; public static class HippoLayUpdateProbe {" + $methods + "}")
$cases = @(
 @{Url='https://github.com/ContentHippo/HippoLay/releases/download/v2.14.0/Hippolay-Setup-2.14.0.exe'; Expected=$true},
 @{Url='https://github.com/ContentHippo/HippoLay/releases/download/v2.14.0/Hippolay-Setup-v2.14.0.exe'; Expected=$true},
 @{Url='https://github.com/ContentHippo/HippoLay/releases/download/v2.14.0/Hippolay-Setup-2.13.0.exe'; Expected=$false},
 @{Url='https://github.com/ContentHippo/HippoLay/releases/download/v2.14.0/Other.exe'; Expected=$false},
 @{Url='https://other.example/ContentHippo/HippoLay/releases/download/v2.14.0/Hippolay-Setup-2.14.0.exe'; Expected=$false},
 @{Url='https://github.com/ContentHippo/HippoLay/archive/refs/tags/v2.14.0.zip'; Expected=$false}
)
foreach ($case in $cases) {
 [version]$v = $null
 $actual = [HippoLayUpdateProbe]::TryGetInstallerVersion($case.Url,[ref]$v)
 if($actual -ne $case.Expected){throw "Asset validation failed: $($case.Url)"}
}
'PASS 6 installer-asset validation cases'

$overlay = Get-Content "$root/src/UI/OverlayForm.cs" -Raw
$start = $overlay.IndexOf('    private static Point ComputeCornerPosition')
$end = $overlay.IndexOf('    private void ApplyLayeredBitmap', $start)
$corner = $overlay.Substring($start,$end-$start).Replace('private static Point ComputeCornerPosition','public static Point ComputeCornerPosition')
Add-Type -TypeDefinition ("using System; using System.Drawing; public enum OverlayCorner { TopLeft, TopRight, BottomRight, BottomLeft } public static class HippoLayGeometryProbe {" + $corner + "}")
foreach ($bounds in @([Drawing.Rectangle]::new(0,0,3440,1440), [Drawing.Rectangle]::new(-5120,0,5120,1440), [Drawing.Rectangle]::new(0,0,1920,1080))) {
    $work = [Drawing.Rectangle]::new($bounds.X,$bounds.Y,$bounds.Width,($bounds.Height-40))
    $size = [Drawing.Size]::new(240,80)
    foreach($c in [Enum]::GetValues([OverlayCorner])) {
        $pt = [HippoLayGeometryProbe]::ComputeCornerPosition($size,$c,12,$bounds,$work)
        if (-not $bounds.Contains([Drawing.Rectangle]::new($pt,$size))) { throw "HUD outside display: $bounds $c" }
        if ($c -in @([OverlayCorner]::BottomLeft,[OverlayCorner]::BottomRight) -and ($pt.Y+$size.Height) -gt $work.Bottom) {throw 'HUD outside working area'}
    }
}
'PASS 12 monitor/corner checks (16:9, 21:9, negative-origin 32:9)'

$geometry = Get-Content "$root/src/Models/HudPlacementGeometry.cs" -Raw
Add-Type -TypeDefinition ("using System;`n" + $geometry)
$size = [Drawing.Size]::new(240,80)
foreach ($monitor in @([Drawing.Rectangle]::new(0,0,1920,1080), [Drawing.Rectangle]::new(2560,0,3440,1440), [Drawing.Rectangle]::new(-5120,-120,5120,1440))) {
    foreach ($safe in @($false,$true)) {
        $view = [HippoLay.Models.HudPlacementGeometry]::GetViewport($monitor,$safe)
        $offset = [Drawing.Point]::new(123,456)
        $screen = [HippoLay.Models.HudPlacementGeometry]::ToScreen($offset,$size,$view)
        $roundTrip = [HippoLay.Models.HudPlacementGeometry]::FromScreen($screen,$size,$view)
        if ($roundTrip -ne $offset) {throw "Pixel round-trip failed: $view"}
        $clamped = [HippoLay.Models.HudPlacementGeometry]::ToScreen([Drawing.Point]::new(999999,999999),$size,$view)
        if (-not $view.Contains([Drawing.Rectangle]::new($clamped,$size))) {throw "Custom HUD offscreen: $view"}
        if ($safe -and $view.Width -gt [int]($view.Height*16/9)) {throw 'Safe-area width incorrect'}
    }
}
'PASS 12 custom placement round-trip/clamp cases, including negative origins and safe areas'

$responsive = Get-Content "$root/src/UI/ResponsiveText.cs" -Raw
$start = $responsive.IndexOf('    internal static float FitScale')
$end = $responsive.IndexOf('    internal static void Draw', $start)
$fit = $responsive.Substring($start,$end-$start).Replace('internal static float','public static float')
Add-Type -TypeDefinition ("using System; using System.Drawing; public static class HippoLayTextFitProbe {" + $fit + "}")
foreach ($case in @(@(400,40,200,40,.5), @(100,30,250,15,.5), @(100,20,200,40,1), @(100,20,0,40,0))) {
    $scale = [HippoLayTextFitProbe]::FitScale([Drawing.SizeF]::new($case[0],$case[1]),[Drawing.SizeF]::new($case[2],$case[3]))
    if ([Math]::Abs($scale - $case[4]) -gt .001) {throw "Text fitting failed: $case"}
}
'PASS text scaling width, height, no enlargement and empty-space cases'
