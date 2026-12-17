using System;
using System.Collections.Generic;

namespace MTile;

// Block-eating thorns (2026-12-16): what a placed spike tile does to the terrain it clings
// to. The spike itself is unchanged (a hazard cell: TileState.Spike, TileSpikeSeeds arming,
// SpikeContactSystem damage); this table adds the ROT it puts into blocks. The point is to
// make terrain spam answerable: a tower, or a floor built out under the stage, is cheap to
// raise and one thorn at its foot takes it down.
//
//   ROOTING  — a placed thorn (ChunkMap.TryRequestSpike rooting: true: the player's build
//              gestures, and the thorns a crystal wave leaves) infects the block it clings
//              to RootDelayFrames after placement. This always works, on any block but the
//              unbreakable walls. Thorns grown by the rot itself do not root, nor do the
//              spikes a stage lays down or a planted ThornPatches patch grows (that plant
//              REINFORCES its blocks).
//   ROTTING  — an infected block is eaten through ChunkMap.DamageCell until it breaks.
//   SPREAD   — on randomised timers, sideways every ~SideIntervalFrames and up at twice that
//              rate; never down. What a cell may spread INTO depends on the target:
//                LOOSE  (placed by a player, either one, under SolidifyFrames ago) — always.
//                       The cell becomes its own source, so rot runs through fresh builds
//                       without limit.
//                SET    (natural, or an old player block) — only within MaxSetSide sideways
//                       and MaxSetUp up of the cell's source: the block the thorn rooted in,
//                       or the last loose block the rot came through. So a thorn takes a
//                       bite out of the stage, never the stage.
//   REGROWTH — a spreading cell sometimes pushes a new spike out of its open top.
//
// Answers: break the infected blocks (BreakCell clears the entry), knock the thorn off before
// it roots, or cut a gap.
//
// Determinism: value entries keyed on global cell coords, snapshotted with the other terrain
// side tables and folded into ChunkMap.ChecksumTerrain. The randomness is a hash of (cell,
// terrain frame), so there is no generator state to roll back. Passes with effects walk
// SORTED keys, so dictionary order cannot leak. Nothing static is mutable.
public sealed class ThornRot
{
    // ── Tuning: STARTING POINTS, to be tuned by feel ──────────────────────────────
    // Frames from placement until a thorn roots (the arming telegraph is 75 of them).
    public const int   RootDelayFrames    = 120;
    // How long a player-placed block counts as fresh.
    public const int   SolidifyFrames     = 30 * 60;
    // Mean frames between sideways spreads of one loose cell; upward runs at half this.
    // Each wait is randomised over 50%..150%.
    public const int   SideIntervalFrames = 80;
    public const int   UpIntervalFrames   = SideIntervalFrames / 2;
    // Rot works this many times slower through a set block.
    public const int   SetIntervalScale   = 2;
    // Time to eat a block, in multiples of BlockEaterInfection.EatSecondsFor (dirt 1.5 s,
    // stone 6 s, sand 1 s, foam 0.75 s).
    public const float LooseEatScale      = 1.5f;
    public const float SetEatScale        = 5f;
    // Reach from the source through set blocks, in tiles.
    public const int   MaxSetSide         = 1;
    public const int   MaxSetUp           = 2;
    // Chance, per sideways timer, that the cell pushes a thorn out of its open top.
    public const int   RegrowPercent      = 35;

    // Cosmetic growth-event kinds (ChunkMap.OnThornGrow / PresentationKind.ThornGrow payload).
    public const byte GrowKindSpread = 0;   // rot spread into a neighbouring block
    public const byte GrowKindRoot   = 1;   // a placed thorn rooted into its host block
    public const byte GrowKindSpike  = 2;   // a new thorn spike sprouted on a surface

    // Cosmetic crumble stages (ChunkMap.OnThornCrumble / PresentationKind.ThornCrumble payload).
    // 1..2 = intermediate fracture stages crossed while rotting; 3 = block collapsed from rot.
    public const byte CrumbleStageBreak = 3;
    private const int CrumbleIntervals  = 3;

    public struct Cell
    {
        public byte Team;            // the thorn's team (Tile.Team): whom regrown thorns spare
        public bool Loose;           // was a fresh player block when infected
        public byte From;            // BlockEaterInfection.From* — the side it came in by (render)
        public int  InfectedFrame;   // TerrainFrame
        public int  SrcGtx, SrcGty;  // the source the set-block reach is measured from
        public int  NextSide, NextUp;
    }

    private readonly Dictionary<(int gtx, int gty), Cell> _cells = new();
    private readonly Dictionary<(int gtx, int gty), int>  _roots = new();   // thorn cell → placed frame
    private readonly List<(int gtx, int gty)> _order = new();

    public int  Count => _cells.Count;
    public bool Has(int gtx, int gty) => _cells.ContainsKey((gtx, gty));
    public bool TryGet(int gtx, int gty, out Cell cell) => _cells.TryGetValue((gtx, gty), out cell);
    public bool IsRooting(int gtx, int gty) => _roots.ContainsKey((gtx, gty));

    // Order unspecified; consumers must be order-independent (checksum XOR, renderer).
    public Dictionary<(int gtx, int gty), Cell> Entries => _cells;
    public Dictionary<(int gtx, int gty), int>  Roots   => _roots;

    // ChunkMap hooks: a rooting thorn was placed / a spike tile went away / a block went away.
    public void OnThornPlaced(int gtx, int gty, int now) => _roots[(gtx, gty)] = now;
    public void OnSpikeCleared(int gtx, int gty)         => _roots.Remove((gtx, gty));
    public void Clear(int gtx, int gty)                  => _cells.Remove((gtx, gty));

    // A player-placed block that has not solidified yet.
    public static bool IsLoose(ChunkMap map, int gtx, int gty, int now)
        => map.Ownership.Entries.TryGetValue((gtx, gty, TileZLayer.Mid), out var claim)
        && now - claim.PlacedFrame < SolidifyFrames;

    public static float EatSeconds(TileType type, bool loose)
        => BlockEaterInfection.EatSecondsFor(type) * (loose ? LooseEatScale : SetEatScale);

    // Infested blocks lose 80% durability (MaterialStrengths.ThornInfestedDurabilityScale),
    // so rot's own eat rate scales against the infested MaxHP to keep EatSeconds accurate
    // while external attacks, impacts, and explosions break infested blocks in 20% damage.
    private static float DamagePerFrame(TileType type, bool loose)
        => TileDamage.MaxHPFor(type, thornInfested: true) / (EatSeconds(type, loose) * 60f) * 1.0001f;

    private bool IsFood(ChunkMap map, int gtx, int gty)
        => map.GetCellState(gtx, gty) == TileState.Solid
        && !TileTypes.IsUnbreakableWall(map.GetCellType(gtx, gty))
        && !_cells.ContainsKey((gtx, gty));

    private void Infect(ChunkMap map, int gtx, int gty, byte team, int srcGtx, int srcGty, byte from, int now, byte growKind)
    {
        bool loose = IsLoose(map, gtx, gty, now);
        if (loose) { srcGtx = gtx; srcGty = gty; }
        _cells[(gtx, gty)] = new Cell
        {
            Team = team, Loose = loose, From = from, InfectedFrame = now,
            SrcGtx = srcGtx, SrcGty = srcGty,
            NextSide = now + Wait(SideIntervalFrames, loose, gtx, gty, now, 1),
            NextUp   = now + Wait(UpIntervalFrames,   loose, gtx, gty, now, 2),
        };
        map.NotifyThornGrow(gtx, gty, growKind);
    }

    private bool TrySpread(ChunkMap map, in Cell c, int gtx, int gty, byte from, int now)
    {
        if (!IsFood(map, gtx, gty)) return false;
        if (!IsLoose(map, gtx, gty, now))
        {
            int up = c.SrcGty - gty;
            if (Math.Abs(gtx - c.SrcGtx) > MaxSetSide || up < 0 || up > MaxSetUp) return false;
        }
        Infect(map, gtx, gty, c.Team, c.SrcGtx, c.SrcGty, from, now, GrowKindSpread);
        return true;
    }

    // One terrain tick (ChunkMap.TickSprouts, after TerrainFrame advanced).
    public void Tick(ChunkMap map, int now)
    {
        // 1. Thorns whose rooting delay has run infect the block they cling to: a fresh one
        //    if there is one (a thorn at the foot of a tower bites the tower, not the floor),
        //    then below, the sides, above. One try; a thorn with nothing but unbreakable
        //    walls and already rotting blocks around it has nothing more to do.
        if (_roots.Count > 0)
        {
            _order.Clear();
            foreach (var (k, placed) in _roots) if (now - placed >= RootDelayFrames) _order.Add(k);
            SortOrder();
            foreach (var k in _order)
            {
                _roots.Remove(k);
                byte team = (byte)map.GetCellTeam(k.gtx, k.gty);
                bool found = false, foundLoose = false;
                int bx = 0, by = 0;
                foreach (var face in TileSproutNode.FaceOrder)
                {
                    var o = TileSproutNode.FaceOffset(face);
                    int x = k.gtx + o.X, y = k.gty + o.Y;
                    if (foundLoose || !IsFood(map, x, y)) continue;
                    bool loose = IsLoose(map, x, y, now);
                    if (found && !loose) continue;
                    found = true; foundLoose = loose; bx = x; by = y;
                }
                if (found) Infect(map, bx, by, team, bx, by, FromSide(k.gtx - bx, k.gty - by), now, GrowKindRoot);
            }
        }
        if (_cells.Count == 0) return;

        _order.Clear();
        foreach (var k in _cells.Keys) _order.Add(k);
        SortOrder();

        // 2. Spread and regrowth.
        foreach (var k in _order)
        {
            var c = _cells[k];
            // Safety net: a cell emptied by a path that forgot to clear its entry.
            if (map.GetCellState(k.gtx, k.gty) != TileState.Solid) { _cells.Remove(k); continue; }
            bool due = false;
            if (now >= c.NextUp)
            {
                due = true;
                c.NextUp = now + Wait(UpIntervalFrames, c.Loose, k.gtx, k.gty, now, 3);
                TrySpread(map, in c, k.gtx, k.gty - 1, BlockEaterInfection.FromBelow, now);
            }
            if (now >= c.NextSide)
            {
                due = true;
                c.NextSide = now + Wait(SideIntervalFrames, c.Loose, k.gtx, k.gty, now, 4);
                // A random side, or the other one when there is nothing to take there.
                int dx = (Hash(k.gtx, k.gty, now, 5) & 1) == 0 ? -1 : 1;
                if (!TrySpread(map, in c, k.gtx + dx, k.gty, FromSide(-dx, 0), now))
                    TrySpread(map, in c, k.gtx - dx, k.gty, FromSide(dx, 0), now);
                if (Hash(k.gtx, k.gty, now, 6) % 100 < RegrowPercent)
                    map.TryRequestSpike(k.gtx, k.gty - 1, c.Team);
            }
            if (due) _cells[k] = c;
        }

        // 3. Eat (cells that were already rotting at the top of the tick). A break clears the
        //    entry, and drops every thorn that clung only to that block.
        foreach (var k in _order)
        {
            if (!_cells.TryGetValue(k, out var c) || c.InfectedFrame == now) continue;
            var type = map.GetCellType(k.gtx, k.gty);
            float maxHp = TileDamage.MaxHPFor(type, thornInfested: true);
            float before = map.Damage.Get(k.gtx, k.gty);
            if (map.DamageCell(k.gtx, k.gty, DamagePerFrame(type, c.Loose)))
            {
                map.NotifyThornCrumble(k.gtx, k.gty, type, CrumbleStageBreak);
            }
            else if (maxHp > 0f)
            {
                float after = map.Damage.Get(k.gtx, k.gty);
                int s0 = (int)(before / maxHp * CrumbleIntervals);
                int s1 = (int)(after  / maxHp * CrumbleIntervals);
                if (s1 > s0 && s1 < CrumbleStageBreak)
                    map.NotifyThornCrumble(k.gtx, k.gty, type, (byte)s1);
            }
        }
    }

    // Which side of a cell its neighbour at offset (dx, dy) lies on.
    private static byte FromSide(int dx, int dy)
        => dy < 0 ? BlockEaterInfection.FromAbove
         : dy > 0 ? BlockEaterInfection.FromBelow
         : dx < 0 ? BlockEaterInfection.FromLeft
                  : BlockEaterInfection.FromRight;

    private void SortOrder()
        => _order.Sort(static (a, b) => a.gtx != b.gtx ? a.gtx.CompareTo(b.gtx) : a.gty.CompareTo(b.gty));

    // A wait of 50%..150% of `interval`, slower in set blocks. Integer arithmetic throughout.
    private static int Wait(int interval, bool loose, int gtx, int gty, int now, uint salt)
    {
        if (!loose) interval *= SetIntervalScale;
        return Math.Max(1, interval / 2 + (int)(Hash(gtx, gty, now, salt) % (uint)(interval + 1)));
    }

    private static uint Hash(int gtx, int gty, int frame, uint salt)
    {
        uint h = (uint)gtx * 73856093u ^ (uint)gty * 19349663u ^ (uint)frame * 83492791u ^ salt * 2654435761u;
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return h;
    }

    // ── Snapshot / restore — value entries, so dictionary copies are deep ──────────
    public sealed class Data
    {
        public Dictionary<(int gtx, int gty), Cell> Cells;
        public Dictionary<(int gtx, int gty), int>  Roots;
    }

    public Data Capture()
        => _cells.Count == 0 && _roots.Count == 0 ? null : new Data
        {
            Cells = _cells.Count == 0 ? null : new(_cells),
            Roots = _roots.Count == 0 ? null : new(_roots),
        };

    public void Restore(Data src)
    {
        _cells.Clear();
        _roots.Clear();
        if (src == null) return;
        if (src.Cells != null) foreach (var kv in src.Cells) _cells[kv.Key] = kv.Value;
        if (src.Roots != null) foreach (var kv in src.Roots) _roots[kv.Key] = kv.Value;
    }
}
