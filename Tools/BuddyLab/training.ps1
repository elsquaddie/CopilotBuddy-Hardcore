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
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$')]
    [string]$RotationSearch,
    [switch]$BattleExercise,
    [switch]$NaturalPull,
    [ValidatePattern('^[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}$')]
    [string]$RotationFrom,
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

if ($RotationSearch) {
    if ($BattleExercise -or $NaturalPull) { throw 'RotationSearch already uses a natural battle exercise.' }
    $BattleExercise = $true
}
if (($NaturalPull -or $RotationFrom) -and !$BattleExercise) { throw 'Use -BattleExercise for local B trials.' }
if ($BattleExercise -and ($Scenario -or $Speed)) { throw 'Use a restored field snapshot for B trials.' }
$exerciseFlags = @($BattleExercise, $ControlExercise, $StagedControlExercise, $CasterExercise, $EqualExercise, $DuelExercise, $MassExercise, $EliteExercise, $FieldExercise, $NoControlExercise).Where({ $_ })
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
        elseif ($RotationSearch) {
            $source = if ($RotationFrom) { $RotationFrom } else { 'none' }
            $search = & "$PSScriptRoot/tools/lab-risk-venv/Scripts/python.exe" -X utf8 -B "$PSScriptRoot/server/b5_launch.py" $RotationSearch $source
            if ($LASTEXITCODE -or $search -notmatch '^search:[a-zA-Z0-9_-]+:[a-f0-9]{64}:[a-f0-9]{64}:[0-8]:(none|[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8})$') {
                throw 'Invalid local B5 plan or rotation evidence.'
            }
            "--battle-exercise=$search"
        }
        elseif ($BattleExercise) {
            $mode = if ($NaturalPull) { 'natural' } else { 'matrix' }
            $choice = '0-0'
            if ($RotationFrom) {
                $python = "$PSScriptRoot/tools/lab-risk-venv/Scripts/python.exe"
            if (!(Test-Path -LiteralPath "$PSScriptRoot/datasets/b4/$RotationFrom-final")) {
                & $python -X utf8 -B "$PSScriptRoot/server/b_compare.py" $RotationFrom --tag final
                if ($LASTEXITCODE) { throw 'Could not evaluate the prior local rotation trial.' }
            }
            $choice = & $python -X utf8 -B "$PSScriptRoot/server/b_rotation.py" $RotationFrom
                if ($LASTEXITCODE -or $choice -notmatch '^(0-0|1-0|2-0|3-1|3-2)$') { throw 'Invalid local rotation evidence.' }
            } else { $RotationFrom = 'none' }
            "--battle-exercise=$($mode):$($RotationFrom):$choice"
        }
        elseif ($FieldExercise) { "--field-exercise=$FieldExercise" }
        else { '--no-control-exercise' }
}

Invoke-LabWsl -Script 'training.sh' -LabArguments $arguments
