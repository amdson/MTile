using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Void sense for a brain on a stage with a kill plane (Stage.VoidY, e.g. `island`,
// `fractured_island`): a last-pass filter over the frame's finished input, like SpikeGuard,
// so it covers every maneuver — a backpedal walks off the rim as readily as the default chase.
//
//   * On the ground: never walk, slide or dash past an outer void rim. Small internal
//     fissures (1..MaxJumpGapTiles wide with reachable solid slab across) still stop a
//     passive walk so the bot never steps down into a crack, while permitting a deliberate
//     jump (Space + direction) or safe dash whose landing zone sits on the far slab.
//   * In the air over floor: a steer or dash that would carry the landing off the
//     stage is masked (unless steering into a reachable landing on the far side of a gap).
//   * In the air with no floor under the arc (jumped, or knocked, off stage): recovery
//     owns the input. Evaluates ALL nearby standable surfaces (main island, satellite
//     islands, and adjacent fractured slabs) by horizontal + vertical reachability,
//     avoiding tiny 1-tile splinters and unreachable high ledges, and steers / double-jumps /
//     air-dashes / wall-climbs onto the best reachable safe rim.
//
// Terrain is on screen, so it is read live. Inert when the sim has no void.
public sealed class VoidGuard
{
    public bool  Enabled = true;                         // ablation (tests)
    public int   DropTiles = 6;                          // deepest step-down still treated as floor
    public float DashReach = 8f * Chunk.TileSize;        // burst + carry, with margin
    public int   RimMargin = 2;                          // columns in from the rim a recovery aims at
    public int   MaxJumpGapTiles = 5;                    // widest internal fissure considered jumpable

    // Diagnostics.
    public int Stops, DashBlocks, Recoveries, DoubleJumps, Dashes;

    private bool _recovering;
    private int  _lastSpaceEdge = -100;
    private int  _crossingDir;
    private Vector2 _crossingRim;

    private static float T => Chunk.TileSize;
    private const float Gravity = 600f, AirSpeed = 54f, AirAccel = 900f;

    public static bool Active(BotView v) => !float.IsPositiveInfinity(v.Sim.VoidY);
    private static int VoidRow(BotView v) => (int)MathF.Floor(v.Sim.VoidY / T);

    // First solid row at or below `fromRow` and above the kill plane in column gx, or -1.
    public static int FloorRow(BotView v, int gx, int fromRow)
    {
        int end = VoidRow(v);
        for (int y = fromRow; y < end; y++) if (v.Solid(gx, y)) return y;
        return -1;
    }

    // First solid row at or below `fromRow` (above the kill plane) with at least 2 open
    // headroom rows above it so a body can actually stand there (skips overhangs/ceilings).
    public static int StandableFloorRow(BotView v, int gx, int fromRow)
    {
        int end = VoidRow(v);
        for (int y = fromRow; y < end; y++)
            if (v.Solid(gx, y) && !v.Solid(gx, y - 1) && !v.Solid(gx, y - 2))
                return y;
        return -1;
    }

    // Is there floor to stand on near world x, for a body whose feet are about at `feetY`?
    public bool FloorAt(BotView v, float x, float feetY)
    {
        if (!Active(v)) return true;
        int gx = (int)MathF.Floor(x / T), fy = (int)MathF.Floor(feetY / T);
        int row = FloorRow(v, gx, fy - 3);
        return row >= 0 && row <= fy + DropTiles;
    }

    // Is there any floor at all under (x, y) before the kill plane? False = off stage.
    public static bool OverFloor(BotView v, float x, float y)
        => !Active(v) || FloorRow(v, (int)MathF.Floor(x / T), (int)MathF.Floor(y / T) - 1) >= 0;

    // Walkable distance (px) from x to the nearest rim or fissure on side `dir`, for a body
    // with feet at feetY; +infinity when there is no drop within maxTiles (or no void).
    public float RimDistance(BotView v, float x, float feetY, int dir, int maxTiles = 40)
    {
        if (!Active(v)) return float.PositiveInfinity;
        for (int k = 1; k <= maxTiles; k++)
            if (!FloorAt(v, x + dir * k * T, feetY)) return (k - 1) * T;
        return float.PositiveInfinity;
    }

    // Inspect the gap just ahead of `fromX` in direction `dir`: true when there is a small
    // internal fissure (1..MaxJumpGapTiles wide) with a real standable slab (width >= 2,
    // step within [-3, +DropTiles]) on the far side — distinguishing jumpable cracks on
    // `fractured_island` from fatal outer void drops or distant satellite islands.
    public bool HasJumpableGap(BotView v, float fromX, float feetY, int dir,
                               out int gapTiles, out int farGx, out int farRow)
    {
        gapTiles = 0; farGx = 0; farRow = -1;
        if (!Active(v) || dir == 0) return false;
        int startGx = (int)MathF.Floor(fromX / T);
        int fy = (int)MathF.Floor(feetY / T);

        // Locate the first missing-floor column within 3 columns ahead.
        int gapStart = int.MinValue;
        for (int k = 0; k <= 3; k++)
        {
            int gx = startGx + dir * k;
            if (!FloorAt(v, (gx + 0.5f) * T, feetY)) { gapStart = gx; break; }
        }
        if (gapStart == int.MinValue) return false;

        int maxGap = Math.Max(1, MaxJumpGapTiles);
        int width = 0;
        for (int i = 0; i <= maxGap; i++)
        {
            int gx = gapStart + dir * i;
            int row = StandableFloorRow(v, gx, fy - 4);
            if (row >= 0 && row >= fy - 3 && row <= fy + DropTiles)
            {
                if (width == 0) return false;   // not actually a gap
                // Require at least a 2-tile wide landing slab so we never leap onto a 1-tile crumb.
                int nextRow = StandableFloorRow(v, gx + dir, row - 2);
                if (nextRow < 0 || Math.Abs(nextRow - row) > 2) return false;
                gapTiles = width;
                farGx = gx;
                farRow = row;
                return true;
            }
            width++;
        }
        return false;
    }

    // Pull a walk target back onto a standable slab/island and at least `margin` columns in
    // from either rim. Supports stepped fractured slabs (up to +/-5 rows from our feet) and
    // narrow satellite islands (centers cleanly when narrower than 2 * margin).
    public float ClampX(BotView v, float x, int margin = -1)
    {
        if (!Active(v)) return x;
        if (margin < 0) margin = RimMargin;
        float feet = v.Self.Body.Bounds.Bottom;
        int fy = (int)MathF.Floor(feet / T);

        float SlabFeet(float wx, out bool hasFloor)
        {
            int gx = (int)MathF.Floor(wx / T);
            int row = StandableFloorRow(v, gx, fy - 5);
            if (row >= 0 && row <= fy + DropTiles)
            {
                hasFloor = true;
                return row * T;
            }
            hasFloor = FloorAt(v, wx, feet);
            return feet;
        }

        float step = x > v.Me.X ? -T : T;
        int i = 0;
        float targetFeet = SlabFeet(x, out bool ok);
        while (!ok)
        {
            x += step;
            if (++i > 80 || (x - v.Me.X) * step > 0f) return v.Me.X;
            targetFeet = SlabFeet(x, out ok);
        }
        float l = RimDistance(v, x, targetFeet, -1, margin);
        float r = RimDistance(v, x, targetFeet,  1, margin);
        bool nl = !float.IsPositiveInfinity(l), nr = !float.IsPositiveInfinity(r);
        if (nl && nr) return x + (r - l) * 0.5f;          // narrower than two margins: its middle
        if (nl) return x + (margin * T - l);
        if (nr) return x - (margin * T - r);
        return x;
    }

    public void Apply(BotView v, ref PlayerInput input)
    {
        if (!Enabled || !Active(v)) return;
        var b = v.Self.Body.Bounds;
        float feet = b.Bottom;

        if (v.Grounded)
        {
            _recovering = false;
            _crossingDir = 0;
            int walk = input.Right ? 1 : input.Left ? -1 : 0;
            int d = walk != 0 ? walk : MathF.Abs(v.MyVel.X) > 20f ? MathF.Sign(v.MyVel.X) : 0;
            if (d != 0)
            {
                float lead = d > 0 ? b.Right : b.Left;
                int look = Math.Clamp(1 + (int)MathF.Ceiling(MathF.Max(0f, v.MyVel.X * d) * 0.2f / T), 2, 6);
                bool edge = false;
                for (int k = 1; k <= look && !edge; k++) edge = !FloorAt(v, lead + d * k * T, feet);
                if (edge)
                {
                    // Allow a deliberate jump takeoff across a small internal fissure (e.g.
                    // fractured_island), while still stopping passive walks at fissures and
                    // stopping ALL walks/jumps at outer void rims or distant satellite gaps.
                    int farGx = 0, farRow = -1;
                    bool jumpingFissure = input.Space && walk == d && !input.Down
                        && HasJumpableGap(v, lead, feet, d, out _, out farGx, out farRow);
                    if (jumpingFissure)
                    {
                        _crossingDir = d;
                        int inX = farGx + d;
                        int inRow = StandableFloorRow(v, inX, farRow - 2);
                        if (inRow < 0 || Math.Abs(inRow - farRow) > 2) { inX = farGx; inRow = farRow; }
                        _crossingRim = new Vector2(inX * T + T * 0.5f, inRow * T - 2f * T);
                    }
                    else
                    {
                        input.Left = input.Right = false;
                        if (v.MyVel.X * d > 25f) BotInput.Move(ref input, -d);
                        Stops++;
                    }
                }
            }
            BlockDashOffStage(v, ref input, feet);
            NoteSpace(v, input);
            return;
        }

        // Airborne. Where does the arc come down if nothing is pressed?
        bool drift = Lands(v, 0);
        if (drift && !_recovering)
        {
            int walk = input.Right ? 1 : input.Left ? -1 : 0;
            if (_crossingDir != 0 && walk == _crossingDir)
            {
                // Still lifting off toward the far side of a deliberate fissure jump.
                NoteSpace(v, input);
                return;
            }
            if (walk != 0 && !Lands(v, walk)) { input.Left = input.Right = false; Stops++; }
            BlockDashOffStage(v, ref input, feet);
            NoteSpace(v, input);
            return;
        }

        // If we deliberately took off across a jumpable internal fissure and still have the
        // far slab ahead of us, keep steering/double-jumping FORWARD onto that far slab
        // instead of letting FindRim yank us back onto the slab we just jumped from!
        if (_crossingDir != 0)
        {
            float ahead = (_crossingRim.X - v.Me.X) * _crossingDir;
            bool stillAhead = ahead > -T && ahead < (MaxJumpGapTiles + 5) * T
                           && v.Me.Y < _crossingRim.Y + 8f * T;
            var ab = v.Self.Abilities;
            bool canMakeIt = Lands(v, _crossingDir) || !ab.HasDoubleJumped || !ab.HasDashed
                          || v.Self.CurrentStateName is "JumpingState" or "RunningJumpState" or "DoubleJumpingState" or "DashState" or "WallSlidingState" or "LedgeGrabState";
            if (stillAhead && canMakeIt)
            {
                if (!_recovering) { _recovering = true; Recoveries++; }
                Recover(v, ref input, _crossingRim);
                NoteSpace(v, input);
                return;
            }
            _crossingDir = 0;
        }

        // If the bot is actively jumping/steering across a small fissure and steering toward
        // the far slab already lands safely on it, let the jump complete cleanly!
        int airWalk = input.Right ? 1 : input.Left ? -1 : 0;
        if (!_recovering && airWalk != 0 && Lands(v, airWalk))
        {
            BlockDashOffStage(v, ref input, feet);
            NoteSpace(v, input);
            return;
        }

        if (!FindRim(v, out Vector2 rim)) { NoteSpace(v, input); return; }   // nothing to aim at
        if (!_recovering) { _recovering = true; Recoveries++; }
        Recover(v, ref input, rim);
        NoteSpace(v, input);
    }

    private void NoteSpace(BotView v, PlayerInput input)
    {
        if (input.Space && !v.Previous.Space) _lastSpaceEdge = v.Frame;
    }

    // A dash chord aimed where the burst would end over nothing becomes a plain jump/guard.
    // Dashing across a narrow internal fissure (<= MaxJumpGapTiles + 1) onto a real solid
    // landing slab is permitted; dashing off an outer rim or wide void chasm is blocked.
    private void BlockDashOffStage(BotView v, ref PlayerInput input, float feet)
    {
        if (!(input.Space && input.Shift)) return;
        float ax = input.MouseWorldPosition.X - v.Me.X;
        if (MathF.Abs(ax) < 4f) return;
        int s = ax > 0f ? 1 : -1;

        int runGap = 0, maxGap = 0;
        for (float r = T; r <= DashReach; r += T)
        {
            if (FloorAt(v, v.Me.X + s * r, feet)) runGap = 0;
            else { runGap++; if (runGap > maxGap) maxGap = runGap; }
        }
        if (maxGap == 0) return;

        // If there was a gap along the burst, only allow it when it's a small fissure AND
        // there is solid landing floor waiting at the end of the dash.
        bool landingSafe = maxGap <= MaxJumpGapTiles + 1
            && FloorAt(v, v.Me.X + s * DashReach, feet)
            && FloorAt(v, v.Me.X + s * (DashReach + T), feet);
        if (!landingSafe)
        {
            input.Shift = false;
            DashBlocks++;
        }
    }

    // Ballistic rollout of the body centre from the current velocity; `steer` adds full air
    // control toward that side. True when the feet come down on a solid cell before the
    // kill plane. Drift keeps its lateral speed (no drag), which errs toward recovering early.
    private static bool Lands(BotView v, int steer)
    {
        const float dt = 1f / 30f;
        float foot = v.Self.Body.Bounds.Bottom - v.Me.Y;
        Vector2 p = v.Me, vel = v.MyVel;
        for (int i = 0; i < 150; i++)
        {
            if (steer != 0)
            {
                float along = vel.X * steer;
                if (along < AirSpeed) vel.X = steer * MathF.Min(AirSpeed, along + AirAccel * dt);
            }
            vel.Y += Gravity * dt;
            float nx = p.X + vel.X * dt;
            if (v.Solid(new Vector2(nx, p.Y))) { vel.X = 0f; nx = p.X; }   // ran into a face
            p = new Vector2(nx, p.Y + vel.Y * dt);
            if (p.Y > v.Sim.VoidY) return false;
            if (vel.Y >= 0f && v.Solid(new Vector2(p.X, p.Y + foot + 1f)) && !v.Solid(p)) return true;
        }
        return false;
    }

    // Best reachable standable rim across main island, satellite islands, and fractured slabs:
    // balances horizontal distance, vertical climb needed (against remaining double-jump / dash /
    // wall-climb reach), slab width (avoids 1-tile floating crumbs), and hostile spikes.
    private bool FindRim(BotView v, out Vector2 rim)
    {
        int cx = (int)MathF.Floor(v.Me.X / T);
        int top = (int)MathF.Floor(v.Me.Y / T) - 40;
        int endRow = VoidRow(v);
        var ab = v.Self.Abilities;
        float maxAirClimb = (!ab.HasDoubleJumped ? 68f : 0f)
                          + (!ab.HasDashed ? 78f : 0f)
                          + MathF.Max(0f, -v.MyVel.Y * 0.25f) + 38f;

        float bestCost = float.PositiveInfinity;
        int bestGx = 0, bestRow = -1, bestDir = 0;

        for (int k = 0; k <= 70; k++)
        for (int s = -1; s <= 1; s += 2)
        {
            if (k == 0 && s > 0) continue;
            int gx = cx + s * k;
            float surfaceX = (gx + 0.5f) * T;
            float dxPx     = MathF.Abs(surfaceX - v.Me.X);
            if (dxPx >= bestCost) continue;

            // Scan EVERY standable surface in column gx so upper satellite perches never hide
            // lower recovery islets stacked beneath them (and main decks never hide lower debris).
            for (int row = top; row < endRow; row++)
            {
                if (!v.Solid(gx, row) || v.Solid(gx, row - 1) || v.Solid(gx, row - 2)) continue;

                float surfaceY = row * T;
                float climbPx  = MathF.Max(0f, v.Me.Y - surfaceY);

                // Count contiguous slab width in direction `s` (up to 4) to separate real islands/slabs
                // from tiny 1-tile decorative crumbs/splinters.
                int slabWidth = 1;
                int walkDir = s != 0 ? s : 1;
                for (int w = 1; w <= 3; w++)
                {
                    int wr = StandableFloorRow(v, gx + walkDir * w, row - 2);
                    if (wr >= 0 && Math.Abs(wr - row) <= 2) slabWidth++;
                    else break;
                }
                if (k == 0)
                {
                    for (int w = 1; w <= 3; w++)
                    {
                        int wr = StandableFloorRow(v, gx - w, row - 2);
                        if (wr >= 0 && Math.Abs(wr - row) <= 2) slabWidth++;
                        else break;
                    }
                }

                // Is there a solid wall face under this rim we can wall-jump / climb up?
                bool climbableFace = climbPx > 0f && dxPx <= 14f * T && HasWallFaceBelow(v, gx, row, v.Me.Y);

                float cost = dxPx + climbPx * 1.35f;
                if (climbPx > maxAirClimb && !climbableFace)
                    cost += 380f + (climbPx - maxAirClimb) * 3.5f;
                if (slabWidth < 2)
                    cost += 140f;
                if (SpikeGuard.Hostile(v, gx, row))
                    cost += 55f;

                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestGx   = gx;
                    bestRow  = row;
                    bestDir  = k == 0 ? 0 : s;
                }
            }
        }

        if (bestRow < 0)
        {
            rim = default;
            return false;
        }

        // Step inward up to RimMargin columns ONLY while staying on the same contiguous surface,
        // so narrow fractured slabs and small satellite islands stay cleanly targeted.
        int inX = bestGx, inRow = bestRow;
        if (bestDir != 0)
        {
            for (int m = 1; m <= RimMargin; m++)
            {
                int nx = bestGx + bestDir * m;
                int nr = StandableFloorRow(v, nx, bestRow - 2);
                if (nr >= 0 && Math.Abs(nr - bestRow) <= 2) { inX = nx; inRow = nr; }
                else break;
            }
        }
        rim = new Vector2(inX * T + T * 0.5f, inRow * T - 2f * T);
        return true;
    }

    private static bool HasWallFaceBelow(BotView v, int gx, int topRow, float bodyY)
    {
        int bodyRow = (int)MathF.Floor(bodyY / T);
        int solidCount = 0;
        int span = Math.Min(bodyRow + 2, topRow + 18);
        for (int y = topRow; y <= span; y++)
            if (v.Solid(gx, y)) solidCount++;
        return solidCount >= 3;
    }

    private void Recover(BotView v, ref PlayerInput input, Vector2 rim)
    {
        int dir = rim.X >= v.Me.X ? 1 : -1;
        string st = v.Self.CurrentStateName;
        var ab = v.Self.Abilities;

        // Recovery owns the frame: no swings, guards or builds on the way back.
        input.LeftClick = input.RightClick = input.Shift = input.Up = input.Down = input.Space = false;
        BotInput.Move(ref input, dir);
        input.MouseWorldPosition = rim;

        bool canPress = !v.Previous.Space && v.Frame - _lastSpaceEdge >= 5;
        bool ledge = st is "LedgeGrabState" or "LedgePullState";
        bool faceAhead = v.Solid(v.Me + new Vector2(dir * (PlayerCharacter.Radius + T), 0f));
        if (ledge) { input.Up = true; return; }
        if (st == "WallSlidingState" || faceAhead)
        {
            // Below the lip against the island's side: climb it (see WallClimbManeuver).
            input.Up = true;
            if (st == "WallSlidingState" && canPress) input.Space = true;
            else if (st == "WallJumpingState" && v.MyVel.Y < 0f) input.Space = true;
            return;
        }

        bool rising = st is "JumpingState" or "RunningJumpState" or "WallJumpingState" or "DoubleJumpingState" or "LedgeJumpState";
        if (rising && v.MyVel.Y < 0f && v.Previous.Space) { input.Space = true; return; }   // hold for height
        if (st == "DashState") return;
        if (Lands(v, dir)) return;                       // steering alone makes it back

        if (!ab.HasDoubleJumped)
        {
            if (canPress) { input.Space = true; DoubleJumps++; }
            return;
        }
        if (!ab.HasDashed && v.MyVel.Y > -30f && canPress)
        {
            // Up and in: at the rim if it is above us, otherwise a steep reach toward it.
            Vector2 to = rim - v.Me;
            if (to.Y > -T || MathF.Abs(to.X) < 1f) to = new Vector2(dir * 0.75f, -0.66f);
            input.MouseWorldPosition = v.Me + Vector2.Normalize(to) * 100f;
            input.Space = true; input.Shift = true;
            Dashes++;
        }
    }
}
