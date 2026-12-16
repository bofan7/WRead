param([string[]]$WindowsMetadata)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
if (-not $WindowsMetadata) {
    $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/UnionMetadata'
    # Facade\Windows.winmd only forwards types to contract files, so csc cannot use it on its own.
    $WindowsMetadata = Get-ChildItem $sdk -Filter Windows.winmd -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -ne 'Facade' } |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $WindowsMetadata) {
    # Without the Windows SDK, use the per-namespace metadata that ships with Windows 10/11.
    $WindowsMetadata = (Get-ChildItem (Join-Path $env:WINDIR 'System32/WinMetadata') -Filter *.winmd -ErrorAction SilentlyContinue).FullName
}
Write-Host "Windows metadata: $(@($WindowsMetadata)[0])$(if (@($WindowsMetadata).Count -gt 1) { " (+$(@($WindowsMetadata).Count - 1) more)" })"
if (-not $WindowsMetadata) { throw 'Supply -WindowsMetadata with the path to Windows.winmd from the Windows 10 or 11 SDK.' }
$contract = Get-ChildItem "$env:WINDIR/Microsoft.NET/assembly/GAC_MSIL/System.Runtime" -Filter System.Runtime.dll -Recurse | Select-Object -First 1
$refs = @("$fx/WPF/WindowsBase.dll", "$fx/WPF/PresentationCore.dll", "$fx/WPF/PresentationFramework.dll",
    "$fx/System.Xaml.dll", "$fx/System.Xml.Linq.dll", "$fx/System.IO.Compression.dll",
    "$fx/System.IO.Compression.FileSystem.dll", "$fx/System.Runtime.WindowsRuntime.dll",
    $contract.FullName) + @($WindowsMetadata) | ForEach-Object { "/reference:$_" }
$sources = (Get-ChildItem src -Filter *.cs).FullName
& "$fx/csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /out:WRead.exe /win32icon:src/WRead.ico /win32manifest:src/reader.manifest /resource:src/Window.xaml,Window.xaml /resource:src/Logo.png,Logo.png @refs @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
