param(
    [Parameter(Mandatory)][string]$Directory,
    [int]$ParentId = 0,
    [switch]$Once,
    [switch]$DryRun,
    [string]$MockChoice = ''
)

$ErrorActionPreference = 'Stop'
$requestPath = Join-Path $Directory 'leveling-request.json'
$responsePath = Join-Path $Directory 'leveling-response.json'
$seenPath = Join-Path $Directory 'leveling-advisor-seen.json'
$statusPath = Join-Path $Directory 'leveling-advisor-status.txt'
$utf8 = [System.Text.UTF8Encoding]::new($false)

function Set-AdvisorStatus([string]$status) {
    try { [IO.File]::WriteAllText($statusPath, $status, $utf8) } catch { }
}

function Read-Offer {
    try {
        $file = Get-Item -LiteralPath $requestPath
        if ($file.Length -gt 16384) { return }
        $raw = [IO.File]::ReadAllText($file.FullName)
        $o = $raw | ConvertFrom-Json
        $id = [guid]$o.Id
        $expiry = [DateTimeOffset]$o.ExpiresAt
        $remaining = ($expiry - [DateTimeOffset]::UtcNow).TotalSeconds
        if ($id -eq [guid]::Empty -or $remaining -le 0 -or $remaining -gt 12.5) { return }
        if (($o.Level -isnot [int] -and $o.Level -isnot [long]) -or $o.Level -lt 1 -or $o.Level -gt 255) { return }
        foreach ($n in @($o.Map, $o.Zone, $o.ActiveQuest)) {
            if ($n -isnot [int] -and $n -isnot [long]) { return }
            if ($n -lt 0 -or $n -gt [uint32]::MaxValue) { return }
        }
        $options = @($o.Options)
        if ($options.Count -lt 2 -or $options.Count -gt 16) { return }
        $choices = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $clean = @()
        foreach ($option in $options) {
            if ($option.Choice -isnot [string] -or $option.Choice -cnotmatch '^[a-z][a-z0-9_]{0,47}$' -or -not $choices.Add($option.Choice)) { return }
            if ($option.QuestId -isnot [int] -and $option.QuestId -isnot [long]) { return }
            if ($option.QuestId -lt 0 -or $option.QuestId -gt [uint32]::MaxValue) { return }
            if (($option.QuestLevel -isnot [int] -and $option.QuestLevel -isnot [long]) -or $option.QuestLevel -lt 0 -or $option.QuestLevel -gt 255) { return }
            if (($option.WorkOrder -isnot [int] -and $option.WorkOrder -isnot [long]) -or $option.WorkOrder -lt 0 -or $option.WorkOrder -gt [int]::MaxValue) { return }
            if ($option.Description -isnot [string] -or $option.Description.Length -gt 200 -or $option.Description -match '[\r\n\p{C}]') { return }
            $clean += @{ choice = $option.Choice; quest_id = $option.QuestId; quest_level = $option.QuestLevel; work_order = $option.WorkOrder; description = $option.Description }
        }
        return @{ Id = $id.ToString(); Expires = $expiry; Raw = $raw; Choices = $choices; Level = $o.Level; Map = $o.Map; Zone = $o.Zone; ActiveQuest = $o.ActiveQuest; Options = $clean }
    } catch { return }
}

function Get-ApiKey {
    $key = [Environment]::GetEnvironmentVariable('OPENAI_API_KEY', 'Process')
    if ([string]::IsNullOrWhiteSpace($key)) { $key = [Environment]::GetEnvironmentVariable('OPENAI_API_KEY', 'User') }
    if ([string]::IsNullOrWhiteSpace($key) -and $env:LOCALAPPDATA) {
        $path = Join-Path $env:LOCALAPPDATA 'CopilotBuddy\Secrets\openai-api-key.txt'
        if (Test-Path -LiteralPath $path -PathType Leaf) { $key = [IO.File]::ReadAllText($path) }
    }
    if ($key) { return $key.Trim() }
}

function Invoke-Offer($offer) {
    $choices = @($offer.Options | ForEach-Object { @{ value = $_.choice; description = $_.description } })
    $body = @{
        model = 'gpt-6-luna'
        input = (@{ level = $offer.Level; map = $offer.Map; zone = $offer.Zone; active_quest = $offer.ActiveQuest; options = $offer.Options } | ConvertTo-Json -Depth 6 -Compress)
        questions = @(@{ type = 'choice'; name = 'leveling'; instructions = 'Select one offered long-term goal, considering quest level and work order. Choose only a listed option.'; choices = $choices })
    } | ConvertTo-Json -Depth 8 -Compress
    if ($DryRun) { $choice = $MockChoice }
    else {
        $key = Get-ApiKey
        if ([string]::IsNullOrWhiteSpace($key)) { Set-AdvisorStatus 'missing_key'; return }
        try {
            $result = Invoke-RestMethod -Uri 'https://api.openai.com/v1/decisions' -Method Post -Headers @{ Authorization = "Bearer $key" } -ContentType 'application/json' -Body $body -TimeoutSec 6 -MaximumRedirection 0
            $answers = @($result.answers | Where-Object { $_.name -ceq 'leveling' })
            if ($answers.Count -ne 1 -or $answers[0].type -cne 'choice') { return }
            $choice = $answers[0].choice
        } catch {
            $status = $_.Exception.Response.StatusCode
            if ($status) { Set-AdvisorStatus "http_$([int]$status)" } else { Set-AdvisorStatus 'request_failed_or_timeout' }
            return
        }
    }
    if ($choice -isnot [string] -or -not $offer.Choices.Contains($choice) -or [DateTimeOffset]::UtcNow -ge $offer.Expires) { return }
    $current = Read-Offer
    if (-not $current -or $current.Raw -cne $offer.Raw) { return }
    $temp = "$responsePath.$PID.tmp"
    try {
        [IO.File]::WriteAllText($temp, (@{ Id = $offer.Id; Choice = $choice } | ConvertTo-Json -Compress), $utf8)
        [IO.File]::Move($temp, $responsePath, $true)
        Set-AdvisorStatus 'reply_written'
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -ErrorAction SilentlyContinue } }
}

if (-not (Test-Path -LiteralPath $Directory -PathType Container)) { exit 0 }
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($utf8.GetBytes([IO.Path]::GetFullPath($Directory).ToUpperInvariant())))
$mutex = [Threading.Mutex]::new($false, "Local\CopilotBuddy-Leveling-$hash")
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { exit 0 }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    try { if (Test-Path -LiteralPath $seenPath) { foreach ($id in @((Get-Content -LiteralPath $seenPath -Raw | ConvertFrom-Json))) { [void]$seen.Add([string]$id) } } } catch { }
    $parent = if ($ParentId -gt 0) { Get-Process -Id $ParentId -ErrorAction SilentlyContinue } else { $null }
    if ($ParentId -gt 0 -and -not $parent) { exit 0 }
    do {
        if ($parent -and $parent.HasExited) { break }
        $offer = Read-Offer
        if ($offer -and $seen.Add($offer.Id)) {
            # Persist before the network call so a restart cannot repeat it.
            try {
                $seenTemp = "$seenPath.$PID.tmp"
                [IO.File]::WriteAllText($seenTemp, (ConvertTo-Json -InputObject @($seen) -Compress), $utf8)
                [IO.File]::Move($seenTemp, $seenPath, $true)
                Invoke-Offer $offer
            } catch { Set-AdvisorStatus 'local_error' }
        }
        if (-not $Once) { Start-Sleep -Milliseconds 400 }
    } while (-not $Once)
} finally {
    if ($owned) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
