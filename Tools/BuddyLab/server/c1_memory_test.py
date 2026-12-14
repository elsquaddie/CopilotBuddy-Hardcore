"""C1 evidence boundaries for archived local exercise observations."""
from hashlib import sha256
import json
from math import pi
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from c1_memory import facts


RUN = "20261214T155736Z.q1U3g4Hi"


def event(kind, world, **fields):
    return dict(dict(event=kind, guid=10, id=11, map=1, world=world, x=-2, y=3, z=7,
                     hp=10, before=0, after=3000), **fields)


def frame(kind, ms, pos, **fields):
    return dict(dict(schema_version=2, event=kind, source="core", run=RUN, player_guid="10",
                     encounter_id="11", ms=ms, command_id=2, pos=pos, moving=1, spline_active=1), **fields)


class Memory(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.folder = self.root / "training" / RUN
        self.folder.mkdir(parents=True)
        (self.folder / "summary.md").write_text("Процесс мира завершён.\n", encoding="utf8")
        (self.folder / "mass_open.jsonl").touch()
        (self.folder / "mass_run.json").write_text(json.dumps(dict(run=RUN)))
        self.events = [event("level", 20), event("mass_begin", 25),
                       event("no_escape_path", 26, id=1), event("b_extra", 27, before=106),
                       event("mass_end", 28, before=2, hp=0)]
        self.frames = [frame("sent", 500, [-2, 3, 7]), frame("displaced", 800, [-2, 5.1, 7.2])]

    def archive(self, b5=False):
        hashes = {}
        for name, rows in (("events.jsonl", self.events), ("trace-1.jsonl", self.frames)):
            blob = "".join(json.dumps(row) + "\n" for row in rows).encode()
            (self.folder / name).write_bytes(blob)
            hashes[name] = sha256(blob).hexdigest()
        if b5:
            (self.folder / "field-b5-run").touch()
            report = self.root / "b5" / RUN / "report.json"
        else:
            report = self.root / "b4" / (RUN + "-final") / "manifest.json"
        report.parent.mkdir(parents=True, exist_ok=True)
        report.write_text(json.dumps(dict(run=RUN, sha256=hashes)))
        return report

    def load(self):
        return list(facts(self.root, RUN, 1000))

    def test_incidents_use_active_hero_and_actual_map_and_world_time(self):
        self.events.insert(1, event("no_escape_path", 21))
        self.archive()
        items = [f for f in self.load() if f.layer == "incident"]
        self.assertEqual([f.value["kind"] for f in items], ["no_escape_path", "b_extra", "death"])
        self.assertEqual([f.seen for f in items], [1006, 1007, 1008])
        self.assertEqual(items[1].value["entry"], 106)
        for f in items:
            self.assertEqual((f.map_id, f.x, f.y, f.z, f.heading), (1, -2, 3, 7, None))
            self.assertEqual(f.value["serial"], 11)
            self.assertEqual((f.rank, f.ttl), (1, 604800))
            self.assertIn(RUN, f.source)

    def test_passage_is_measured_displacement_only(self):
        self.frames[0]["destination"] = [90, 80, 70]
        self.archive(b5=True)
        row, = (f for f in self.load() if f.layer == "passage")
        self.assertEqual(row.end, (-2, 5.1, 7.2))
        self.assertEqual((row.x, row.y, row.z), (-2, 3, 7))
        self.assertEqual((row.seen, row.ttl, row.value["walkable"]), (1005.8, 86400, True))
        self.assertAlmostEqual(row.heading, pi / 2)

    def test_no_credit_for_intent_wrong_command_teleport_or_missing_motion(self):
        for fields in (dict(command_id=3), dict(ms=500), dict(ms=2700), dict(pos=[1, 1, 31]),
                       dict(pos=[-2, 3, 7]), dict(moving=0), dict(spline_active=0)):
            with self.subTest(fields):
                self.frames[1] = frame("displaced", 800, [-2, 5.1, 7.2]) | fields
                self.archive()
                self.assertFalse(any(f.layer == "passage" for f in self.load()))

    def test_reject_changed_bytes_and_open_archive(self):
        for name in ("events.jsonl", "trace-1.jsonl", "mass_open.jsonl"):
            self.archive()
            (self.folder / name).write_bytes(b"{}\n")
            with self.assertRaises(ValueError):
                self.load()

    def test_reject_cross_run_and_foreign_hero(self):
        for fields in (dict(run="foreign"), dict(player_guid="20"), dict(source="other")):
            self.frames[0] = frame("sent", 500, [-2, 3, 7]) | fields
            self.archive()
            with self.assertRaises(ValueError):
                self.load()

    def test_bad_archive_name_and_mismatched_summary(self):
        with self.assertRaises(ValueError):
            list(facts(self.root, "../anything", 0))
        report = self.archive()
        report.write_text(json.dumps(dict(run="other")))
        with self.assertRaises(ValueError):
            self.load()
