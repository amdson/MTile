using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Distributes an impact's kinetic energy across the tiles around the contact point, so a
// fast body opens a crater rather than punching a body-width hole.
//
// MODEL. Every solid cell is a node carrying a displacement u. Each node is tied to the
// world by a stiff ground spring (k_g) and to each solid neighbour by a coupling spring
// (k_n). The struck cell is pinned at unit displacement along the impact direction and
// the rest relax around it. A cell breaks when the energy in its own ground spring,
// ½k_g|u|², exceeds the HP it has left.
//
// Setting ∂E/∂u_i = 0 for a free node gives
//
//     u_i = β · Σ_j w_ij u_j / (1 + β · Σ_j w_ij)        β = k_n / k_g
//
// — a damped weighted average of the neighbours, i.e. exactly one Jacobi sweep. So
// relaxation IS the solver here, not an approximation of a different one, and Beta is the
// only shape parameter: it alone sets how far energy travels before it dies out.
//
// WHY IT IS CHEAP. The system is linear and its energy is quadratic and homogeneous, so
// the field for any impact is a scalar multiple of the field for a unit impact. We relax
// once at unit amplitude to get φ and its ground-spring energy E1, then rescale by
// s = √(E_impact / E1). That is exact — there is no outer loop searching for the
// displacement that absorbs the right amount of energy.
//
// AFTER THE FIELD, three rules turn it into damage:
//   * SHARE. The relaxed field is read as a distribution — cell i takes a share |φ_i|² of
//     the impact — normalised over the ground springs alone, since they are where breakage
//     is decided. Including the coupling energy parks most of the impact in springs that
//     can never break anything and then refunds it.
//   * SPILL. A cell can only absorb the HP it has. Excess is spilled once, proportionally,
//     into whatever capacity the neighbourhood has left, so a hard hit widens the crater
//     rather than handing surplus back as forward motion. One pass, so it cannot cascade.
//   * YIELD. Below YieldFraction of a cell's full strength nothing is marked, but the
//     energy is still spent — under yield a material deforms elastically and springs back,
//     it does not hand the impactor its energy back.
//
// THREE THINGS THAT FALL OUT FOR FREE.
//   * Free surfaces amplify. A cell at the surface has fewer solid neighbours, so the
//     1/(1 + β·Σw) denominator is smaller and it moves further for the same neighbour
//     sum. That is real spalling behaviour, and it means a surface slam craters wide
//     while the same energy inside a tunnel stays narrow, with no special-casing.
//   * Craters follow damage. The threshold is HP *remaining*, so a crater preferentially
//     opens along rock that is already chipped.
//   * Work is bounded by construction. Rounds hops of propagation cannot reach past
//     Radius cells, whatever the impact speed.
//
// SHAPE AND SCALING NOTES.
//   * The 8-neighbourhood is deliberate. Propagating on 4 neighbours makes the support an
//     L1 ball, so craters come out as diamonds and read as an engine artifact. Diagonal
//     springs are weighted 1/√2 for their longer rest length.
//   * Radius grows as ln(E), not √E: φ decays geometrically per hop, so the break contour
//     sits where s·φ crosses the threshold, i.e. r ∝ ln(s) ∝ ½ln(E). Doubling the energy
//     adds to the crater radius instead of multiplying it. That saturates gracefully into
//     the Radius cap rather than slamming into it.
//
// DETERMINISM. Jacobi, not Gauss-Seidel: round t+1 is computed entirely from round t, so
// the result does not depend on traversal order and replays identically under rollback.
// The iteration count is fixed and no state outside the scratch buffers is touched.
public static class ImpactSpringField
{
    // How far energy can propagate, in cells, and how many relaxation sweeps to run.
    // Radius has to leave room for the biggest crater the model wants to make, or the
    // window edge starts deciding the shape instead of the physics — at 5 a hard hit came
    // out as a flat-sided rectangle, clipped rather than tapered.
    // Radius is in CELLS, so the physical window it buys shrinks with TileSize: at the old
    // 16px grid, Radius 7 gave a span of 2·7+1 = 15 cells = 240px. On the 11px grid the
    // same 7 would collapse to 165px and start clipping craters that used to taper, so it
    // is 10 here — span 21 = 231px, the closest to 240 without overshooting the cost (the
    // scratch buffers are Span·Span, 441 cells vs the old 225).
    // Rounds must be at least Radius — a Jacobi sweep advances influence exactly one hop,
    // so fewer would leave the outer ring permanently zero — but it also has to be enough
    // for the field to converge, and convergence gets slower as Beta rises. At Beta = 9,
    // five rounds is nowhere near settled and the crater comes out narrower than a much
    // softer material would give, which is the opposite of what the parameter means.
    // 20 ≥ 10, so Rounds still clears the Radius floor with room for convergence.
    public const int Radius = 10;
    public const int Rounds = 20;

    private const int Span = 2 * Radius + 1;
    private const int Cells = Span * Span;
    private const int Centre = Radius * Span + Radius;

    // β = k_n / k_g — the coupling-to-anchor stiffness ratio, and the only crater-shape
    // knob. Higher transmits energy further (wider, shallower); lower keeps it local
    // (narrower, deeper).
    private const float Beta = 3f;

    // Kinetic energy (½·Mass·v², in px/s and the Impact profile's mass units) per unit of
    // tile HP. Calibrated so a single Dirt cell gives way at roughly the speed it used to
    // under the old per-cell impulse cap, leaving the low-speed feel alone; the crater is
    // what the surplus above that now buys.
    // The calibration is per CELL, but what the impact should buy is a physical VOLUME of
    // rock, and a fixed area holds (16/11)² = 2.116x more cells on the 11px grid than on
    // the 16px grid this was tuned against. So the original 1/245000 is scaled by that
    // factor to keep the same energy carving the same physical crater:
    //     1/245000 · (16/11)² = 1/115800.
    private const float HpPerUnitEnergy = 1.0f / 115800f;

    // Below this share of a cell's remaining strength, an impact does nothing at all.
    // Real materials deform elastically under light load and spring back; only past the
    // yield point is the deformation permanent. Without a yield point every graze leaves
    // a mark and terrain quietly erodes under repeated footfalls and small landings — the
    // job ImpulseThreshold used to do in the old per-cell impulse model.
    private const float YieldFraction = 0.25f;

    // How many times surplus energy is re-offered to the neighbourhood. Each pass is
    // capped by what the cells can take, so one pass can leave energy unplaced; a handful
    // converges without ever being able to cascade.
    private const int SpillPasses = 4;

    // How much better coupling ACROSS the impact conducts than coupling ALONG it. At 1
    // the material is isotropic and a hit spreads as readily downward as sideways, so the
    // crater burrows as much as it widens. Above 1 the energy prefers to run sideways and
    // the crater opens out. Measured perpendicular to the impact direction rather than to
    // the world axes, so a hit into a wall widens along the wall the same way a hit into
    // the floor widens along the floor.
    private const float LateralBias = 2.6f;

    // Ring of 8 neighbours. Diagonals are √2 further apart, so their springs are weaker
    // by the same factor.
    private static readonly int[] NeighbourDx = { -1, 0, 1, -1, 1, -1, 0, 1 };
    private static readonly int[] NeighbourDy = { -1, -1, -1, 0, 0, 1, 1, 1 };
    private static readonly float[] NeighbourW =
    {
        0.70710678f, 1f, 0.70710678f,
        1f,              1f,
        0.70710678f, 1f, 0.70710678f,
    };

    // Per-thread scratch: the game steps on one thread, but the test runner steps
    // independent sims in parallel. Matches PhysicsWorld's _impactCellsScratch.
    [ThreadStatic] private static Vector2[] _phi;
    [ThreadStatic] private static Vector2[] _next;
    [ThreadStatic] private static float[] _hp;
    [ThreadStatic] private static float[] _yield;
    [ThreadStatic] private static float[] _weight;
    [ThreadStatic] private static bool[] _solid;
    [ThreadStatic] private static float[] _energy;

    public readonly struct Result
    {
        // Tile HP actually consumed — the energy the terrain took out of the body,
        // expressed in HP units. Convert back with EnergyForHp.
        public readonly float HpConsumed;
        // Whether every cell the body was about to move into gave way. The body only
        // carries on through the gap if this is true; cells that broke off to the side
        // widen the crater but do not open a path.
        public readonly bool PathCleared;

        // The part of HpConsumed that went into cells this impact BROKE. What cushions
        // the impactor: rock that gives way under it softens the stop. Chipped cells
        // don't count — a scar is cosmetic next to a cell that is gone, and counting
        // chips let a wide spray of them across stone soak up most of any hit.
        public readonly float HpBroken;

        public Result(float hpConsumed, bool pathCleared, float hpBroken = 0f)
        {
            HpConsumed = hpConsumed;
            PathCleared = pathCleared;
            HpBroken = hpBroken;
        }
    }

    public static float HpForEnergy(float energy) => energy * HpPerUnitEnergy;
    public static float EnergyForHp(float hp) => hp / HpPerUnitEnergy;

    // Relax the field around (gtx0, gty0), then chip or break everything the scaled field
    // reaches. `direction` is the unit vector the body is travelling along, `energyHp` its
    // available kinetic energy expressed in HP units, and `pathCells` the cells directly
    // in front of it (the contact silhouette) whose fate decides whether it breaks through.
    public static Result Apply(
        ChunkMap chunks, int gtx0, int gty0, Vector2 direction, float energyHp,
        System.Collections.Generic.List<(int gtx, int gty)> pathCells)
    {
        if (energyHp <= 0f) return new Result(0f, false);

        var phi = _phi ??= new Vector2[Cells];
        var next = _next ??= new Vector2[Cells];
        var hp = _hp ??= new float[Cells];
        var yield = _yield ??= new float[Cells];
        var weight = _weight ??= new float[8];
        var solid = _solid ??= new bool[Cells];
        var energy = _energy ??= new float[Cells];

        // ---- effective spring weights for this impact direction ------------------------
        // Depends only on `direction`, so it is worked out once here rather than per cell
        // per round. align = 1 for a neighbour straight along the impact, 0 for one square
        // across it.
        for (int k = 0; k < 8; k++)
        {
            float ox = NeighbourDx[k], oy = NeighbourDy[k];
            float inv = 1f / MathF.Sqrt(ox * ox + oy * oy);
            float align = MathF.Abs(direction.X * ox * inv + direction.Y * oy * inv);
            weight[k] = NeighbourW[k] * (1f + (LateralBias - 1f) * (1f - align));
        }

        // ---- sample the neighbourhood -------------------------------------------------
        bool anySolid = false;
        for (int ly = 0; ly < Span; ly++)
        {
            for (int lx = 0; lx < Span; lx++)
            {
                int i = ly * Span + lx;
                int gtx = gtx0 + lx - Radius;
                int gty = gty0 + ly - Radius;
                bool isSolid = chunks.GetCellState(gtx, gty) == TileState.Solid;
                solid[i] = isSolid;
                phi[i] = Vector2.Zero;
                next[i] = Vector2.Zero;
                if (!isSolid) { hp[i] = 0f; yield[i] = 0f; continue; }
                anySolid = true;
                var type = chunks.GetCellType(gtx, gty);
                float maxHp = chunks.MaxHPFor(gtx, gty, type);
                hp[i] = MathF.Max(0f, maxHp - chunks.Damage.Get(gtx, gty));
                // Yield is a property of the material, so it keys off full strength, not
                // what is left. Scaling it to remaining HP instead would shrink the
                // threshold as a tile weakens, letting ever-smaller taps finish off
                // anything already scratched — death by a thousand cuts.
                yield[i] = YieldFraction * maxHp;
            }
        }
        if (!anySolid || !solid[Centre]) return new Result(0f, false);

        // ---- relax at unit amplitude --------------------------------------------------
        // The struck cell is a Dirichlet boundary pinned along the impact direction; every
        // other solid cell relaxes around it. Cells beyond the window are treated as solid
        // and held at zero, which absorbs at the edge instead of reflecting off it.
        phi[Centre] = direction;
        for (int round = 0; round < Rounds; round++)
        {
            for (int ly = 0; ly < Span; ly++)
            {
                for (int lx = 0; lx < Span; lx++)
                {
                    int i = ly * Span + lx;
                    if (!solid[i]) { next[i] = Vector2.Zero; continue; }
                    if (i == Centre) { next[i] = direction; continue; }

                    // Pair horizontally symmetric neighbours (W+E, NW+NE, SW+SE) and N+S so
                    // horizontal reflection x ↦ -x gives bit-identical Jacobi updates.
                    Vector2 sumW = Vector2.Zero, sumE = Vector2.Zero;
                    Vector2 sumNW = Vector2.Zero, sumNE = Vector2.Zero;
                    Vector2 sumSW = Vector2.Zero, sumSE = Vector2.Zero;
                    Vector2 sumN = Vector2.Zero, sumS = Vector2.Zero;
                    double wNW = 0, wNE = 0, wW = 0, wE = 0, wSW = 0, wSE = 0, wN = 0, wS = 0;

                    for (int k = 0; k < 8; k++)
                    {
                        int nx = lx + NeighbourDx[k];
                        int ny = ly + NeighbourDy[k];
                        float w = weight[k];
                        bool oob = nx < 0 || nx >= Span || ny < 0 || ny >= Span;
                        int j = oob ? -1 : ny * Span + nx;
                        if (!oob && !solid[j]) continue;      // empty neighbour ⇒ no spring ⇒ free surface
                        Vector2 term = oob ? Vector2.Zero : w * phi[j];
                        switch (k)
                        {
                            case 0: wNW = w; sumNW = term; break;
                            case 1: wN  = w; sumN  = term; break;
                            case 2: wNE = w; sumNE = term; break;
                            case 3: wW  = w; sumW  = term; break;
                            case 4: wE  = w; sumE  = term; break;
                            case 5: wSW = w; sumSW = term; break;
                            case 6: wS  = w; sumS  = term; break;
                            default: wSE = w; sumSE = term; break;
                        }
                    }
                    double wsum = (wN + wS) + ((wW + wE) + ((wNW + wNE) + (wSW + wSE)));
                    Vector2 num = (sumN + sumS) + ((sumW + sumE) + ((sumNW + sumNE) + (sumSW + sumSE)));
                    next[i] = wsum <= 0 ? Vector2.Zero : (Beta * num) / (float)(1.0 + Beta * wsum);
                }
            }
            (phi, next) = (next, phi);
        }

        // ---- normalisation ------------------------------------------------------------
        // Sum the ground-spring energy at unit amplitude. Only the ground springs matter
        // here: they are where breakage is decided, so they are the reservoir the impact
        // is shared into. The coupling springs have already done their job by shaping the
        // relaxed field, and folding their stored energy into the budget would park most
        // of the impact in springs that can never break anything and then refund it —
        // which showed up as craters that stayed small however hard you hit AND a body
        // that barely decelerated.
        double groundE = 0.0;
        for (int ly = 0; ly < Span; ly++)
        {
            int row = ly * Span;
            int mid = Radius;
            if (solid[row + mid]) groundE += 0.5 * phi[row + mid].LengthSquared();
            for (int d = 1; d <= Radius; d++)
            {
                double pL = solid[row + mid - d] ? 0.5 * phi[row + mid - d].LengthSquared() : 0.0;
                double pR = solid[row + mid + d] ? 0.5 * phi[row + mid + d].LengthSquared() : 0.0;
                groundE += pL + pR;
            }
        }
        // Read the relaxed field as a distribution: cell i takes a share |phi_i|^2 of the
        // impact, and the shares sum to exactly the energy delivered.
        float e1 = (float)groundE;
        if (e1 <= 1e-9f) return new Result(0f, false);

        // Exact rescale: energy is quadratic in the field, so s² = E / E1.
        float s2 = energyHp / e1;


        // ---- share out, then spill the surplus -----------------------------------------
        double surplusD = 0.0;
        for (int ly = 0; ly < Span; ly++)
        {
            int row = ly * Span;
            for (int lx = 0; lx < Span; lx++)
            {
                int i = row + lx;
                if (!solid[i]) { energy[i] = 0f; continue; }
                energy[i] = 0.5f * s2 * phi[i].LengthSquared();
                if (energy[i] >= yield[i]) yield[i] = 0f;
                if (energy[i] > hp[i]) energy[i] = hp[i];
            }
            int mid = Radius;
            if (solid[row + mid])
            {
                float raw = 0.5f * s2 * phi[row + mid].LengthSquared();
                if (raw > hp[row + mid]) surplusD += raw - hp[row + mid];
            }
            for (int d = 1; d <= Radius; d++)
            {
                int iL = row + mid - d, iR = row + mid + d;
                double exL = solid[iL] ? Math.Max(0.0, 0.5 * s2 * phi[iL].LengthSquared() - hp[iL]) : 0.0;
                double exR = solid[iR] ? Math.Max(0.0, 0.5 * s2 * phi[iR].LengthSquared() - hp[iR]) : 0.0;
                surplusD += exL + exR;
            }
        }
        float surplus = (float)surplusD;

        for (int pass = 0; pass < SpillPasses && surplus > 1e-6f; pass++)
        {
            double wsumD = 0.0;
            for (int ly = 0; ly < Span; ly++)
            {
                int row = ly * Span;
                int mid = Radius;
                if (solid[row + mid] && energy[row + mid] < hp[row + mid]) wsumD += phi[row + mid].LengthSquared();
                for (int d = 1; d <= Radius; d++)
                {
                    int iL = row + mid - d, iR = row + mid + d;
                    double wL = (solid[iL] && energy[iL] < hp[iL]) ? phi[iL].LengthSquared() : 0.0;
                    double wR = (solid[iR] && energy[iR] < hp[iR]) ? phi[iR].LengthSquared() : 0.0;
                    wsumD += wL + wR;
                }
            }
            float wsum = (float)wsumD;
            if (wsum <= 1e-9f) break;

            double placedD = 0.0;
            for (int ly = 0; ly < Span; ly++)
            {
                int row = ly * Span;
                int mid = Radius;
                if (solid[row + mid])
                {
                    float room = hp[row + mid] - energy[row + mid];
                    if (room > 0f)
                    {
                        float give = MathF.Min(room, surplus * phi[row + mid].LengthSquared() / wsum);
                        energy[row + mid] += give;
                        placedD += give;
                    }
                }
                for (int d = 1; d <= Radius; d++)
                {
                    int iL = row + mid - d, iR = row + mid + d;
                    double gL = 0.0, gR = 0.0;
                    if (solid[iL])
                    {
                        float room = hp[iL] - energy[iL];
                        if (room > 0f) { float give = MathF.Min(room, surplus * phi[iL].LengthSquared() / wsum); energy[iL] += give; gL = give; }
                    }
                    if (solid[iR])
                    {
                        float room = hp[iR] - energy[iR];
                        if (room > 0f) { float give = MathF.Min(room, surplus * phi[iR].LengthSquared() / wsum); energy[iR] += give; gR = give; }
                    }
                    placedD += gL + gR;
                }
            }
            float placed = (float)placedD;
            if (placed <= 1e-9f) break;
            surplus -= placed;
        }

        // ---- chip and break -----------------------------------------------------------
        double consumedD = 0.0;
        double brokenHpD = 0.0;
        int broken = 0;
        var unitDir = direction.LengthSquared() > 1e-6f ? Vector2.Normalize(direction) : Vector2.Zero;
        float baseIntensity = MathHelper.Clamp(0.45f + MathF.Log2(1f + energyHp / 4f) * 0.24f, 0.45f, 1.25f);
        for (int ly = 0; ly < Span; ly++)
        {
            int row = ly * Span;
            int mid = Radius;
            if (solid[row + mid] && energy[row + mid] > 0f)
                consumedD += MathF.Min(energy[row + mid], hp[row + mid]);
            for (int d = 1; d <= Radius; d++)
            {
                int iL = row + mid - d, iR = row + mid + d;
                double cL = (solid[iL] && energy[iL] > 0f) ? MathF.Min(energy[iL], hp[iL]) : 0.0;
                double cR = (solid[iR] && energy[iR] > 0f) ? MathF.Min(energy[iR], hp[iR]) : 0.0;
                consumedD += cL + cR;
            }
            for (int lx = 0; lx < Span; lx++)
            {
                int i = row + lx;
                if (!solid[i] || energy[i] <= 0f) continue;
                if (energy[i] < yield[i]) continue;   // absorbed, but elastic — no scar

                int dx = lx - Radius;
                int dy = ly - Radius;
                int gtx = gtx0 + dx;
                int gty = gty0 + dy;
                Vector2 breakDir;
                float cellIntensity = baseIntensity;
                if (dx == 0 && dy == 0)
                {
                    breakDir = unitDir;
                }
                else
                {
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    var radial = new Vector2(dx / dist, dy / dist);
                    var blended = unitDir * 0.65f + radial * 0.50f;
                    breakDir = blended.LengthSquared() > 1e-6f
                        ? Vector2.Normalize(blended)
                        : (unitDir.LengthSquared() > 1e-6f ? unitDir : radial);
                    cellIntensity = baseIntensity * (1f - MathF.Min(dist / Radius, 1f) * 0.20f);
                }
                if (chunks.DamageCell(gtx, gty, energy[i], breakDir, cellIntensity)) { broken++; brokenHpD += hp[i]; }
            }
        }
        float consumed = (float)consumedD;
        float brokenHp = (float)brokenHpD;

        // ---- did the body's path open? ------------------------------------------------
        bool pathCleared = pathCells != null && pathCells.Count > 0;
        if (pathCleared)
        {
            foreach (var (gtx, gty) in pathCells)
            {
                if (chunks.GetCellState(gtx, gty) == TileState.Solid) { pathCleared = false; break; }
            }
        }

        return new Result(consumed, pathCleared, brokenHp);
    }
}
