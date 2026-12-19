using System.Collections.Generic;

namespace MTile;

// Per-cell accumulating "build mass", plus the spill cascade that turns it into
// sprouts. This is the deposition half of the mass-ball scheme, lifted out so it can
// run *live* (a held RMB dribbling mass in as the ball moves) instead of only as a
// one-shot at the end of a gesture.
//
// Why it lives on ChunkMap rather than on the action: a live painter has to carry
// partial mass across frames, which makes it sim state that must survive a rollback.
// As a sparse per-tile table next to TileDamage / TileImpactAccumulator it snapshots
// by value like they do, instead of needing the reference-type deep-copy treatment
// BlockEruptionAction's sample buffer gets.
//
// It's a bucket brigade. EVERY cell accumulates; crossing Threshold is what moves mass
// onward, one whole unit at a time:
//   Empty + supported — commit a sprout here and spill the excess.
//   Empty, no support — the request fails, so a full unit is passed to the neighbours and
//                       the remainder stays. Mass therefore *seeks* support: a stroke into
//                       open air pushes its mass toward whatever terrain is in cascade
//                       range, and dies out via MaxSpillDepth if there is none.
//   Sprouting / solid — occupied, so hand a full unit onward and keep the remainder.
//
// Note that solid cells forward mass rather than absorbing it, unlike the one-shot
// MassBallPlanner. A painter's ball spends most of its time sitting on the tile it just
// made, so discarding on solid means a held stroke places exactly one block and then
// silently eats everything after it. Forwarding is what makes a mound grow outward from
// the first tile — and it's why painting into a wall builds out from the wall face.
//
// The accumulate-then-release order is load-bearing, and getting it wrong is subtle. A
// live painter deposits ~0.2 mass per frame; splitting *that* four ways on arrival gives
// each neighbour ~0.05, which is then split again — so nothing downstream ever reaches
// Threshold and a held stroke places exactly one tile. Pooling at the occupied cell and
// forwarding a full unit keeps the quanta at 0.25 per hop, which do accumulate. (The
// one-shot MassBallPlanner never hit this because it deposits in big lumps.)
//
// Recursion is bounded twice over: MaxSpillDepth, and the fact that a hop only fires on a
// threshold crossing. Face order is fixed (N/E/S/W) so the cascade is deterministic.
public sealed class TileMassField
{
    // Mass needed to commit one tile — the mass→tiles exchange rate. Matches
    // MassBallPlanner.Threshold so a budget number means the same thing in both paths.
    public const float Threshold = 1f;

    private const float SpillShare    = 0.25f;
    private const float EpsAmount     = 0.001f;
    private const int   MaxSpillDepth = 8;

    // Slow bleed on partial mass. This is NOT a gameplay dial — it exists so a long
    // session can't grow the table without bound (which would inflate every rollback
    // snapshot). The half-life is ~1.4s, far slower than any paint stroke, so a stroke
    // never feels lossy.
    private const float Decay    = 0.5f;
    private const float PruneEps = 0.01f;

    // A cell's pooled partial mass plus its avalanche provenance. Wave is FIRST
    // CONTRIBUTION WINS: whichever wave opened the bucket owns everything it later
    // pools, commits, and spills — one deterministic owner per cell, no numeric
    // direction merging (AVALANCHE_RIDING_V2 Part 2). None = ordinary building.
    // The tag dies with the bucket (drained or pruned), so a later stroke re-tags.
    public struct MassBucket
    {
        public float    Amount;
        public EntityId Wave;
    }

    private readonly Dictionary<(int gtx, int gty), MassBucket> _mass = new();
    private readonly List<(int gtx, int gty)> _scratchPrune = new();

    // Scratch buffers for Deposit's iterative wave-front cascade. Cleared inside Deposit,
    // never persisted across calls, so they carry no rollback state.
    private struct WaveIncoming
    {
        public float    FromN, FromS, FromE, FromW;
        public EntityId Wave;
    }
    private Dictionary<(int gtx, int gty), WaveIncoming> _waveCur  = new();
    private Dictionary<(int gtx, int gty), WaveIncoming> _waveNext = new();
    private readonly List<(int gtx, int gty)> _waveOrder = new();


    // Drop `amount` of mass at (gtx, gty). Returns the number of tiles committed by
    // this deposit and everything it cascaded into. `wave` tags the mass with its
    // avalanche (EntityId.None = untagged manual building). `owner` is the placer
    // (BlockOwnership) every tile this deposit commits is stamped with. It is not stored
    // on the bucket: pooled mass belongs to whoever's deposit tips it over Threshold.
    //
    // TileType.Spike mass runs the same cascade; a commit places a spike tile
    // (ChunkMap.TryRequestSpike, stamped with `team`) on an empty cell touching solid on
    // any face. An existing spike counts as occupied, so a held stroke forwards past the
    // spikes it has laid and spreads along the surface. Like `type` and `owner`, `team`
    // is not stored on the bucket.
    //
    // Iterative breadth-first wave-front cascade (levels 0..MaxSpillDepth):
    //   • Every cell updates `_mass` BEFORE the next depth reads it, eliminating the
    //     re-entrant read-modify-write that created or clobbered mass.
    //   • Because the 2D grid is bipartite, all cells in wave `d` share chessboard parity
    //     `(x + y) & 1`, so no two cells in the same wave are 4-neighbours — commits
    //     within a wave cannot affect each other's support.
    //   • Incoming shares accumulate per cardinal face and sum as `(N + S) + (E + W)`,
    //     making horizontal reflection bit-for-bit symmetric (IEEE-754 `+` commutes).
    public int Deposit(ChunkMap chunks, int gtx, int gty, float amount, TileType type,
                       EntityId wave = default, byte owner = BlockOwnership.None, int team = 0)
    {
        if (amount < EpsAmount) return 0;
        // Mass of a material no player can build with (natural Wood, the bedrock walls)
        // places nothing, whoever deposits it: a wood clod that lands must not grow trunks.
        if (!TileTypes.IsPlaceable(type)) return 0;

        _waveCur.Clear();
        _waveCur[(gtx, gty)] = new WaveIncoming { FromN = amount, Wave = wave };

        int committed = 0;
        for (int depth = 0; depth <= MaxSpillDepth && _waveCur.Count > 0; depth++)
        {
            _waveOrder.Clear();
            foreach (var k in _waveCur.Keys) _waveOrder.Add(k);
            _waveOrder.Sort(static (a, b) =>
            {
                int cy = a.gty.CompareTo(b.gty);
                return cy != 0 ? cy : a.gtx.CompareTo(b.gtx);
            });

            _waveNext.Clear();
            for (int i = 0; i < _waveOrder.Count; i++)
            {
                var key = _waveOrder[i];
                var inc = _waveCur[key];
                float incoming = (inc.FromN + inc.FromS) + (inc.FromE + inc.FromW);
                if (incoming < EpsAmount) continue;

                int cx = key.gtx, cy = key.gty;
                var cellWave = inc.Wave;

                _mass.TryGetValue(key, out var bucket);
                // Crystal-wave residue yields (todo.txt #7): leftover mass a crystal wave pooled
                // here must not claim someone's later stroke and turn it into crystals. Any
                // other deposit simply replaces it (it is cheap mass that was going to decay).
                if (bucket.Amount >= EpsAmount && !bucket.Wave.IsNone && bucket.Wave != cellWave
                    && chunks.Crystals.IsWave(bucket.Wave))
                    bucket = default;
                // First REAL wave owns the bucket. An untagged bucket (manual paint —
                // notably the live stroke that precedes an eruption at the same cells)
                // is claimed by the first tagged deposit: otherwise the eruption's mass
                // merges in as None, commits ungated, and the backward race survives
                // exactly where the wave launches. Two real waves stay first-wins.
                if (bucket.Amount >= EpsAmount && !bucket.Wave.IsNone) cellWave = bucket.Wave;

                // Walls block avalanches (todo #4): a wave's spill never ENTERS solid the wave
                // didn't make — pre-existing terrain, anyone's barricade, another wave. The
                // share is absorbed by the face. Hops only (depth > 0): the root deposit is the
                // ball's own cell, which MassBall already keeps off foreign solid once armed.
                if (depth > 0 && !cellWave.IsNone && chunks.IsForeignToWave(cellWave, cx, cy)) continue;

                float cur = bucket.Amount + incoming;
                bool crystal = !cellWave.IsNone && chunks.Crystals.IsWave(cellWave);
                float spillTotal = 0f;

                while (cur >= Threshold)
                {
                    bool took;
                    if (crystal) took = chunks.TryRequestCrystal(cx, cy, cellWave);
                    else if (type == TileType.Spike) took = chunks.TryRequestSpike(cx, cy, team, rooting: true);
                    else
                    {
                        var z = TileTypes.DefaultZLayer(type);
                        var state = chunks.GetCellState(cx, cy, z);
                        bool free = (z == TileZLayer.Mid ? state.IsOpen() : state == TileState.Empty)
                                 && !chunks.Graph.TryGet(cx, cy, z, out _);
                        took = free && chunks.TryRequestTile(cx, cy, type, cellWave, owner) != null;
                    }
                    if (took)
                    {
                        // Committed here. Anything left over keeps flowing outward.
                        cur -= Threshold;
                        committed++;
                        spillTotal += cur;
                        cur = 0f;
                        break;
                    }

                    // Occupied, or free but unsupported: hand one unit to the neighbours and
                    // keep looping on what's left.
                    cur -= Threshold;
                    spillTotal += Threshold;
                }

                if (cur > 0f) _mass[key] = new MassBucket { Amount = cur, Wave = cellWave };
                else          _mass.Remove(key);

                if (spillTotal >= EpsAmount && depth < MaxSpillDepth)
                {
                    float share = spillTotal * SpillShare;
                    AddWaveShare(_waveNext, cx,     cy - 1, share, 0, cellWave); // enters from South
                    AddWaveShare(_waveNext, cx,     cy + 1, share, 1, cellWave); // enters from North
                    AddWaveShare(_waveNext, cx + 1, cy,     share, 2, cellWave); // enters from West
                    AddWaveShare(_waveNext, cx - 1, cy,     share, 3, cellWave); // enters from East
                }
            }

            (_waveCur, _waveNext) = (_waveNext, _waveCur);
        }

        _waveCur.Clear();
        _waveNext.Clear();
        _waveOrder.Clear();
        return committed;
    }

    private static void AddWaveShare(Dictionary<(int gtx, int gty), WaveIncoming> dst,
                                     int gtx, int gty, float share, int fromFace, EntityId wave)
    {
        var key = (gtx, gty);
        dst.TryGetValue(key, out var e);
        switch (fromFace)
        {
            case 0: e.FromS += share; break;
            case 1: e.FromN += share; break;
            case 2: e.FromW += share; break;
            default: e.FromE += share; break;
        }
        if (!wave.IsNone)
        {
            if (e.Wave.IsNone
                || wave.Index < e.Wave.Index
                || (wave.Index == e.Wave.Index && wave.Generation < e.Wave.Generation))
                e.Wave = wave;
        }
        dst[key] = e;
    }

    // Exponential bleed + prune. Called once per frame from ChunkMap.TickSprouts.
    public void Tick(float dt)
    {
        if (_mass.Count == 0) return;
        float factor = System.MathF.Exp(-Decay * dt);
        _scratchPrune.Clear();
        foreach (var key in _mass.Keys) _scratchPrune.Add(key);
        foreach (var key in _scratchPrune)
        {
            var b = _mass[key];
            b.Amount *= factor;
            if (b.Amount < PruneEps) _mass.Remove(key);
            else                     _mass[key] = b;
        }
    }

    // Snapshot/restore (roadmap goal 6). Dict copy = deep copy (value-typed entries).
    // Live entries, without Capture()'s copy — Simulation.Checksum() folds these into
    // the terrain fingerprint every frame and must not allocate on the sim hot path.
    public Dictionary<(int gtx, int gty), MassBucket> Entries => _mass;

    public Dictionary<(int gtx, int gty), MassBucket> Capture() => _mass.Count == 0 ? null : new(_mass);

    public void Restore(Dictionary<(int gtx, int gty), MassBucket> s)
    {
        _mass.Clear();
        if (s == null) return;
        foreach (var kv in s) _mass[kv.Key] = kv.Value;
    }
}
