"""Reconstruct the last encounter for every life, including interrupted runs."""
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path
import json
import os
import sys
import tempfile


@dataclass
class Encounter:
    contact: dict | None = None
    peak: int = 0
    exit_start: dict | None = None
    potion: bool = False

    def observe(self, event):
        if event['event'] == 'engaged' and event['after']:
            self.contact = self.contact or event
            self.peak = max(self.peak, event['after'])
        elif event['event'] == 'withdraw' and self.exit_start is None:
            self.exit_start = event
        elif event['event'] == 'potion':
            self.potion = True

    def sites(self, death):
        # An escape can end far from where the pack was first pulled.
        if self.contact:
            yield self.contact
        yield death


class Memory:
    def __init__(self):
        self.active = defaultdict(Encounter)
        self.deaths = {}
        self.killers = {}

    def observe(self, event):
        guid, kind = event['guid'], event['event']
        if kind in ('combat_end', 'start', 'goal'):
            self.active.pop(guid, None)
        elif kind == 'killer':
            self.killers[guid] = event['id']
        elif kind == 'death':
            self.deaths.setdefault(guid, (event, self.active.pop(guid, Encounter())))
        else:
            self.active[guid].observe(event)

    def records(self):
        for guid, (death, combat) in self.deaths.items():
            for pos in combat.sites(death):
                yield (guid, pos['map'], pos['x'], pos['y'], pos['z'], death['level'], combat.peak)

    def save(self, directory):
        with tempfile.NamedTemporaryFile(mode='w', dir=directory, delete=False) as tmp:
            for row in self.records():
                print(*row, sep='\t', file=tmp)
        os.chmod(tmp.name, 0o644)
        os.replace(tmp.name, directory / 'risk.tsv')

    def details(self, guid):
        death, fight = self.deaths[guid]
        peak = str(fight.peak) if fight.peak else 'нет данных'
        retreat = 'нет записи'
        if fight.exit_start:
            retreat = f"за {death.get('world', death['utc']) - fight.exit_start.get('world', fight.exit_start['utc'])} с, {fight.exit_start['hp']} HP"
        killer = self.killers.get(guid)
        result = f"Максимум нападавших — {peak}. Отход — {retreat}."
        return result + (f" Последний удар нанёс NPC {killer}." if killer else "")


def rebuild(directory):
    memory = Memory()
    source = directory / 'events.jsonl'
    if source.exists():
        with source.open('rb') as stream:
            for line in stream:
                if line.endswith(b'\n'):
                    memory.observe(json.loads(line))
    memory.save(directory)
    print('Loaded', len(memory.deaths), 'previous deaths into the risk map')


if __name__ == '__main__':
    rebuild(Path(sys.argv[1]))
