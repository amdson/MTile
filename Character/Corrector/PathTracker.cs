using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The path-following core shared by every state that tracks a GEOMETRIC path
// with capped channels (Plans/LATTICE_PATH_PLANNER.md §3.7). Extracted from
// LatticeTracker so authored maneuvers (LedgePull's clip, ...) follow their
// paths the same way the lattice's walk follows its plan:
//
//   nominal    the exact free rollout — v += (F_baseline + g)·dt, p += v·dt;
//              channel forces enter linearly, nothing is predicted;
//   reference  a sliding BEAD per tick: the nearest point on the polyline to
//              the iterate's tick-T position, monotone along the path — where
//              along the path the body is, is the solve's own output (path
//              following, not trajectory tracking: there is no clock, so the
//              body keeps whatever speed it arrives with);
//   band       hard rows per tick: within Band of the bead PERPENDICULAR to
//              the path — progress along it is free;
//   progress   one soft row at the last tick along the chord body → last bead,
//              whose depth is what the channels could add at their caps —
//              "as fast as the channels allow", no target speed;
//   channels   the caller's (masks + caps); pace lives in their caps
//              (velocity-faded, the LegServo idiom), never in a target speed.
//
// The caller fills the free rollout (FreeRollout), its held-state samples
// (s.Samples — the masks' input), the polyline (BeginPolyline/AppendVertex)
// and the wall rows, then calls Solve with a policy that supplies the parts
// that differ per state; ApplyTick0 applies the result.
public interface IPathTrackPolicy
{
    // Rows after the per-tick band rows (e.g. an x-only speed cap). Return
    // the new row count.
    int AddRows(CorrectorScratch s, int H, float dt, int pass, int rowCount);
    // Progress-row authority along t̂ (the channels' unfaded caps projected on
    // it), from the held state in s.Samples. False: no progress row this solve.
    bool ProgressAuthority(CorrectorScratch s, Vector2 tAlong, out float capAlong);
    // Fill s.Problem.Channels (and their masks/caps); return the count.
    int BuildChannels(CorrectorScratch s, int H, int rowCount);
}

public struct PathTrackSettings
{
    public int     H;
    public float   Dt;
    public Vector2 Origin;          // body position
    public Vector2 Vel0;            // body velocity relative to support surface (for soft hover damping)
    public float   ArcStart;        // the body's arc position on the polyline (0 when it IS vertex 0; may be < 0)
    public int     VertexCount;     // polyline vertices in s.BeadVerts (< 2: no path)
    public float   Band;            // perpendicular following tolerance
    public float   ArcSpeedCap;     // hard cap on along-path speed; ∞ = none
    public float   HoverLineY;      // no path: band rows on y around this line; NaN = none
    public float   HoverY;          // continuous C-space hover target when HoverCenter is true; NaN = none
    public float   HoverDownMaxAccel; // downward accel cap for soft hover settling (≤ 1g: no suction)
    public bool    HoverCenter;     // emit critically-damped soft centerline rows inside the band
    public Vector2 FallbackTangent; // progress direction when there is no path
    public int     WallRows;        // rows already in s.Rows (terrain clearance)
    public int     Iterations;      // CorrectionSolver inner iterations
}

public static class PathTracker
{
    // 5 ticks: stopping times are 1–4 ticks (legs stop a 100 px/s descent in
    // one; tuck + gravity stop a rise in ~3), so the QP sees the deceleration
    // it will need.
    public  const int   Horizon            = 5;
    public  const int   BeadPasses         = 3;      // project → rows → solve, alternated
    private const int   ExactSweepCount    = 6;      // exact coordinate sweeps after the gradient solve
    public  const float HingeWeight        = 1e6f;   // the solver's stiffness constant
    public  const float ProgressHingeScale = 0.02f;
    // Soft hover-centering inside the ±Band dead-zone (50× softer than hard
    // wall/band rows so obstacles always win, strong enough to damp zero-g drift).
    public  const float CenterHingeScale   = 0.02f;
    private const float HoverOmega         = 24f;    // rad/s (τ = 42 ms, critically damped ζ = 1)
    private const float HoverUpMaxAccel    = 2400f;  // px/s² upward cap for soft settling

    // Critically-damped exponential settling profile from (e0, v0) toward 0,
    // with asymmetric acceleration caps (downward ≤ 1g so descending to hover
    // never pulls faster than gravity). Unconditionally stable at any dt.
    private static void ComputeCenterProfile(float e0, float v0, float dt, float maxDownAccel,
                                             Span<float> eCmd)
    {
        float e = e0, v = v0;
        float decay = MathF.Exp(-HoverOmega * dt);
        float downCap = maxDownAccel > 0f ? maxDownAccel : Simulation.WorldGravityY;
        for (int T = 0; T < eCmd.Length; T++)
        {
            float vExact = (v - HoverOmega * (v + HoverOmega * e) * dt) * decay;
            float aEff = Math.Clamp((vExact - v) / dt, -HoverUpMaxAccel, downCap);
            v += aEff * dt;
            e += v * dt;
            eCmd[T] = e;
        }
    }

    // Half a lattice cell: the following tolerance every path tracker uses —
    // the path's resolution, not a clearance (the tiles are the wall rows).
    public static float FollowBand(MovementConfig cfg)
        => 0.5f * (float)Chunk.TileSize / Math.Clamp(cfg.LatticeCellsPerTile, 2, 8);

    // ── Nominal: the exact free rollout ──────────────────────────────────
    // p̄_T into s.DeliverySamples, v̄_T into s.CoastVel. The baseline is
    // whatever the state has already put in body.AppliedForce.
    public static void FreeRollout(CorrectorScratch s, PhysicsBody body, Vector2 gravity, int H, float dt)
    {
        Vector2 aFree = body.AppliedForce + gravity;
        Vector2 v = body.Velocity, pos = body.Position;
        for (int k = 0; k < H; k++)
        {
            v += aFree * dt; pos += v * dt;
            s.DeliverySamples[k].Pos = pos;
            s.CoastVel[k] = v;
        }
    }

    // Held-state samples (the masks' and caps' input): the body's current
    // state for every tick, as the tracker freezes it per solve.
    public static void HoldSamples(CorrectorScratch s, PhysicsBody body, int H, float floorY, bool grounded)
    {
        for (int k = 0; k < H; k++)
        {
            s.Samples[k].Pos      = body.Position;
            s.Samples[k].Vel      = body.Velocity;
            s.Samples[k].FloorY   = floorY;
            s.Samples[k].Grounded = grounded;
        }
    }

    // ── Polyline: vertex 0 is the body, then the path's nodes ────────────
    public static int BeginPolyline(CorrectorScratch s, Vector2 origin)
    {
        s.BeadVerts[0] = origin; s.BeadArc[0] = 0f;
        return 1;
    }

    // Appends q (dropping a duplicate of the last vertex); false when full.
    public static bool AppendVertex(CorrectorScratch s, ref int nv, Vector2 q)
    {
        if ((q - s.BeadVerts[nv - 1]).LengthSquared() < 1e-6f) return true;
        if (nv >= s.BeadVerts.Length) return false;
        s.BeadArc[nv] = s.BeadArc[nv - 1] + (q - s.BeadVerts[nv - 1]).Length();
        s.BeadVerts[nv] = q; nv++;
        return true;
    }

    // ── The solve: sliding beads, outer passes of project → rows → solve ─
    // Leaves the final pass in s.Problem / s.Z / s.TickDv.
    public static void Solve<TPolicy>(CorrectorScratch s, in PathTrackSettings set, ref TPolicy policy)
        where TPolicy : struct, IPathTrackPolicy
    {
        int H = set.H, nv = set.VertexCount;
        float dt = set.Dt, band = set.Band;
        bool havePath  = nv >= 2;
        bool hoverLine = !havePath && !float.IsNaN(set.HoverLineY);
        bool arcSpeed  = havePath && float.IsFinite(set.ArcSpeedCap);
        var pr = s.Problem;
        // The terrain rows as built. Each pass keeps only those the route
        // itself satisfies (plan §12): the planner decided which tiles are
        // avoided; a wall or ceiling the route runs into is hit, not braked
        // for.
        Span<ClearanceRow> wall = stackalloc ClearanceRow[set.WallRows];
        for (int i = 0; i < set.WallRows; i++) wall[i] = s.Rows[i];
        Span<Vector2> beadQ = stackalloc Vector2[H];
        Span<Vector2> beadT = stackalloc Vector2[H];
        Span<float>   beadS = stackalloc float[H];
        // Each tick's own projection, before the bead's forward-only clamp:
        // negative = behind vertex 0, on the first segment's backward extension.
        Span<float>   rawS  = stackalloc float[H];
        Span<float>   eCmd  = stackalloc float[H];

        for (int pass = 0; pass < BeadPasses; pass++)
        {
            Vector2 tLast = set.FallbackTangent, qLast = set.Origin;
            if (havePath)
            {
                float sPrev = set.ArcStart;
                for (int T = 0; T < H; T++)
                {
                    Vector2 delta = pass == 0 ? Vector2.Zero : s.TrackDelta[T];
                    rawS[T] = ProjectArc(s.BeadVerts, s.BeadArc, nv, s.DeliverySamples[T].Pos + delta);
                    float sT = MathF.Max(sPrev, rawS[T]);
                    sPrev = sT;
                    PointAt(s.BeadVerts, s.BeadArc, nv, sT, out beadQ[T], out beadT[T]);
                    beadS[T] = sT;
                }
                tLast = beadT[H - 1]; qLast = beadQ[H - 1];
            }
            else
            {
                // No polyline (a refused plan with nothing beyond its seed, or
                // no route): the route is the body's own ray along the
                // fallback tangent — intent, which is what the tracker drives
                // along in that regime. Zero tangent: the route is the body.
                var ft = set.FallbackTangent;
                for (int T = 0; T < H; T++)
                {
                    float a = MathF.Max(0f, Vector2.Dot(s.DeliverySamples[T].Pos - set.Origin, ft));
                    beadQ[T] = set.Origin + ft * a;
                }
            }

            int rowCount = 0;
            for (int i = 0; i < wall.Length; i++)
            {
                int k = Math.Clamp(wall[i].Tick, 0, H - 1);
                if (RouteSatisfies(wall[i], beadQ[k] - s.DeliverySamples[k].Pos))
                    s.Rows[rowCount++] = wall[i];
            }

            // Soft critically-damped hover settling profile inside the ±band
            // dead-zone (eliminates zero-g vertical ping-pong on flat ground and
            // after landings/vaults while staying 50× softer than hard rows).
            bool doCenter = set.HoverCenter && (havePath || hoverLine);
            if (doCenter)
            {
                if (havePath)
                {
                    PointAt(s.BeadVerts, s.BeadArc, nv, set.ArcStart, out var q0, out var t0);
                    var n0 = new Vector2(-t0.Y, t0.X);
                    if (n0.Y < 0f) n0 = -n0;
                    // On flat segments where continuous HoverY lies inside the cell's band,
                    // center on HoverY rather than the quantized lattice cell center so
                    // starting/stopping and cell boundaries never cause a height kick.
                    var q0Target = (MathF.Abs(t0.Y) < 0.05f && !float.IsNaN(set.HoverY)
                                    && MathF.Abs(set.HoverY - q0.Y) <= band + 0.05f)
                        ? new Vector2(q0.X, set.HoverY) : q0;
                    float e0 = Vector2.Dot(set.Origin - q0Target, n0);
                    float v0 = Vector2.Dot(set.Vel0, n0);
                    ComputeCenterProfile(e0, v0, dt, set.HoverDownMaxAccel, eCmd);
                }
                else
                {
                    ComputeCenterProfile(set.Origin.Y - set.HoverLineY, set.Vel0.Y, dt, set.HoverDownMaxAccel, eCmd);
                }
            }

            for (int T = 0; T < H; T++)
            {
                Vector2 delta = pass == 0 ? Vector2.Zero : s.TrackDelta[T];
                Vector2 pT = s.DeliverySamples[T].Pos + delta;
                if (havePath)
                {
                    float sT = beadS[T];
                    var q = beadQ[T]; var t = beadT[T];
                    var n = new Vector2(-t.Y, t.X);
                    // Canonicalize band normal downward so walking right (t=+x) and walking
                    // left (t=-x) emit the band row pair in identical vertical order (CR-1).
                    if (n.Y < 0f) n = -n;
                    // e: the FREE rollout's offset from the bead along n
                    // (rows measure Δp from the free rollout).
                    float e = Vector2.Dot(pT - q, n) - Vector2.Dot(delta, n);
                    // The band is the SIDEWAYS row, and there is no route behind
                    // vertex 0 to be beside: back there the first segment is only
                    // a line continued, and on a tilted segment (the seed's drop to
                    // the hover line) travel away from the route read as
                    // perpendicular error that rising cured — a body knocked back
                    // from a route behind it was lifted off the floor. A tick more
                    // than the band (the path's resolution: the seed's grid snap)
                    // behind the start is behind the route, which is along-path
                    // error: Drive's and the progress row's, never the band's.
                    if (rawS[T] >= -band)
                    {
                        s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = n,  Depth = -band - e, HingeScale = 1f, Reference = true };
                        s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = -n, Depth = e - band,  HingeScale = 1f, Reference = true };
                        if (doCenter)
                        {
                            var nDown = n.Y < 0f ? -n : n;
                            var qTarget = (MathF.Abs(t.Y) < 0.05f && !float.IsNaN(set.HoverY)
                                           && MathF.Abs(set.HoverY - q.Y) <= band + 0.05f)
                                ? new Vector2(q.X, set.HoverY) : q;
                            float eFree = Vector2.Dot(pT - qTarget, nDown) - Vector2.Dot(delta, nDown);
                            s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal =  nDown, Depth = eCmd[T] - eFree, HingeScale = CenterHingeScale, Reference = true };
                            s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = -nDown, Depth = eFree - eCmd[T], HingeScale = CenterHingeScale, Reference = true };
                        }
                    }
                    if (arcSpeed)
                    {
                        // A speed along the path: the body's arc position is the
                        // bead's, so the cap is the bead's own coordinate,
                        // s_T − s_body ≤ speed·(T+1)·dt.
                        float sFree = sT - set.ArcStart - Vector2.Dot(delta, t);
                        s.Rows[rowCount++] = new ClearanceRow
                            { Tick = T, Normal = -t, Depth = sFree - set.ArcSpeedCap * (T + 1) * dt, HingeScale = 1f, Reference = true };
                    }
                }
                else if (hoverLine)
                {
                    float e = s.DeliverySamples[T].Pos.Y - set.HoverLineY;
                    s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = new Vector2(0f, 1f),  Depth = -band - e, HingeScale = 1f, Reference = true };
                    s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = new Vector2(0f, -1f), Depth = e - band,  HingeScale = 1f, Reference = true };
                    if (doCenter)
                    {
                        s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = new Vector2(0f, 1f),  Depth = eCmd[T] - e, HingeScale = CenterHingeScale, Reference = true };
                        s.Rows[rowCount++] = new ClearanceRow { Tick = T, Normal = new Vector2(0f, -1f), Depth = e - eCmd[T], HingeScale = CenterHingeScale, Reference = true };
                    }
                }
            }
            rowCount = policy.AddRows(s, H, dt, pass, rowCount);

            // Progress: what the channels could add along t̂ by the last tick
            // at their caps — Σ_k (T−k+1)·dt² = dt²·(T+1)(T+2)/2. t̂ is the
            // CHORD body → last bead, the direction the plan takes over the
            // horizon, not the last segment's tangent: a cell-quantized path
            // zigzags, and a descending segment tangent prices a TUCK as
            // progress.
            if (havePath)
            {
                // ...measured from the body's own point ON the route, not from
                // the body: the body's offset from the route is perpendicular
                // error (the band's), and a body at rest beside the route made
                // that offset the whole chord — "progress" pointed at the route.
                PointAt(s.BeadVerts, s.BeadArc, nv, set.ArcStart, out var q0, out _);
                var chord = qLast - q0;
                if (chord.LengthSquared() > 1e-6f) tLast = Vector2.Normalize(chord);
            }
            if (policy.ProgressAuthority(s, tLast, out float capAlong))
            {
                int T9 = H - 1;
                float progDepth = capAlong * dt * dt * (T9 + 1) * (T9 + 2) * 0.5f;
                // Never ask Progress for more displacement than ArcSpeedCap allows:
                // otherwise Progress stays perpetually unsatisfied at walk speed and
                // pushes Drive past ArcSpeed, triggering a tug-of-war with Redirect.
                if (arcSpeed)
                {
                    Vector2 delta9 = pass == 0 ? Vector2.Zero : s.TrackDelta[T9];
                    float sFree9 = beadS[T9] - set.ArcStart - Vector2.Dot(delta9, beadT[T9]);
                    float legal = MathF.Max(0f, set.ArcSpeedCap * (T9 + 1) * dt - sFree9);
                    progDepth = MathF.Min(progDepth, legal);
                }
                if (progDepth > 1e-5f)
                {
                    s.Rows[rowCount++] = new ClearanceRow
                    {
                        Tick = T9, Normal = tLast, HingeScale = ProgressHingeScale,
                        Depth = progDepth,
                    };
                }
            }

            pr.H = H; pr.Dt = dt;
            pr.CoastVel = s.CoastVel;
            pr.Rows = s.Rows; pr.RowCount = rowCount;
            pr.ChannelCount = policy.BuildChannels(s, H, rowCount);
            // No Δ-smoothing: caps and the band bound the plan, and "as fast
            // as possible" IS bang-bang (a launch is the legs at their cap on
            // tick 0; smoothing anchored it to the previous frame's output).
            for (int c = 0; c < pr.ChannelCount; c++) pr.PrevApplied[c] = Vector2.Zero;
            pr.DeltaWeight = 0f;
            pr.HingeWeight = HingeWeight;
            pr.InnerIterations = set.Iterations;
            // Contact-push attribution is only consumed on the final pass (ApplyTick0).
            pr.RowPush = (pass == BeadPasses - 1 || !havePath) ? s.RowPush : null;

            CorrectionSolver.Solve(pr, s.Z, s.ZScratch);
            // The applied tick, exactly (the sweeps under-deliver: a channel a
            // row asks for at its cap reaches a few percent of it).
            CorrectionSolver.ExactSweeps(pr, s.Z, ExactSweepCount, H);
            CorrectorChannels.ComputeTickDv(s, pr, H, dt);
            if (!havePath) break;                                // no beads to slide
            // Corrected displacement per tick for the next pass's projection:
            // δv at tick k moves tick T by (T − k + 1)·dt.
            for (int T = 0; T < H; T++)
            {
                var d = Vector2.Zero;
                for (int k = 0; k <= T; k++) d += s.TickDv[k] * ((T - k + 1) * dt);
                s.TrackDelta[T] = d;
            }
        }
    }

    // The whole loop for a state whose only actuators are its policy's
    // channels: free rollout from the state's baseline (already in
    // body.AppliedForce), held samples, terrain clearance rows, the bead
    // solve, and tick 0 applied. The polyline must already be in s.BeadVerts
    // (BeginPolyline/AppendVertex, or BuildClipPolyline).
    public static void FollowPolyline<TPolicy>(EnvironmentContext ctx, CorrectorScratch s, int nv,
        ref TPolicy policy, float floorY = float.PositiveInfinity, bool grounded = false)
        where TPolicy : struct, IPathTrackPolicy
    {
        var cfg = MovementConfig.Current;
        var body = ctx.Body;
        float dt = ctx.Dt;
        int H = Math.Min(Horizon, BallisticPredictor.MaxHorizon);
        FreeRollout(s, body, ctx.Gravity + ctx.ExternalAccel, H, dt);
        HoldSamples(s, body, H, floorY, grounded);
        // The path is guidance; the tiles are the constraint (LatticeTracker's
        // wall rows, same margin).
        int wallRows = ClearanceConstraintBuilder.Build(ctx.Chunks, body.Polygon, s.DeliverySamples, H,
            LatticePathPlanner.Clearance, ClearanceConstraintBuilder.DefaultDeepViolation, s.Rows, out _);
        wallRows = Math.Min(wallRows, ClearanceConstraintBuilder.MaxEvents - (3 * H + 1));
        float arcStart = nv >= 2 ? ProjectArc(s.BeadVerts, s.BeadArc, nv, body.Position) : 0f;
        Vector2 fallbackT = Vector2.Zero;
        if (nv >= 2) PointAt(s.BeadVerts, s.BeadArc, nv, arcStart, out _, out fallbackT);
        var set = new PathTrackSettings
        {
            H = H, Dt = dt, Origin = body.Position, ArcStart = arcStart, VertexCount = nv,
            Band = FollowBand(cfg),
            ArcSpeedCap = float.PositiveInfinity,
            HoverLineY  = float.NaN,
            FallbackTangent = fallbackT,
            WallRows = wallRows,
            Iterations = cfg.FoldIterations,
        };
        Solve(s, set, ref policy);
        ApplyTick0(s, body, dt);
        if (s.CaptureTrajectories)
        {
            int m = Math.Min(nv, BallisticPredictor.MaxHorizon);
            for (int i = 0; i < m; i++) s.SolvedTrajectory[i] = new CoastSample { Pos = s.BeadVerts[i] };
            s.SolvedCount = m;
            for (int k = 0; k < H; k++) s.BallisticTrajectory[k] = s.DeliverySamples[k];
            s.BallisticCount = H;
        }
    }

    // Applies tick 0 of the last solve to the body and records the ledger.
    public static void ApplyTick0(CorrectorScratch s, PhysicsBody body, float dt)
    {
        body.AppliedForce += s.TickDv[0] / dt;
        s.Ledger.Record(s.Problem, s.Z, s.RowPush, s.Samples, dt);
    }

    // Does the route point (the bead the body follows at the row's tick)
    // satisfy a terrain row? The row asks the body to move Depth along Normal
    // from the free rollout; routeOffset = bead − free-rollout sample at that
    // tick. Tested against the tile itself (the row's depth less the margin
    // it was inflated by): the planner keeps its nodes that same margin
    // clear, so a route that goes around a tile always passes, and one whose
    // extension enters the tile (a refused plan's ray into a wall, a jump's
    // column into a ceiling) fails.
    public static bool RouteSatisfies(in ClearanceRow row, Vector2 routeOffset)
        => Vector2.Dot(routeOffset, row.Normal) >= row.Depth - LatticePathPlanner.Clearance;

    // Arc length of the nearest point on the polyline (vertices 0..nv−1,
    // last segment extended as a ray — the honest carry past the end — and
    // the first extended backward the same way: arc < 0 behind vertex 0).
    public static float ProjectArc(ReadOnlySpan<Vector2> verts, ReadOnlySpan<float> arc, int nv, Vector2 p)
    {
        float best = float.PositiveInfinity, bestArc = 0f;
        for (int i = 0; i + 1 < nv; i++)
        {
            var a = verts[i]; var d = verts[i + 1] - a;
            float len2 = d.LengthSquared();
            if (len2 < 1e-9f) continue;
            float t = Vector2.Dot(p - a, d) / len2;
            bool last = i + 2 == nv;
            if (i > 0) t = MathF.Max(0f, t);
            if (!last) t = MathF.Min(1f, t);
            var q = a + d * t;
            float dist2 = (p - q).LengthSquared();
            if (dist2 < best) { best = dist2; bestArc = arc[i] + t * MathF.Sqrt(len2); }
        }
        return bestArc;
    }

    // Point and unit tangent at arc length `s` (past the end: along the last
    // segment's ray).
    public static void PointAt(ReadOnlySpan<Vector2> verts, ReadOnlySpan<float> arc, int nv, float s,
                               out Vector2 q, out Vector2 t)
    {
        int i = 0;
        while (i + 2 < nv && s > arc[i + 1]) i++;
        var a = verts[i]; var d = verts[i + 1] - a;
        float len = d.Length();
        t = len > 1e-6f ? d / len : new Vector2(1f, 0f);
        q = a + t * (s - arc[i]);
    }

    // ── Authored paths ───────────────────────────────────────────────────
    // A retargeted reference clip as a GEOMETRIC path: its time
    // parametrization is dropped — the tracker's caps set the pace. The
    // polyline starts at the body and continues from the clip node just past
    // the body's own projection onto the clip, so a body that has already
    // moved along (or arrived moving) is not pulled back to the clip start.
    // Returns the vertex count in s.BeadVerts; totalArc = the full clip's
    // retargeted length (for deriving a pace from an authored duration).
    public const int ClipPathSamples = 24;
    // Penetration tolerance (px) for IsPolylineClear: ignores tiny flush wall/floor
    // grazes at maneuver start while catching any real obstacle (ceiling, overhang,
    // hanging block) intersecting the authored clip.
    public const float ClipGrazeTolerance = 1.0f;

    public static int BuildClipPolyline(CorrectorScratch s, Vector2 origin,
        HermiteClipDocument clip, in ReferenceFrame frame, out float totalArc)
    {
        Span<Vector2> pts = stackalloc Vector2[ClipPathSamples + 1];
        Span<float>   arc = stackalloc float[ClipPathSamples + 1];
        for (int i = 0; i <= ClipPathSamples; i++)
        {
            pts[i] = frame.Map(clip.Eval((float)i / ClipPathSamples));
            arc[i] = i == 0 ? 0f : arc[i - 1] + (pts[i] - pts[i - 1]).Length();
        }
        totalArc = arc[ClipPathSamples];
        float a0 = MathF.Max(0f, ProjectArc(pts, arc, ClipPathSamples + 1, origin));   // behind the clip's start = at its start
        int nv = BeginPolyline(s, origin);
        for (int i = 1; i <= ClipPathSamples; i++)
            if (arc[i] > a0 + 0.5f) AppendVertex(s, ref nv, pts[i]);
        if (nv < 2)
        {
            // Past the clip's end: the path continues along its final direction
            // FROM ITS END POINT — a point on that ray just ahead of the body's own
            // projection — so a body that overshot the arc (a vault cresting high
            // past its gate) is drawn back onto the authored line. A ray from the
            // body itself would hold the body at whatever height it overshot to.
            var end = pts[ClipPathSamples];
            var dir = end - pts[ClipPathSamples - 1];
            float len = dir.Length();
            dir = len > 1e-6f ? dir / len : new Vector2(1f, 0f);
            float ahead = MathF.Max(0f, a0 - totalArc) + 2f * (totalArc / ClipPathSamples);
            AppendVertex(s, ref nv, end + dir * ahead);
        }
        return nv;
    }

    // C-space filter for an authored clip polyline: true when every vertex after
    // `origin` stays clear of solid C-obstacles (within `grazeTolerance`).
    public static bool IsPolylineClear(ChunkMap chunks, Polygon body,
        ReadOnlySpan<Vector2> verts, int nv, float grazeTolerance = ClipGrazeTolerance)
    {
        var template = CObstacleTemplate.For(body);
        for (int i = 1; i < nv; i++)
            if (template.Penetration(chunks, verts[i]) > grazeTolerance)
                return false;
        return true;
    }

    // Clip-first, C-space lattice fallback for any preset Hermite clip:
    //   1. Retarget the authored clip and filter its remaining path in C-space.
    //   2. Clear → keep the exact preset clip (zero lattice work, exact animation sync).
    //   3. Obstructed → fall back to the existing LatticePathPlanner.Solve along
    //      `fallbackDir` in real C-space (writes the planned samples into s.LatticePath
    //      and loads the polyline into s.BeadVerts; returns `latticeCount` so the caller
    //      can inspect where the plan goes).
    //   4. Blocked (Solve returns < 2 samples) → keep the original clip for an honest
    //      bonk until state timeout (`usedFallback = false`).
    public static int BuildClipOrFallback(
        ChunkMap chunks, Polygon body, CorrectorScratch s, Vector2 origin, Vector2 velocity,
        HermiteClipDocument clip, in ReferenceFrame frame,
        Vector2 fallbackDir, bool hover, float hoverOffset, float riseCost, float recoverCost,
        out float totalArc, out int latticeCount, out bool usedFallback,
        float lookahead = 0f)
    {
        int clipNv = BuildClipPolyline(s, origin, clip, frame, out totalArc);
        if (IsPolylineClear(chunks, body, s.BeadVerts, clipNv))
        {
            latticeCount = 0;
            usedFallback = false;
            return clipNv;
        }

        latticeCount = s.Lattice.Solve(chunks, body, origin, velocity,
            fallbackDir, hover, hoverOffset, riseCost, recoverCost,
            s.LatticePath, out _, out _, lookahead);
        if (latticeCount >= 2)
        {
            int nv = BeginPolyline(s, s.LatticePath[0].Pos);
            for (int i = 1; i < latticeCount; i++) AppendVertex(s, ref nv, s.LatticePath[i].Pos);
            if (nv >= 2)
            {
                usedFallback = true;
                return nv;
            }
        }
        else if (latticeCount == 1)
        {
            int nv = BeginPolyline(s, origin);
            AppendVertex(s, ref nv, s.LatticePath[0].Pos);
            if (nv >= 2)
            {
                usedFallback = true;
                return nv;
            }
        }

        // No route from the planner: keep the clip so the body makes an honest bonk
        // until timeout rather than dropping limply.
        usedFallback = false;
        return clipNv;
    }
}
