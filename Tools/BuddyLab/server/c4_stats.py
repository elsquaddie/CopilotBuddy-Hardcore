"""C4 timing metrics. Use timestamps from one monotonic nanosecond clock."""
from math import isfinite
from statistics import median


def summary(samples):
    """Describe nonnegative durations with the nearest-rank 95th percentile."""
    values = list(samples)
    for value in values:
        if type(value) not in (int, float) or value < 0 or not isfinite(value):
            raise ValueError("expected a finite nonnegative sample")
    if not values:
        return dict(n=0, median=None, p95=None, max=None)
    values.sort()
    n = len(values)
    return dict(n=n, median=median(values), p95=values[(95*n - 1) // 100], max=values[-1])


_SECOND = 1_000_000_000


def _timestamp(value):
    if type(value) is not int or value < 0:
        raise ValueError("expected a nonnegative integer timestamp in ns")
    return value


def _milliseconds(values):
    return summary(ns / 1_000_000 for ns in values)


class Clocked:
    """One periodic task. Each late wake executes once and skips expired slots."""

    def __init__(self, rate, start_ns):
        if type(rate) is not int or not 1 <= rate <= 1000:
            raise ValueError("expected an integer rate of 1 to 1000 Hz")
        self._rate = rate
        self._start = _timestamp(start_ns)
        self._slot = 0
        self._last = None
        self._intervals = []
        self._lateness = []

    @property
    def due_ns(self):
        return self._start + self._slot * _SECOND // self._rate

    def tick(self, now_ns):
        """Return False when early. Measure lateness from the original deadline."""
        due = self.due_ns
        if _timestamp(now_ns) < due:
            return False
        self._lateness.append(now_ns - due)
        if self._last is not None:
            self._intervals.append(now_ns - self._last)
        self._last = now_ns
        # First slot whose floor(slot * second / rate) exceeds elapsed time.
        elapsed = now_ns - self._start
        self._slot = ((elapsed + 1) * self._rate - 1) // _SECOND + 1
        return True

    def report(self):
        n = len(self._lateness)
        hz = (n - 1) * _SECOND / sum(self._intervals) if self._intervals else None
        return dict(n=n, missed=self._slot - n, hz=hz,
                    interval_ms=_milliseconds(self._intervals),
                    lateness_ms=_milliseconds(self._lateness))


def latency(rows):
    """Measure each observation through world update and command issuance."""
    world, control, total = [], [], []
    for row in rows:
        captured, ready, issued = map(_timestamp, row)
        if not captured <= ready <= issued:
            raise ValueError("expected capture <= world ready <= command")
        world.append(ready - captured)
        control.append(issued - ready)
        total.append(issued - captured)
    return dict(world_ms=_milliseconds(world), control_ms=_milliseconds(control),
                total_ms=_milliseconds(total))
