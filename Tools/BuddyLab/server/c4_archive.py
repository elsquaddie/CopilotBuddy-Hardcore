"""C4 offline field traces. The logger samples reports, not every observation.

frame.Time is the monotonic read start in seconds. Last.At is the local
command receipt, never proof of an in-game result. A Seq gap can reflect
intentional report suppression. Neither a hidden attack nor a hidden response
can be timed. All duration summaries use milliseconds.
"""
import json
from dataclasses import dataclass, field
from math import isfinite

from c4_stats import summary


STAMPS = ('005135', '005953', '010309', '011514', '012241', '013028', '013716', '014725')
DIRECT = {('Cast', 'cast'), ('Melee', 'melee')}
DEFENSE = {('Heal', 'heal'), ('Stomp', 'stomp'), ('Escape', 'walk')}


def _number(value):
    if type(value) not in (int, float) or not isfinite(value) or value < 0:
        raise ValueError('invalid field recording time')
    return value


def _stamp(frame):
    seq = frame['Seq']
    if type(seq) is not int or seq < 1:
        raise ValueError('invalid observation number')
    return seq, _number(frame['Time'])


def _receipt(row, sources):
    """Only match a receipt for the actual reported answer to a known frame."""
    frame = row['frame']
    receipt = frame.get('Last')
    answer = row.get('answer')
    if not receipt or not answer or answer['Seq'] not in sources:
        return None
    if receipt['Seq'] != answer['Seq'] or receipt['Command'] != answer['Action']:
        return None
    if receipt['Effect'] != row['effect'] or _number(receipt['At']) < frame['Time']:
        return None
    return receipt


@dataclass
class _Episode:
    start: float
    initial: set
    sources: dict = field(default_factory=dict)
    response: float | None = None
    targeted: float | None = None
    gap: bool = False
    held: int = 0
    stale: int = 0

    def observe(self, row, attackers, skipped):
        frame = row['frame']
        if self.response is None and self.sources and skipped:
            self.gap = True
        receipt = _receipt(row, self.sources)
        if receipt:
            self.command(receipt, attackers)
        self.sources[frame['Seq']] = attackers

    def count_refusal(self, receipt, action, known):
        if self.response is not None or action['Op'] not in ('Cast','Melee'):
            return
        if action['Id'] in known:
            self.held += int(receipt['Effect']=='held')
            self.stale += int(receipt['Effect']=='stale')

    def command(self, receipt, attackers):
        action = receipt['Command']
        pair = action['Op'], receipt['Effect']
        delay = (receipt['At'] - self.start) * 1000
        known = self.initial & attackers & self.sources[receipt['Seq']]
        self.count_refusal(receipt,action,known)
        if pair in DIRECT:
            if action['Id'] not in known:
                return
            self.targeted = delay
        elif pair not in DEFENSE:
            return
        if self.response is None:
            self.response = delay


class _Attacks:
    def __init__(self):
        self.active = None
        self.previous = None
        self.attempts = []
        self.frames = self.unknown = self.onset_gap = 0
        self.responses, self.clean, self.direct, self.censored = [], [], [], []

    def observe(self, row, skipped):
        frame = row['frame']
        attackers = {u['Id'] for u in frame['Units'] if u['Attacker'] and not u['Dead']}
        if attackers:
            self.frames += 1
            if self.previous is None:
                self.unknown += 1
            elif not self.previous:
                self.onset_gap += int(skipped)
                self.active = _Episode(frame['Time'], attackers)
            if self.active and self.active.targeted is None:
                self.active.observe(row, attackers, skipped)
        elif self.active:
            self.close()
        self.previous = bool(attackers)
        self.last_time = frame['Time']

    def close(self):
        event = self.active
        self.active = None
        self.attempts.append(dict(held=event.held,stale=event.stale,response_ms=event.response))
        if event.response is None:
            self.censored.append((self.last_time - event.start) * 1000)
            return
        self.responses.append(event.response)
        if not event.gap:
            self.clean.append(event.response)
        if event.targeted is not None:
            self.direct.append(event.targeted)

    def report(self):
        if self.active:
            self.close()
        return dict(before_response=self.attempts,attack_frames=self.frames, unknown_onset=self.unknown,
                    episodes=len(self.responses) + len(self.censored), onset_after_gap=self.onset_gap,
                    first_response_ms=summary(self.responses), first_targeted_ms=summary(self.direct),
                    uninterrupted_response_ms=summary(self.clean),
                    response_after_gap=len(self.responses) - len(self.clean),
                    censored=len(self.censored), censored_ms=summary(self.censored))


def _check_order(same_session, seq, previous, t, last):
    if not same_session or t <= last or seq <= previous:
        raise ValueError('mixed session or non-increasing recording')


def analyze(path):
    """Read one session in file order. Never infer execution from an action plan."""
    attacks = _Attacks()
    intervals, reads, ages = [], [], []
    gaps = 0
    with path.open(encoding='utf-8-sig') as stream:
        for raw in stream:
            row = json.loads(raw)
            seq, t = _stamp(row['frame'])
            if not reads:
                first, start, session = seq, t, row['session']
                skipped = False
            else:
                _check_order(session == row['session'], seq, previous, t, last)
                intervals.append((t - last) * 1000)
                skipped = seq > previous + 1
                gaps += int(skipped)
            reads.append(_number(row['readMs']))
            if row.get('ageMs') is not None:
                ages.append(_number(row['ageMs']))
            attacks.observe(row, skipped)
            previous, last = seq, t
    if not reads:
        raise ValueError('empty field recording')
    span = last - start
    return dict(frames=len(reads), span_s=span, logged_hz=len(intervals) / span if span else None,
                seq_span_hz=(previous - first) / span if span else None,
                frame_interval_ms=summary(intervals), seq_gap_count=gaps,
                missing_seq=previous - first - len(intervals),
                read_ms=summary(reads), answer_age_ms=summary(ages), **attacks.report())


def archives(root):
    """Fixed December 12 corpus, unaffected by subsequently created logs."""
    paths = [root / 'agent' / f'field-20261212-{stamp}.jsonl' for stamp in STAMPS]
    return {path.name: analyze(path) for path in paths}
