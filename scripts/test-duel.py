"""Run after building MTile.Bench in Release. No model or network required."""
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest

from duel import BENCH
from match import act


def duel(plans, *options, seconds=1):
    result = subprocess.run(
        ["dotnet", str(BENCH), "--duel", "--seconds", str(seconds), *options],
        input=plans, text=True, capture_output=True, timeout=30, check=True)
    return result.stdout.splitlines()


class DuelTests(unittest.TestCase):
    def test_one_minute(self):
        lines = duel("dl d\n" * 480, "--bot", "Pivot", seconds=60)
        self.assertEqual(len(lines), 481)
        for turn, state in enumerate(lines[:-1]):
            frame = (turn * 15 + 1) // 2
            self.assertTrue(state.startswith(f"P1 {frame}+{8 - turn % 2} "))
            self.assertLess(len(state), 200)
        self.assertIn(" E? T.", lines[0])
        self.assertIn("GroundSlash1", lines[1])
        self.assertTrue(lines[-1].startswith("END 3600 "))

    def test_opponent_history(self):
        idle = duel("-|-\n" * 8)
        move = duel("-:3 d|-\n" + "-|-\n" * 7)
        # At frame 8 P2 sees frame 2. P1 only started moving on frame 3.
        self.assertNotEqual(idle[2], move[2])
        self.assertEqual(idle[3], move[3])
        self.assertNotEqual(idle[5], move[5])

    def test_invalid_plans_are_atomic(self):
        valid = "d:3 dl@40,-2 d|g\n" * 8
        lines = duel("l|bad!\nd:8 a|a\nd\nd|a@1,\n" + valid)
        self.assertEqual(lines[2:6], ["ERR 0 expected plan|plan"] * 4)
        self.assertEqual(lines[:2] + lines[6:], duel(valid))

    def test_button_limit_crosses_turns(self):
        opening = "-:6 l -|-\n"
        # The next tap, two frames after the last one, must have no effect.
        self.assertEqual(duel(opening + "l -|-\n" + "-|-\n" * 6),
                         duel(opening + "-|-\n" * 7))

    def test_void_ko(self):
        result = duel("a|-\n" * 64, "--arena", "island", seconds=8)[-1]
        self.assertRegex(result, r"^END 480 P2 KO 0/[1-9]")

    def test_saved_match(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "test.sqlite"
            db = sqlite3.connect(path)
            act(db, "open", [], seconds=1)
            act(db, "p1", ["0", "d"])
            db.close()

            db = sqlite3.connect(path)
            for seat, args in (("open", []), ("p1", ["0", "g"]), ("p2", ["0", "a:8 l"]),
                               ("p2", ["0", "a|d"]), ("replay", [])):
                with self.assertRaises(SystemExit):
                    act(db, seat, args)
            self.assertEqual(act(db, "p2", [])["pending"], {"p1": "d"})
            state = act(db, "p2", ["0", "a"])
            with self.assertRaises(SystemExit):
                act(db, "p2", ["0", "a"])

            for frame in ("8", "15", "23", "30", "38", "45", "53"):
                self.assertTrue(state["views"][1].startswith(f"P2 {frame}+"))
                act(db, "p2", [frame, "a"])
                state = act(db, "p1", [frame, "d"])
            log = act(db, "replay", [])["log"]
            db.close()
        self.assertEqual(log, "d|a\n" * 8)
        self.assertEqual(state["end"], duel(log)[-1])

    @unittest.skipIf(sys.platform == "win32", "Uses executable scripts with a shebang")
    def test_private_clients_and_replay(self):
        with tempfile.TemporaryDirectory() as folder:
            clients = []
            for side, plan in (("P1", "d"), ("P2", "a")):
                path = Path(folder) / side
                path.write_text(f"""#!/usr/bin/env python3
import sys
for line in sys.stdin:
    assert line.startswith('{side} ')
    print('{plan}', flush=True)
""")
                path.chmod(0o700)
                clients.append(str(path))
            relay = subprocess.run(
                [sys.executable, str(Path(__file__).with_name("duel.py")), *clients, "--seconds", "1"],
                text=True, capture_output=True, check=True, timeout=15)
        self.assertEqual(relay.stdout, "d|a\n" * 8)
        self.assertIn(duel(relay.stdout)[-1], relay.stderr)


if __name__ == "__main__":
    unittest.main()
