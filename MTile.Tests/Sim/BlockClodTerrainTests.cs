using System;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// An auto-thrown clod ignores terrain for GrabClodTerrainGraceSeconds so it can leave its
// own crater. A clod thrown INTO the ground ends that window already inside rock; it must
// land there, not tunnel through the whole mass under the sensor's "buried" rule.
public class BlockClodTerrainTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    // Floating block (4,0), a thick floor from row 3 down.
    private static ChunkMap Terrain() => SimTerrain.FromAscii(@"
        OOOOXOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static readonly Vector2 OnBlock = new(4 * Chunk.TileSize + Chunk.TileSize / 2f, Chunk.TileSize / 2f);
    // Player stands left of the block so the throw down-right doesn't start inside them.
    private static readonly Vector2 Start   = new(1 * Chunk.TileSize + Chunk.TileSize / 2f, 2 * Chunk.TileSize + Chunk.TileSize / 2f);

    [Fact]
    public void ClodThrownIntoGround_LandsNearSurface_DoesNotTunnel()
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = OnBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = OnBlock });
            var p   = OnBlock;
            var dir = Vector2.Normalize(new Vector2(1f, 1.2f));   // yank down-right, into the floor
            for (int i = 0; i < 20; i++)
            {
                p += dir * 9f;
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            bool    sawClod = false;
            float   burstY  = float.NaN;
            float   maxY    = float.NegativeInfinity;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = Terrain(), Frames = 150, Dt = Dt, Gravity = new Vector2(0f, 600f),
                    Players = new[] { new SimPlayer { StartPosition = Start, Script = script } },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile b) continue;
                        sawClod = true;
                        maxY = MathF.Max(maxY, b.Body.Position.Y);
                        if (b.Detonated && float.IsNaN(burstY)) burstY = b.Body.Position.Y;
                    }
                });

            float floorTop = 3f * Chunk.TileSize;
            output.WriteLine($"sawClod={sawClod} burstY={burstY:F1} maxY={maxY:F1} floorTop={floorTop:F1}");
            Assert.True(sawClod, "the yank should break the block out as a clod");
            Assert.False(float.IsNaN(burstY), "the clod should land somewhere");
            // Landed within a couple of tiles of the surface it was thrown into — not at the
            // bottom of (or out the far side of) the floor.
            Assert.True(burstY < floorTop + 3f * Chunk.TileSize,
                        $"clod tunnelled into the floor: burst at y={burstY:F1}, surface {floorTop:F1}");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // Long after its launch grace: terrain that solidifies around a flying clod buries its
    // center, and the sensor ignores touches made while buried. It must land, not fly on
    // through the mass.
    [Fact]
    public void ClodBuriedMidFlight_Lands_DoesNotFlyThroughTheMass()
    {
        var map = Terrain();
        var sim = new Simulation(map, Start);
        var clod = LobbedAreaProjectile.MakeAutoThrown(new Vector2(60f, -250f), new Vector2(120f, 0f), 4,
                                                       TileType.Stone, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);
        int grace = (int)(MovementConfig.Current.GrabClodTerrainGraceSeconds * 60f) + 5;
        for (int f = 0; f < grace; f++) sim.Step(default);
        Assert.False(clod.Detonated);

        var at = clod.Body.Position;
        int cx = (int)MathF.Floor(at.X / Chunk.TileSize), cy = (int)MathF.Floor(at.Y / Chunk.TileSize);
        for (int x = cx - 8; x <= cx + 8; x++)
        for (int y = cy - 8; y <= cy + 8; y++) map.EditorSetCell(x, y, TileState.Solid, TileType.Stone);

        for (int f = 0; f < 3 && !clod.Detonated; f++) sim.Step(default);
        Assert.True(clod.Detonated, "a clod buried mid-flight should land at once");
    }

    // Helper: build a room with a vertical wall of `wallThickness` tiles starting at col `wallCol`
    // spanning rows 0..5, with open air on both sides and a floor at row 6.
    private static ChunkMap ThinWallRoom(int wallCol, int wallThickness)
    {
        const int cols = 22, rows = 8;
        var lines = new string[rows];
        for (int r = 0; r < rows; r++)
        {
            var chars = new char[cols];
            for (int c = 0; c < cols; c++)
            {
                bool floor = r >= 6;
                bool wall  = r <= 5 && c >= wallCol && c < wallCol + wallThickness;
                chars[c] = (floor || wall) ? 'X' : 'O';
            }
            lines[r] = new string(chars);
        }
        return SimTerrain.FromAscii(string.Join("\n", lines), originTileX: 0, originTileY: 0);
    }

    // Clod thrown straight into a 1-, 2-, or 3-tile vertical wall from close range (well
    // inside GrabClodTerrainGraceSeconds) must ALWAYS impact on the near face and NEVER
    // tunnel through to the open air on the far side.
    [Theory]
    [InlineData(1, 450f, 1)]   // 1-tile wall, 1 tile away, fast
    [InlineData(1, 470f, 2)]   // 1-tile wall, 2 tiles away, max speed
    [InlineData(2, 450f, 1)]   // 2-tile wall, 1 tile away
    [InlineData(3, 470f, 1)]   // 3-tile wall, 1 tile away
    public void AutoThrownClod_IntoWall_NeverPassesThrough(int wallThickness, float speed, int gapTiles)
    {
        const int wallCol = 8;
        float ts = Chunk.TileSize;
        var map = ThinWallRoom(wallCol, wallThickness);
        var playerStart = new Vector2(2f * ts + ts * 0.5f, 5f * ts);
        var sim = new Simulation(map, playerStart);

        var spawn = new Vector2((wallCol - gapTiles) * ts + ts * 0.5f, 2f * ts + ts * 0.5f);
        var clod = LobbedAreaProjectile.MakeAutoThrown(spawn, new Vector2(speed, 0f), 4,
                                                       TileType.Stone, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);

        float maxX = float.NegativeInfinity;
        float burstX = float.NaN;
        for (int f = 0; f < 60; f++)
        {
            sim.Step(default);
            maxX = MathF.Max(maxX, clod.Body.Position.X);
            if (clod.Detonated && float.IsNaN(burstX)) { burstX = clod.Body.Position.X; break; }
        }

        float wallNearX = wallCol * ts;
        float wallFarX  = (wallCol + wallThickness) * ts;
        output.WriteLine($"wall={wallThickness}t gap={gapTiles}t speed={speed}: burstX={burstX:F1} maxX={maxX:F1} wall=[{wallNearX:F1},{wallFarX:F1}]");
        Assert.False(float.IsNaN(burstX), "clod must detonate on the wall");
        Assert.True(maxX < wallFarX, $"clod tunnelled past the far side of the {wallThickness}-tile wall (maxX={maxX:F1} vs far={wallFarX:F1})");
        Assert.True(burstX <= wallNearX + 1f, $"clod should burst on the near face of the wall (burstX={burstX:F1} vs near={wallNearX:F1})");
    }

    // End-to-end peel-and-auto-throw of a floating block right next to a 1-, 2-, or 3-tile
    // wall (exercising the real PullPointEntity spawn -> skipped frame-0 integration path):
    // must burst on the near side of the wall, never exiting the far side.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PeeledClod_AutoThrownStraightIntoWall_ImpactsNearFace(int wallThickness)
    {
        const int wallCol = 7;
        float ts = Chunk.TileSize;
        var map = ThinWallRoom(wallCol, wallThickness);
        // Place a floating grabbable block at (4, 2) two tiles left of the wall.
        map.EditorSetCell(4, 2, TileState.Solid, TileType.Stone);

        var onBlock = new Vector2(4f * ts + ts * 0.5f, 2f * ts + ts * 0.5f);
        var playerStart = new Vector2(2f * ts + ts * 0.5f, 5f * ts);

        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock });
            // Yank straight right into the wall (cursor travels past the wall into far-side air).
            var p = onBlock;
            for (int i = 0; i < 20; i++)
            {
                p += new Vector2(9f, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            bool sawClod = false;
            float maxX = float.NegativeInfinity, burstX = float.NaN;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = map, Frames = 100, Dt = Dt, Gravity = new Vector2(0f, 600f),
                    Players = new[] { new SimPlayer { StartPosition = playerStart, Script = script } },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile b) continue;
                        sawClod = true;
                        maxX = MathF.Max(maxX, b.Body.Position.X);
                        if (b.Detonated && float.IsNaN(burstX)) burstX = b.Body.Position.X;
                    }
                });

            float wallNearX = wallCol * ts;
            float wallFarX  = (wallCol + wallThickness) * ts;
            output.WriteLine($"peel->wall({wallThickness}t): sawClod={sawClod} burstX={burstX:F1} maxX={maxX:F1} wall=[{wallNearX:F1},{wallFarX:F1}]");
            Assert.True(sawClod, "the floating block should break out as a clod");
            Assert.False(float.IsNaN(burstX), "clod must impact the wall");
            Assert.True(maxX < wallFarX, $"clod passed through the {wallThickness}-tile wall (maxX={maxX:F1} vs far={wallFarX:F1})");
            Assert.True(burstX <= wallNearX + 1f, $"clod should burst on the near face (burstX={burstX:F1} vs near={wallNearX:F1})");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // Clod thrown downward (straight down or diagonally) into a 1-, 2-, or 3-tile floor
    // with open air underneath must impact the top surface and NEVER emerge underneath.
    [Theory]
    [InlineData(1, 0f,   450f)]   // 1-tile bridge, straight down
    [InlineData(1, 240f, 380f)]   // 1-tile bridge, diagonal down-right
    [InlineData(2, 0f,   470f)]   // 2-tile floor, straight down
    [InlineData(3, 220f, 400f)]   // 3-tile floor, diagonal down-right
    public void AutoThrownClod_IntoThinFloor_NeverPassesThroughUnderneath(int floorThickness, float vx, float vy)
    {
        const int floorRow = 4;
        const int cols = 20, rows = 12;
        var lines = new string[rows];
        for (int r = 0; r < rows; r++)
            lines[r] = new string(r >= floorRow && r < floorRow + floorThickness ? 'X' : 'O', cols);
        var map = SimTerrain.FromAscii(string.Join("\n", lines), originTileX: 0, originTileY: 0);

        float ts = Chunk.TileSize;
        var sim = new Simulation(map, new Vector2(2f * ts, 3f * ts));
        var spawn = new Vector2(6f * ts + ts * 0.5f, (floorRow - 1) * ts + ts * 0.5f);
        var clod = LobbedAreaProjectile.MakeAutoThrown(spawn, new Vector2(vx, vy), 5,
                                                       TileType.Stone, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);

        float maxY = float.NegativeInfinity, burstY = float.NaN;
        for (int f = 0; f < 60; f++)
        {
            sim.Step(default);
            maxY = MathF.Max(maxY, clod.Body.Position.Y);
            if (clod.Detonated && float.IsNaN(burstY)) { burstY = clod.Body.Position.Y; break; }
        }

        float floorTopY    = floorRow * ts;
        float floorBottomY = (floorRow + floorThickness) * ts;
        output.WriteLine($"floor={floorThickness}t v=({vx},{vy}): burstY={burstY:F1} maxY={maxY:F1} floor=[{floorTopY:F1},{floorBottomY:F1}]");
        Assert.False(float.IsNaN(burstY), "clod must impact the floor");
        Assert.True(maxY < floorBottomY, $"clod tunnelled under the {floorThickness}-tile floor (maxY={maxY:F1} vs bottom={floorBottomY:F1})");
        Assert.True(burstY <= floorTopY + 1f, $"clod should burst on the top face (burstY={burstY:F1} vs top={floorTopY:F1})");
    }

    // Clod thrown straight up into a 1-tile ceiling must impact the underside, never passing above it.
    [Fact]
    public void AutoThrownClod_StraightUpIntoThinCeiling_NeverPassesThrough()
    {
        const int ceilRow = 3;
        var map = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float ts = Chunk.TileSize;
        var sim = new Simulation(map, new Vector2(2f * ts, 6f * ts));
        var spawn = new Vector2(8f * ts + ts * 0.5f, (ceilRow + 1) * ts + ts * 0.5f);
        var clod = LobbedAreaProjectile.MakeAutoThrown(spawn, new Vector2(0f, -450f), 4,
                                                       TileType.Stone, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);

        float minY = float.PositiveInfinity, burstY = float.NaN;
        for (int f = 0; f < 60; f++)
        {
            sim.Step(default);
            minY = MathF.Min(minY, clod.Body.Position.Y);
            if (clod.Detonated && float.IsNaN(burstY)) { burstY = clod.Body.Position.Y; break; }
        }

        float ceilTopY    = ceilRow * ts;
        float ceilBottomY = (ceilRow + 1) * ts;
        output.WriteLine($"ceiling: burstY={burstY:F1} minY={minY:F1} ceil=[{ceilTopY:F1},{ceilBottomY:F1}]");
        Assert.False(float.IsNaN(burstY), "clod must impact the ceiling");
        Assert.True(minY > ceilTopY, $"clod passed above the 1-tile ceiling (minY={minY:F1} vs top={ceilTopY:F1})");
        Assert.True(burstY >= ceilBottomY - 1f, $"clod should burst on the underside (burstY={burstY:F1} vs bottom={ceilBottomY:F1})");
    }

    // Clod spawned inside a 1-tile crater carved out of the near face of a 2-tile wall and
    // launched straight into the remaining 1-tile backing wall at max speed must still impact
    // the backing wall's near face rather than phasing out the far side.
    [Fact]
    public void AutoThrownClod_PointBlankFromWallCraterIntoBackingWall_ImpactsNearFace()
    {
        const int wallCol = 8;
        float ts = Chunk.TileSize;
        var map = ThinWallRoom(wallCol, wallThickness: 2);
        // Carve a 1-tile crater at (8, 2); (9, 2) remains as a 1-tile backing wall.
        map.EditorSetCell(wallCol, 2, TileState.Empty, TileType.Stone);

        var sim = new Simulation(map, new Vector2(3f * ts, 5f * ts));
        var spawn = new Vector2(wallCol * ts + ts * 0.5f, 2f * ts + ts * 0.5f);
        var clod = LobbedAreaProjectile.MakeAutoThrown(spawn, new Vector2(470f, 0f), 3,
                                                       TileType.Stone, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);

        float maxX = float.NegativeInfinity, burstX = float.NaN;
        for (int f = 0; f < 40; f++)
        {
            sim.Step(default);
            maxX = MathF.Max(maxX, clod.Body.Position.X);
            if (clod.Detonated && float.IsNaN(burstX)) { burstX = clod.Body.Position.X; break; }
        }

        float backingNearX = (wallCol + 1) * ts;
        float backingFarX  = (wallCol + 2) * ts;
        output.WriteLine($"backing wall: burstX={burstX:F1} maxX={maxX:F1} backing=[{backingNearX:F1},{backingFarX:F1}]");
        Assert.False(float.IsNaN(burstX), "clod must impact the backing wall");
        Assert.True(maxX < backingFarX, $"clod phased through the backing wall (maxX={maxX:F1} vs far={backingFarX:F1})");
        Assert.True(burstX <= backingNearX + 1f, $"clod should burst on the near face (burstX={burstX:F1} vs near={backingNearX:F1})");
    }

    // Shallow-angle throw peeled straight out of a flat floor: must escape its own crater
    // and clear floor seams cleanly rather than self-detonating right next to the crater.
    [Theory]
    [InlineData(18f)]
    [InlineData(25f)]
    public void ClodPeeledFromFloor_ShallowAngleThrow_EscapesCraterAndFliesCleanly(float angleDeg)
    {
        float ts = Chunk.TileSize;
        var lines = new string[8];
        for (int r = 0; r < 8; r++)
            lines[r] = new string(r >= 4 ? 'X' : 'O', 40);
        var map = SimTerrain.FromAscii(string.Join("\n", lines), originTileX: 0, originTileY: 0);
        // Make surface dirt so a quick shallow yank cleanly breaks out a 3-block patch.
        for (int c = 0; c < 40; c++)
            map.EditorSetCell(c, 4, TileState.Solid, TileType.Dirt);

        var playerStart = new Vector2(4f * ts + ts * 0.5f, 3f * ts);
        var onFloor     = new Vector2(6f * ts + ts * 0.5f, 4f * ts + ts * 0.5f);
        float rad = MathHelper.ToRadians(angleDeg);
        var dir = new Vector2(MathF.Cos(rad), -MathF.Sin(rad));

        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onFloor })
                .For(14, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onFloor });
            var p = onFloor;
            for (int i = 0; i < 24; i++)
            {
                p += dir * 7.5f;
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            Vector2 spawnPos = default;
            bool sawClod = false;
            float burstX = float.NaN;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = map, Frames = 140, Dt = Dt, Gravity = new Vector2(0f, 600f),
                    Players = new[] { new SimPlayer { StartPosition = playerStart, Script = script } },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile b) continue;
                        if (!sawClod) { sawClod = true; spawnPos = b.SpawnPos; }
                        if (b.Detonated && float.IsNaN(burstX)) burstX = b.Body.Position.X;
                    }
                });

            float travelTiles = (burstX - spawnPos.X) / ts;
            output.WriteLine($"angle={angleDeg}°: sawClod={sawClod} spawnX={spawnPos.X:F1} burstX={burstX:F1} travel={travelTiles:F1} tiles");
            Assert.True(sawClod, $"shallow {angleDeg}° pull should break out a clod");
            Assert.False(float.IsNaN(burstX), "clod should eventually land downrange");
            Assert.True(travelTiles >= 6f, $"shallow {angleDeg}° throw snagged on its crater/floor: travelled only {travelTiles:F1} tiles");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // Shallow-angle throw peeled from a vertical wall (moving up-left away from the wall):
    // must escape its crater and clear the wall seams cleanly without self-detonating.
    [Fact]
    public void ClodPeeledFromWall_ShallowAngleThrow_EscapesCleanly()
    {
        float ts = Chunk.TileSize;
        const int wallCol = 14;
        var lines = new string[16];
        for (int r = 0; r < 16; r++)
        {
            var chars = new char[20];
            for (int c = 0; c < 20; c++)
                chars[c] = (r >= 14 || c >= wallCol) ? 'X' : 'O';
            lines[r] = new string(chars);
        }
        var map = SimTerrain.FromAscii(string.Join("\n", lines), originTileX: 0, originTileY: 0);
        for (int r = 0; r < 14; r++)
            map.EditorSetCell(wallCol, r, TileState.Solid, TileType.Dirt);

        var playerStart = new Vector2((wallCol - 2) * ts, 13f * ts);
        var onWall      = new Vector2(wallCol * ts + ts * 0.5f, 11f * ts + ts * 0.5f);
        // 22° away from the vertical wall (up-left).
        float rad = MathHelper.ToRadians(22f);
        var dir = new Vector2(-MathF.Sin(rad), -MathF.Cos(rad));

        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onWall })
                .For(14, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onWall });
            var p = onWall;
            for (int i = 0; i < 24; i++)
            {
                p += dir * 7.5f;
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            Vector2 spawnPos = default;
            bool sawClod = false;
            float minY = float.PositiveInfinity;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = map, Frames = 120, Dt = Dt, Gravity = new Vector2(0f, 600f),
                    Players = new[] { new SimPlayer { StartPosition = playerStart, Script = script } },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile b) continue;
                        if (!sawClod) { sawClod = true; spawnPos = b.SpawnPos; }
                        minY = MathF.Min(minY, b.Body.Position.Y);
                    }
                });

            float riseTiles = (spawnPos.Y - minY) / ts;
            output.WriteLine($"wall shallow throw: sawClod={sawClod} spawnY={spawnPos.Y:F1} minY={minY:F1} rise={riseTiles:F1} tiles");
            Assert.True(sawClod, "shallow upward pull off a wall should break out a clod");
            Assert.True(riseTiles >= 5f, $"wall shallow throw snagged on the wall: rose only {riseTiles:F1} tiles");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // Determinism & rollback gate: snapshotting mid-shallow-grace flight and replaying must
    // reproduce the exact trajectory and detonation frame bit for bit.
    [Fact]
    public void ShallowGraceFlight_SnapshotRestore_ReproducesBitForBit()
    {
        float ts = Chunk.TileSize;
        var map = ThinWallRoom(wallCol: 14, wallThickness: 2);
        // Carve a 1-tile crater in the floor at (5, 6) so a +20° throw grazes lip (6, 6).
        map.EditorSetCell(5, 6, TileState.Empty, TileType.Stone);

        var spawn = new Vector2(5f * ts + ts * 0.5f, 6f * ts + ts * 0.5f);
        float rad = MathHelper.ToRadians(20f);
        var vel = new Vector2(MathF.Cos(rad), -MathF.Sin(rad)) * 410f;

        var sim = new Simulation(map, new Vector2(2f * ts, 5f * ts));
        var clod = LobbedAreaProjectile.MakeAutoThrown(spawn, vel, 3, TileType.Stone, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);

        // Step 2 frames (mid-grace, grazing lip), snapshot, run 35 frames, restore, replay.
        sim.Step(default);
        sim.Step(default);
        var snap = sim.Snapshot();

        string Sig(Simulation s)
        {
            foreach (var e in s.Entities)
                if (e is LobbedAreaProjectile b)
                    return $"{BitConverter.SingleToInt32Bits(b.Body.Position.X)},{BitConverter.SingleToInt32Bits(b.Body.Position.Y)},{BitConverter.SingleToInt32Bits(b.Body.Velocity.X)},{BitConverter.SingleToInt32Bits(b.Body.Velocity.Y)},{b.Detonated},{b.ContactPending}";
            return "gone";
        }

        var live = new string[35];
        for (int i = 0; i < live.Length; i++) { sim.Step(default); live[i] = Sig(sim); }

        sim.Restore(snap);
        for (int i = 0; i < live.Length; i++)
        {
            sim.Step(default);
            Assert.Equal(live[i], Sig(sim));
        }
    }
}
