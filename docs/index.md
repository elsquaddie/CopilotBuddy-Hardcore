# Карта харнесса

| Задача | Куда смотреть |
| --- | --- |
| Продолжить разработку автономного друида и проверить прогресс | [План BuddyLab, этапы A–F и журнал](../Tools/BuddyLab/reports/56-MASTER-PLAN.md) |
| Запустить Windows x86 и выбрать профиль | [Инструкция к альфе](../HARDCORE-WINDOWS.md) |
| Найти обычный квестовый движок | [QuestBot](../Bots/Quest/QuestBot.cs), [исполнение дерева](../Styx/Logic/BehaviorTree/TreeRoot.cs) |
| Разобраться, почему Hardcore не начал действие | [Архитектура Hardcore](hardcore.md) и [разбор журнала](verification.md#журнал) |
| Настроить выбор Decisions при тупике и проверить результат | [Decisions при тупиках](hardcore-decisions.md) |
| Собрать BuddyLab Field и проверить решения без игры | [Модули и офлайн-проверки](../Tools/BuddyLab/README.md) |
| Воспроизвести сравнение боевой политики и Decisions | [Офлайн-проверка решений](hardcore-offline.md) |
| Проверить прямое агро, связанные группы и цепочки помощи | [Оценка угроз перед пулом](hardcore-threats.md) |
| Изменить проверку шага или пути отхода | [Правила Hardcore](../Bots/Hardcore/HardcorePolicy.cs), [навигатор](../Styx/Logic/Pathing/Navigator.cs), [нативные вызовы](../Tripper/Navigation/NativeMethods.cs) |
| Изменить генерацию профилей или состав ZIP | [Упаковка и профили](../Tools/HardcoreRelease/package.py) |
| Проверить изменение | [Сборка и приёмка](verification.md), [проверки политики](../Tools/HardcoreDruidTests/Program.cs) |

Корневой [AGENTS.md](../AGENTS.md) указывает входы. Подробности добавляй сюда или в страницу конкретной области. Решения о поведении сверяй с кодом и прикладывай воспроизводимую проверку.

Организация карты следует статье [Harness engineering, OpenAI, 11 февраля 2026](https://openai.com/index/harness-engineering/).
