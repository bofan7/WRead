# Compares the Avalonia reader with the WPF reader on Windows: Chinese body text on screen,
# scrolling a long novel, and memory. Run after build.ps1:  powershell -File tests\bench.ps1
# Writes bench-out\report.md, the screen captures (PNG) and both raw logs.
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'bench-out'), [long]$Bytes = 43000000, [int]$Runs = 1, [string[]]$Apps = @('wpf', 'avalonia'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
New-Item -Type Directory $Out -Force | Out-Null

# WPF benchmark: a separate exe that hosts WRead.exe, with the same DPI manifest as the app.
$bin = Join-Path $env:TEMP 'WReadBench'
New-Item -Type Directory $bin -Force | Out-Null
Copy-Item (Join-Path $root 'WRead.exe') $bin -Force
$refs = @("$bin/WRead.exe", "$fx/WPF/WindowsBase.dll", "$fx/WPF/PresentationCore.dll", "$fx/WPF/PresentationFramework.dll", "$fx/System.Xaml.dll") | ForEach-Object { "/reference:$_" }
& "$fx/csc.exe" /nologo /codepage:65001 /optimize+ "/out:$bin/Bench.exe" "/win32manifest:$root/src/reader.manifest" @refs (Get-Item (Join-Path $PSScriptRoot 'Bench.cs')).FullName (Get-Item (Join-Path $PSScriptRoot 'BenchShared.cs')).FullName
if ($LASTEXITCODE) { throw 'WPF benchmark did not compile' }

# Avalonia app, Release build.
$build = & (Join-Path $root 'mac/build-local.ps1') -Configuration Release
if (($build | Select-Object -Last 1) -ne 'BUILD OK') { $build; throw 'Avalonia build failed' }
$avalonia = Join-Path $root 'mac/bin/Release/net8.0/WRead.exe'
# A per-user .NET install (the one build-local.ps1 prefers) is only found by the app through DOTNET_ROOT.
$localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if (Test-Path (Join-Path $localDotnet 'dotnet.exe')) { $env:DOTNET_ROOT = $localDotnet }

$book = Join-Path $bin '长篇测试.txt'
if (-not (Test-Path $book) -or (Get-Item $book).Length -lt $Bytes) {
    & "$bin/Bench.exe" --make-novel $book $Bytes
    if ($LASTEXITCODE) { throw 'could not write the test novel' }
}
"Test novel: {0:N1} MiB" -f ((Get-Item $book).Length / 1MB)

function Metrics($log) {
    $m = [ordered]@{}
    foreach ($line in Get-Content $log -Encoding UTF8) {
        if ($line -match '^METRIC (\S+) (\S+)') { $m[$Matches[1]] = [double]$Matches[2] }
    }
    $m
}
$results = @{ wpf = @(); avalonia = @() }
for ($run = 1; $run -le $Runs; $run++) {
    foreach ($app in $Apps) {
        $dir = Join-Path $Out "run$run"
        Remove-Item (Join-Path $dir "settings-$app") -Recurse -Force -ErrorAction SilentlyContinue
        $exe = if ($app -eq 'wpf') { "$bin/Bench.exe" } else { $avalonia }
        $argsList = if ($app -eq 'wpf') { @('--run', "`"$dir`"", "`"$book`"") } else { @('--bench', "`"$dir`"", "`"$book`"") }
        "Run $run - $app"
        $p = Start-Process -FilePath $exe -ArgumentList $argsList -PassThru -WindowStyle Normal
        if (-not $p.WaitForExit(240000)) { $p.Kill(); throw "$app benchmark did not finish in 4 minutes" }
        $log = Join-Path $dir "$app.log"
        if (-not (Test-Path $log)) { throw "$app wrote no log" }
        Get-Content $log -Encoding UTF8 | Where-Object { $_ -match '^NOTE (FAILED|.*not on screen)' } | ForEach-Object { Write-Warning $_ }
        $results[$app] += , (Metrics $log)
        Start-Sleep -Seconds 2
    }
}

# Reading the book with no window: the .NET Framework and .NET 8 share of opening time and memory.
foreach ($app in $Apps) {
    $exe = if ($app -eq 'wpf') { "$bin/Bench.exe" } else { $avalonia }
    $m = [ordered]@{}
    foreach ($line in (& $exe --parse $book | Out-String) -split "`r?`n") {
        if ($line -match '^METRIC (\S+) (\S+)') { $m[$Matches[1]] = [double]$Matches[2] }
    }
    $results[$app] += , $m
}

# Median of the runs for each metric.
function Median($values) { $s = @($values | Sort-Object); if ($s.Count -eq 0) { return $null }; $s[[int][math]::Floor(($s.Count - 1) / 2)] }
$names = @($results.wpf + $results.avalonia | ForEach-Object { $_.Keys }) | Select-Object -Unique
$better = @{ 'fps' = 'high'; 'solid' = 'high'; 'edge' = 'high'; 'ink' = 'high' }
$md = New-Object Text.StringBuilder
[void]$md.AppendLine("# Avalonia vs WPF on Windows ($(Get-Date -Format 'yyyy-MM-dd HH:mm'))")
[void]$md.AppendLine("")
[void]$md.AppendLine("Novel: {0:N1} MiB, $Runs run(s), median shown. Avalonia/WPF is the ratio; under 1 is less time or memory." -f ((Get-Item $book).Length / 1MB))
[void]$md.AppendLine("")
[void]$md.AppendLine("| Metric | WPF | Avalonia | Avalonia/WPF |")
[void]$md.AppendLine("|---|---:|---:|---:|")
foreach ($n in $names) {
    $a = Median ($results.wpf | ForEach-Object { $_[$n] } | Where-Object { $_ -ne $null })
    $b = Median ($results.avalonia | ForEach-Object { $_[$n] } | Where-Object { $_ -ne $null })
    $ratio = if ($a -and $b -ne $null -and $a -ne 0) { '{0:0.00}' -f ($b / $a) } else { '' }
    [void]$md.AppendLine("| $n | $a | $b | $ratio |")
}
[void]$md.AppendLine("")
foreach ($app in $Apps) {
    [void]$md.AppendLine("## Notes: $app")
    $first = Join-Path $Out "run1/$app.log"
    if (Test-Path $first) { Get-Content $first -Encoding UTF8 | Where-Object { $_ -like 'NOTE *' } | ForEach-Object { [void]$md.AppendLine("- " + $_.Substring(5)) } }
    [void]$md.AppendLine("")
}
[IO.File]::WriteAllText((Join-Path $Out 'report.md'), $md.ToString(), (New-Object Text.UTF8Encoding $false))

# Screen captures as PNG, and one picture with both apps' text at the same place, also enlarged 4×.
Add-Type -AssemblyName System.Drawing
$dir = Join-Path $Out 'run1'
# Images are read from memory, so no file stays locked if a step fails.
function Load($path) { [Drawing.Image]::FromStream((New-Object IO.MemoryStream (, [IO.File]::ReadAllBytes($path)))) }
Get-ChildItem $dir -Filter *.bmp | ForEach-Object {
    $img = Load $_.FullName
    $png = [IO.Path]::ChangeExtension($_.FullName, '.png')
    Remove-Item $png -ErrorAction SilentlyContinue
    try { $img.Save($png, [Drawing.Imaging.ImageFormat]::Png) } finally { $img.Dispose() }
    Remove-Item $_.FullName
}
foreach ($kind in 'zoom100', 'auto', 'sans', 'kai') {
    $w = Join-Path $dir "wpf-$kind.png"; $a = Join-Path $dir "avalonia-$kind.png"
    if (-not ((Test-Path $w) -and (Test-Path $a))) { continue }
    $iw = Load $w; $ia = Load $a
    $cw = [math]::Min($iw.Width, $ia.Width); $ch = [math]::Min(330, [math]::Min($iw.Height, $ia.Height))
    $zw = 240; $zh = 90; $z = 4
    $canvas = New-Object Drawing.Bitmap ([int]($cw + 20 + $zw * $z)), ([int](2 * $ch + 60))
    $g = [Drawing.Graphics]::FromImage($canvas)
    $g.Clear([Drawing.Color]::White)
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::Half
    $font = New-Object Drawing.Font 'Segoe UI', 11
    $row = 0
    foreach ($pair in @(@('WPF', $iw), @('Avalonia', $ia))) {
        $top = $row * ($ch + 30) + 22
        $g.DrawString($pair[0] + " ($kind)", $font, [Drawing.Brushes]::Black, 2, $top - 21)
        $g.DrawImage($pair[1], [Drawing.Rectangle]::new(0, $top, $cw, $ch), [Drawing.Rectangle]::new(0, 0, $cw, $ch), [Drawing.GraphicsUnit]::Pixel)
        $zoomH = [int][math]::Min($zh, [math]::Floor($ch / $z))
        $g.DrawImage($pair[1], [Drawing.Rectangle]::new($cw + 20, $top, $zw * $z, $zoomH * $z), [Drawing.Rectangle]::new(0, 0, $zw, $zoomH), [Drawing.GraphicsUnit]::Pixel)
        $row++
    }
    $canvas.Save((Join-Path $Out "compare-$kind.png"), [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $canvas.Dispose(); $iw.Dispose(); $ia.Dispose()
}
Get-Content (Join-Path $Out 'report.md') -Encoding UTF8
