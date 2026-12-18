"""Audit fight outcomes from the local BuddyLab event exports."""

import argparse
import json
import os
from collections import Counter
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path


DATASETS = Path(__file__).resolve().parents[1] / "datasets"
SERIES_START = int(datetime.fromisoformat("2026-12-13T01:11:13+04:00").timestamp())
NIGHT_END = int(datetime.fromisoformat("2026-12-13T04:46:44+04:00").timestamp())
EXPERIMENT_SOURCES = {"directed", "staged", "caster", "equal_pair", "equal_caster"}
EXPERIMENT_EVENTS = {"training_control_invite", "training_control_spawn", "training_caster_begin", "training_caster_end",
                     "training_equal_stage", "training_equal_rejected"}


@dataclass(slots=True)
class Fight:
    features: tuple[bool, int] | None = None
    build: str | None = None
    initial: int = 0
    peak: int = 0

    def observe(self, row):
        if self.features is None and row["after"] > 0 and row["id"] > 0 and row["before"] > 0:
            self.initial = row["after"]
            self.build = row.get("build")
            difference = min(1, max(-2, row["before"] - row["level"]))
            self.features = self.initial > 1, difference
        if self.features is not None:
            self.peak = max(self.peak, row["after"])

    @property
    def growth(self):
        return self.peak > self.initial


@dataclass
class Audit:
    active: dict[int, Fight] = field(default_factory=dict)
    groups: dict[int, Counter] = field(default_factory=dict)
    confirmed: int = 0
    growth: int = 0
    deaths: int = 0
    events: Counter = field(default_factory=Counter)
    closed_without_contact: int = 0
    interrupted: int = 0
    ends_without_start: int = 0
    starts: Counter = field(default_factory=Counter)
    builds: dict = field(default_factory=dict)
    build_outcomes: dict[str, Counter] = field(default_factory=dict)
    directed_experiment: bool = False

    def close(self, guid, death):
        fight = self.active.pop(guid, None)
        if fight is None:
            self.ends_without_start += not death
        elif fight.features is None:
            self.closed_without_contact += 1
        else:
            self.groups.setdefault(guid, Counter())[fight.features, fight.growth] += 1
            self.confirmed += 1
            self.growth += fight.growth
            self.deaths += death
            if fight.build:
                self.build_outcomes.setdefault(fight.build, Counter())[fight.growth] += 1

    def observe(self, row):
        guid, event = row["guid"], row["event"]
        build = row.get("build")
        if build:
            self.builds.setdefault(build, Counter())[event] += 1
        self.events[event] += 1
        if event in {"start", "training_ready"}:
            self.interrupted += self.active.pop(guid, None) is not None
            if event == "training_ready":
                key = guid, build, row["level"], row["map"], row["x"], row["y"], row["z"]
                self.starts[key] += 1
        elif event == "engaged":
            if guid not in self.active:
                self.active[guid] = Fight()
            self.active[guid].observe(row)
        elif event in {"combat_end", "death"}:
            self.close(guid, death=event == "death")


@dataclass
class EventStream:
    path: Path
    partial: bool = False

    def __iter__(self):
        with self.path.open("rb") as source:
            remaining = os.fstat(source.fileno()).st_size
            number = 0
            while remaining:
                line = source.readline(remaining)
                if not line:
                    raise ValueError(f"{self.path}: truncated while reading")
                remaining -= len(line)
                number += 1
                if not line.strip():
                    continue
                try:
                    yield json.loads(line)
                except (ValueError, UnicodeError) as exc:
                    if not remaining and not line.endswith(b"\n"):
                        self.partial = True
                        return
                    raise ValueError(f"{self.path}:{number}: {exc}") from exc


@dataclass
class Score:
    n: int = 0
    positive: int = 0
    frequency_error: float = 0
    flat_error: float = 0

    def add(self, train, test):
        if not train:
            return
        flat = sum(count for (_, growth), count in train.items() if growth) / train.total()
        for (key, growth), count in test.items():
            positive = train[key, True]
            estimate = (positive + 20 * flat) / (positive + train[key, False] + 20)
            self.n += count
            self.positive += count * growth
            self.frequency_error += count * (estimate - growth) ** 2
            self.flat_error += count * (flat - growth) ** 2

    def row(self, label):
        if not self.n:
            return f"| {label} | нет проверяемой выборки | — | — | — |"
        return (f"| {label} | {self.n} | {self.positive} | "
                f"{self.frequency_error / self.n:.6f} | {self.flat_error / self.n:.6f} |")


def combine(counters):
    total = Counter()
    for counts in counters:
        total.update(counts)
    return total


def by_character(audit):
    score = Score()
    total = combine(audit.groups.values())
    for test in audit.groups.values():
        score.add(total - test, test)
    return score


def count_row(label, audit):
    return (f"| {label} | {audit.confirmed} | {len(audit.groups)} | "
            f"{audit.growth} | "
            f"{audit.deaths} / {audit.events['death']} | "
            f"{audit.closed_without_contact} | {audit.ends_without_start} | "
            f"{audit.interrupted} / {len(audit.active)} | {audit.events['training_pull_timeout']} |")


def build_rows(training):
    for name, audit in training.items():
        for build, counts in sorted(audit.builds.items()):
            outcomes = audit.build_outcomes.get(build, Counter())
            yield (f"| {name} | {build} | {counts['training_ready']} | {outcomes.total()} | "
                   f"{outcomes[True]} | {counts['training_pull_timeout']} |")


def start_overlap(training, latest):
    before = combine(audit.starts for name, audit in training.items() if name != latest)
    after = training[latest].starts if latest else Counter()
    starts = before.total() + after.total()
    repeat = starts - len(before.keys() | after.keys())
    guids = {start[0] for start in before} & {start[0] for start in after}
    exact = len(set(before) & set(after))
    return starts, repeat, len(guids), exact


def read_training(root):
    training = {}
    partial = 0
    for path in sorted((root / "training").glob("*/events.jsonl")):
        stream = EventStream(path)
        audit = Audit()
        audit.directed_experiment = path.with_name("control-exercise").is_file()
        for row in stream:
            audit.observe(row)
            audit.directed_experiment |= (
                row["event"] in EXPERIMENT_EVENTS or row.get("control_source") in EXPERIMENT_SOURCES
            )
        training[path.parent.name] = audit
        partial += stream.partial
    return training, partial


def training_holdout(training):
    eligible = {name: audit for name, audit in training.items() if not audit.directed_experiment}
    latest = next((name for name in reversed(eligible) if eligible[name].confirmed), None)
    score = Score()
    if latest:
        train = combine(counts for name, audit in eligible.items() if name != latest
                        for counts in audit.groups.values())
        score.add(train, combine(eligible[latest].groups.values()))
    return eligible, latest, score


def overlap_summary(eligible, latest, score):
    starts, repeated, overlap_guids, overlap_exact = start_overlap(eligible, latest)
    summary = (f"В запусках без признаков управляемого вовлечения зарегистрировано {starts} подготовленных стартов. "
               f"Точная комбинация GUID, билда, уровня, карты и координат повторилась {repeated} раз.")
    if score.n:
        summary += (f" Отложенный запуск пересекается с предыдущими по {overlap_guids} GUID "
                    f"и {overlap_exact} точным стартовым комбинациям.")
        if overlap_guids or overlap_exact:
            summary += " Проверка включает повторно использованных персонажей или стартовые условия."
    return summary


def read_campaign(path):
    historical, campaign, night = Audit(), Audit(), Audit()
    stream = EventStream(path)
    for row in stream:
        timestamp = row["utc"]
        if timestamp < SERIES_START:
            historical.observe(row)
        else:
            campaign.observe(row)
            if timestamp <= NIGHT_END:
                night.observe(row)
    return historical, campaign, night, stream.partial


def audit_report(root):
    campaign_path = root / "server-observations" / "hardcore-events.jsonl"
    historical, campaign, night, partial = read_campaign(campaign_path)
    training, training_partial = read_training(root)
    history_score, campaign_score = by_character(historical), by_character(campaign)
    eligible, latest, training_score = training_holdout(training)
    observed_growth = any(score.positive for score in (history_score, campaign_score, training_score))
    growth_summary = ("Журнала хватает для пробной оценки риска дополнительного агро после первого контакта."
                      if observed_growth else
                      "В проверяемых выборках пока нет подтверждённых примеров дополнительного агро.")
    lines = [
        "# Хватит ли боевых наблюдений для обучения",
        "",
        f"{growth_summary} Для оценки риска смерти, выбора маршрута до боя и обучения боевой стратегии "
        "нужны отдельные наблюдения по этим задачам.",
        "",
        "Основная серия начинается 13 декабря 2026 в 01:11:13 по Самаре. "
        "Ночной срез приведён для сверки с опубликованной выгрузкой и входит в основную серию. "
        "В расчёте используется исходный журнал и отдельные учебные журналы. Производные CSV и вложенные копии не суммируются.",
        "",
        "| Источник | Подтв. бои | Персонажи | Рост числа врагов | Смерти в боях / в журнале | "
        "Закрыто без контакта | Концов без начала | Обрыв при сбросе / на конце файла | Таймауты начала боя |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|",
        count_row("Исторические прогоны", historical),
        count_row("Основная серия", campaign),
        count_row("В том числе ночной срез", night),
        *(count_row(f"{name} · управляемый эксперимент" if audit.directed_experiment else name, audit)
          for name, audit in training.items()),
        "",
        "Бой идёт от первого `engaged` до `combat_end` или `death`. "
        "Для подтверждённого контакта нужны положительное число нападающих, ID и уровень врага. "
        "Рост означает, что после подтверждённого контакта зарегистрировано больше одновременных нападающих. "
        "`start` и `training_ready` прерывают незакрытые бои. Таймаут сближения `training_pull_timeout` "
        "считается отдельно и не служит примером боя.",
        "",
        "## Проверка прогноза",
        "",
        "Сравниваются частота роста в группах по начальному числу врагов (один или несколько) и разнице уровней "
        "(≤−2, −1, 0, ≥1) и единая частота роста в обучении. Групповая оценка сглажена общей частотой с весом "
        "20 наблюдений. Использованы только признаки на момент контакта. Оценка Брайера меньше при более точных вероятностях.",
        "В учебном сравнении использованы запуски без управляемого вовлечения и упражнений с заклинателями. "
        "Признак упражнения в сохранённом режиме или журнале исключает весь запуск из обучения, "
        "проверки и расчёта пересечений.",
        "",
        "| Отложенная выборка | Боёв | С ростом | Брайер по группам | Брайер по общей частоте |",
        "|---|---:|---:|---:|---:|",
        history_score.row("История, по одному целому персонажу"),
        campaign_score.row("Основная серия, по одному целому персонажу"),
        training_score.row(f"Последний учебный запуск {latest or 'отсутствует'}"),
        "",
        overlap_summary(eligible, latest, training_score),
        "Версии правил основной серии менялись. Прогноз оценивается на наблюдавшихся боях.",
        "",
        "## Подтверждённые бои по учебным билдам",
        "",
        "| Запуск | Билд | Стартов | Боёв | С ростом | Таймаутов сближения |",
        "|---|---|---:|---:|---:|---:|",
        *build_rows(training),
        "",
        f"Неполных строк на конце входных файлов пропущено {partial + training_partial}. Обрывы исключены из оценки. "
        "Проверка относится к прогнозу следующего агро в зарегистрированном бою.",
    ]
    return "\n".join(lines) + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--datasets", type=Path, default=DATASETS)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    output = args.output or args.datasets / "encounter-audit.md"
    output.write_text(audit_report(args.datasets), encoding="utf-8")
    print(output)


if __name__ == "__main__":
    main()
