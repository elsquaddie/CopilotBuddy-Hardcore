# BuddyLab Field

Field управляет одним тестовым друидом. [Правила проекта](RULES.md) описывают выбор цели, защиту и подтверждение результата. Проект расположен в Tools и собирается отдельно от CopilotBuddy.

| Компонент | Задача |
| --- | --- |
| [Bridge](agent/Bridge/Agent.cs) · x86 | Снимает состояние, сверяет актуальность решения и передаёт действие клиенту. |
| [Player](agent/Player/Director.cs) · x64 | Выбирает задачу, оценивает угрозы, рассчитывает маршрут, бой и отход. |
| [Contract](agent/Contract.cs) | Задаёт общие проверки дальности, риска начала боя и пути отхода. |
| [Field.ps1](agent/Field.ps1) | Собирает модули, запускает офлайн-проверки и управляет локальным экземпляром. |

## Проверка без игры

Внешняя рабочая папка BuddyLab содержит SDK .NET 10 x64 и x86, сборку DotRecast, ссылки Windows SDK, локальные карты, данные мира и записи для Replay. Они не входят в Git. Переменная `BUDDYLAB_ROOT` должна указывать на эту папку, а `BUDDY_HOME` на локальную сборку CopilotBuddy с папкой mmaps. Команды выполняются из корня CopilotBuddy-Hardcore в PowerShell.

```powershell
$lab = $env:BUDDYLAB_ROOT
$buddy = $env:BUDDY_HOME
$env:BUDDYLAB_MAPS = Join-Path $buddy 'mmaps'
$env:DOTNET_CLI_HOME = Join-Path $lab 'tools/dotnet-home-navprobe'
$x64 = Join-Path $lab 'tools/dotnet-win-x64/dotnet.exe'
$x86 = Join-Path $lab 'tools/dotnet-win-x86/dotnet.exe'
$win = Join-Path $lab 'builds/nuget-cache/microsoft.windows.sdk.net.ref/10.0.19041.57/lib/net8.0'
$recast = Join-Path $lab 'repositories/navigation/ikpil--DotRecast/src/DotRecast.Detour/bin/Release/net10.0'
$agent = 'Tools/BuddyLab/agent'
& $x64 build "$agent/Player" -c Release "-p:WindowsRef=$win" "-p:RecastDir=$recast" -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Player build failed' }
& $x86 build "$agent/Bridge" -c Release "-p:BuddyHome=$buddy" -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Bridge build failed' }
foreach ($mode in 'index','replay','practice','ravine') {
    & $x64 "$agent/Player/bin/Release/net10.0/Player.dll" $mode
    if ($LASTEXITCODE) { throw "$mode failed" }
}
```

Индекс строится по локальной копии справочников AzerothCore в `repositories/game-cores/azerothcore--azerothcore-wotlk`. Replay читает ранее собранные снимки из `datasets/server-observations`. Для автономной проверки нужен профиль [q747](scenarios/q747-buddy-profile.xml) в каталоге scenarios рабочей лаборатории. Practice и Ravine используют навигационные данные. При первоначальной проверке обработано 12 снимков, пройдены два сценария Practice и три Ravine.

## Границы проверки

Скрипт Field.ps1 и адаптер рассчитывают пути относительно установленной лаборатории. Для действующего экземпляра синхронизируй исходники agent, experiments и scenarios с соответствующими каталогами внешней BuddyLab и собирай оттуда. Записи сеансов, игровые данные, настройки, клиент и сборки хранятся вне репозитория.

При нападении обездвиженный противник остаётся угрозой. В защите учитывается полная дальность заклинания. Перед началом боя действует дополнительный запас. На сохранённых кадрах проверены отказ от боя рядом с группой и более раннее решение об отходе. Проверка на записях не подтверждает исполнение команд или выживание в игре. В последнем выезде персонаж погиб. После исправлений живой запуск не выполнялся.
