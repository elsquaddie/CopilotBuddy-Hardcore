# Fallback for a paused BotBase, where the normal session mailbox is not polled.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$HostNumber,
    [Parameter(Mandatory)][long]$StartTicks,
    [Parameter(Mandatory)][int]$GameNumber
)
$ErrorActionPreference='Stop'
$lab=Split-Path -Parent $PSScriptRoot
$expected=(Resolve-Path -LiteralPath (Join-Path $lab 'builds\agent-client\CopilotBuddy.exe')).Path
$process=Get-Process -Id $HostNumber -ErrorAction SilentlyContinue
if(!$process){exit 0}
if($process.ProcessName -ne 'CopilotBuddy' -or $process.Path -ne $expected -or
    $process.StartTime.ToUniversalTime().Ticks -ne $StartTicks){exit 11}
$client=Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $HostNumber"
if($client.ExecutablePath -ne $expected -or $client.CommandLine -notmatch "(?:^|\s)/pid=$GameNumber(?:\s|$)"){exit 12}
if(!$process.CloseMainWindow()){exit 13}
if(!$process.WaitForExit(12000)){exit 14}
exit 0
