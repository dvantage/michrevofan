<#
.SYNOPSIS
  Probe the MECHREVO iMini (Sixunited) BIOS WMI fan/power interface.
.DESCRIPTION
  Read-only by default. Must run elevated: the BIOS WMI classes are admin-only.
  Meaning of every value: ..\docs\protocol.md
.PARAMETER Benchmark
  Time GetFanControl over a reused CIM instance vs. the ControlCenter way
  (new WMI connection for every call).
.PARAMETER DumpEc
  Dump all 256 bytes of EC ACPI RAM (group 4, 0xFE0B0400) via SuRwECRegInterface.ReadECReg (read-only).
.PARAMETER TestFan
  WRITES TO THE EC: hold the fan(s) at this duty (0..100 %) for 10 s while printing RPM,
  then restore AUTO (101) in a finally block (also on Ctrl+C).
.PARAMETER SweepFan
  WRITES TO THE EC: fan1 at 100/70/50/30/20/0 %, 6 s each, printing RPM; aborts if CPU >= 85 C;
  then restores AUTO (101) and watches the EC take over for 6 s.
#>
[CmdletBinding()]
param(
    [switch]$Benchmark,
    [switch]$DumpEc,
    [switch]$SweepFan,
    [ValidateRange(0, 100)][int]$TestFan = -1
)

Set-StrictMode -Version 3
$ErrorActionPreference = 'Stop'

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Not elevated. The BIOS WMI classes are admin-only: run this from an Administrator PowerShell.' -ForegroundColor Red
    exit 1
}

$Ns = 'root/WMI'
$script:Ps = Get-CimInstance -Namespace $Ns -ClassName PowerSwitchInterface | Select-Object -First 1
$script:Ec = Get-CimInstance -Namespace $Ns -ClassName SuRwECRegInterface -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $script:Ps) { throw 'PowerSwitchInterface instance not found (different BIOS?)' }

function Invoke-Bios {
    param([string]$Method, [hashtable]$Arguments = @{})
    Invoke-CimMethod -InputObject $script:Ps -MethodName $Method -Arguments $Arguments
}

function Get-Feature([byte]$Id) {
    [int](Invoke-Bios GetFeatureValue @{ Reserved1 = $Id; Reserved2 = [byte]0; Reserved3 = [byte]0; Reserved4 = [byte]0 }).ResultStatus
}

# GetFanControl(1) returns RPM of both fans: low word = fan1, high word = fan2.
function Get-FanRpm {
    $v = [uint32](Invoke-Bios GetFanControl @{ FanNumber = [byte]1 }).FanDuty
    [pscustomobject]@{ Fan1 = [int]($v -band 0xFFFF); Fan2 = [int](($v -shr 16) -band 0xFFFF); Raw = '0x{0:X8}' -f $v }
}

# GetHwTemp(1): byte0 = CPU C, byte1 = GPU, byte2 = CPAD, byte3 = GPAD (EC 0x70..0x73).
function Get-Temps {
    $v = [uint32](Invoke-Bios GetHwTemp @{ HwTempType = [byte]1 }).Temp
    [pscustomobject]@{
        CPU  = [int]($v -band 0xFF)
        GPU  = [int](($v -shr 8) -band 0xFF)
        CPAD = [int](($v -shr 16) -band 0xFF)
        GPAD = [int](($v -shr 24) -band 0xFF)
        Raw  = '0x{0:X8}' -f $v
    }
}

# WMAC returns ToHexString(Buffer[8]) = [status, value, ...]; the exact text format is parsed defensively.
function ConvertFrom-AcpiHexString([string]$s) {
    if (-not $s) { return @() }
    try {
        $clean = $s -replace '[^0-9A-Fa-fxX,\s]', ''
        $tokens = @($clean -split '[,\s]+' | Where-Object { $_ -ne '' })
        if ($tokens.Count -eq 1 -and ($tokens[0] -replace '^0[xX]', '').Length -gt 2) {
            $t = $tokens[0] -replace '^0[xX]', ''
            $tokens = @(for ($i = 0; $i + 1 -lt $t.Length; $i += 2) { $t.Substring($i, 2) })
        }
        return @($tokens | ForEach-Object { [Convert]::ToByte(($_ -replace '^0[xX]', ''), 16) })
    }
    catch { return @() }
}

function Read-EcByte([int]$Offset, [int]$Group = 4) {
    if (-not $script:Ec) { return $null }
    $go = [uint32](($Group -band 0xFF) -bor (($Offset -band 0xFF) -shl 8))
    $s = [string](Invoke-CimMethod -InputObject $script:Ec -MethodName ReadECReg -Arguments @{ GroupOffset = $go }).uStringReturn
    $b = @(ConvertFrom-AcpiHexString $s)
    [pscustomobject]@{
        Status = $(if ($b.Count -gt 0) { $b[0] } else { $null })
        Value  = $(if ($b.Count -gt 1) { $b[1] } else { $null })
        Raw    = $s
    }
}

function Format-EcByte($b) {
    if ($b -and $null -ne $b.Value) { '0x{0:X2}' -f $b.Value } else { '?' }
}

Write-Host "PowerSwitchInterface : $($script:Ps.InstanceName)  Active=$($script:Ps.Active)"
if ($script:Ec) { Write-Host "SuRwECRegInterface   : $($script:Ec.InstanceName)  Active=$($script:Ec.Active)" }

$modeNames = @{ 0 = 'Balance (45W)'; 1 = 'Performance (65W)'; 2 = 'Silence (35W)' }

$f = @(1..5 | ForEach-Object { Get-Feature ([byte]$_) })
'Features: OSD0=0x{0:X2} [{1}]  powerModes={2}  fans={3}  gpu={4}  cpuTurbo={5}' -f $f[0], [Convert]::ToString($f[0], 2).PadLeft(8, '0'), $f[1], $f[2], $f[3], $f[4]

$pm = [int](Invoke-Bios GetPowerMode).CurrentPowerMode
$pmName = if ($modeNames.ContainsKey($pm)) { $modeNames[$pm] } else { 'unknown' }
"Power mode: $pm = $pmName"

$r = Get-FanRpm
"Fans : fan1=$($r.Fan1) rpm  fan2=$($r.Fan2) rpm  (raw $($r.Raw))"
$t = Get-Temps
"Temps: CPU=$($t.CPU) C  GPU=$($t.GPU)  CPAD=$($t.CPAD)  GPAD=$($t.GPAD)  (raw $($t.Raw))"

if ($script:Ec) {
    $regs = [ordered]@{
        0x00 = 'MVER'; 0x01 = 'SVER'; 0x02 = 'KBDV'; 0x03 = 'TVER'
        0x31 = 'FCMO mode'; 0x32 = 'FCMI mode req'; 0x33 = 'FAN1 cmd'; 0x34 = 'FAN2 cmd'
        0x35 = 'FN1L rpm hi'; 0x36 = 'FN1H rpm lo'; 0x37 = 'FN2L rpm hi'; 0x38 = 'FN2H rpm lo'
        0x3E = 'SEF flags'; 0x3F = 'OSD0'; 0x4A = 'ACTY'; 0x4B = 'WTYP'
        0x70 = 'CPUT'; 0x71 = 'GPUT'; 0x72 = 'CPAD'; 0x73 = 'GPAD'
    }
    $first = $true
    # NB: never index an [ordered] dictionary with an [int]: PowerShell picks the positional indexer.
    foreach ($entry in $regs.GetEnumerator()) {
        $off = [int]$entry.Key
        $b = Read-EcByte $off
        if ($first) { "EC registers (ReadECReg raw reply example: '$($b.Raw)'):"; $first = $false }
        $val = if ($null -ne $b.Value) { '0x{0:X2} ({0})' -f $b.Value } else { "? raw='$($b.Raw)'" }
        '  EC[0x{0:X2}] {1,-13} = {2}' -f $off, $entry.Value, $val
    }
}

if ($DumpEc -and $script:Ec) {
    'EC ACPI RAM dump (group 4 = 0xFE0B0400):'
    '      ' + ((0..15 | ForEach-Object { '{0:X2}' -f $_ }) -join ' ')
    for ($row = 0; $row -lt 16; $row++) {
        $cells = for ($col = 0; $col -lt 16; $col++) {
            $b = Read-EcByte ($row * 16 + $col)
            if ($null -ne $b.Value -and $b.Status -eq 0) { '{0:X2}' -f $b.Value } else { '??' }
        }
        '  {0:X2}: {1}' -f ($row * 16), ($cells -join ' ')
    }
}

if ($Benchmark) {
    $n = 50
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $n; $i++) { $null = Get-FanRpm }
    $sw.Stop()
    'Benchmark: GetFanControl, reused CIM instance: {0:N1} ms/call' -f ($sw.Elapsed.TotalMilliseconds / $n)
    try {
        # the exact path string ControlCenter uses: single-quoted key, backslashes as-is
        $path = "PowerSwitchInterface.InstanceName='" + $script:Ps.InstanceName + "'"
        $m = 10
        $sw.Restart()
        for ($i = 0; $i -lt $m; $i++) {
            # exactly what ControlCenter does for every single call
            $svc = [Runtime.InteropServices.Marshal]::BindToMoniker('winmgmts:/root/WMI')
            $obj = $svc.Get($path)
            $in = $obj.Methods_.Item('GetFanControl').InParameters.SpawnInstance_()
            $in.Properties_.Item('FanNumber').Value = 1
            $null = $svc.ExecMethod($path, 'GetFanControl', $in)
        }
        $sw.Stop()
        'Benchmark: GetFanControl, ControlCenter style (new connection each call): {0:N1} ms/call' -f ($sw.Elapsed.TotalMilliseconds / $m)
    }
    catch { "Benchmark (ControlCenter style) skipped: $($_.Exception.Message)" }
}

if ($TestFan -ge 0) {
    $fanCount = if ($f[2] -eq 2) { 2 } else { 1 }
    Write-Host "TestFan: holding $fanCount fan(s) at $TestFan % for 10 s, then AUTO." -ForegroundColor Yellow
    try {
        foreach ($fan in 1..$fanCount) {
            $res = (Invoke-Bios SetFanControl @{ FanNumber = [byte]$fan; FanDuty = [byte]$TestFan }).ResultStatus
            "  SetFanControl(fan=$fan, duty=$TestFan) -> $res"
        }
        for ($s = 1; $s -le 10; $s++) {
            Start-Sleep -Seconds 1
            $r = Get-FanRpm
            $t = Get-Temps
            $cmd = Read-EcByte 0x33
            $cmdText = if ($cmd -and $null -ne $cmd.Value) { '0x{0:X2}' -f $cmd.Value } else { '?' }
            '  t+{0,2}s  fan1={1,5} rpm  fan2={2,5} rpm  cpu={3} C  EC[0x33]={4}' -f $s, $r.Fan1, $r.Fan2, $t.CPU, $cmdText
        }
    }
    finally {
        foreach ($fan in 1, 2) { $null = Invoke-Bios SetFanControl @{ FanNumber = [byte]$fan; FanDuty = [byte]101 } }
        Write-Host 'Fans restored to AUTO (101).' -ForegroundColor Green
    }
}

if ($SweepFan) {
    $steps = 100, 70, 50, 30, 20, 0
    Write-Host ('SweepFan: fan1 at {0} %, 6 s each, then AUTO. Aborts to AUTO if CPU >= 85 C.' -f ($steps -join ' / ')) -ForegroundColor Yellow
    try {
        :sweep foreach ($duty in $steps) {
            $res = (Invoke-Bios SetFanControl @{ FanNumber = [byte]1; FanDuty = [byte]$duty }).ResultStatus
            "  duty $duty %  (SetFanControl -> $res)"
            for ($s = 1; $s -le 6; $s++) {
                Start-Sleep -Seconds 1
                $r = Get-FanRpm
                $t = Get-Temps
                '    t+{0}s  fan1={1,5} rpm  cpu={2} C  EC[0x33]={3}' -f $s, $r.Fan1, $t.CPU, (Format-EcByte (Read-EcByte 0x33))
                if ($t.CPU -ge 85) {
                    Write-Host '  CPU >= 85 C, aborting the sweep' -ForegroundColor Red
                    break sweep
                }
            }
        }
    }
    finally {
        foreach ($fan in 1, 2) { $null = Invoke-Bios SetFanControl @{ FanNumber = [byte]$fan; FanDuty = [byte]101 } }
        Write-Host 'Fans restored to AUTO (101). Watching the EC take over:' -ForegroundColor Green
    }
    for ($s = 1; $s -le 6; $s++) {
        Start-Sleep -Seconds 1
        $r = Get-FanRpm
        '    auto t+{0}s  fan1={1,5} rpm  EC[0x33]={2}  EC[0x34]={3}' -f $s, $r.Fan1, (Format-EcByte (Read-EcByte 0x33)), (Format-EcByte (Read-EcByte 0x34))
    }
}
