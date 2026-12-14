"""Vision readings sampled by archived answers, not a continuous capture trace.

Each logged answer has equal weight, including repeated frame counters and
zero FPS. AgeMs belongs to the view, distinct from the outer answer ageMs.
"""
import json

from c4_archive import STAMPS
from c4_stats import summary


def _views(path):
    previous = None
    with path.open(encoding="utf-8-sig") as stream:
        for line in stream:
            view = (json.loads(line)["answer"] or {}).get("View")
            if view is None:
                yield None
                continue
            count = view["Frames"]
            if type(count) is not int or count < 0:
                raise ValueError("invalid vision frame counter")
            yield view["Fps"], view["AgeMs"], count == previous, previous is not None and count < previous
            previous = count


def _report(rows):
    views = [item for item in rows if item is not None]
    fps = [item[0] for item in views]
    return dict(rows=len(rows), missing=len(rows) - len(views),
                fps=summary(fps), age_ms=summary(item[1] for item in views),
                zero_fps=fps.count(0), in_30_60=sum(30 <= rate <= 60 for rate in fps),
                repeats=sum(item[2] for item in views), counter_drops=sum(item[3] for item in views))


def measure(root):
    """Summarize the same eight field logs as c4_archive, resetting counters per file."""
    files, rows = {}, []
    for stamp in STAMPS:
        path = root / "agent" / f"field-20261212-{stamp}.jsonl"
        samples = list(_views(path))
        files[path.name] = _report(samples)
        rows.extend(samples)
    return dict(files=files, **_report(rows))
