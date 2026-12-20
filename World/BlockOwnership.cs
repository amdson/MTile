using System;
using System.Collections.Generic;

namespace MTile;

// Sparse per-cell "who built this, and when" (Plans/BLOCK_OWNERSHIP_SPIKES.md §1). Any
// cell a player creates — paint, place, burst, eruption, a thrown clod's splat — is
// stamped with that player and the terrain frame it became visible terrain. Pre-existing
// terrain, enemy builds and editor writes are unowned. Breaking or emptying a cell
// clears its claim (ChunkMap does that on every path that empties a cell), and
// re-placing over a cell re-stamps it.
//
// Outside-in fading: ownership settles from real (unowned solid) blocks inward into
// placed blocks, never as independent per-cell timers that leave spotty boundaries.
// A solid owned cell advances its `FadeFrames` only while touching a real solid block
// or an owned solid neighbour at least `SpreadLagFrames` further along; once
// `FadeFrames` reaches `FadeDurationFrames` the claim is dropped and the cell itself
// becomes a real block that feeds the next layer inward. Strength eases 1 -> 0 along a
// smoothstep over `FadeDurationFrames`.
//
// Sim state: the block grab reads it (PullPointEntity scales an owned cell's glue by
// 1 - s for its owner), so it snapshots and restores with the other sparse per-tile
// tables and folds into ChunkMap.ChecksumTerrain.
public sealed class BlockOwnership
{
    // Owner ids. 0 is "nobody"; players are 1-based so default(Claim) reads as unowned.
    // In netplay player 0 (host) is Faction.Player1 and the joiner Faction.Player2.
    public const byte None    = 0;
    public const byte Player1 = 1;
    public const byte Player2 = 2;

    // 30 s for a real-adjacent block to settle completely into natural terrain, with
    // 15 s of lag per tile step inward so the wave advances cleanly outside-in with a
    // soft 2-tile fade gradient (never popping at full brightness or leaving holes).
    public const int FadeDurationFrames = 30 * 60;
    public const int SpreadLagFrames    = 15 * 60;

    public struct Claim
    {
        public byte Owner;
        public int  PlacedFrame;
        public int  FadeFrames;
    }

    // Keyed per layer (a leaf and the dirt behind it are separate blocks). The (gtx, gty)
    // overloads mean the mid plane.
    private readonly Dictionary<(int gtx, int gty, TileZLayer z), Claim> _claims = new();
    private readonly List<(int gtx, int gty, TileZLayer z)> _scratch = new();

    // The owner id a placing faction stamps. Only players own blocks.
    public static byte OwnerFor(Faction f) => f switch
    {
        Faction.Player1 => Player1,
        Faction.Player2 => Player2,
        _               => None,
    };

    // Smoothstep 1 -> 0 over [0, FadeDurationFrames]: holds near full strength while fresh,
    // passes 0.5 at the midpoint, and eases smoothly to 0 with no snap.
    public static float StrengthAt(int fadeFrames)
    {
        if (fadeFrames <= 0) return 1f;
        if (fadeFrames >= FadeDurationFrames) return 0f;
        float t = fadeFrames / (float)FadeDurationFrames;
        return 1f - t * t * (3f - 2f * t);
    }

    public void Stamp(int gtx, int gty, byte owner, int frame, int fadeFrames = 0)
        => Stamp(gtx, gty, TileZLayer.Mid, owner, frame, fadeFrames);

    public void Stamp(int gtx, int gty, TileZLayer z, byte owner, int frame, int fadeFrames = 0)
    {
        if (owner == None || fadeFrames >= FadeDurationFrames) { _claims.Remove((gtx, gty, z)); return; }
        _claims[(gtx, gty, z)] = new Claim
        {
            Owner       = owner,
            PlacedFrame = frame,
            FadeFrames  = Math.Max(0, fadeFrames),
        };
    }

    public void Clear(int gtx, int gty) => _claims.Remove((gtx, gty, TileZLayer.Mid));
    public void Clear(int gtx, int gty, TileZLayer z) => _claims.Remove((gtx, gty, z));

    // Owner and live strength of a cell's claim; false (owner None, s 0) when the cell
    // is unowned or has finished settling into real terrain.
    public bool TryGet(int gtx, int gty, int now, out byte owner, out float strength)
        => TryGet(gtx, gty, TileZLayer.Mid, now, out owner, out strength);

    public bool TryGet(int gtx, int gty, TileZLayer z, int now, out byte owner, out float strength)
    {
        if (_claims.TryGetValue((gtx, gty, z), out var c))
        {
            float s = StrengthAt(c.FadeFrames);
            if (s > 0f) { owner = c.Owner; strength = s; return true; }
        }
        owner = None; strength = 0f;
        return false;
    }

    // Strength of `owner`'s claim on the cell — 0 when unowned, settled, or owned by
    // someone else. This is the grab's question: "is this mine, and how much?"
    public float StrengthFor(int gtx, int gty, byte owner, int now)
        => StrengthFor(gtx, gty, TileZLayer.Mid, owner, now);

    public float StrengthFor(int gtx, int gty, TileZLayer z, byte owner, int now)
        => owner != None && TryGet(gtx, gty, z, now, out var o, out var s) && o == owner ? s : 0f;

    public int Count => _claims.Count;

    // Advance outside-in settling by one terrain frame. Two-phase (read pre-tick state,
    // then apply) so dictionary iteration order never leaks across rollback peers.
    public void Tick(ChunkMap map)
    {
        if (_claims.Count == 0) return;
        _scratch.Clear();
        foreach (var kv in _claims)
        {
            var (gtx, gty, z) = kv.Key;
            if (map.GetCellState(gtx, gty, z) != TileState.Solid) continue;
            if (CanFade(map, gtx, gty, z, kv.Value.FadeFrames))
                _scratch.Add(kv.Key);
        }
        for (int i = 0; i < _scratch.Count; i++)
        {
            var k = _scratch[i];
            var c = _claims[k];
            c.FadeFrames++;
            if (c.FadeFrames >= FadeDurationFrames) _claims.Remove(k);
            else _claims[k] = c;
        }
    }

    private bool CanFade(ChunkMap map, int gtx, int gty, TileZLayer z, int myFade)
    {
        if (FeedsFade(map, gtx - 1, gty, z, myFade)) return true;
        if (FeedsFade(map, gtx + 1, gty, z, myFade)) return true;
        if (FeedsFade(map, gtx, gty - 1, z, myFade)) return true;
        if (FeedsFade(map, gtx, gty + 1, z, myFade)) return true;
        // Background/foreground blocks can anchor directly onto a mid-plane block.
        if (z != TileZLayer.Mid && FeedsFade(map, gtx, gty, TileZLayer.Mid, myFade)) return true;
        return false;
    }

    private bool FeedsFade(ChunkMap map, int nx, int ny, TileZLayer nz, int myFade)
    {
        if (map.GetCellState(nx, ny, nz) != TileState.Solid) return false;
        if (!_claims.TryGetValue((nx, ny, nz), out var nc)) return true;
        return nc.FadeFrames >= myFade + SpreadLagFrames;
    }

    // Live entries, every layer, for the checksum fold and the render overlay (no copy).
    public Dictionary<(int gtx, int gty, TileZLayer z), Claim> Entries => _claims;

    // Snapshot/restore. Value-typed entries, so a dictionary copy is a deep copy. Null when empty.
    public Dictionary<(int gtx, int gty, TileZLayer z), Claim> Capture() => _claims.Count == 0 ? null : new(_claims);

    public void Restore(Dictionary<(int gtx, int gty, TileZLayer z), Claim> src)
    {
        _claims.Clear();
        if (src == null) return;
        foreach (var kv in src) _claims[kv.Key] = kv.Value;
    }
}
