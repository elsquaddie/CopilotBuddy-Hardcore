"""Check answer sampling, missing vision and counter changes across files."""
import json
from pathlib import Path
import tempfile
import unittest

from c4_archive import STAMPS
from c4_vision import measure


def row(count, fps, age):
    return dict(answer=dict(View=dict(Frames=count, Fps=fps, AgeMs=age)),
                frame=dict(View=None), ageMs=999)


class VisionTest(unittest.TestCase):
    def setUp(self):
        space = tempfile.TemporaryDirectory()
        self.addCleanup(space.cleanup)
        self.root = Path(space.name)
        (self.root / "agent").mkdir()
        for stamp in STAMPS:
            self.write(stamp, [dict(answer=None)])

    def write(self, stamp, rows):
        path = self.root / "agent" / f"field-20261212-{stamp}.jsonl"
        path.write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")
        return path.name

    def test_replies_not_unique_captures(self):
        name = self.write(STAMPS[0], [row(4, 0, 12), row(4, 15, 20), row(1, 30, 3),
                                      dict(answer=dict(View=None)), row(2, 60, 4)])
        self.write(STAMPS[1], [row(0, 61, 0)])
        self.write("000254", [row(1, 200, 10)])
        result = measure(self.root)
        self.assertEqual(result["files"][name]["fps"]["median"], 22.5)
        self.assertEqual(result["rows"], 12)
        self.assertEqual(result["missing"], 7)
        self.assertEqual(result["repeats"], 1)
        self.assertEqual(result["counter_drops"], 1)
        self.assertEqual(result["fps"], dict(n=5, median=30, p95=61, max=61))
        self.assertEqual(result["age_ms"], dict(n=5, median=4, p95=20, max=20))
        self.assertEqual(result["zero_fps"], 1)
        self.assertEqual(result["in_30_60"], 2)

    def test_absent_is_not_zero(self):
        result = measure(self.root)
        self.assertIsNone(result["fps"]["median"])
        self.assertEqual(result["zero_fps"], 0)
        self.assertEqual(result["missing"], len(STAMPS))

    def test_invalid_metrics(self):
        for bad in (row(-1, 20, 5), row(True, 2, 1), row(1, -1, 1), row(1, 2, -1)):
            self.write(STAMPS[0], [bad])
            with self.assertRaises(ValueError):
                measure(self.root)
