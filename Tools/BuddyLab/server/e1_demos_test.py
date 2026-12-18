import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from e1_demos import analyze, expert, manual, screen, _choices, _start


def route(elapsed, spell, episode=1, **values):
    state = dict(hp=100, mana=50, freeSlots=6, combat=False, casting=spell, **values)
    state["target"] = {"id": 2952}
    return dict(kind="Route", episode=episode,
                data=dict(state=state, map=1, zone=215, elapsed=elapsed))


def logged(seq, ms, spell=0, session="private", mode="auto", receipt=False):
    frame = dict(Seq=seq, Time=ms / 1000, Target=11, Mana=50, Hp=90, Combat=False, Slots=8,
                 Vitals=dict(CastingId=spell), Units=[dict(Id=11, Entry=2952)], Map=1, Zone=215)
    cmd = dict(Op="Cast", Spell=5176, Id=11)
    if receipt:
        frame["Last"] = dict(Command=cmd, Seq=seq-1, Effect="cast", At=ms / 1000 + .01)
    return dict(session=session, mode=mode, frame=frame, answer=dict(Seq=seq-1, Action=cmd))


class Demonstrations(unittest.TestCase):
    def test_onset_only_prior_frame_and_conservative_gate(self):
        now = route(.2, 5176)
        now["data"]["state"]["mana"] = 100
        rows = [route(.1, 0), now, route(.4, 5176), route(.5, 0), route(.6, 5176, 2)]
        result = list(manual(rows))
        self.assertEqual(len(result), 1)
        self.assertEqual(screen(result[0]), "low_mana")
        self.assertEqual(list(manual([route(.1, 0), route(.7, 5176)])), [])
        self.assertEqual(list(manual([now, now])), [])
        changed = route(.1, 0)
        changed["data"]["state"]["target"]["id"] = 999
        self.assertEqual(list(manual([changed, now])), [])

    def test_defense_is_not_voluntary(self):
        first = route(.1, 0)
        first["data"]["state"]["combat"] = True
        row, = manual([first, route(.2, 5176)])
        self.assertEqual(screen(row), "already_in_combat")

    def test_no_confirmation_without_receipt_and_later_cast(self):
        command = logged(1, 100, receipt=True)
        start = logged(2, 200, 5176)
        observed = list(expert([command, start, logged(3, 300, 5176)]))
        self.assertEqual(len(observed), 1)
        for next_row in [logged(2, 200, 5177), logged(2, 200, 5176, session="B"),
                         logged(2, 800, 5176), logged(2, 200, 5176, mode="observe"),
                         logged(2, 105, 5176), logged(1, 200, 5176)]:
            self.assertEqual(list(expert([command, next_row])), [])
        self.assertEqual(list(expert([logged(1, 100), start])), [])
        command["frame"]["Last"]["Effect"] = "held"
        self.assertEqual(list(expert([command, start])), [])

    def test_require_previous_source_consistency(self):
        first = logged(8, 100, receipt=True)
        second = logged(9, 200, 5176)
        first["answer"]["Seq"] = 6
        self.assertEqual(list(expert([first, second])), [])
        first["answer"]["Seq"] = 7
        first["frame"]["Last"]["At"] = .05
        self.assertEqual(list(expert([first, second])), [])
        first["frame"]["Last"]["At"] = .11
        self.assertEqual(list(expert([first, {}, second])), [])
        second["frame"]["Target"] = 14
        self.assertEqual(list(expert([first, second])), [])
        first["frame"]["Last"]["Command"]["Id"] = 0
        self.assertEqual(list(expert([first, second])), [])
        first["frame"]["Last"]["Command"]["Id"] = 11
        first["frame"]["Units"] = []
        self.assertEqual(list(expert([first, second])), [])

    def test_observable_gate_thresholds(self):
        def observe(hp=85, mana=75, slots=2):
            return screen(_start((0, 1), 22, 5176, False, hp, mana, slots, 0))
        self.assertEqual(observe(), "no_visible_veto")
        self.assertEqual(observe(hp=84), "low_health")
        self.assertEqual(observe(slots=1), "bag_space")
        self.assertEqual(observe(mana=74), "low_mana")
        for invalid in [dict(hp=None), dict(slots=-1), dict(mana=float("nan"))]:
            with self.assertRaises(ValueError):
                observe(**invalid)

    def test_unknown_area_and_invalid_map_rejected(self):
        for region in ((-1, 1), (1, 0)):
            with self.assertRaises(ValueError):
                _start(region, 22, 5176, False, 85, 75, 2, 0)

    def test_cross_episode_or_future_context_rejected(self):
        rows = [route(.6, 5176)]
        scan = dict(elapsed=.1, scan=dict(map=1, zone=215, npcs=[dict(id=2952)]))
        events = [dict(episode=1, kind="Npcs", data=scan)]
        choice = dict(episode=1, eventLine=1, frameLine=1, age=.5, targetEntry=2952, matches=1)
        line = json.dumps(choice)
        self.assertEqual(_choices([line], rows, events), 1)
        with self.assertRaises(ValueError):
            _choices([line, line], rows, events)
        for wrong in [dict(episode=2), dict(age=-.5), dict(matches=2), dict(frameLine=0)]:
            with self.assertRaises(ValueError):
                _choices([json.dumps(choice | wrong)], rows, events)
        scan["scan"]["zone"] = 17
        with self.assertRaises(ValueError):
            _choices([line], rows, events)

    def test_deduplicate_and_validate_sources(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            data = root / "datasets"
            for parent in ["a", "b"]:
                lesson = data / "lessons" / parent
                lesson.mkdir(parents=True)
                (lesson / "summary.json").write_text('{"schema":1,"counts":{"Route":2}}')
                self.write(lesson / "frames.jsonl", [route(.1, 0), route(.2, 5176)])
                (lesson / "events.jsonl").touch()
            (lesson / "choices.jsonl").touch()
            source = data / "agent" / "field-test.jsonl"
            source.parent.mkdir()
            self.write(source, [logged(1, 100, receipt=True), logged(2, 200, 5176)])
            manifest = data / "a4/archive/examples.json"
            manifest.parent.mkdir(parents=True)
            files = {source.name: hashlib.sha256(source.read_bytes()).hexdigest()}
            manifest.write_text(json.dumps(dict(files=files)))
            result = analyze(root)
            self.assertNotIn("private", json.dumps(result))
            self.assertEqual(result["manual"]["observed"], 1)
            self.assertEqual(result["manual"]["choices"], 0)
            self.assertEqual(result["expert"]["observed"], 1)
            self.assertEqual(result["comparison"]["overlap_manual"], 1)
            source.write_text("[]")
            with self.assertRaises(ValueError):
                analyze(root)

    def write(self, path, rows):
        path.write_text("".join(json.dumps(row)+"\n" for row in rows))
