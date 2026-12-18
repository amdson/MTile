# Bug sweep: rules every sweep agent follows

The owner wants a compiled list of existing bugs and probably-unintended emergent
behaviours in MTile, each with a deterministic repro. This is bug FINDING only.

## Hard rules
1. **Never change game source.** You may add/edit files only under `MTile.Tests/Sweep/`
   and `Plans/sweep/` (a test-audit parcel may also delete existing tests under
   `MTile.Tests/`, as its prompt says). Do not fix what you find, however small.
   Movement and corrector bugs especially: find and document, never fix or tune.
2. **Never launch the game window** (`dotnet run --project MTile.Desktop`,
   `MTILE_SCREENSHOT`, `MTile.Demo`). Headless tests and ASCII dumps only.
3. **Never run the full suite** unless your prompt says so. Build with
   `dotnet build MTile.Tests/MTile.Tests.csproj`, run your own classes with
   `dotnet test MTile.Tests/MTile.Tests.csproj --no-build --filter "FullyQualifiedName~<YourPrefix>&FullyQualifiedName!~Zzz"`
   under a hard timeout. About ten other agents are building and testing on this
   machine at the same time, so everything is slow: use generous timeouts and never
   treat wall-clock slowness as a finding. Work only inside your own worktree, and keep
   scratch files inside it too (the shared scratchpad gets overwritten by other agents).
4. Tests mutate process-wide statics (`MovementConfig.Current` etc.); restore what you
   change. A bare test host runs CODE-DEFAULT tuning; if a finding could depend on
   tuning, re-check it with shipped configs (see how `MTile.Tests/Sweep/SweepFuzzHarness.cs`
   or existing whole-sim tests load them) and say which you used.

## Setup
Your worktree may be on a stale base. First command: `git reset --hard bug-sweep`,
then `git log --oneline -1` to confirm you are on the bug-sweep head. Then read
CLAUDE.md, CODEBASE_OVERVIEW.md, the MAP.md beside each source area you cover,
BACKLOG.md (§5 is the known-failing table), and every existing
`Plans/sweep/*_FINDINGS.md` so you do not re-report what is already listed
(a known finding seen from a new angle is worth one line referencing its ID, no more).
Reuse `MTile.Tests/Sweep/SweepFuzzHarness.cs` and `SweepCombatRig.cs` /
`SweepCombatSpecHarness.cs` where they fit rather than building a new rig.

## What counts as a bug (the judgment-call rule)
This project has been burned by tests that codify what an earlier agent assumed the
game should do. An expectation is admissible only when grounded in:
- (a) a universal invariant: no NaN, no sustained burial in solid tiles, no soft-lock
  (a state that never exits under neutral input, falling forever), determinism,
  snapshot/rollback round trip, left/right mirror symmetry (mirrored terrain +
  mirrored input gives the mirrored result), P0/P1 symmetry, an effect applied once,
  no leaked state after something ends, conservation rules the docs state;
- (b) a rule written in CLAUDE.md, CODEBASE_OVERVIEW.md, a MAP.md, Plans/*.md or a
  code comment stating intent: cite file and line;
- (c) two code paths, or code and its own declared data, disagreeing.
Anything else is **emergent** (probably unintended; say why you think so) or a
**design question**, never a bug. Never pin a feel/tuning number as the expectation;
read numbers from config/FrameData at test time. Candidates you could not reproduce
are listed separately as **unconfirmed (code reading only)**.

Before listing a finding, try to refute it: your harness, an input no controller can
produce, a debug-only stage, code-default vs shipped tuning, already in BACKLOG.

## Repro tests
Under `MTile.Tests/Sweep/`, class names starting with the prefix your prompt gives
(all start `Sweep`, which puts them in the `sweep` test group). Drive a real
`Simulation` when the scenario needs the whole loop; `SimRunner` is only a partial
mirror (see `MTile.Tests/Sim` MAP.md). A repro for a confirmed bug asserts the CORRECT
behaviour and therefore fails today; it must print enough (seed, frame, states,
ASCII tile dump) to understand the failure from the test output alone. Passing
invariant checks stay as regression coverage. Tests of yours that turned out wrong
are fixed or deleted, not left red. For emergent items, a probe test that prints what
happens and passes is fine.

## Deliverables
1. Commit on your worktree branch (messages end with the line
   `Co-Authored-By: Claude Opus <noreply@anthropic.com>`). Commit early and again at
   the end, so an interrupted run still leaves its work.
2. `Plans/sweep/<NAME>_FINDINGS.md` (name in your prompt), one entry per finding:
   ID, title, class (bug / emergent / design question / doc contradiction /
   unconfirmed), severity, repro test name (+ seed/frame), observed vs expected,
   grounding citation, cause with file:line if traced, confidence, how you tried to
   refute it. End with "not covered" and "could not verify" lists.
3. Final message: branch, commit hash, findings as a compact table, the two lists.
   State plainly what failed or was skipped.
