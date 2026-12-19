using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

/*
Types of queries to support:
- SolidTilesInRect
- SolidTilesInArea (e.g. circle or capsule) 
- IsSolidAt (point query or tile query)
- Is(Top/Bottom/Left/Right)Exposed
- IntersectsLineSegment
- TileEdgesInRect
- TileCornersInRect
- OpenEdgesInRect (Edge for which parent tile is solid, but no solid tile borders the edge)
- OpenCornersInRect (Corner for which parent tile is solid, but no solid tile borders the corner, including diagonals)
*/

public static class TileQuery
{
    private const int ChunkPixelSize = Chunk.Size * Chunk.TileSize;

    // Zero-alloc ref-struct enumeration of solid tiles overlapping a world-space rect
    // (same chunk-major, tx-major iteration order as SolidTilesInRect).
    public readonly ref struct SolidTileEnumerable
    {
        private readonly ChunkMap _chunks;
        private readonly float _left, _top, _right, _bottom;

        public SolidTileEnumerable(ChunkMap chunks, float left, float top, float right, float bottom)
        {
            _chunks = chunks; _left = left; _top = top; _right = right; _bottom = bottom;
        }

        public SolidTileEnumerator GetEnumerator()
            => new(_chunks, _left, _top, _right, _bottom);
    }

    public ref struct SolidTileEnumerator
    {
        private readonly ChunkMap _chunks;
        private readonly float _left, _top, _right, _bottom;
        private readonly int _cxMax, _cyMin, _cyMax;
        private int _cx, _cy;
        private Chunk _chunk;
        private int _tx, _ty, _txMax, _tyMin, _tyMax;
        private TileRef _current;

        public SolidTileEnumerator(ChunkMap chunks, float left, float top, float right, float bottom)
        {
            _chunks = chunks;
            _left = left; _top = top; _right = right; _bottom = bottom;
            // Half-open [left, right) × [top, bottom) bounds: mirror-symmetric across
            // x ↦ -x (a tile whose left edge equals `right` is excluded just as a tile
            // whose right edge equals `left` is excluded).
            _cx    = (int)MathF.Floor(left   / ChunkPixelSize);
            _cxMax = (int)MathF.Ceiling(right  / ChunkPixelSize) - 1;
            _cyMin = (int)MathF.Floor(top    / ChunkPixelSize);
            _cyMax = (int)MathF.Ceiling(bottom / ChunkPixelSize) - 1;
            if (_cx > _cxMax || _cyMin > _cyMax)
                _cx = _cxMax + 1;
            _cy    = _cyMin - 1;
            _chunk = null;
            _tx = 0; _ty = 0; _txMax = -1; _tyMin = 0; _tyMax = -1;
            _current = default;
        }

        public TileRef Current => _current;

        public bool MoveNext()
        {
            while (true)
            {
                if (_chunk != null)
                {
                    while (_tx <= _txMax)
                    {
                        while (_ty <= _tyMax)
                        {
                            int ty = _ty++;
                            if (_chunk.Tiles[_tx, ty].IsSolid)
                            {
                                _current = new TileRef((_cx << 4) + _tx, (_cy << 4) + ty);
                                return true;
                            }
                        }
                        _tx++;
                        _ty = _tyMin;
                    }
                    _chunk = null;
                }

                _cy++;
                if (_cy > _cyMax)
                {
                    _cy = _cyMin;
                    _cx++;
                    if (_cx > _cxMax) return false;
                }

                if (!_chunks.TryGet(new Point(_cx, _cy), out var chunk)) continue;
                float ox = _cx * ChunkPixelSize;
                float oy = _cy * ChunkPixelSize;
                int txMin = Math.Max(0,              (int)MathF.Floor((_left   - ox) / Chunk.TileSize));
                int txMax = Math.Min(Chunk.Size - 1, (int)MathF.Ceiling((_right  - ox) / Chunk.TileSize) - 1);
                int tyMin = Math.Max(0,              (int)MathF.Floor((_top    - oy) / Chunk.TileSize));
                int tyMax = Math.Min(Chunk.Size - 1, (int)MathF.Ceiling((_bottom - oy) / Chunk.TileSize) - 1);
                if (txMin > txMax || tyMin > tyMax) continue;

                _chunk = chunk;
                _tx = txMin; _txMax = txMax;
                _ty = tyMin; _tyMin = tyMin; _tyMax = tyMax;
            }
        }
    }

    public static SolidTileEnumerable SolidTiles(ChunkMap chunks, BoundingBox region)
        => new(chunks, region.Left, region.Top, region.Right, region.Bottom);

    public static SolidTileEnumerable SolidTiles(ChunkMap chunks, float left, float top, float right, float bottom)
        => new(chunks, left, top, right, bottom);

    public static bool AnySolid(ChunkMap chunks, BoundingBox region)
    {
        foreach (var _ in SolidTiles(chunks, region)) return true;
        return false;
    }

    // Convenience overload: query solid tiles overlapping a BoundingBox-defined region.
    public static IEnumerable<TileRef> SolidTilesInRect(ChunkMap chunks, BoundingBox region)
        => SolidTilesInRect(chunks, region.Left, region.Top, region.Right, region.Bottom);

    public static IEnumerable<TileRef> SolidTilesInRect(
        ChunkMap chunks, float left, float top, float right, float bottom)
    {
        int cxMin = (int)MathF.Floor(left   / ChunkPixelSize);
        int cxMax = (int)MathF.Ceiling(right  / ChunkPixelSize) - 1;
        int cyMin = (int)MathF.Floor(top    / ChunkPixelSize);
        int cyMax = (int)MathF.Ceiling(bottom / ChunkPixelSize) - 1;

        for (int cx = cxMin; cx <= cxMax; cx++)
        for (int cy = cyMin; cy <= cyMax; cy++)
        {
            if (!chunks.TryGet(new Point(cx, cy), out var chunk)) continue;

            float ox = cx * ChunkPixelSize;
            float oy = cy * ChunkPixelSize;

            int txMin = Math.Max(0,              (int)MathF.Floor((left   - ox) / Chunk.TileSize));
            int txMax = Math.Min(Chunk.Size - 1, (int)MathF.Ceiling((right  - ox) / Chunk.TileSize) - 1);
            int tyMin = Math.Max(0,              (int)MathF.Floor((top    - oy) / Chunk.TileSize));
            int tyMax = Math.Min(Chunk.Size - 1, (int)MathF.Ceiling((bottom - oy) / Chunk.TileSize) - 1);

            if (txMin > txMax || tyMin > tyMax) continue;

            for (int tx = txMin; tx <= txMax; tx++)
            for (int ty = tyMin; ty <= tyMax; ty++)
            {
                if (chunk.Tiles[tx, ty].IsSolid)
                    yield return new TileRef((cx << 4) + tx, (cy << 4) + ty);
            }
        }
    }

    public static bool IsSolidAt(ChunkMap chunks, float worldX, float worldY)
    {
        int gtx = (int)MathF.Floor(worldX / Chunk.TileSize);
        int gty = (int)MathF.Floor(worldY / Chunk.TileSize);
        return chunks.IsSolidCell(gtx, gty);
    }
}
