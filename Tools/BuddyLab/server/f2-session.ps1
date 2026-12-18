#Requires -Version 7.4
[CmdletBinding()]
param([switch]$CheckOnly,[switch]$ImportOnly)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/native-lab.ps1"
$client = Join-Path $LabRoot 'clients/wow335a'
$dotnet = Join-Path $LabRoot 'tools/dotnet-win-x64/dotnet.exe'
$runner = Join-Path $LabRoot 'agent/DecisionTests/bin/Release/net10.0/DecisionTests.dll'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:BUDDYLAB_ROOT = $LabRoot

function Find-F2Lesson {
    $files = @(Get-ChildItem -Path "$client/WTF/Account/*/SavedVariables/F2Observer.lua" -File)
    if ($files.Count -gt 1) { throw 'Несколько журналов F2. Автоматическое объединение отключено.' }
    if ($files.Count -eq 1) { return $files[0] }
}

function Save-F2Report([string]$Previous) {
    $file = Find-F2Lesson
    if (!$file) { throw 'Не найден журнал F2. Нужны зелёная надпись F2 REC и штатный выход из игры.' }
    $hash = (Get-FileHash -LiteralPath $file.FullName).Hash
    if ($hash -eq $Previous) { throw 'В этой игре новых кадров F2 не было.' }
    $json = & $dotnet $runner --manual-session $file.FullName
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось проверить формат урока.' }
    if ($hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw 'Сеанс изменился во время импорта.' }
    $summary = $json | ConvertFrom-Json
    if ($summary.schema -notin 2,3,4 -or !$summary.frames) { throw 'Неожиданный отчёт F2.' }
    $dir = Join-Path $LabRoot 'datasets/f2'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $output = Join-Path $dir "lesson-$hash.json"
    [IO.File]::WriteAllText($output,$json,[Text.UTF8Encoding]::new($false))
    Write-Host "F2. Всего кадров $($summary.frames), предложений $($summary.proposals), расхождений $($summary.disagreements)."
    if ($summary.schema -eq 4) {
        $stats = $summary.defense
        Write-Host "Защита. Сопоставлено решений $($stats.responses.Count), расхождений $($stats.differences), сигналов отказа $($stats.failureSignals)."
    }
    Write-Host $output
}

if ($ImportOnly) { Save-F2Report ''; return }
if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw 'Сначала соберите DecisionTests Release.' }
if (Get-Process -Name Wow,CopilotBuddy -ErrorAction SilentlyContinue) {
    throw 'Закрой игру и Buddy перед отдельным локальным уроком.'
}
if (!(Get-LabDistro)) { throw 'Не найдена локальная лаборатория.' }
$status = Invoke-LabWsl -Script 'status-native.sh'
if ('listen=127.0.0.1:3724' -notin $status -or 'listen=127.0.0.1:8085' -notin $status) {
    Invoke-LabWsl -Script 'f2-local.sh' -LabArguments 'prepare'
    & "$LabRoot/start-server.ps1"
}
Invoke-LabWsl -Script 'f2-local.sh' -LabArguments 'check'
& "$PSScriptRoot/start-local-client.ps1" -CheckOnly
foreach ($port in 3724,8085) {
    $probe = [Net.Sockets.TcpClient]::new()
    try { $probe.Connect('127.0.0.1',$port) } finally { $probe.Dispose() }
}
$folder = Join-Path $client 'Interface/AddOns/F2Observer'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
# Validate the entire previous bundle before replacing any part. Load the manifest last.
$control = @(wsl.exe --distribution $LabDistro --user root --cd "$LabLinux/server" --exec python3 -B f2_control.py)
if ($LASTEXITCODE -or $control.Count -lt 4 -or $control[0] -cne 'local _, addon = ...' -or
    $control[1] -cne 'addon.Control = {' -or $control[-1] -cne '}') { throw 'Нет локального справочника контроля.' }
$last = 0
foreach ($line in $control[2..($control.Count-2)]) {
    if ($line -cnotmatch '^\[([1-9][0-9]{0,7})\]=[123],$' -or [int]$Matches[1] -le $last -or
        [int]$Matches[1] -gt 16777215) { throw 'Повреждён справочник контроля.' }
    $last = [int]$Matches[1]
}
$controlPath = Join-Path $LabRoot 'builds/f2-control.lua'
[IO.File]::WriteAllText($controlPath,($control -join "`n")+"`n",[Text.UTF8Encoding]::new($false))
$legacy = @{
    'Defense.lua' = 'B01A4DFFC49F3C4987FDEAD87DE41E2EEF365BA123712EAE0A78F85FE0C2B470'
    'Feral.lua' = '0405592ED697EEDD65C0626BA99BA3EFD3C6905FD7A369116CD6EADF96D15EE8'
    'F2Observer.lua' = '70FB8C91F3C96B087FF8F258044C208832DE08C83E4C7B843F11700D1CFAA0F8','E4244248AC1CFD53D0C24A37610638DC69DDE93A1A37D2B64DA49F85C425E90E'
    'F2Observer.toc' = '1E8B13FB63E9DBF6C1794C7592BAAE06F3A27DD595A0CE722CC3D4A7876CC01D','CBEA1EF9AFDBAC8EB99F409E69880E0E382EE70F1FF58BB4172A13240ADB4221'
}
if ((Get-Item -LiteralPath $folder).LinkType) { throw 'Каталог аддона должен быть локальным.' }
$updates = foreach ($name in 'Feral.lua','Control.lua','Defense.lua','F2Observer.lua','F2Observer.toc') {
    $src = if ($name -eq 'Control.lua') { $controlPath } else { Join-Path $PSScriptRoot "F2Observer/$name" }
    $dest = Join-Path $folder $name
    $expected = (Get-FileHash -LiteralPath $src).Hash
    $item = Get-Item -LiteralPath $dest -Force -ErrorAction SilentlyContinue
    if ($item) {
        if ($item.LinkType -or $item.PSIsContainer) { throw 'Нужен обычный локальный файл F2.' }
        $actual = (Get-FileHash -LiteralPath $dest).Hash
        if ($actual -eq $expected) { continue }
        if ($actual -notin @($legacy[$name])) { throw 'Обнаружены локальные изменения F2Observer. Установка отменена.' }
    }
    [pscustomobject]@{Source=$src; Destination=$dest; Hash=$expected}
}
foreach ($update in $updates) {
    Copy-Item -LiteralPath $update.Source -Destination $update.Destination
    if ((Get-FileHash -LiteralPath $update.Destination).Hash -ne $update.Hash) {
        throw 'Не удалось подтвердить обновление F2Observer.'
    }
}
& $dotnet $runner --shadow-check
if ($LASTEXITCODE -ne 0) { throw 'Локальная проверка F2 не пройдена.' }
if ($CheckOnly) { Write-Host 'BuddyLab Local. Taurleaf. F2 готов.'; return }

$prior = Find-F2Lesson
$previous = if ($prior) { (Get-FileHash -LiteralPath $prior.FullName).Hash } else { '' }
if ($prior) {
    . "$PSScriptRoot/f2-archive.ps1"
    Start-F2LessonArchive $LabRoot $prior $previous $dotnet $runner
}
$game = & "$PSScriptRoot/start-local-client.ps1"
if (!$game.Id -or $game.Path -ne (Join-Path $client 'Wow.exe')) { throw 'Неверный клиент.' }
Write-Host 'Войди за Taurleaf в BuddyLab Local. Вверху экрана должна появиться зелёная надпись F2 REC.'
Write-Host 'В конце выйди из игры через меню. Не закрывай это окно до выхода.'
Add-Type -AssemblyName System.Windows.Forms
$dialog = [Windows.Forms.Form]::new()
try {
    $dialog.Text = 'BuddyLab Local  •  Taurleaf'
    $dialog.StartPosition = 'CenterScreen'
    $dialog.ClientSize = [Drawing.Size]::new(410,135)
    $dialog.TopMost = $true
    $label = [Windows.Forms.Label]::new()
    $label.SetBounds(16,12,385,52)
    $label.Text = "Только локальная учётная запись BuddyLab.`nНажми кнопку, чтобы увидеть данные для входа."
    $button = [Windows.Forms.Button]::new()
    $button.SetBounds(16,75,175,36)
    $button.Text = 'Показать данные'
    $button.Add_Click({
        if ($button.Text -eq 'Скрыть') {
            $label.Text = 'Данные скрыты.'
            $button.Text = 'Показать данные'
            return
        }
        $login = @(Invoke-LabWsl -Script 'test-account.sh' -LabArguments 'show-password')
        if ($login.Count -ne 2 -or $login[0] -cnotmatch '^username=BUDDYLAB[0-9A-F]{6}$' -or
            $login[1] -cnotmatch '^password=[0-9A-F]{12}$') { throw 'Нет данных локального входа.' }
        $label.Text = "Логин   $($login[0].Substring(9))`nПароль   $($login[1].Substring(9))"
        $button.Text = 'Скрыть'
    })
    $close = [Windows.Forms.Button]::new()
    $close.SetBounds(215,75,175,36)
    $close.Text = 'Закрыть подсказку'
    $close.Add_Click({ $dialog.Close() })
    $dialog.Controls.AddRange(@($label,$button,$close))
    [void]$dialog.ShowDialog()
} finally { $dialog.Dispose() }
Wait-Process -Id $game.Id -ErrorAction SilentlyContinue
Save-F2Report $previous
