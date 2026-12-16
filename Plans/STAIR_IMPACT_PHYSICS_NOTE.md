# Hard Impacts on Stair-Like Terrain — Technical Note

## 1. Situation & Geometry

In MTile, terrain is a grid of axis-aligned `11 × 11 px` square tiles (`Chunk.TileSize = 11`) whose collision normals are strictly cardinal `(±1, 0)` and `(0, ±1)`. The player's collision body ([PlayerCharacter.cs](../Character/PlayerCharacter.cs)) is a squeezed hexagon (`halfW = 5.04 px`, `y ∈ [-12.0, +7.2]`) whose four sloped sides sit at **43.6°** (`normal = (±0.690, -0.724)`).

The hex bevels exist for low-speed locomotion so walking, jumping, and climbing glide cleanly past 1-pixel corners. Under **hard impacts** (falls, throws, knockback launches above `BounceImpulseThreshold = 300 px/s` or `CrushImpulseThreshold = 400 px/s`), the interaction between those 43.6° bevels, 90° tile corners, and sequential swept collision resolution ([PhysicsWorld.cs](../Physics/PhysicsWorld.cs)) produced visibly inconsistent outcomes across sub-tile offsets (`0..10 px`).

Reproducible sweeps live in [StairImpactProbeTests.cs](../MTile.Tests/Sim/StairImpactProbeTests.cs).

---

## 2. Bugs Already Fixed

Two outright physics bugs were compounding the geometric problem and have been fixed in [PhysicsWorld.cs](../Physics/PhysicsWorld.cs):

1. **`ComputeImpactCells` bevel blind spot:** The old impact-cell query probed a cardinal `1 px` AABB face strip (`|ny| ≥ |nx| → StripBelow`). Because bevel normals have `|ny| = 0.724 > |nx| = 0.690`, every bevel hit probed beneath the bottom vertex and missed the tile corner touching the diagonal side — turning a `1000 px/s` 45° Dirt slam from a 14-tile crater into a 0-tile bounce with `1000` crush.
   - **Fix:** Always seed `pathCells[0]` with the swept tile `(hitGx, hitGy)` and gather remaining path cells via polygon-overlap (`Collision.Check`) nudged `Epsilon + 0.5 px` along `-hitNormal`.
2. **Stale bounce-frame friction & unreflected bounce displacement:** Bouncing impacts previously ran `ApplyFrictionAtImpact`, stamped a persistent `SurfaceDistance` floor constraint (whose `GroundFriction = 2250` fired *again* on the next frame before the body separated past `2·Epsilon`), and projected remaining `displacement` along the struck face rather than reflecting it. A symmetric `(-124, -124)` rebound lost 61% of its horizontal speed (`→ (-49, -124)`).
   - **Fix:** On `bounced == true`, skip impact friction, clear any matching `SurfaceDistance`, guard pre-sweep `SurfaceDistance` friction against separating bodies (`vnRel > 10`), and advance the remaining step fraction via `displacement = body.Velocity * remainingDt`.

---

## 3. The Remaining Technical Problem

With the two bugs removed, the remaining inconsistencies come from two purely geometric sources that occur on any stepped or corner-dense surface (1×1 stairs, 2×1 stairs, 1×2 slopes, jagged craters, ledge corners).

### A. Sub-tile cliff between cardinal faces and the 43.6° hex bevel
On an `11 px` 1×1 stair step, roughly half the tile width (`dx = 1..5`) contacts the flat tread `(0, -1)` and the other half (`dx = 6..10, 0`) catches the exposed step corner on the hex's 43.6° bevel:

| Scenario (1×1 ascending stairs, Hardened) | Flat-face offsets | Bevel-corner offsets (1 px over) |
|---|---|---|
| Vertical drop, `vy = 600` | `n = (0, -1)` → bounces **straight up** `(0, -210)`, `crush = 600` | `n = (-0.69, -0.72)` → slings **down-left** `(-405, +175)` (still falling), `crush = 434` |
| Vertical drop, `vy = 400` | `vn = 400 ≥ 300` → bounces `(0, -140)` | `vn = 290 < 300` → **no bounce**, slides down `(-145, +139)` |
| Horizontal slam, `vx = 800` | `n = (-1, 0)` → bounces **straight left** `(-280, 0)`, `crush = 800` | `n = (-0.69, -0.72)` → **ramps up-right** `(+286, -539)`, `crush = 552` |
| Horizontal slam, `vx = 800` (Dirt) | Breaks **7 tiles**, stops `(0, 0)` | Breaks **1 corner tile**, skips up-right `(+392, -374)` |

### B. Multi-contact split in concave L-pockets (2 axes / 2 frames)
When slamming head-on at 45° (`vx = vy = v / √2`) into ascending stairs, offsets that miss the convex corner enter the inner L-pocket and resolve as two separate orthogonal hits (tread + riser):
- **Threshold & energy split:** Each hit sees `vn = v / √2` (half the kinetic energy per hit). At `v = 380` (`vx = vy = 269`), both faces fall below `BounceImpulseThreshold = 300` → dead stop (`off = 0..8`), while bevel hits (`off = 9..10`) see `vn = 380` → bounce.
- **Cross-frame split:** Depending on phase (`off = 4..8` at `v = 500`), the riser hit occurs on frame `N` and the tread hit on frame `N+1`. Because `LastCrushImpulse` resets each frame, a `500 px/s` slam splits into `354` + `354` (`0 HP` crush damage) instead of `500` (`0.25 HP`). On breakable Dirt (`v = 1000`), breaking the riser on frame `N` opens the tread below so the body keeps full `vy = +707` and plunges straight down, while `off = 0..3` & `9..10` stop dead in a 14-tile crater.

---

## 4. Candidate Approaches & Trade-Offs

### 1. Terrain-normal smoothing (local occupancy / SDF gradient)
Sample a weighted 3×3 or 5×5 neighborhood of solid tiles around the contact to estimate a macro surface normal (naturally yields 45° on 1×1, ~26.6° on 2×1, ~63.4° on 1×2, 0°/90° on flats without stair templates).
- **Primary flaw — geometric re-collision conflict:** Rotating the response normal away from the actual SAT normal `n_geo` can produce a post-impact velocity with `dot(v_after, n_geo) < 0` (e.g., deflecting a vertical drop down-slope at 45° while sitting on a flat `(0, -1)` tread). On the very next sweep iteration, SAT immediately hits the same flat tile and destroys the smoothed bounce. Solving this cleanly requires either clamping the response to stay outside `n_geo` (defeating down-slope deflection on flat treads) or changing the collision geometry itself (marching-squares / sloped tiles — high blast radius across `CObstacle`, lattice planner, checkers, and rendering).
- **Secondary edge cases:** 1-tile-thick floors, pillars, and 1-wide corridors require half-space masking so opposing/absent tiles don't cancel or flip the gradient; 90° cliff ledges round into ~45° ramps; mid-step cratering mutates the stencil between sweep iterations.

### 2. Impulse-scaled (Coulomb) impact friction: `|Δv_t| = min(|v_t|, μ · |Δv_n|)`
Zero terrain queries and physically grounded: tangential velocity loss scales with the normal impulse of the hit.
- **What it fixes:** Strongly tames bevel slingshots without touching low-speed locomotion. On Hardened stairs with `μ = 0.5`:
  - Vertical drop `vy = 600` on bevel: `(-405, +175)` → **`(-192, -27)`** (up-and-down-slope, no downward plunge).
  - Horizontal slam `vx = 800` on bevel: `(+286, -539)` → **`(+17, -283)`** (or `(-91, -180)` at `μ = 0.7`).
  - Diagonal slams onto flat floors lose horizontal speed in proportion to impact severity instead of skipping like ice.
- **Trap #1 — order-dependent L-pocket asymmetry:** Applying Coulomb friction *inside* the sweep loop scrubs the tangential component on hit 1 before hit 2 occurs. On a 45° slam (`vx = vy = 354`), tread-first scrubs `vx` below `300` and bounces straight up `(0, -124)`; riser-first bounces straight left `(-124, 0)`; bevel hits have `v_t ≈ 0` and bounce at 45° `(-112, -135)`.
- **Salvage — end-of-step net-normal impulse (`J_n = Σ Δv_n`):**
  - Defer impact friction until after the sweep loop finishes, computing `n_eff = normalize(J_n)` from the vector sum of all normal impulses in that step, and applying Coulomb friction perpendicular to `n_eff`.
  - For any **same-step** L-pocket hit (either order), `J_n = (-478, -478)` ⇒ `n_eff = (-0.707, -0.707)` ⇒ `v_t = 0` ⇒ **zero friction and exact order-independent `(-124, -124)` rebound**.
  - For **riser-then-tread across 2 frames**, keeping vertical walls frictionless (`n_eff.Y < -0.5` gate, preserving wall-slides and jump-into-wall feel) plus an optional 1-frame `PrevNormalImpulse` memory lets frame `N+1` form `normalize(J_n + J_prev)` so it won't wipe out the riser rebound.
  - For **tread-then-riser across 2 frames**, frame `N` legitimately completes before frame `N+1` hits the riser; keeping `μ` modest (`~0.25–0.4`) avoids harsh snaps.
- **What it does not fix:** Normal-component thresholds (`vn = 400` vs `290` at `vy = 400`, or `269` vs `380` in L-pockets) still differ across cardinal vs. bevel hits unless paired with a smooth restitution ramp or cross-frame crush window.

### 3. Orthogonal small-scope mitigations (composable with #2)
- **Smooth restitution ramp above `BounceImpulseThreshold`:** Replaces the binary `0% → 35%` step at `299 → 300 px/s` with a short ramp so modest sub-tile `vn` differences don't flip between dead stop and full bounce.
- **2-frame crush accumulation:** Vector-sums `CrushDv` across 2 consecutive frames when impacts are near-orthogonal, preventing 2-frame L-pocket hits from halving crush damage.
- **High-speed bevel cardinalization (alternative to Coulomb friction):** Above hard-impact speed, snap bevel normals to the dominant tile axis — makes hard impacts behave like box-vs-tile (100% uniform across all stair pitches and ledges, zero ramps/slingshots), at the cost of losing diagonal slope deflection on 1×1 stairs.

---

## 5. Implemented Solution (Delayed Velocity-Cutoff Coulomb Friction)

Implemented in [PhysicsWorld.cs](../Physics/PhysicsWorld.cs) (`ImpactFrictionMinSpeed = 220`, `ImpactFrictionRampWidth = 80`, `ImpactFrictionMu = 0.5`), with `PrevNormalDv` snapshotted in [PhysicsBody.cs](../Physics/PhysicsBody.cs) and [BodyState.cs](../Physics/BodyState.cs):

- Below `220 px/s` (above walk `60`, air `54`, wall-jump `90`, and dash `220`), delayed Coulomb friction is completely off.
- Above `220 px/s`, non-floating tile hits defer tangential friction until the end of `ResolveChunkCollisionsSwept`, where it is applied once perpendicular to `effNormal = normalize(netNormalDv)` (combining with `PrevNormalDv` when a floor/bevel hit immediately follows an orthogonal hard hit on the prior frame). Vertical walls and ceilings (`rawNormal.Y >= -0.5`) stay frictionless.
- **Measured results** ([StairImpactProbeTests.cs](../MTile.Tests/Sim/StairImpactProbeTests.cs)):
  - **Vertical drop (`vy = 600`, Hardened):** bevel hit changed from `(-405, +175)` (downward plunge) → **`(-192, -27)`** (clean upward-left hop); full-player `v = (0, 550)` bevel hit changed from `(-440, +120)` → **`(-205, -107)`**.
  - **Horizontal slam (`vx = 800`, Hardened):** bevel hit changed from `(+286, -539)` (forward ski-jump) → **`(+17, -283)`**.
  - **45° head-on (`speed = 500`, Hardened):** all 11 sub-tile offsets (`0..10` — tread→riser, riser→tread, 2-frame riser→tread, and bevel) rebound cleanly at **`(-121..-124, -124..-127)`** with zero order-dependent asymmetry and zero post-bounce bleed.
  - **Normal 22-tile fall onto Hardened stairs:** all offsets settle within ~1 tile horizontally (`x = 266..279`, vs `x = 197..279` previously).

### Remaining Optional Follow-Ups (if needed after playtesting)

1. **Bounce threshold sharpness:** `BounceImpulseThreshold = 300` is still a binary cutoff, so threshold-adjacent hits (`vy = 400` → `vn = 400` on flat vs `290` on bevel; `speed = 380` at 45° → `269` in pocket vs `380` on bevel) still bifurcate. A smooth restitution ramp above threshold would soften that if noticed in play.
2. **Cross-frame crush accumulation:** 2-frame L-pocket hits (`off = 4..8` at `500 px/s`) still split `LastCrushImpulse` across two steps (`354` then `354` vs `500`). Easy to add if stair crush damage feels inconsistent in combat.
