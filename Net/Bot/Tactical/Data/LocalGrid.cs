using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Sliding 40x24 local terrain + hazard + rim snapshot published to BotBlackboard.
// Reusable flat arrays => zero per-frame allocations after construction.
public sealed class LocalGridData
{
    public const int DefaultW = 40;
    public const int DefaultH = 24;

    public int X0, Y0;
    public readonly int W;
    public readonly int H;
    public int LastUpdateFrame = -1;

    // Flat cell arrays indexed by (gy - Y0) * W + (gx - X0).
    public readonly bool[]     Solid;
    public readonly TileType[] Material;
    public readonly bool[]     HostileSpike;
    public readonly bool[]     Rotted;
    public readonly float[]    HazardDanger;

    // Per-column summaries indexed by (gx - X0).
    public readonly int[]  FloorRow;
    public readonly bool[] VoidColumn;

    // Stage / rim / backstop scalars (all opponent reads strictly 6f-delayed via BotView/ApexSense).
    public bool  OnVoidStage;
    public float StageCenterX;

    public float SelfRimLeft  = float.PositiveInfinity;
    public float SelfRimRight = float.PositiveInfinity;
    public float SelfBackRim  = float.PositiveInfinity;

    // Outer-void rim distances: skip narrow internal jumpable fissures (1..5 tiles with a solid
    // landing slab across) so fractured_island fissures don't trigger fatal-abyss panic!
    public float SelfOuterRimLeft  = float.PositiveInfinity;
    public float SelfOuterRimRight = float.PositiveInfinity;
    public float SelfOuterBackRim  = float.PositiveInfinity;

    public float OppRimLeft   = float.PositiveInfinity;
    public float OppRimRight  = float.PositiveInfinity;
    public float OppBackRim   = float.PositiveInfinity;

    public float OppOuterRimLeft  = float.PositiveInfinity;
    public float OppOuterRimRight = float.PositiveInfinity;
    public float OppOuterBackRim  = float.PositiveInfinity;

    public bool  SelfOffStage;
    public bool  OppOffStage;
    // True when opponent is over floor (e.g., a satellite island) separated from us by a wide (>5 tile) void gap.
    public bool  OppAcrossVoidGap;
    public bool  OppOnSatellite;      // Directional: Me holds wider main deck while Opp sits on a satellite/wing
    public bool  SelfOnSatellite;     // Directional: Me is stranded on a narrow satellite while Opp holds main deck

    public float SelfBackstopDist = float.PositiveInfinity;
    public float OppBackstopDist  = float.PositiveInfinity;

    public float SelfVoidLaunchDanger;
    public float OppVoidLaunchDanger;

    public LocalGridData(int w = DefaultW, int h = DefaultH)
    {
        W = w;
        H = h;
        int n = w * h;
        Solid        = new bool[n];
        Material     = new TileType[n];
        HostileSpike = new bool[n];
        Rotted       = new bool[n];
        HazardDanger = new float[n];
        FloorRow     = new int[w];
        VoidColumn   = new bool[w];
    }

    public int Index(int gx, int gy) => (gy - Y0) * W + (gx - X0);

    public bool InBounds(int gx, int gy)
        => gx >= X0 && gx < X0 + W && gy >= Y0 && gy < Y0 + H;

    public bool IsSolid(int gx, int gy)
        => InBounds(gx, gy) && Solid[(gy - Y0) * W + (gx - X0)];

    public TileType GetMaterial(int gx, int gy)
        => InBounds(gx, gy) ? Material[(gy - Y0) * W + (gx - X0)] : TileType.Stone;

    public bool IsHostileSpike(int gx, int gy)
        => InBounds(gx, gy) && HostileSpike[(gy - Y0) * W + (gx - X0)];

    public bool IsRotted(int gx, int gy)
        => InBounds(gx, gy) && Rotted[(gy - Y0) * W + (gx - X0)];

    public float GetHazardDanger(int gx, int gy)
        => InBounds(gx, gy) ? HazardDanger[(gy - Y0) * W + (gx - X0)] : 0f;

    public float GetHazardDanger(Vector2 worldPos)
    {
        var c = BotView.Cell(worldPos);
        return GetHazardDanger(c.X, c.Y);
    }

    public int GetFloorRow(int gx)
    {
        int i = gx - X0;
        return i >= 0 && i < W ? FloorRow[i] : -1;
    }

    public bool IsVoidCol(int gx)
    {
        int i = gx - X0;
        return i >= 0 && i < W && VoidColumn[i];
    }

    // Matches NavGrid.IsStandCell against the cached local window.
    public bool IsStandCell(int gx, int gy)
    {
        if (!InBounds(gx, gy) || !InBounds(gx, gy + 1)) return false;
        int floorIdx = (gy + 1 - Y0) * W + (gx - X0);
        if (!Solid[floorIdx] || HostileSpike[floorIdx]) return false;
        for (int k = 0; k < NavGrid.HeadroomCells; k++)
        {
            int ry = gy - k;
            if (ry < Y0) return false;
            if (Solid[(ry - Y0) * W + (gx - X0)]) return false;
        }
        return true;
    }

    // Horizontal distance in columns from gx to the nearest void column in direction dir (-1/+1)
    // inside the local window, or maxScan if none found.
    public int LocalVoidDistCols(int gx, int dir, int maxScan = 16)
    {
        if (!OnVoidStage || dir == 0) return maxScan;
        for (int k = 1; k <= maxScan; k++)
        {
            int cx = gx + dir * k;
            int i = cx - X0;
            if (i < 0 || i >= W) return maxScan;
            if (VoidColumn[i]) return k - 1;
        }
        return maxScan;
    }

    // Horizontal distance in columns to the nearest TRUE OUTER VOID (ignoring internal fissures
    // <= maxJumpGap columns wide that have >= 2 solid floor columns immediately across).
    public int LocalOuterVoidDistCols(int gx, int dir, int maxScan = 16, int maxJumpGap = 5)
    {
        if (!OnVoidStage || dir == 0) return maxScan;
        int k = 1;
        while (k <= maxScan)
        {
            int cx = gx + dir * k;
            int i = cx - X0;
            if (i < 0 || i >= W) return maxScan;
            if (!VoidColumn[i]) { k++; continue; }

            // Measure gap width from k.
            int gapStart = k;
            int gapW = 0;
            while (k <= maxScan && gapW <= maxJumpGap)
            {
                int j = (gx + dir * k) - X0;
                if (j < 0 || j >= W) return gapStart - 1;
                if (!VoidColumn[j]) break;
                gapW++;
                k++;
            }
            if (gapW > maxJumpGap) return gapStart - 1;

            // Verify there is at least a 2-column slab on the far side (within window).
            int farIdx = (gx + dir * k) - X0;
            int farNext = (gx + dir * (k + 1)) - X0;
            bool hasSlab = farIdx >= 0 && farIdx < W && !VoidColumn[farIdx]
                        && (farNext < 0 || farNext >= W || !VoidColumn[farNext]);
            if (!hasSlab) return gapStart - 1;
        }
        return maxScan;
    }
}

public sealed class LocalGridSensor : ISensor
{
    public string Name => "LocalGrid";
    public int CadenceFrames => 2;

    private const float SiegeWindowSeconds = 2.5f;
    private const float TntWindowSeconds   = 2.0f;
    private const int   BackstopScanTiles  = 20;
    private const int   RimScanTiles       = 40;

    public void Update(BotContext ctx)
    {
        var v = ctx.View;
        var data = ctx.Board.GetOrCreate(() => new LocalGridData());
        data.LastUpdateFrame = v.Frame;

        int w = data.W;
        int h = data.H;
        float ts = Chunk.TileSize;

        var meCell  = BotView.Cell(v.Me);
        var oppCell = BotView.Cell(v.TargetPos);

        // Center window on midpoint when players are within 34 tiles horizontally and 18 vertically,
        // otherwise center near Me biased toward TargetPos.
        int dxCells = oppCell.X - meCell.X;
        int dyCells = oppCell.Y - meCell.Y;
        int cx, cy;
        if (Math.Abs(dxCells) <= 34 && Math.Abs(dyCells) <= 18)
        {
            cx = (meCell.X + oppCell.X) >> 1;
            cy = (meCell.Y + oppCell.Y) >> 1;
        }
        else
        {
            cx = meCell.X + Math.Clamp(dxCells, -10, 10);
            cy = meCell.Y + Math.Clamp(dyCells, -5, 5);
        }

        int x0 = cx - (w >> 1);
        int y0 = cy - (h >> 1);

        // Guarantee Me is inside with at least 2-tile margin, and Opp too when within 34x18.
        x0 = Math.Clamp(x0, meCell.X - (w - 3), meCell.X - 2);
        y0 = Math.Clamp(y0, meCell.Y - (h - 3), meCell.Y - 2);
        if (Math.Abs(dxCells) <= 34)
        {
            int minX0 = Math.Max(meCell.X, oppCell.X) - (w - 3);
            int maxX0 = Math.Min(meCell.X, oppCell.X) - 2;
            if (minX0 <= maxX0) x0 = Math.Clamp(x0, minX0, maxX0);
        }
        if (Math.Abs(dyCells) <= 18)
        {
            int minY0 = Math.Max(meCell.Y, oppCell.Y) - (h - 3);
            int maxY0 = Math.Min(meCell.Y, oppCell.Y) - 2;
            if (minY0 <= maxY0) y0 = Math.Clamp(y0, minY0, maxY0);
        }

        data.X0 = x0;
        data.Y0 = y0;

        var ch   = v.Sim.Chunks;
        int team = v.Self.Team;
        bool onVoid = VoidGuard.Active(v);
        data.OnVoidStage = onVoid;

        // 1. Scan terrain cells in window.
        int n = w * h;
        Array.Clear(data.HazardDanger, 0, n);

        for (int j = 0; j < h; j++)
        {
            int gy = y0 + j;
            int rowOff = j * w;
            for (int i = 0; i < w; i++)
            {
                int gx = x0 + i;
                int idx = rowOff + i;
                var st = ch.GetCellState(gx, gy);
                bool solid = st == TileState.Solid;
                data.Solid[idx] = solid;
                if (solid)
                {
                    data.Material[idx] = ch.GetCellType(gx, gy);
                    data.HostileSpike[idx] = SpikeGuard.Hostile(v, gx, gy);
                    data.Rotted[idx] = ch.Rot.Has(gx, gy) || (ch.GetCellFlags(gx, gy) & CellFlags.Rot) != 0;
                }
                else
                {
                    data.Material[idx] = TileType.Stone;
                    data.HostileSpike[idx] = st == TileState.Spike
                        && SpikeContactSystem.Opposes(ch.GetCellTeam(gx, gy), team);
                    data.Rotted[idx] = false;
                }
            }
        }

        // 2. Per-column FloorRow & VoidColumn.
        int refRow = meCell.Y;
        int voidRow = onVoid ? (int)MathF.Floor(v.Sim.VoidY / ts) : y0 + h + 16;

        double centerSumX = 0.0;
        int    centerCols = 0;

        for (int i = 0; i < w; i++)
        {
            int gx = x0 + i;
            int bestFloor = -1;
            int bestDist  = int.MaxValue;

            // Prefer standable floor rows inside the window closest to player elevation.
            for (int j = 2; j < h; j++)
            {
                int idx = j * w + i;
                if (data.Solid[idx] && !data.Solid[(j - 1) * w + i] && !data.Solid[(j - 2) * w + i])
                {
                    int gy = y0 + j;
                    int d = Math.Abs(gy - refRow);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestFloor = gy;
                    }
                }
            }

            if (bestFloor < 0)
            {
                // Fallback: look below the window down to voidRow (or +10 rows on non-void).
                int maxY = onVoid ? voidRow : y0 + h + 10;
                int startY = y0;
                for (int gy = startY; gy < maxY; gy++)
                {
                    if (v.Solid(gx, gy) && !v.Solid(gx, gy - 1))
                    {
                        bestFloor = gy;
                        break;
                    }
                }
            }

            if (onVoid)
            {
                bool hasAnyFloor = bestFloor >= 0 || VoidGuard.FloorRow(v, gx, y0) >= 0;
                data.VoidColumn[i] = !hasAnyFloor;
                data.FloorRow[i]   = hasAnyFloor ? bestFloor : -1;
            }
            else
            {
                data.VoidColumn[i] = false;
                data.FloorRow[i]   = bestFloor;
            }

            if (!data.VoidColumn[i] && data.FloorRow[i] >= 0)
            {
                centerSumX += (gx + 0.5) * ts;
                centerCols++;
            }
        }

        // Compute stable StageCenterX (on void stages widen scan slightly if local window sits at a rim).
        if (onVoid)
        {
            double wideSum = 0.0;
            int wideCount = 0;
            int scanFrom = meCell.X - 32;
            int scanTo   = meCell.X + 32;
            int probeTop = Math.Min(meCell.Y, oppCell.Y) - 10;
            for (int gx = scanFrom; gx <= scanTo; gx++)
            {
                if (VoidGuard.FloorRow(v, gx, probeTop) >= 0)
                {
                    wideSum += (gx + 0.5) * ts;
                    wideCount++;
                }
            }
            if (wideCount > 0)
                data.StageCenterX = (float)(wideSum / wideCount);
            else if (centerCols > 0)
                data.StageCenterX = (float)(centerSumX / centerCols);
            else
                data.StageCenterX = 0.5f * (v.Me.X + v.TargetPos.X);
        }
        else
        {
            data.StageCenterX = centerCols > 0
                ? (float)(centerSumX / centerCols)
                : 0.5f * (v.Me.X + v.TargetPos.X);
        }

        // 3. Accumulate HazardDanger from SiegePods, aged TNT, and aged incoming projectiles.
        AccumulateSiegeDanger(v, data);
        AccumulateTntDanger(v, data);
        AccumulateProjectileDanger(ctx, data);

        // 4. Scalar rim, off-stage, backstop, and void-launch danger facts.
        RefreshActorTelemetry(ctx);
    }

    // Recomputes frame-current actor-relative rim, off-stage, backstop, and void-launch danger
    // every frame (even on cached grid frames) so side switches never leave rim data stale.
    public void RefreshActorTelemetry(BotContext ctx)
    {
        var v    = ctx.View;
        var data = ctx.Board.Get<LocalGridData>();
        if (data == null) return;
        float ts    = Chunk.TileSize;
        bool onVoid = data.OnVoidStage;

        // Anchor rim scans to the actual floor row beneath each body so jumping mid-island
        // never falsely reports rim=0 / SelfVoidLaunchDanger=1.0!
        float selfFeetY = AnchorFeetToFloor(v, v.Me.X, v.Self.Body.Bounds.Bottom, onVoid);
        float oppFeetY  = AnchorFeetToFloor(v, v.TargetPos.X, v.TargetPos.Y + BarrierPlanner.Bottom, onVoid);

        if (onVoid)
        {
            data.SelfRimLeft  = MeasureRim(v, ctx.Void, v.Me.X, selfFeetY, -1);
            data.SelfRimRight = MeasureRim(v, ctx.Void, v.Me.X, selfFeetY,  1);
            data.SelfBackRim  = v.Toward > 0 ? data.SelfRimLeft : data.SelfRimRight;

            data.SelfOuterRimLeft  = MeasureOuterRim(v, v.Me.X, selfFeetY, -1);
            data.SelfOuterRimRight = MeasureOuterRim(v, v.Me.X, selfFeetY,  1);
            data.SelfOuterBackRim  = v.Toward > 0 ? data.SelfOuterRimLeft : data.SelfOuterRimRight;

            data.OppRimLeft   = MeasureRim(v, ctx.Void, v.TargetPos.X, oppFeetY, -1);
            data.OppRimRight  = MeasureRim(v, ctx.Void, v.TargetPos.X, oppFeetY,  1);
            data.OppBackRim   = v.Toward > 0 ? data.OppRimRight : data.OppRimLeft;

            data.OppOuterRimLeft  = MeasureOuterRim(v, v.TargetPos.X, oppFeetY, -1);
            data.OppOuterRimRight = MeasureOuterRim(v, v.TargetPos.X, oppFeetY,  1);
            data.OppOuterBackRim  = v.Toward > 0 ? data.OppOuterRimRight : data.OppOuterRimLeft;

            data.SelfOffStage = IsTrulyOffStage(v, v.Me.X, v.Me.Y);
            data.OppOffStage  = IsTrulyOffStage(v, v.TargetPos.X, v.TargetPos.Y);
            data.OppAcrossVoidGap = !data.SelfOffStage && !data.OppOffStage
                && HasWideVoidBetween(v, v.Me.X, v.TargetPos.X, MathF.Min(v.Me.Y, v.TargetPos.Y) - 4f * ts);

            // Directional satellite awareness: compare deck span widths so MoveEdgeGuard only
            // guards the lip when WE hold the main deck and OPP is on a satellite/outer wing!
            if (data.OppAcrossVoidGap)
            {
                float selfSpan = (float.IsFinite(data.SelfOuterRimLeft)  ? data.SelfOuterRimLeft  : 40f * ts)
                               + (float.IsFinite(data.SelfOuterRimRight) ? data.SelfOuterRimRight : 40f * ts);
                float oppSpan  = (float.IsFinite(data.OppOuterRimLeft)   ? data.OppOuterRimLeft   : 40f * ts)
                               + (float.IsFinite(data.OppOuterRimRight)  ? data.OppOuterRimRight  : 40f * ts);
                data.OppOnSatellite  = selfSpan >= oppSpan - 2f * ts;
                data.SelfOnSatellite = oppSpan  >  selfSpan + 2f * ts;
            }
            else
            {
                data.OppOnSatellite  = false;
                data.SelfOnSatellite = false;
            }

            // Launch danger uses OUTER void rims so 2-tile fractured_island fissures don't cause panic!
            data.SelfVoidLaunchDanger = ComputeVoidLaunchDanger(
                data.SelfOffStage, data.SelfOuterBackRim, v.Me.X, v.TargetPos.X, data.StageCenterX, ts);
            data.OppVoidLaunchDanger  = ComputeVoidLaunchDanger(
                data.OppOffStage, data.OppOuterBackRim, v.TargetPos.X, v.Me.X, data.StageCenterX, ts);
        }
        else
        {
            data.SelfRimLeft = data.SelfRimRight = data.SelfBackRim = float.PositiveInfinity;
            data.SelfOuterRimLeft = data.SelfOuterRimRight = data.SelfOuterBackRim = float.PositiveInfinity;
            data.OppRimLeft  = data.OppRimRight  = data.OppBackRim  = float.PositiveInfinity;
            data.OppOuterRimLeft = data.OppOuterRimRight = data.OppOuterBackRim = float.PositiveInfinity;
            data.SelfOffStage = data.OppOffStage = data.OppAcrossVoidGap = data.OppOnSatellite = data.SelfOnSatellite = false;
            data.SelfVoidLaunchDanger = 0f;
            data.OppVoidLaunchDanger  = 0f;
        }

        data.SelfBackstopDist = MeasureBackstop(v, v.Me, -v.Toward);
        data.OppBackstopDist  = MeasureBackstop(v, v.TargetPos, v.Toward);
    }

    // Projects an airborne body's feet down to the actual floor directly underneath it (if any)
    // so mid-stage jumps don't exceed VoidGuard.DropTiles and report false rim=0.
    private static float AnchorFeetToFloor(BotView v, float x, float rawFeetY, bool onVoid)
    {
        if (!onVoid) return rawFeetY;
        float ts = Chunk.TileSize;
        int gx = (int)MathF.Floor(x / ts);
        int gy = (int)MathF.Floor(rawFeetY / ts);
        int fl = VoidGuard.FloorRow(v, gx, gy - 2);
        if (fl < 0) return rawFeetY;
        float floorTopY = fl * ts;
        return floorTopY > rawFeetY ? floorTopY : rawFeetY;
    }

    // Measures distance to a TRUE OUTER VOID (> maxJumpGap consecutive void columns),
    // bridging across narrow internal fissures (1..5 tiles) on fractured_island.
    private static float MeasureOuterRim(BotView v, float x, float feetY, int dir)
    {
        float ts = Chunk.TileSize;
        int startGx = (int)MathF.Floor(x / ts);
        int curFy   = (int)MathF.Floor(feetY / ts);
        const int maxJumpGap = 5;

        int k = 1;
        while (k <= RimScanTiles)
        {
            int gx = startGx + dir * k;
            int row = VoidGuard.FloorRow(v, gx, curFy - 5);
            if (row >= 0 && row <= curFy + 8)
            {
                curFy = row;
                k++;
                continue;
            }

            // Gap starts at column k: check if it is a narrow jumpable internal fissure.
            int gapStart = k;
            int gapW = 0;
            int farRow = -1;
            while (gapW <= maxJumpGap && k <= RimScanTiles)
            {
                int cgx = startGx + dir * k;
                int r = VoidGuard.StandableFloorRow(v, cgx, curFy - 5);
                if (r >= 0 && r <= curFy + 8)
                {
                    farRow = r;
                    break;
                }
                gapW++;
                k++;
            }

            if (farRow >= 0 && gapW <= maxJumpGap)
            {
                // Verify at least 2-tile slab on the far side.
                int nextRow = VoidGuard.StandableFloorRow(v, startGx + dir * (k + 1), farRow - 3);
                if (nextRow >= 0 && Math.Abs(nextRow - farRow) <= 3)
                {
                    curFy = farRow;
                    k++;
                    continue;
                }
            }

            return (gapStart - 1) * ts;
        }
        return float.PositiveInfinity;
    }

    // True when there is a >5-column continuous void chasm between xA and xB (e.g. main island vs satellite).
    private static bool HasWideVoidBetween(BotView v, float xA, float xB, float topY)
    {
        float ts = Chunk.TileSize;
        int gA = (int)MathF.Floor(xA / ts);
        int gB = (int)MathF.Floor(xB / ts);
        if (Math.Abs(gA - gB) <= 6) return false;
        int lo = Math.Min(gA, gB) + 1;
        int hi = Math.Max(gA, gB) - 1;
        int fromRow = (int)MathF.Floor(topY / ts);
        int run = 0;
        for (int gx = lo; gx <= hi; gx++)
        {
            if (VoidGuard.FloorRow(v, gx, fromRow) < 0)
            {
                if (++run > 5) return true;
            }
            else run = 0;
        }
        return false;
    }

    // Distinguishes genuine off-stage falls from mid-air hops over a narrow (1..5 tile) internal
    // fissure on fractured_island so crossing a crack never triggers false OffStage/vd=1.0 panic.
    private static bool IsTrulyOffStage(BotView v, float x, float y)
    {
        if (VoidGuard.OverFloor(v, x, y)) return false;
        float ts = Chunk.TileSize;
        int gx = (int)MathF.Floor(x / ts);
        int gy = (int)MathF.Floor(y / ts);
        bool leftFloor = false;
        bool rightFloor = false;
        for (int k = 1; k <= 3; k++)
        {
            if (!leftFloor)
            {
                int rL = VoidGuard.FloorRow(v, gx - k, gy - 4);
                if (rL >= 0 && rL >= gy - 2 && rL <= gy + 9) leftFloor = true;
            }
            if (!rightFloor)
            {
                int rR = VoidGuard.FloorRow(v, gx + k, gy - 4);
                if (rR >= 0 && rR >= gy - 2 && rR <= gy + 9) rightFloor = true;
            }
            if (leftFloor && rightFloor) return false; // Airborne over a narrow internal fissure.
        }
        return true;
    }

    private static float MeasureRim(BotView v, VoidGuard vg, float x, float feetY, int dir)
    {
        if (vg != null) return vg.RimDistance(v, x, feetY, dir, RimScanTiles);
        float ts = Chunk.TileSize;
        int fy = (int)MathF.Floor(feetY / ts);
        for (int k = 1; k <= RimScanTiles; k++)
        {
            int gx = (int)MathF.Floor((x + dir * k * ts) / ts);
            int row = VoidGuard.FloorRow(v, gx, fy - 3);
            if (row < 0 || row > fy + 6) return (k - 1) * ts;
        }
        return float.PositiveInfinity;
    }

    private static float MeasureBackstop(BotView v, Vector2 bodyPos, int backDir)
    {
        if (backDir == 0) return float.PositiveInfinity;
        float ts = Chunk.TileSize;
        int startGx = (int)MathF.Floor(bodyPos.X / ts);
        int torsoGy = (int)MathF.Floor(bodyPos.Y / ts);
        for (int k = 1; k <= BackstopScanTiles; k++)
        {
            int gx = startGx + backDir * k;
            if (v.Solid(gx, torsoGy) || v.Solid(gx, torsoGy - 1))
                return (k - 0.5f) * ts;
        }
        return float.PositiveInfinity;
    }

    private static float ComputeVoidLaunchDanger(
        bool offStage, float backRimPx, float subjectX, float threatX, float centerX, float ts)
    {
        if (offStage) return 1f;
        float rimZone = 13f * ts;
        if (backRimPx >= rimZone) return 0f;

        float baseDanger = Math.Clamp(1f - backRimPx / rimZone, 0f, 1f);
        // Opponent standing between subject and stage center amplifies launch danger.
        bool threatBetweenCenter = (subjectX < centerX && threatX > subjectX)
                                || (subjectX > centerX && threatX < subjectX);
        float dist = MathF.Abs(threatX - subjectX);
        float proximity = Math.Clamp(1f - dist / 180f, 0f, 1f);
        float boost = threatBetweenCenter ? 0.35f * proximity : 0.10f * proximity;
        return Math.Clamp(baseDanger * (0.75f + boost) + (backRimPx < 4f * ts ? 0.25f : 0f), 0f, 1f);
    }

    private static void AccumulateSiegeDanger(BotView v, LocalGridData data)
    {
        var pods = v.SiegePods;
        if (pods.Count == 0) return;

        float ts = Chunk.TileSize;
        float blastPad = SiegeBlast.BlastRadius + ts;

        for (int pIdx = 0; pIdx < pods.Count; pIdx++)
        {
            var p = pods[pIdx];
            if (p.Dormant || p.HasFired || p.IsDead) continue;
            float ttf = p.GrowSeconds - p.Growth;
            if (ttf > SiegeWindowSeconds) continue;

            float urgency = Math.Clamp(1f - ttf / SiegeWindowSeconds, 0.25f, 1f);
            StampDisc(data, p.Muzzle, blastPad, urgency);

            var reach = SiegeBlast.Preview(v.Sim.Chunks, p.Muzzle, p.Aim);
            float step = ts * 0.5f;
            for (int j = 0; j < reach.LaneCount; j++)
            {
                var lane = reach[j];
                var seg = lane.End - lane.Start;
                float len = seg.Length();
                if (len < 1e-3f) continue;
                int steps = Math.Min(96, (int)MathF.Ceiling(len / step));
                var inc = seg / steps;
                var cur = lane.Start;
                for (int s = 0; s <= steps; s++)
                {
                    var c = BotView.Cell(cur);
                    StampCellRadius1(data, c.X, c.Y, urgency * 0.9f);
                    cur += inc;
                }
            }
        }
    }

    private static void AccumulateTntDanger(BotView v, LocalGridData data)
    {
        float minAge = ApexSense.ReactionFrames * Simulation.FixedDt;
        var entities = v.Sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not TntExplosive tnt || tnt.IsDead || tnt.Detonated) continue;
            if (tnt.FuseElapsed < minAge || tnt.FuseRemaining > TntWindowSeconds) continue;

            float urgency = Math.Clamp(1f - tnt.FuseRemaining / TntWindowSeconds, 0.30f, 1f);
            float radius  = tnt.BlastRadius + PlayerCharacter.Radius + Chunk.TileSize;
            StampDisc(data, tnt.Body.Position, radius, urgency);
        }
    }

    private static void AccumulateProjectileDanger(BotContext ctx, LocalGridData data)
    {
        var proj = ctx.Sense?.IncomingProj;
        if (proj == null || proj.IsDead) return;

        var v = ctx.View;
        var p = proj.Body.Position;
        var vel = proj.Body.Velocity;
        const float dt = Simulation.FixedDt;

        if (proj is LobbedAreaProjectile clod)
        {
            float radMul = 1f + 0.35f * clod.ChargedBlocks;
            float blastR = 48f * radMul + 9f * radMul + PlayerCharacter.Radius;
            if (clod.ContactPending)
            {
                StampDisc(data, p, blastR, 1f);
                return;
            }
            float clodGrav = Simulation.WorldGravityY * (clod.Tracking
                ? MovementConfig.Current.GrabClodGravityScale
                : clod.GravityScale);
            for (int k = 1; k <= 24; k++)
            {
                if (!clod.Tracking || k >= 5) vel.Y += clodGrav * dt;
                p += vel * dt;
                var cell = BotView.Cell(p);
                float val = Math.Clamp(1f - k * 0.025f, 0.4f, 0.95f);
                StampCellRadius1(data, cell.X, cell.Y, val);
                if (v.Solid(cell.X, cell.Y))
                {
                    StampDisc(data, p, blastR, val);
                    break;
                }
            }
        }
        else
        {
            // Straight-line SpitProjectile path.
            for (int k = 1; k <= 24; k++)
            {
                p += vel * dt;
                var cell = BotView.Cell(p);
                if (v.Solid(cell.X, cell.Y)) break;
                float val = Math.Clamp(0.95f - k * 0.025f, 0.35f, 0.95f);
                StampCell(data, cell.X, cell.Y, val);
            }
        }
    }

    private static void StampCell(LocalGridData data, int gx, int gy, float danger)
    {
        if (!data.InBounds(gx, gy)) return;
        int idx = data.Index(gx, gy);
        if (danger > data.HazardDanger[idx]) data.HazardDanger[idx] = danger;
    }

    private static void StampCellRadius1(LocalGridData data, int gx, int gy, float danger)
    {
        StampCell(data, gx, gy, danger);
        float edge = danger * 0.7f;
        StampCell(data, gx - 1, gy, edge);
        StampCell(data, gx + 1, gy, edge);
        StampCell(data, gx, gy - 1, edge);
        StampCell(data, gx, gy + 1, edge);
    }

    private static void StampDisc(LocalGridData data, Vector2 center, float radiusPx, float peakDanger)
    {
        float ts = Chunk.TileSize;
        int minX = Math.Max(data.X0, (int)MathF.Floor((center.X - radiusPx) / ts));
        int maxX = Math.Min(data.X0 + data.W - 1, (int)MathF.Floor((center.X + radiusPx) / ts));
        int minY = Math.Max(data.Y0, (int)MathF.Floor((center.Y - radiusPx) / ts));
        int maxY = Math.Min(data.Y0 + data.H - 1, (int)MathF.Floor((center.Y + radiusPx) / ts));
        if (minX > maxX || minY > maxY) return;

        float rSq = radiusPx * radiusPx;
        float invR = radiusPx > 1e-3f ? 1f / radiusPx : 0f;
        for (int gy = minY; gy <= maxY; gy++)
        {
            float cy = gy * ts + ts * 0.5f;
            float dy = cy - center.Y;
            float dySq = dy * dy;
            int rowOff = (gy - data.Y0) * data.W;
            for (int gx = minX; gx <= maxX; gx++)
            {
                float cx = gx * ts + ts * 0.5f;
                float dx = cx - center.X;
                float dSq = dx * dx + dySq;
                if (dSq > rSq) continue;
                float falloff = 1f - 0.35f * (MathF.Sqrt(dSq) * invR);
                float val = peakDanger * falloff;
                int idx = rowOff + (gx - data.X0);
                if (val > data.HazardDanger[idx]) data.HazardDanger[idx] = val;
            }
        }
    }
}
