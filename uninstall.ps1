#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Removes MichrevoFan and hands the fan back to the EC (AUTO).
.PARAMETER Purge
  Also delete the settings and logs in ProgramData.
#>
param([switch]$Purge)

$ErrorActionPreference = 'Stop'
$name = 'MichrevoFan'
$showTask = 'MichrevoFan Show'
$dest = Join-Path $env:ProgramFiles $name
$data = Join-Path $env:ProgramData $name
$exe = Join-Path $dest 'fanctl.exe'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\MichrevoFan.lnk'

if (Test-Path $exe) {
    Start-Process -FilePath $exe -ArgumentList '--quit' -Wait -WindowStyle Hidden
    Start-Process -FilePath $exe -ArgumentList '--set-auto' -Wait -WindowStyle Hidden
}
foreach ($t in @($name, $showTask)) {
    if (Get-ScheduledTask -TaskName $t -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $t -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $t -Confirm:$false
    }
}
if (Test-Path $shortcut) { Remove-Item -LiteralPath $shortcut -Force }
if (Test-Path $dest) {
    for ($i = 1; ; $i++) {
        try { Remove-Item -LiteralPath $dest -Recurse -Force; break }
        catch { if ($i -ge 5) { throw }; Start-Sleep -Seconds 1 }
    }
}
if ($Purge -and (Test-Path $data)) { Remove-Item -LiteralPath $data -Recurse -Force }

'MichrevoFan removed, the fan is controlled by the EC again.'
if (-not $Purge -and (Test-Path $data)) { "Settings and log kept in $data (use -Purge to delete them)." }
