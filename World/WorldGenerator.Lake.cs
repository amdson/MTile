using System;

namespace MTile;

// A hand-placed water test feature for the endless generator (WorldGenConfig.LakeFeature):
// a lake of source water, a cliff on its far side with a spring-fed stream that runs off
// the edge as a waterfall into the lake, steps down the back of the cliff, and one loose
// spring on open ground. Stamped last, and a pure function of the column like everything
// else here, so chunk seams and rollback replays agree.
//
//   columns  [LakeX, LakeX+LakeWidth)            lake: open above the water line, source
//                                                water down to a bowl-shaped bed
//            [lake end, +CliffWidth)             cliff, top LakeFallHeight tiles above the
//                                                water; a source sits in a channel on top
//            the LakeFallHeight columns after    one-tile steps back down
//   and a single source one cell above the ground at SpringX.
public sealed partial class WorldGenerator
{
    private const int CliffWidth    = 12;
    private const int ChannelLength = 5;    // source sits this many columns in from the cliff edge

    // Does a tree trunk (roots included) anchored at column x reach into the columns the
    // lake, cliff and steps rebuild? Forest slots there stay empty (WorldGenerator.Forest.cs):
    // the carve would cut the tree in half, and the steps would bury its trunk.
    private bool InLakeCarve(int x)
    {
        if (!_cfg.LakeFeature) return false;
        int x0 = _cfg.LakeX;
        int stairs1 = x0 + _cfg.LakeWidth - 1 + CliffWidth + _cfg.LakeFallHeight;
        return x + 5 >= x0 && x - 2 <= stairs1;
    }

    private void ApplyLakeFeature(Chunk chunk, int baseX, int baseY)
    {
        int x0 = _cfg.LakeX, x1 = x0 + _cfg.LakeWidth - 1;
        int cliff1 = x1 + CliffWidth, stairs1 = cliff1 + _cfg.LakeFallHeight;
        int springX = _cfg.SpringX;
        if (baseX > stairs1 || baseX + Chunk.Size <= Math.Min(x0, springX)) return;

        // Water line: one cell below the near rim's surface, so the rim holds it in.
        int water   = SurfaceY(x0 - 1) + 1;
        int cliffTop = water - _cfg.LakeFallHeight;      // topmost solid row of the cliff
        int sourceX = x1 + ChannelLength, lipX = sourceX + 1;

        for (int tx = 0; tx < Chunk.Size; tx++)
        {
            int wx = baseX + tx;
            if (wx == springX && (wx < x0 || wx > stairs1))
            {
                int ty = SurfaceY(wx) - 3 - baseY;   // a little above the ground: a small fountain
                if (ty >= 0 && ty < Chunk.Size && !chunk.Tiles[tx, ty].IsSolid)
                    chunk.Tiles[tx, ty].Fluid = Fluid.SourceCell;
                continue;
            }
            if (wx < x0 || wx > stairs1) continue;

            int bed = 0;
            if (wx <= x1)
            {
                float u = (wx - x0 + 0.5f) / _cfg.LakeWidth;
                bed = water + 2 + (int)MathF.Round((_cfg.LakeDepth - 2) * MathF.Sin(MathF.PI * u));
            }

            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                int wy = baseY + ty;
                ref var t = ref chunk.Tiles[tx, ty];
                if (wx <= cliff1)
                {
                    // Lake and cliff columns are rebuilt from scratch: nothing a tree or
                    // shrub put on the other layers survives here, so no trunk or leaf is
                    // left hanging over the water or buried in the cliff.
                    chunk.BackTiles[tx, ty]  = default;
                    chunk.FrontTiles[tx, ty] = default;
                }
                if (wx <= x1)
                {
                    // Lake column: sky, water, bed.
                    if (wy < bed)
                    {
                        t = default;
                        if (wy >= water) t.Fluid = Fluid.SourceCell;
                    }
                    else Fill(ref t, wy < bed + 2 ? TileType.Mud : TileType.Stone, force: wy < bed + 2);
                }
                else if (wx <= cliff1)
                {
                    // Cliff column: cleared above the top, with the stream's source and
                    // the lip that keeps it from running off the back.
                    if (wy >= cliffTop) Fill(ref t, TileType.Stone, force: false);
                    else
                    {
                        t = default;
                        if (wx == lipX && wy >= cliffTop - 2) Fill(ref t, TileType.Stone, force: true);
                        else if (wx == sourceX && wy == cliffTop - 1) t.Fluid = Fluid.SourceCell;
                    }
                }
                else if (wy >= cliffTop + (wx - cliff1))
                {
                    // Steps: only ever raise the ground, never cut it. Clear foreground leaves
                    // so hillside shrubs or canopy overhangs never stay pasted onto stone steps.
                    Fill(ref t, TileType.Stone, force: false);
                    chunk.FrontTiles[tx, ty] = default;
                }
            }
        }
    }

    // Make a cell solid. An already-solid cell keeps its material unless `force`.
    private static void Fill(ref Tile t, TileType type, bool force)
    {
        if (t.IsSolid && !force) return;
        t = default;
        t.State = TileState.Solid;
        t.Type  = type;
    }
}
