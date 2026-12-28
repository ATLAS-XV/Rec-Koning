# Builds Rec-Koning.exe with the compiler that ships with Windows. ASCII only: PowerShell 5.1 reads this file as ANSI.
#   -To <folder>     puts it there instead
#   -Tests <folder>  builds the tests there instead of the program
param([string]$To, [string]$Tests)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$net = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$common = '/nologo', '/optimize+', '/platform:x64', '/codepage:65001', '/utf8output', '/warn:4', '/highentropyva+'
$wpf = 'PresentationCore', 'PresentationFramework', 'WindowsBase' | ForEach-Object { "/reference:$net\WPF\$_.dll" }
$refs = $wpf + "/reference:$net\System.Xaml.dll"
$parts = "/resource:$src\Window.xaml,Window.xaml", "/resource:$src\app.ico,app.ico"
$code = Get-ChildItem -LiteralPath $src -Filter *.cs | ForEach-Object FullName

if ($Tests) {
    New-Item -ItemType Directory -Force $Tests | Out-Null
    & "$net\csc.exe" $common /target:winexe "/out:$(Join-Path $Tests 'Tone.exe')" (Join-Path $src 'tests\Tone.cs')
    if ($LASTEXITCODE) { throw 'tone build failed' }
    & "$net\csc.exe" $common /target:exe /main:RecKoning.Tests "/out:$(Join-Path $Tests 'Tests.exe')" $refs $parts $code (Join-Path $src 'tests\Tests.cs')
    if ($LASTEXITCODE) { throw 'tests build failed' }
    'built Tests.exe'
    return
}
$out = Join-Path $(if ($To) { $To } else { Split-Path $src }) 'Rec-Koning.exe'
& "$net\csc.exe" $common /target:winexe "/out:$out" $refs $parts "/win32icon:$src\app.ico" "/win32manifest:$src\app.manifest" $code
if ($LASTEXITCODE) { throw 'build failed' }
"built Rec-Koning.exe: $([math]::Round((Get-Item -LiteralPath $out).Length / 1KB)) KB"
