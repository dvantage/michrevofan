#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Builds MichrevoFan, installs it to Program Files, registers a logon task that starts it
  (minimized, highest privileges, no UAC prompt) and a Start-menu shortcut that opens the window.
.PARAMETER NoStart
  Install only, do not start the program now.
#>
param([switch]$NoStart)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$name = 'MichrevoFan'
$showTask = 'MichrevoFan Show'
$dest = Join-Path $env:ProgramFiles $name
$data = Join-Path $env:ProgramData $name
$exe = Join-Path $dest 'fanctl.exe'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\MichrevoFan.lnk'

& (Join-Path $root 'build.ps1')

if (Get-Process -Name ControlCenter -ErrorAction SilentlyContinue) {
    Write-Warning 'ControlCenter is running. It writes to the same EC registers - close or uninstall it.'
}

# stop a running copy gracefully: it hands the fan back to the EC on exit
if (Test-Path $exe) {
    $quit = Start-Process -FilePath $exe -ArgumentList '--quit' -Wait -PassThru -WindowStyle Hidden
    if ($quit.ExitCode -ne 0) { throw "Could not close MichrevoFan. See $(Join-Path $data 'fanctl.log')." }
}
foreach ($t in @($name, $showTask)) {
    if (Get-ScheduledTask -TaskName $t -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $t -ErrorAction SilentlyContinue }
}

# the program runs elevated, so it lives where only administrators can replace it
New-Item -ItemType Directory -Force -Path $dest, $data | Out-Null
for ($i = 1; ; $i++) {
    try { Copy-Item -Path (Join-Path $root 'bin\fanctl.exe') -Destination $exe -Force; break }
    catch { if ($i -ge 5) { throw }; Start-Sleep -Seconds 1 }
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $dest 'LICENSE.txt') -Force

# settings and log: SYSTEM and Administrators may write, users may only read
& icacls.exe $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls failed for $data" }

$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name

# Register the same logon and Start-menu tasks as Setup.
$tasks = Start-Process -FilePath $exe -ArgumentList '--install-tasks' -Wait -PassThru -WindowStyle Hidden
if ($tasks.ExitCode -ne 0) { throw "Could not configure the scheduled tasks. See $(Join-Path $data 'fanctl.log')." }

# Start-menu shortcut -> runs the on-demand task
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($shortcut)
$lnk.TargetPath = Join-Path $env:SystemRoot 'System32\schtasks.exe'
$lnk.Arguments = "/run /tn `"$showTask`""
$lnk.WindowStyle = 7
$lnk.IconLocation = "$exe,0"
$lnk.Description = 'MichrevoFan - fan control window'
$lnk.Save()

if (-not $NoStart) {
    Start-ScheduledTask -TaskName $showTask
}
"Installed: $exe (logon task configured for $user)"
"Open the window: click the tray icon or 'MichrevoFan' in the Start menu"
"Settings and log: $data"
