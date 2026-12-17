# Builds the Avalonia app for Windows as one self-contained exe: the .NET runtime, Avalonia, Skia, PDFium
# and the body fonts in fonts/ are all inside it, so it runs by double-clicking with nothing installed.
# Output: publish\win-x64\WRead.exe. The native libraries are unpacked to a temporary folder on first run.
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'publish\win-x64'))
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_UI_LANGUAGE = 'en'
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$local = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (Test-Path $local) { $dotnet = $local } elseif ($dotnet) { $dotnet = $dotnet.Source } else { throw 'Install the .NET 8 SDK first.' }
if (-not (Get-ChildItem (Join-Path (Split-Path $PSScriptRoot) 'fonts') -Include *.ttf, *.otf -Recurse -ErrorAction SilentlyContinue)) {
    Write-Warning 'fonts\ has no font files: the exe will use the fonts installed on each computer.'
}
# Not compressed: a compressed bundle unpacks WRead.dll, fonts included, into memory on every start.
$output = & $dotnet publish (Join-Path $PSScriptRoot 'WRead.Mac.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $Out -nologo 2>&1
$output | Where-Object { $_ -match ': (error|warning) ' -and $_ -notmatch 'CS0618|CS0649' } | ForEach-Object { ($_ -replace '\s*\[.*\]$', '') -replace '^.*\\mac\\', '' } | Sort-Object -Unique
if ($LASTEXITCODE -ne 0) { 'PUBLISH FAILED'; exit 1 }
$exe = Get-Item (Join-Path $Out 'WRead.exe')
'PUBLISHED {0} ({1:N0} MB)' -f $exe.FullName, ($exe.Length / 1MB)
