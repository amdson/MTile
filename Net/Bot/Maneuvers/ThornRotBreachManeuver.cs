using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Situational spike / thorn terrain destruction (raw PlayerInput only, 6-frame delayed perception).
//
// Exploits block-eating thorns (World/ThornRot.cs) and their -80% durability penalty on
// infested blocks against three situational terrain targets:
//   1. Wall / Barricade blocking LoS or path between the bot and opponent (fresh player-built
//      walls or thick/tall breakable walls — ignores trivial 1-tile soft bumps and bedrock).
//   2. Tower / Pillar the opponent is perched atop or camping behind (plants at the FOOT so
//      rot climbs upward at 2x speed and collapses the whole structure).
//   3. VoidBridge — a fresh player-built bridge / ledge extension out over the void on void
//      stages (one rooting thorn eats sideways across the fresh bridge and drops them).
//
// Delivery:
//   * Close range (within BuildReach, or a short safe walk-up): Num5 + Shift+RMB rooting
//     spike at the base/foot of the obstacle, then restores previous material key.
//   * Mid range (out of BuildReach with a clear floor run to the obstacle base): fires a
//     level CrystalWave (Num5 + charged RMB) straight into the base face so faded crystals
//     coat the base in rooting thorns.
//   * Weakened smash (optional): once a blocking wall right ahead is actively rotting
//     (ChunkMap.Rot.Has, -80% MaxHP) and our rooting thorn has already rooted, smashes right
//     through the weakened blocks cleanly without ever knocking off an unrooted thorn.
//
// Reusable: works standalone (sense == null) or integrated with ApexSense.
public sealed class ThornRotBreachManeuver : BotManeuver
{
    public override bool IsAttack => false;

    public enum TargetKind { None, Wall, Tower, VoidBridge }
    public enum Delivery   { None, PlaceSpike, WalkAndPlace, CrystalWave, SmashWeakened }

    private readonly ApexSense _s;
    public ThornRotBreachManeuver(ApexSense sense = null) => _s = sense;

    // ── Tuning ────────────────────────────────────────────────────────────────
    public float MinWaveRange     = 5.5f * Chunk.TileSize;
    public float MaxWaveRange     = 18f * Chunk.TileSize;
    public float MaxWalkRange     = 9.5f * Chunk.TileSize;
    public float MeleeIgnoreRange = 5.5f * Chunk.TileSize;   // don't thorn if already in clear-LoS melee
    public float AbortRushRange   = 4.2f * Chunk.TileSize;
    public int   WaveChargeFrames = 34;                      // ~56 EruptMove -> ~127 crystals
    public int   WaveChargeGrace  = 24;
    public float WaveSkimSpeed    = 7f;
    public float WaveReleaseSpeed = 300f;
    public float MinWaveBuild     = BuildMeters.EruptMinToFire + 15f;
    public bool  SmashWeakened    = true;

    public float WallUtility       = 1.54f;
    public float TowerUtility      = 1.58f;
    public float VoidBridgeUtility = 1.66f;
    public float SmashUtility      = 1.46f;

    public override int  Cooldown       => _delivery == Delivery.SmashWeakened ? 16 : _failed ? 55 : 90;
    public override bool OwnsLocomotion => true;

    private enum Phase { Pick, Walk, Place, Charge, Lift, Skim, Smash, Done }

    private readonly BarrierLayer _layer = new();
    private Phase      _phase;
    private TargetKind _targetKind;
    private Delivery   _delivery;
    private Point      _spikeCell;       // open cell where close-range thorn goes
    private Point      _anchorBlock;     // solid base block being targeted
    private int        _t, _dir;
    private bool       _failed;
    private Vector2    _cursor, _charge;
    private float      _skimY;
    private TileType   _origType;
    private bool       _origSpikes;

    // Diagnostics / test visibility.
    public TargetKind LastTarget;
    public Delivery   LastDelivery;
    public Point      LastSpikeCell;
    public int        SpikesPlaced, WavesFired, Smashes, Cancelled;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Self.SeedBarActive) return 0f;
        var c = v.Self.Combat;
        if (c.BlocksAttack || c.HitstunActive || c.StunActive || c.GrabbedActive || c.GuardCharged) return 0f;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me)) return 0f;
        if (ApexSense.IsImminentTntDanger(v, v.Me)) return 0f;
        if (_s != null && _s.IncomingProj != null && _s.ProjEtaFrames <= 10f) return 0f;

        if (!TryPlan(v, out _, out _, out _, out _, out float score))
            return 0f;
        return score;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        _failed = false;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;

        if (!TryPlan(v, out _targetKind, out _delivery, out _spikeCell, out _anchorBlock, out _))
        {
            _failed = true;
            _phase = Phase.Done;
            return;
        }

        LastTarget    = _targetKind;
        LastDelivery  = _delivery;
        LastSpikeCell = _spikeCell;
        _dir = BotView.CellCenter(_anchorBlock).X >= v.Me.X ? 1 : -1;

        switch (_delivery)
        {
            case Delivery.PlaceSpike:
                SetupPlace(v);
                break;

            case Delivery.WalkAndPlace:
                _phase = Phase.Walk;
                break;

            case Delivery.CrystalWave:
                if (RampartCrystalWave.FindFloor(v, _dir, out float surfaceY, out _charge))
                {
                    _skimY  = surfaceY - Chunk.TileSize * 0.5f;
                    _cursor = _charge;
                    _phase  = Phase.Pick;
                }
                else
                {
                    _failed = true;
                    _phase = Phase.Done;
                }
                break;

            case Delivery.SmashWeakened:
                _phase = Phase.Smash;
                break;

            default:
                _failed = true;
                _phase = Phase.Done;
                break;
        }
    }

    private void SetupPlace(BotView v)
    {
        _layer.Reset(spikes: true, TileType.Stone);
        _layer.Cells.Add(_spikeCell);
        // If a tall/wide wall has a second adjacent loose cell one row higher (still in reach),
        // one thorn at the foot is enough — rot spreads upward at 2x speed and never down!
        _layer.StallFrames = 16;
        _phase = Phase.Place;
        _t = 0;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        // Abort cleanly if an opponent has clear LoS right in melee range or an incoming shot threatens.
        if (_phase != Phase.Done && _phase != Phase.Smash)
        {
            bool rushed = MathF.Abs(v.Dx) < AbortRushRange && MathF.Abs(v.Dy) < 2.8f * Chunk.TileSize && v.LineOfSight();
            bool proj   = _s != null && _s.IncomingProj != null && _s.ProjEtaFrames <= 9f;
            if (rushed || proj)
            {
                Cancelled++;
                _failed = true;
                if (_phase is Phase.Charge or Phase.Lift or Phase.Skim)
                    input.MouseWorldPosition = _charge;
                return Restore(ref input);
            }
        }

        switch (_phase)
        {
            case Phase.Walk:
            {
                if (_t > 38 || !v.Grounded) { _failed = true; return Restore(ref input); }
                if (BarrierPlanner.InReach(v.Me, _spikeCell, 3f))
                {
                    SetupPlace(v);
                    goto case Phase.Place;
                }
                var cellPos = BotView.CellCenter(_spikeCell);
                int moveDir = cellPos.X >= v.Me.X ? 1 : -1;
                // Don't walk into void or hostile spikes while approaching the structure.
                if (VoidGuard.Active(v) && !VoidGuard.OverFloor(v, v.Me.X + moveDir * 2f * Chunk.TileSize, v.Me.Y))
                { _failed = true; return Restore(ref input); }
                BotInput.Move(ref input, moveDir);
                return true;
            }

            case Phase.Place:
            {
                if (_t > 24) { _failed = _layer.Placed == 0; return Restore(ref input); }
                var st = _layer.Step(v, ref input);
                if (st == BarrierLayer.Status.Done)
                {
                    if (_layer.Placed > 0) SpikesPlaced += _layer.Placed;
                    else _failed = true;
                    return Restore(ref input);
                }
                if (st is BarrierLayer.Status.OutOfReach or BarrierLayer.Status.Stalled)
                {
                    if (_layer.Placed > 0) SpikesPlaced += _layer.Placed;
                    else _failed = true;
                    return Restore(ref input);
                }
                return true;
            }

            case Phase.Pick:
                _phase = Phase.Charge; _t = 0;
                if (!v.Self.SpikesSelected) { input.Num5 = true; return true; }
                goto case Phase.Charge;

            case Phase.Charge:
            {
                if (!v.Solid(_charge)) { _failed = true; return Restore(ref input); }
                input.RightClick = true;
                input.MouseWorldPosition = _charge;
                if (_t >= WaveChargeFrames)
                {
                    var m = v.Self.Abilities.Meters;
                    if (m.CanFireEruption && v.Self.CurrentActionName == nameof(BlockPaintAction))
                    {
                        _phase = Phase.Lift; _t = 0;
                        _cursor = new Vector2(_charge.X, _skimY);
                    }
                    else if (_t >= WaveChargeFrames + WaveChargeGrace)
                    {
                        _failed = true;
                        input.MouseWorldPosition = _charge;
                        return Restore(ref input);
                    }
                }
                return true;
            }

            case Phase.Lift:
            {
                input.RightClick = true;
                input.MouseWorldPosition = _cursor;
                if (v.Self.CurrentActionName != nameof(BlockPaintAction)) { _failed = true; return Restore(ref input); }
                var av = v.Self.CurrentActionVars;
                bool settled = MathF.Abs(av.BallPos.Y - _skimY) < 1.5f && av.BallVel.Length() < 40f;
                if (settled || _t > 24) { _phase = Phase.Skim; _t = 0; }
                return true;
            }

            case Phase.Skim:
            {
                _cursor.X += _dir * WaveSkimSpeed;
                input.MouseWorldPosition = _cursor;
                if (v.Self.CurrentActionName != nameof(BlockPaintAction)) { _failed = true; return Restore(ref input); }
                var av = v.Self.CurrentActionVars;
                bool level = MathF.Abs(av.BallVel.Y) < 14f && MathF.Abs(av.BallPos.Y - _skimY) < 3f;
                if (av.BallVel.Length() >= WaveReleaseSpeed && level && !v.Solid(_cursor) && !v.Solid(av.BallPos))
                {
                    input.RightClick = false;
                    WavesFired++;
                    _phase = Phase.Done;
                    return true;
                }
                if (_t > 30 || v.Solid(_cursor))
                {
                    _failed = true;
                    input.MouseWorldPosition = _charge;
                    return Restore(ref input);
                }
                input.RightClick = true;
                return true;
            }

            case Phase.Smash:
            {
                if (!v.Solid(_anchorBlock) || _t > 22) return false;
                var tile = BotView.CellCenter(_anchorBlock);
                input.MouseWorldPosition = tile;
                Vector2 d = tile - v.Me;
                int side = d.X >= 0f ? 1 : -1;
                if (d.Length() > 42f)
                {
                    BotInput.Move(ref input, side);
                }
                else
                {
                    if (v.Facing != side && _t <= 2) { BotInput.Move(ref input, side); return true; }
                    if (!v.Previous.LeftClick && (_t == 1 || _t % 12 == 0))
                    {
                        input.LeftClick = true;
                        Smashes++;
                    }
                }
                return true;
            }

            default:
                return Restore(ref input);
        }
    }

    public override void Abort(BotView v, ref PlayerInput input)
    {
        if (_phase is Phase.Charge or Phase.Lift or Phase.Skim)
            input.MouseWorldPosition = _charge;
        Restore(ref input);
    }

    private bool Restore(ref PlayerInput input)
    {
        input.RightClick = false;
        input.Shift      = false;
        if (_origSpikes) input.Num5 = true;
        else BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }

    // ── Helpers for external callers (e.g. ApexBot protecting its own rooting thorn) ──
    public static bool HasOwnRootingThornNear(BotView v, Point cell, int radiusX = 2, int radiusY = 3)
    {
        var ch = v.Sim.Chunks;
        int myTeam = v.Self.Team;
        for (int dx = -radiusX; dx <= radiusX; dx++)
        for (int dy = -radiusY; dy <= radiusY; dy++)
        {
            int x = cell.X + dx, y = cell.Y + dy;
            if (ch.Rot.IsRooting(x, y) && ch.GetCellState(x, y) == TileState.Spike
                && ch.GetCellTeam(x, y) == myTeam)
                return true;
        }
        return false;
    }

    // ── Situational target detection & delivery planning ──────────────────────
    private bool TryPlan(BotView v, out TargetKind kind, out Delivery delivery,
                         out Point spikeCell, out Point anchorBlock, out float score)
    {
        kind = TargetKind.None;
        delivery = Delivery.None;
        spikeCell = default;
        anchorBlock = default;
        score = 0f;

        float adx = MathF.Abs(v.Dx);
        bool los = v.LineOfSight();

        // Already fighting in melee with clear LoS: never stop to plant thorns!
        if (los && adx < MeleeIgnoreRange && MathF.Abs(v.Dy) < 2.5f * Chunk.TileSize)
            return false;
        // If an opponent with clear LoS is actively rushing us down at close-mid range, fight instead of thorning.
        if (los && adx < 8.5f * Chunk.TileSize && _s != null && _s.Closing(v) > 30f)
            return false;

        // 1. Check for a blocking wall/barricade between us and the opponent.
        if (TryFindBlockingWall(v, out var wallSpike, out var wallAnchor, out bool wallAlreadyRotting))
        {
            if (wallAlreadyRotting)
            {
                if (SmashWeakened && Vector2.Distance(v.Me, BotView.CellCenter(wallAnchor)) <= 4.8f * Chunk.TileSize
                    && !HasOwnRootingThornNear(v, wallAnchor, 1, 1))
                {
                    kind = TargetKind.Wall;
                    delivery = Delivery.SmashWeakened;
                    spikeCell = wallSpike;
                    anchorBlock = wallAnchor;
                    score = SmashUtility;
                    return true;
                }
                return false;
            }
            if (PickDelivery(v, wallSpike, wallAnchor, out delivery))
            {
                kind = TargetKind.Wall;
                spikeCell = wallSpike;
                anchorBlock = wallAnchor;
                score = WallUtility;
                return true;
            }
        }

        // 2. Check for a fresh player-built bridge out over the void (void stages only).
        if (VoidGuard.Active(v) && TryFindVoidBridge(v, out var brSpike, out var brAnchor))
        {
            if (PickDelivery(v, brSpike, brAnchor, out delivery))
            {
                kind = TargetKind.VoidBridge;
                spikeCell = brSpike;
                anchorBlock = brAnchor;
                score = VoidBridgeUtility;
                return true;
            }
        }

        // 3. Check for a built tower / pillar supporting a perched or camping opponent.
        if (TryFindTowerBase(v, out var twSpike, out var twAnchor))
        {
            if (PickDelivery(v, twSpike, twAnchor, out delivery))
            {
                kind = TargetKind.Tower;
                spikeCell = twSpike;
                anchorBlock = twAnchor;
                score = TowerUtility;
                return true;
            }
        }

        return false;
    }

    private bool PickDelivery(BotView v, Point spikeCell, Point anchorBlock, out Delivery delivery)
    {
        delivery = Delivery.None;
        var m = v.Self.Abilities.Meters;
        bool canPlace = m.BuildMove + m.EruptMove >= MaterialStrengths.SpikeBuildCost;

        // Already inside BuildReach: immediate Shift+RMB rooting spike!
        if (canPlace && BarrierPlanner.InReach(v.Me, spikeCell, 2f))
        {
            delivery = Delivery.PlaceSpike;
            return true;
        }

        Vector2 targetCenter = BotView.CellCenter(anchorBlock);
        float distX = MathF.Abs(targetCenter.X - v.Me.X);
        float dist  = Vector2.Distance(v.Me, BotView.CellCenter(spikeCell));
        int   dir   = targetCenter.X >= v.Me.X ? 1 : -1;

        // Mid-range: fire a CrystalWave along the floor into the base of the obstacle!
        if (distX >= MinWaveRange && distX <= MaxWaveRange
            && MathF.Abs(targetCenter.Y - v.Me.Y) <= 3.5f * Chunk.TileSize
            && m.CrystalWaveReady && m.Build >= MinWaveBuild
            && !HasActiveOwnCrystalWave(v)
            && RampartCrystalWave.FindFloor(v, dir, out float surfY, out _)
            && FloorRunClearTo(v, dir, anchorBlock.X, (int)MathF.Floor(surfY / Chunk.TileSize)))
        {
            delivery = Delivery.CrystalWave;
            return true;
        }

        // Short walk-up when just outside BuildReach on safe floor (e.g. uneven floor or low Build).
        if (canPlace && dist <= MaxWalkRange && MathF.Abs(targetCenter.Y - v.Me.Y) <= 3f * Chunk.TileSize
            && SafeWalkTo(v, dir, spikeCell.X))
        {
            delivery = Delivery.WalkAndPlace;
            return true;
        }

        return false;
    }

    // ── Target 1: Blocking wall / barricade ───────────────────────────────────
    private bool TryFindBlockingWall(BotView v, out Point spikeCell, out Point anchorBlock, out bool alreadyRotting)
    {
        spikeCell = default;
        anchorBlock = default;
        alreadyRotting = false;

        var hit = v.FirstSolidAlong(v.Me, v.TargetPos);
        if (!hit.HasValue && MathF.Abs(v.Dy) < 3f * Chunk.TileSize && MathF.Abs(v.Dx) > 3f * Chunk.TileSize)
            hit = v.FirstSolidAlong(v.Me, new Vector2(v.TargetPos.X, v.Me.Y));
        if (!hit.HasValue) return false;

        var ch = v.Sim.Chunks;
        int now = ch.TerrainFrame;
        var hc = BotView.Cell(hit.Value);
        var hitType = ch.GetCellType(hc.X, hc.Y);
        if (TileTypes.IsUnbreakableWall(hitType)) return false;

        int dir = hc.X >= BotView.Cell(v.Me).X ? 1 : -1;
        var meBox = BarrierPlanner.BodyBox(v, v.Me, 0f);
        int floorY = meBox.groundRow >= 0 ? meBox.groundRow : BotView.Cell(v.Me).Y + 2;

        // Measure the obstacle column from floorY - 1 upward to its top.
        int baseY = Math.Min(hc.Y, floorY - 1);
        while (baseY < floorY - 1 && v.Solid(hc.X, baseY + 1)) baseY++;
        int topY = hc.Y;
        while (topY > hc.Y - 16 && v.Solid(hc.X, topY - 1)) topY--;
        int height = baseY - topY + 1;

        int thickness = 0;
        for (int k = 0; k < 4 && v.Solid(hc.X + dir * k, hc.Y); k++) thickness++;

        int looseCount = 0;
        int lowestLooseY = -1;
        for (int y = baseY; y >= topY; y--)
        {
            if (!v.Solid(hc.X, y)) continue;
            if (ThornRot.IsLoose(ch, hc.X, y, now))
            {
                looseCount++;
                if (lowestLooseY < 0) lowestLooseY = y;
            }
            else if (v.Solid(hc.X + dir, y) && ThornRot.IsLoose(ch, hc.X + dir, y, now))
            {
                looseCount++;
            }
        }

        // Skip trivial 1-tile soft Sand/Foam bumps (faster to slash or step over).
        float hp = TileDamage.MaxHPFor(hitType);
        bool worthIt = looseCount >= 2 || (height >= 3 && (thickness >= 2 || hp >= 6f)) || (height >= 2 && hp >= 10f);
        if (!worthIt) return false;

        // Never destroy our own fresh cover kerb unless the opponent is right behind it or we're blocked for real.
        byte myOwner = BlockOwnership.OwnerFor(v.Self.Faction);
        if (ch.Ownership.StrengthFor(hc.X, baseY, myOwner, now) > 0.5f && height <= 2 && MathF.Abs(v.Dx) > 8f * Chunk.TileSize)
            return false;

        int targetY = lowestLooseY >= 0 ? lowestLooseY : baseY;
        anchorBlock = new Point(hc.X, targetY);

        // Check if this wall already has active rot (for SmashWeakened) or a rooting thorn!
        if (ch.Rot.Has(hc.X, hc.Y) || ch.Rot.Has(hc.X, targetY))
        {
            alreadyRotting = true;
            anchorBlock = ch.Rot.Has(hc.X, hc.Y) ? hc : anchorBlock;
            return true;
        }
        if (AlreadyThorned(v, anchorBlock)) return false;

        return TryPickOpenFaceCell(v, hc.X, targetY, topY, dir, out spikeCell);
    }

    // ── Target 2: Opponent perched atop / camping on a built tower or pillar ──
    private bool TryFindTowerBase(BotView v, out Point spikeCell, out Point anchorBlock)
    {
        spikeCell = default;
        anchorBlock = default;

        var ch = v.Sim.Chunks;
        int now = ch.TerrainFrame;
        var tc = BotView.Cell(v.TargetPos);
        var meBox = BarrierPlanner.BodyBox(v, v.Me, 0f);
        int myFloor = meBox.groundRow >= 0 ? meBox.groundRow : BotView.Cell(v.Me).Y + 2;

        // Look under the opponent for a player-built tower / pillar (at least 2 loose cells tall).
        int towerX = int.MinValue, topY = int.MaxValue;
        for (int dx = -1; dx <= 1; dx++)
        {
            int gx = tc.X + dx;
            int g = BarrierPlanner.GroundRow(v, gx, tc.Y, 6);
            if (g < 0) continue;
            if (!ThornRot.IsLoose(ch, gx, g, now)) continue;
            if (g < topY) { topY = g; towerX = gx; }
        }
        if (towerX == int.MinValue) return false;

        // Walk down through the loose tower to find its foot (near myFloor or bottom of loose blocks).
        int footY = topY;
        int looseHeight = 0;
        for (int y = topY; y <= Math.Max(topY + 16, myFloor + 2); y++)
        {
            if (!v.Solid(towerX, y)) break;
            if (ThornRot.IsLoose(ch, towerX, y, now)) { footY = y; looseHeight++; }
            else break;
        }
        if (looseHeight < 2) return false;

        // Walk horizontally along the foot toward our side to find the exposed near edge of the tower!
        int towardMe = v.Me.X < BotView.CellCenter(new Point(towerX, footY)).X ? -1 : 1;
        int nearX = towerX;
        for (int step = 1; step <= 6; step++)
        {
            int nx = towerX + towardMe * step;
            if (v.Solid(nx, footY) && ThornRot.IsLoose(ch, nx, footY, now)) nearX = nx;
            else break;
        }

        anchorBlock = new Point(nearX, footY);
        if (AlreadyThorned(v, anchorBlock)) return false;

        // Plant on the open face beside the tower's foot facing us!
        int dirToTower = -towardMe;
        return TryPickOpenFaceCell(v, nearX, footY, topY, dirToTower, out spikeCell);
    }

    // ── Target 3: Fresh player-built bridge / ledge extension over the void ───
    private bool TryFindVoidBridge(BotView v, out Point spikeCell, out Point anchorBlock)
    {
        spikeCell = default;
        anchorBlock = default;

        var ch = v.Sim.Chunks;
        int now = ch.TerrainFrame;
        var meCell = BotView.Cell(v.Me);
        var tc = BotView.Cell(v.TargetPos);
        int dir = v.Toward;
        int meFloor = BarrierPlanner.GroundRow(v, meCell.X, meCell.Y, 6);
        if (meFloor < 0) return false;

        // Scan columns from near us out past the opponent (up to 18 tiles) for fresh loose blocks
        // that have pure void underneath them (a bridge built out over the drop!).
        int bestDist = int.MaxValue;
        Point bestAnchor = default;
        Point bestSpike = default;
        bool found = false;

        int xStart = Math.Min(meCell.X, tc.X) - 2;
        int xEnd   = Math.Max(meCell.X, tc.X) + 4;
        for (int gx = xStart; gx <= xEnd; gx++)
        {
            if (Math.Abs(gx - meCell.X) > 18) continue;
            // Don't rot the exact column we ourselves are standing on!
            if (Math.Abs(gx - meCell.X) <= 1) continue;

            for (int gy = meFloor - 4; gy <= meFloor + 6; gy++)
            {
                if (!v.Solid(gx, gy)) continue;
                if (!ThornRot.IsLoose(ch, gx, gy, now)) continue;
                if (TileTypes.IsUnbreakableWall(ch.GetCellType(gx, gy))) continue;

                // Must hang over void (no solid floor beneath the bridge's thin deck, skipping 1-2 deck thickness).
                int deckBot = gy;
                while (deckBot < gy + 3 && v.Solid(gx, deckBot + 1)) deckBot++;
                if (VoidGuard.FloorRow(v, gx, deckBot + 1) >= 0) continue;

                // Must be at least a 2-tile bridge (adjacent loose block horizontally).
                if (!ThornRot.IsLoose(ch, gx - 1, gy, now) && !ThornRot.IsLoose(ch, gx + 1, gy, now))
                    continue;

                var candAnchor = new Point(gx, gy);
                if (AlreadyThorned(v, candAnchor)) continue;

                // Prefer planting on top of the bridge cell (gx, gy - 1), or on our side face.
                Point candSpike;
                if (ch.GetCellState(gx, gy - 1) == TileState.Empty && !ch.Graph.TryGet(gx, gy - 1, out _))
                    candSpike = new Point(gx, gy - 1);
                else if (ch.GetCellState(gx - dir, gy) == TileState.Empty && !ch.Graph.TryGet(gx - dir, gy, out _))
                    candSpike = new Point(gx - dir, gy);
                else
                    continue;

                int d = Math.Abs(gx - meCell.X);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestAnchor = candAnchor;
                    bestSpike = candSpike;
                    found = true;
                }
                break;
            }
        }

        if (!found) return false;
        anchorBlock = bestAnchor;
        spikeCell   = bestSpike;
        return true;
    }

    // Find an empty cell clinging to the near side (or top) of the structure's foot so rot
    // enters at the bottom and climbs upward through the entire wall/tower.
    private static bool TryPickOpenFaceCell(BotView v, int wallX, int footY, int topY, int dirToWall, out Point cell)
    {
        var ch = v.Sim.Chunks;
        int faceX = wallX - dirToWall;
        // Try at the exact foot first, then up to 2 rows higher along the face.
        for (int y = footY; y >= Math.Max(topY, footY - 2); y--)
        {
            if (ch.GetCellState(faceX, y) == TileState.Empty && !ch.Graph.TryGet(faceX, y, out _)
                && v.Solid(wallX, y))
            {
                cell = new Point(faceX, y);
                return true;
            }
        }
        // Fallback: top of the wall if the side face is already occupied.
        if (ch.GetCellState(wallX, topY - 1) == TileState.Empty && !ch.Graph.TryGet(wallX, topY - 1, out _))
        {
            cell = new Point(wallX, topY - 1);
            return true;
        }
        cell = default;
        return false;
    }

    // Avoid re-thorning any structure that already has active rot or a rooting thorn nearby.
    private static bool AlreadyThorned(BotView v, Point anchor)
    {
        var ch = v.Sim.Chunks;
        for (int dx = -3; dx <= 3; dx++)
        for (int dy = -4; dy <= 2; dy++)
        {
            int x = anchor.X + dx, y = anchor.Y + dy;
            if (ch.Rot.Has(x, y) || ch.Rot.IsRooting(x, y)) return true;
        }
        return false;
    }

    private static bool HasActiveOwnCrystalWave(BotView v)
    {
        foreach (var e in v.Sim.Entities)
            if (e is MassBall { Crystal: true } b && !b.IsDead && b.Faction == v.Self.Faction)
                return true;
        return false;
    }

    // Skim row is clear from 2 tiles ahead of us UP TO the near face of the target structure.
    private static bool FloorRunClearTo(BotView v, int dir, int targetCol, int floorRow)
    {
        int startX = BotView.Cell(v.Me).X + dir * 2;
        int endX   = targetCol - dir;
        if ((endX - startX) * dir < 0) return false;
        int gaps = 0;
        for (int x = startX; (endX - x) * dir >= 0; x += dir)
        {
            if (v.Solid(x, floorRow - 1)) return false;
            if (!v.Solid(x, floorRow) && !v.Solid(x, floorRow + 1)) gaps++;
            if (gaps > 2) return false;
        }
        return true;
    }

    private static bool SafeWalkTo(BotView v, int dir, int targetCol)
    {
        var me = BotView.Cell(v.Me);
        int floor = BarrierPlanner.GroundRow(v, me.X, me.Y, 5);
        if (floor < 0) return false;
        for (int x = me.X + dir; (targetCol - x) * dir > 0; x += dir)
        {
            if (v.Solid(x, floor - 1) && v.Solid(x, floor - 2)) return false;
            int g = BarrierPlanner.GroundRow(v, x, floor - 2, 5);
            if (g < 0) return false;
            if (SpikeGuard.Hostile(v, x, g)) return false;
        }
        return true;
    }
}
