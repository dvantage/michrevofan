<#
.SYNOPSIS
  Builds bin\fanctl.exe (tray app, asks for admin rights) and bin\fanctl-test.exe
  (console build for --selftest and --mock runs). Uses the C# compiler that ships
  with .NET Framework 4.x, nothing to download.
#>
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe from .NET Framework 4.x not found' }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null
$sources = @(Get-ChildItem -Path (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object { $_.FullName })
$icon = Join-Path $root 'src\app.ico'
$common = @(
    '/nologo', '/codepage:65001', '/optimize+', '/warn:4',
    '/reference:System.Management.dll', '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll',
    "/win32icon:$icon", "/resource:$icon,MichrevoFan.app.ico"
)
$manifest = Join-Path $root 'src\app.manifest'

$builds = @(
    @{ Out = 'fanctl.exe'; Extra = @('/target:winexe', "/win32manifest:$manifest") },
    @{ Out = 'fanctl-test.exe'; Extra = @('/target:exe', "/win32manifest:$(Join-Path $root 'src\test.manifest')") }
)
foreach ($b in $builds) {
    $out = Join-Path $bin $b.Out
    & $csc @common @($b.Extra) "/out:$out" @sources
    if ($LASTEXITCODE -ne 0) { throw "build failed: $($b.Out)" }
    "built $out"
}
