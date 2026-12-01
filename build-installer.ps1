<#
.SYNOPSIS
  Builds bin\MichrevoFan-Setup.exe with Inno Setup.
#>
param([string]$CompilerPath)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $CompilerPath) {
    $command = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) {
        $CompilerPath = $command.Source
    } else {
        foreach ($parent in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs'))) {
            if (-not $parent) { continue }
            foreach ($name in @('Inno Setup 7', 'Inno Setup 6')) {
                $candidate = Join-Path $parent "$name\ISCC.exe"
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { $CompilerPath = $candidate; break }
            }
            if ($CompilerPath) { break }
        }
    }
}
if (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath -PathType Leaf)) {
    throw 'Inno Setup compiler not found. Install Inno Setup or pass -CompilerPath with the path to ISCC.exe.'
}
$CompilerPath = (Resolve-Path -LiteralPath $CompilerPath).ProviderPath

& (Join-Path $root 'build.ps1')
& $CompilerPath (Join-Path $root 'installer\MichrevoFan.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
