---
name: test-slices
description: Use when running MTile's xUnit suite and you want the right subset rather than the whole suite — the subsystem groups behind scripts/test-group.py, which source dirs map to which group, the slow outliers excluded by default, and one-off --filter recipes.
---

### Run a group, not the suite

```bash
scripts/test-group.py list                 # groups and their match terms
scripts/test-group.py combat               # one group
scripts/test-group.py combat animation     # several (they may overlap)
scripts/test-group.py full                 # sweep, minus the slow outliers  (~10 min)
scripts/test-group.py full --slow          # literally everything            (longer)
scripts/test-group.py combat --no-build    # trailing args pass through to `dotnet test`
```

The default is the group matching what you edited. `full` belongs at the end of a piece of work,
before a commit, or when the change is genuinely cross-cutting — a shared base class, `Hitbox` /
`HitResolver`, the ECS, a config loader, `InputParser`.

| Group | Source it covers |
|---|---|
| `combat` | `Character/Action/`, `Character/Input/`, `Entities/`, `World/Hitbox.cs`, `World/CombatSystem.cs`, `Physics/HitResolver.cs`, `Presentation/` |
| `movement` | `Character/Movement/`, `Character/Sensing/` |
| `corrector` | `Character/Corrector/`, lattice + fold engines |
| `terrain` | `World/` tiles + chunks, block build/paint/burst/peel |
| `physics` | `Physics/` |
| `animation` | `Animation/`, `Skeletons/`, `SkeletonStates/`, rig code in `Drawing/` |
| `simcore` | `Simulation.cs`, `Sim/`, `Net/`, `configs/`, `Stage.cs` |
| `bot` | `Net/Bot/` |
| `sweep` | `MTile.Tests/Sweep/` (bug-sweep repros, red until their bug is fixed) |

### Things that bite

**Matching is a substring test on the fully-qualified test name.** `GrabTests` is in `MTile.Tests`
while `CaveMouthTests` is in `MTile.Tests.Sim`, so most terms name classes. The groups are lists of
substrings in `scripts/test-group.py`; a term like `Jump` catches `JumpingStateTests`,
`ArcJumpStateTests` and `VaultJumpAndLipReproTests` alike, plus any test METHOD whose name contains it.

**A new test class whose name matches no term runs only in the full sweep.** That is how group
coverage rots. When adding one, either name it so an existing term catches it or add a term.

**Two slow outliers are excluded from every group and from plain `full`:** the `Zzz*` scratch/timing
harnesses, and `BuriedInIntactTiles` (2 tests). They are real tests, so `full --slow` before a
release-ish milestone; not in an edit-test loop.

**Parallelization is off assembly-wide** (`MTile.Tests/TestAssemblySetup.cs`) because sim tests
mutate `MovementConfig.Current`. Group runs are fast because they are small, not because they are
parallel.

**Red does not mean you broke it.** BACKLOG.md §5 carries the known-failing table. Check there before
investigating.

### One-off filters

```bash
dotnet test MTile.Tests/MTile.Tests.csproj --filter "FullyQualifiedName~SnapshotRoundTrip"
dotnet test MTile.Tests/MTile.Tests.csproj --filter "FullyQualifiedName~DownAirSlash&FullyQualifiedName!~Zzz"
dotnet test MTile.Tests/MTile.Tests.csproj --filter "..." --logger "console;verbosity=detailed"   # see ITestOutputHelper lines
```

`--logger "console;verbosity=detailed"` is how you read `output.WriteLine` diagnostics; without it
they only appear for failing tests.

**Gotcha:** while the game is running, `MTile.exe` is file-locked and the build's copy step fails
even though the compile and test dll succeed. Add `--no-build`, or close the game.
