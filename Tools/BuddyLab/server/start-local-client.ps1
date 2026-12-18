[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Buddy, [switch]$Elevated, [switch]$Quest747, [switch]$Catalog)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/native-lab.ps1"
if ($Elevated -and !$Buddy) { throw 'Elevated is supported for Buddy only.' }
if ($Quest747 -and !$Buddy) { throw 'Quest747 requires Buddy.' }
if ($Catalog -and (!$Buddy -or $Quest747)) { throw 'Catalog requires Buddy and cannot be combined with Quest747.' }
if (!(Get-LabDistro)) { throw 'The dedicated E: server is unavailable.' }
$linuxStatus = Invoke-LabWsl -Script 'status-native.sh'
if ('listen=127.0.0.1:3724' -notin $linuxStatus -or 'listen=127.0.0.1:8085' -notin $linuxStatus) {
    throw 'Start the dedicated loopback auth and world servers first.'
}

$manifest = Get-Content -Raw -LiteralPath (Join-Path $LabRoot 'clients/client-manifest.json') | ConvertFrom-Json
$client = Join-Path $LabRoot 'clients/wow335a'
$exe = Join-Path $client 'Wow.exe'
$hash = $manifest.files | Where-Object path -eq 'Wow.exe' | Select-Object -First 1 -ExpandProperty sha256
if ($manifest.version -ne '3.3.5.12340' -or !$hash -or (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $hash) {
    throw 'The E: lab executable does not match the verified build 12340.'
}
foreach ($file in 'realmlist.wtf','Data/realmlist.wtf','Data/ruRU/realmlist.wtf') {
    $settings = Get-Content -LiteralPath (Join-Path $client $file) | Where-Object { $_ -match '\S' }
    if (!$settings -or ($settings | Where-Object { $_ -notmatch '^\s*set\s+(realmlist|patchlist)\s+"?127\.0\.0\.1"?\s*$' })) {
        throw "Unexpected endpoint in lab client $file."
    }
}
$configEndpoints = @(Get-Content -LiteralPath (Join-Path $client 'WTF/Config.wtf') | Where-Object {
    $_ -match '^\s*SET\s+(realmlist|patchlist|portal)\s+'
})
if ($configEndpoints.Count -lt 3 -or ($configEndpoints | Where-Object { $_ -notmatch '^\s*SET\s+(realmlist|patchlist|portal)\s+"127\.0\.0\.1"\s*$' })) {
    throw 'Unexpected or missing endpoint in the lab client Config.wtf.'
}

$running = @(Get-Process -Name Wow -ErrorAction SilentlyContinue)
if ($running | Where-Object Path -ne $exe) { throw 'A WoW process outside the E: lab is running.' }
if ($CheckOnly) { return }
$runtime = Join-Path $PSScriptRoot 'client-runtime'
$local = Join-Path $runtime 'local'
$roaming = Join-Path $runtime 'roaming'
$temporary = Join-Path $runtime 'tmp'
New-Item -ItemType Directory -Force -Path $local,$roaming,$temporary | Out-Null
$environment = @{LOCALAPPDATA=$local; APPDATA=$roaming; TMP=$temporary; TEMP=$temporary}
if (!$Buddy) {
    if ($running.Count -eq 1) { $running[0] | Select-Object Id,Path; return }
    if ($running.Count -gt 1) { throw 'More than one lab WoW process is already running.' }
    Start-Process -FilePath $exe -WorkingDirectory $client -WindowStyle Normal -Environment $environment -PassThru |
        Select-Object Id,Path
    return
}

if ($running.Count -ne 1) { throw 'Buddy requires exactly one verified E: lab WoW process.' }
$buddyFolder = Join-Path $LabRoot 'repositories/bots/elsquaddie--CopilotBuddy-Hardcore/output/win-x86'
if ($Quest747 -or $Catalog) {
    $asciiRuntime = if ($Catalog) { 'E:\BuddyLab-Catalog' } else { 'E:\BuddyLab-Q747' }
    foreach ($binary in 'CopilotBuddy.exe','CopilotBuddy.dll') {
        $baselineHash = (Get-FileHash -LiteralPath (Join-Path $buddyFolder $binary)).Hash
        if ((Get-FileHash -LiteralPath (Join-Path $asciiRuntime $binary)).Hash -ne $baselineHash) {
            throw "Q747 runtime does not match the verified lab build: $binary."
        }
    }
    $buddyFolder = $asciiRuntime
}
$environment['DOTNET_ROOT_X86'] = Join-Path $LabRoot 'tools/dotnet-win-x86'
$buddyExe = Join-Path $buddyFolder 'CopilotBuddy.exe'
$launch = @{FilePath=$buddyExe; WorkingDirectory=$buddyFolder; WindowStyle='Normal'; PassThru=$true}
if ($Quest747 -or $Catalog) {
    $profileFile = if ($Catalog) { Join-Path $buddyFolder 'Hardcore Profiles/Mulgore-catalog.xml' }
        else { Join-Path $LabRoot 'scenarios/q747-buddy-profile.xml' }
    $profile = (Get-Item -LiteralPath $profileFile).FullName
    $launch.ArgumentList = "/pid=$($running[0].Id) /loadprofile=`"$profile`" /botname=`"Hardcore - Balance Questing`""
}
if (!$Elevated) {
    Start-Process @launch -Environment $environment |
        Select-Object Id,Path
    return
}
$originalEnvironment = @{}
try {
    foreach ($name in $environment.Keys) {
        $originalEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    Start-Process @launch -Verb RunAs |
        Select-Object Id,@{Name='Path';Expression={$buddyExe}}
} finally {
    foreach ($name in $originalEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $originalEnvironment[$name], 'Process')
    }
}
