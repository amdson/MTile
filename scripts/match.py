"""Persistent two-seat frontend for MTile.Bench --duel. See FABLE_MATCH.md."""
import json
from pathlib import Path
import re
import sqlite3
import subprocess
import sys
import time

from duel import BENCH


ROOT = Path(__file__).resolve().parents[1] / ".duels"
USAGE = "python3 scripts/match.py NAME open [--arena NAME]|replay|p1|p2 [FRAME 'PLAN'] [--wait]"


def advance(state):
    """Rebuild from accepted inputs. No daemon or terminal has to stay alive."""
    result = subprocess.run(
        ["dotnet", str(BENCH), "--duel", "--arena", state.get("arena", "plain_close"), "--seconds", str(state["seconds"])],
        input=state["log"], capture_output=True, text=True, timeout=30)
    lines = result.stdout.splitlines()
    if any(line.startswith("ERR ") for line in lines):
        raise SystemExit("Harness rejected a plan. Match unchanged.")
    # Every completed turn consumes exactly two observation lines. Check
    # against the views both players actually received before accepting it.
    offset = 2 * state["log"].count("\n")
    if offset and lines[offset - 2:offset] != state["views"]:
        raise SystemExit("Replay diverged. Check the build and configs. Match unchanged.")
    if result.returncode == 0 and lines and lines[-1].startswith("END "):
        state["end"] = lines[-1]
    elif (result.returncode == 2 and "Incomplete duel at frame" in result.stderr
          and len(lines) == offset + 2 and lines[-2].startswith("P1 ") and lines[-1].startswith("P2 ")):
        # The interactive CLI reports EOF after printing the next two views.
        state["views"] = lines[-2:]
    else:
        raise SystemExit(result.stderr or "Unexpected duel output")


def validate(plan, count):
    if not 0 < len(plan) <= 96:
        raise SystemExit("Expected one plan of 1–96 characters")
    remaining = count
    for part in plan.split(" "):
        if not part:
            continue
        m = re.fullmatch(r"(?:[adwsjglrfp12345]+|-)(?:@-?[0-9]{1,4},-?[0-9]{1,4})?(?::([1-8]))?", part)
        if not m:
            raise SystemExit("Invalid plan. See MTile.Bench/DUEL.md")
        remaining -= int(m[1] or 1)
        if remaining < 0:
            raise SystemExit(f"Plan exceeds {count} frames")


def act(db, seat, args, seconds=60, arena="plain_close"):
    # Serialize the two writers, including when both answer at the same time.
    with db:
        if seat == "open" or args:
            db.execute("BEGIN IMMEDIATE")
        if seat == "open":
            db.execute("CREATE TABLE IF NOT EXISTS duel (id INTEGER PRIMARY KEY, data TEXT)")
        row = db.execute("SELECT data FROM duel WHERE id=1").fetchone()
        if seat == "open":
            if row:
                raise SystemExit("Match already exists")
            state = {"log": "", "pending": {}, "seconds": seconds, "arena": arena}
            advance(state)
        else:
            if not row:
                raise SystemExit("No such match")
            state = json.loads(row[0])
            if seat == "replay":
                if "end" not in state:
                    raise SystemExit("Replay is available after END")
                return state
            if not args or "end" in state:
                return state
            frame, plan = args
            expected, count = state["views"][0].split()[1].split("+")
            if frame != expected:
                raise SystemExit(f"Stale frame. Current frame is {expected}")
            pending = state["pending"]
            if seat in pending:
                raise SystemExit(f"{seat} already submitted frame {frame}")
            plan = plan.strip().lower()
            validate(plan, int(count))
            pending[seat] = plan
            if len(pending) == 2:
                state["log"] += pending["p1"] + "|" + pending["p2"] + "\n"
                pending.clear()
                advance(state)
        db.execute("INSERT OR REPLACE INTO duel VALUES (1, ?)", (json.dumps(state),))
        return state


def main(args):
    wait = args[-1:] == ["--wait"]
    if wait:
        args = args[:-1]
    arena = "plain_close"
    if len(args) == 4 and args[1] == "open" and args[2] == "--arena":
        arena = args[3]
        args = args[:2]
    if len(args) not in (2, 4) or not re.fullmatch(r"[a-zA-Z0-9_-]+", args[0]):
        raise SystemExit(USAGE)
    name, seat, *move = args
    if seat not in ("p1", "p2") and (seat not in ("open", "replay") or wait or move):
        raise SystemExit(USAGE)
    path = ROOT / (name + ".sqlite")
    if seat == "open":
        ROOT.mkdir(mode=0o700, exist_ok=True)
    elif not path.is_file():
        raise SystemExit("No such match in this checkout")
    db = sqlite3.connect(path, timeout=35)
    try:
        state = act(db, seat, move, arena=arena)
        if seat == "open":
            print(f"OPEN {name} {state['arena']} {state['seconds']}s 8Hz")
        elif seat == "replay":
            sys.stdout.write(state["log"])
        else:
            deadline = time.monotonic() + (60 if wait else 0)
            while seat in state["pending"] and time.monotonic() < deadline:
                time.sleep(0.5)
                state = act(db, seat, [])
            if "end" in state:
                print(state["end"])
            elif seat in state["pending"]:
                print(f"WAIT {'P2' if seat == 'p1' else 'P1'}")
            else:
                print(state["views"][0 if seat == "p1" else 1])
    finally:
        db.close()


if __name__ == "__main__":
    main(sys.argv[1:])
