[CmdletBinding()]
param([switch]$DatabaseOnly, [switch]$AuthOnly, [switch]$Playerbots, [switch]$Leveling, [switch]$Hardcore,
      [ValidateRange(1,100)][int]$Speed)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/server/native-lab.ps1"
if ($DatabaseOnly -and $AuthOnly) { throw 'DatabaseOnly and AuthOnly are separate startup modes.' }
if ($Speed -and (!$Hardcore -or $AuthOnly -or $DatabaseOnly)) { throw 'Speed requires -Playerbots -Hardcore with a world.' }
if ($Hardcore) { $Leveling = $true }
if ($Leveling -and !$Playerbots) { throw 'Leveling requires the isolated Playerbots world.' }
$profile = if ($Hardcore) { 'hardcore' } elseif ($Leveling) { 'leveling' } else { 'default' }
$mode = if ($DatabaseOnly) { 'database' } elseif ($AuthOnly) { 'auth' } else { 'world' }
$variant = if ($Playerbots) { 'playerbots' } else { 'baseline' }
Invoke-LabWsl -Script 'server-native.sh' -LabArguments @('start', $mode, $variant, $profile)

if ($Speed) { Invoke-LabWsl -Script 'simulation-speed.sh' -LabArguments @("$Speed") }

if (!$DatabaseOnly) {
    $ports = if ($Playerbots) { @(13724,18085) } else { @(3724,8085) }
    if ($AuthOnly) { $ports = @($ports[0]) }
    foreach ($port in $ports) {
        $socket = [Net.Sockets.TcpClient]::new()
        try {
            $socket.Connect('127.0.0.1', $port)
            "Windows can reach 127.0.0.1:$port"
        } finally {
            $socket.Dispose()
        }
    }
    if ($Leveling -and !$AuthOnly) {
        Invoke-LabWsl -Script 'record-leveling.sh'
        Invoke-LabWsl -Script 'record-leveling.sh' -LabArguments @('progress')
    }
}
