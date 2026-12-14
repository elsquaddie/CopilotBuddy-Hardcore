[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Setup', 'Build', 'Start', 'Status', 'Speed', 'Stop', 'Snapshot', 'Restore', 'SeedMass', 'Reset')]
    [string]$Action = 'Start',
    [Parameter(Position = 1)]
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$')]
    [string]$Name,
    [string]$Scenario,
    [ValidateRange(1, 100)]
    [int]$Speed,
    [switch]$ControlExercise,
    [switch]$StagedControlExercise,
    [switch]$CasterExercise,
    [switch]$EqualExercise,
    [switch]$DuelExercise,
    [switch]$MassExercise,
    [switch]$EliteExercise,
    [ValidatePattern('^[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}$')]
    [string]$FieldExercise,
    [switch]$NoControlExercise
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/server/native-lab.ps1"

$arguments = @(if ($Action -eq 'SeedMass') { 'seed-mass' } else { $Action.ToLowerInvariant() })
if ($Action -in 'Snapshot', 'Restore', 'SeedMass') {
    if (!$Name) { throw "$Action requires a snapshot name." }
    $arguments += $Name
} elseif ($Name) {
    throw 'A snapshot name requires Snapshot, Restore or SeedMass.'
}

if ($Action -eq 'Speed') {
    if (!$Speed -or $Scenario) { throw 'Speed requires a target from 1 to 100.' }
    $arguments += "$Speed"
} elseif ($Scenario -or $Speed) {
    if ($Action -ne 'Start') { throw 'Scenario and Speed require Start.' }
    if (!$Scenario) {
        $file = if ($MassExercise -or $EliteExercise -or $FieldExercise) { 'mass.json' } else { 'druids.json' }
        $Scenario = "$LabLinux/server/training/$file"
    }
    if (!$Scenario.StartsWith('/')) {
        $path = (Resolve-Path -LiteralPath $Scenario).ProviderPath
        if ($path -notmatch '^([A-Za-z]):\\(.*)$') { throw 'The scenario requires a local drive path or an absolute WSL path.' }
        $Scenario = '/mnt/' + $Matches[1].ToLowerInvariant() + '/' + $Matches[2].Replace('\', '/')
    }
    $arguments += $Scenario
    if ($Speed) { $arguments += "$Speed" }
}

$exerciseFlags = @($ControlExercise, $StagedControlExercise, $CasterExercise, $EqualExercise, $DuelExercise, $MassExercise, $EliteExercise, $FieldExercise, $NoControlExercise).Where({ $_ })
if ($exerciseFlags.Count) {
    if ($Action -ne 'Start') { throw 'Control exercise options require Start.' }
    if ($exerciseFlags.Count -gt 1) { throw 'Specify only one control exercise option.' }
    $arguments += if ($ControlExercise) { '--control-exercise' }
        elseif ($StagedControlExercise) { '--staged-control-exercise' }
        elseif ($CasterExercise) { '--caster-exercise' }
        elseif ($EqualExercise) { '--equal-exercise' }
        elseif ($DuelExercise) { '--duel-exercise' }
        elseif ($MassExercise) { '--mass-exercise' }
        elseif ($EliteExercise) { '--elite-exercise' }
        elseif ($FieldExercise) { "--field-exercise=$FieldExercise" }
        else { '--no-control-exercise' }
}

Invoke-LabWsl -Script 'training.sh' -LabArguments $arguments
