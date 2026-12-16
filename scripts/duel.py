"""Relay an 8 Hz duel to two line-oriented clients. See MTile.Bench/DUEL.md."""
from contextlib import ExitStack
from pathlib import Path
from subprocess import PIPE, Popen, TimeoutExpired
import sys


BENCH = Path(__file__).resolve().parents[1] / "MTile.Bench/bin/Release/net8.0/MTile.Bench.dll"


def play(players, options):
    with ExitStack() as stack:
        def finish(proc):
            # Signal EOF so clients can flush their own logs and usage counts.
            proc.stdin.close()
            try:
                proc.wait(timeout=1)
            except TimeoutExpired:
                proc.kill()

        def start(argv):
            proc = stack.enter_context(Popen(argv, stdin=PIPE, stdout=PIPE, text=True, bufsize=1))
            stack.callback(finish, proc)
            return proc

        game = start(["dotnet", str(BENCH), "--duel", *options])
        clients = [start([path]) if path != "-" else None for path in players]
        sizes = [0, 0]
        first = game.stdout.readline()
        while True:
            if first.startswith("END "):
                print(first.strip(), file=sys.stderr)
                print(f"Observation + reply characters: P1 {sizes[0]}, P2 {sizes[1]}", file=sys.stderr)
                return
            if not first.startswith("P1 "):
                raise SystemExit(first.strip() or "Duel stopped before END")
            observations = [first, game.stdout.readline()]
            if not observations[1].startswith("P2 "):
                raise SystemExit("Missing P2 observation")

            # Dispatch both private states before waiting for either answer.
            for client, state in zip(clients, observations):
                if client:
                    client.stdin.write(state)
                else:
                    print(state, end="", file=sys.stderr)
            plans = []
            for i, client in enumerate(clients):
                plan = (client.stdout if client else sys.stdin).readline().strip()
                if not plan or "|" in plan or len(plan) > 96:
                    raise SystemExit(f"Missing or invalid P{i + 1} plan")
                sizes[i] += len(observations[i]) + len(plan) + 1
                plans.append(plan)
            command = "|".join(plans)
            game.stdin.write(command + "\n")
            first = game.stdout.readline()
            if first.startswith("ERR "):
                raise SystemExit(first.strip())
            print(command, flush=True)  # stdout is directly replayable


if __name__ == "__main__":
    if len(sys.argv) < 3 or "--bot" in sys.argv or "--help" in sys.argv:
        raise SystemExit("python3 scripts/duel.py <p1-executable|-> <p2-executable|-> [--seconds N] [--arena NAME]")
    play(sys.argv[1:3], sys.argv[3:])
