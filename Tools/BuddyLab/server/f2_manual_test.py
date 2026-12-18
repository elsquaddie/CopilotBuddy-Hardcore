from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import json
import runpy
from unittest.mock import patch
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from f2_manual import analyze


def route(t, cast=0, *, episode=1, zone=215, hp=100, mana=50, combat=False):
    state = dict(hp=hp, mana=mana, combat=combat, freeSlots=6, casting=cast,
                 target=dict(id=2952), chat="private")
    return dict(kind="Route", episode=episode,
                data=dict(state=state, map=1, zone=zone, elapsed=t))


def save(root, frames, name="private"):
    folder = root / "lessons" / name
    folder.mkdir(parents=True)
    (folder / "summary.json").write_text(json.dumps(dict(schema=1, counts={"Route": len(frames)})))
    (folder / "frames.jsonl").write_text("".join(json.dumps(row) + "\n" for row in frames))
    (folder / "events.jsonl").write_bytes(b"")
    return folder


class ManualTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def test_same_source_once_and_prior_state_only(self):
        rows = [route(0), route(.25, 5177, mana=98, hp=90, combat=True),
                route(.5, 5177), route(.75, combat=True), route(1, 5177)]
        save(self.root, rows)
        save(self.root, rows, "copy")
        result = analyze(self.root)
        self.assertEqual((result["files"], result["unique"], result["frames"]), (2, 1, 5))
        self.assertEqual(result["gate"], {"low_mana": 1, "already_in_combat": 1})
        first, second = result["onsets"]
        self.assertEqual((first["line"], first["ms"], first["spell"]), (2, 250, 5177))
        self.assertEqual((result["schema"], result["onset_limit_ms"], first["source"]), (1, 500, 1))
        self.assertEqual(first["prior"], dict(hp=100, mana=50, slots=6, combat=False, age_ms=250))
        self.assertEqual((first["gate"], first["alternative"]), ("low_mana", "recover"))
        self.assertIsNone(second["alternative"])
        self.assertEqual(second["prior"]["age_ms"], 250)
        self.assertEqual(second["observed"]["max_gap_ms"], 0)
        self.assertNotIn("private", json.dumps(result))

    def test_exact_horizon_and_later_events_excluded(self):
        save(self.root, [route(0, mana=75), route(.25, 5176)] +
             [route(i/4, hp=92, mana=77) for i in range(2, 34)] +
             [route(8.5, hp=0, combat=True)])
        row, = analyze(self.root)["onsets"]
        self.assertEqual(row["gate"], "no_visible_veto")
        self.assertIsNone(row["alternative"])
        self.assertEqual(row["observed"], dict(samples=33, span_ms=8000, max_gap_ms=250,
                                               min_hp=92, last_mana=77, combat_seen=False,
                                               coverage="dense"))

    def test_gap_and_incomplete_scope(self):
        save(self.root, [route(0, hp=75), route(.5, 5176), route(8.25, hp=35, combat=True),
                         route(8.51, hp=0)])
        save(self.root, [route(1), route(1.1, 5176), route(1.2, zone=12, hp=0)], "zone")
        save(self.root, [route(0), route(.1, 5176), route(.2, episode=2, hp=0)], "episode")
        result = analyze(self.root)
        self.assertEqual(result["coverage"], {"gaps": 1, "truncated": 2})
        gap, = [r for r in result["onsets"] if r["gate"] == "low_health"]
        self.assertEqual(gap["observed"], dict(samples=2, span_ms=7750, max_gap_ms=7750,
                                               min_hp=35, last_mana=50, combat_seen=True,
                                               coverage="gaps"))
        self.assertTrue(all(x["observed"]["min_hp"] > 0 for x in result["onsets"]))

    def test_nonadjacent_and_changed_targets_not_compared(self):
        rows = [route(0), route(.51, 5176), route(1), route(1.1, 5177)]
        rows[-1]["data"]["state"]["target"]["id"] += 1
        save(self.root, rows)
        self.assertEqual(analyze(self.root)["onsets"], [])

    def test_bad_copy_is_checked_before_deduplication(self):
        save(self.root, [route(1)])
        folder = save(self.root, [route(1)], "copy")
        (folder / "summary.json").write_text('{"schema":1,"counts":{"Route":2}}')
        with self.assertRaises(ValueError):
            analyze(self.root)

    def test_untrusted_observation_rejected(self):
        for item in [route(.3, hp="private"), route(.3, mana=float("nan")),
                     route(.3, combat="private"), route(.2), route(float("inf"))]:
            with self.subTest(item=item), TemporaryDirectory() as root:
                save(Path(root), [route(.1), route(.2, 5176), item])
                with self.assertRaises(ValueError):
                    analyze(Path(root))

    def test_cli_only_serializes_safe_values(self):
        output, errors = StringIO(), StringIO()
        with patch("sys.argv", ["f2_manual.py", str(self.root)]):
            with redirect_stderr(errors), self.assertRaises(SystemExit) as failure:
                runpy.run_module("f2_manual", run_name="__main__")
            self.assertEqual(failure.exception.code, 2)
            self.assertNotIn(str(self.root), errors.getvalue())
            save(self.root, [route(0), route(.1, 5176)])
            with redirect_stdout(output):
                runpy.run_module("f2_manual", run_name="__main__")
            self.assertEqual(output.getvalue().strip(), json.dumps(analyze(self.root), sort_keys=True))

    def test_corrupt_observation_does_not_propagate(self):
        for row in (route(-1), route("private"), dict(route(0), kind="Npcs")):
            with TemporaryDirectory() as root:
                folder = save(Path(root), [row])
                (folder / "summary.json").write_text(json.dumps(dict(schema=1, counts={row["kind"]: 1})))
                with self.assertRaises(ValueError):
                    analyze(Path(root))

    def test_no_lessons_is_not_a_pass(self):
        with self.assertRaises(ValueError):
            analyze(self.root)


if __name__ == "__main__":
    unittest.main()
