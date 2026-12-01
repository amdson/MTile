using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Root blight zones and Root wood (Plans/TUTORIAL_PLAN.md §5, World/RootBlight.cs):
// player-owned blocks inside a zone are eaten, player sprouts there never stand, natural
// terrain is left alone, Root resists what breaks stone, and a mid-eat snapshot replays
// to the same checksum. Rules only; the delay itself is read from RootBlight.
public class TutorialBlightTests
{
    private const float Dt = 1f / 60f;
    private const byte P1 = BlockOwnership.Player1;
    private const int Floor = 10;

    // A stone floor at row Floor across x = 0..39, with a blight zone over x = 0..19.
    private static ChunkMap Map()
    {
        var m = new ChunkMap();
        for (int x = 0; x < 40; x++) m.EditorSetCell(x, Floor, TileState.Solid, TileType.Stone);
        m.Blight.AddZone(new Rectangle(0, 0, 20, Floor + 1));
        return m;
    }

    private static void OwnedSolid(ChunkMap m, int gtx, int gty, byte owner)
    {
        m.EditorSetCell(gtx, gty, TileState.Solid, TileType.Stone);
        m.Ownership.Stamp(gtx, gty, owner, m.TerrainFrame);
    }

    private static void Tick(ChunkMap m, int frames)
    {
        for (int i = 0; i < frames; i++) m.TickSprouts(Dt);
    }

    [Fact]
    public void Zone_Membership_IsTheRectangle()
    {
        var m = Map();
        Assert.True(m.Blight.InZone(0, 0));
        Assert.True(m.Blight.InZone(19, Floor));
        Assert.False(m.Blight.InZone(20, 5));
        Assert.False(m.Blight.InZone(5, Floor + 1));
    }

    [Fact]
    public void PlayerBlock_InZone_IsEatenShortlyAfterTurningSolid()
    {
        var m = Map();
        OwnedSolid(m, 5, Floor - 1, P1);
        Tick(m, RootBlight.EatDelayFrames);   // doomed on the first tick, so still standing
        Assert.Equal(TileState.Solid, m.GetCellState(5, Floor - 1));
        Assert.True(m.Blight.IsDoomed(5, Floor - 1));
        Tick(m, 1);
        Assert.Equal(TileState.Empty, m.GetCellState(5, Floor - 1));
        Assert.False(m.Blight.IsDoomed(5, Floor - 1));
        Assert.False(m.Ownership.TryGet(5, Floor - 1, m.TerrainFrame, out _, out _));
    }

    [Fact]
    public void PlayerBlock_OutsideZone_Stays()
    {
        var m = Map();
        OwnedSolid(m, 30, Floor - 1, P1);
        Tick(m, RootBlight.EatDelayFrames * 4);
        Assert.Equal(TileState.Solid, m.GetCellState(30, Floor - 1));
        Assert.False(m.Blight.IsDoomed(30, Floor - 1));
    }

    [Fact]
    public void NaturalTerrain_InZone_Stays()
    {
        var m = Map();
        m.EditorSetCell(6, Floor - 1, TileState.Solid, TileType.Dirt);   // unowned
        Tick(m, RootBlight.EatDelayFrames * 4);
        Assert.Equal(TileState.Solid, m.GetCellState(6, Floor - 1));
        for (int x = 0; x < 20; x++) Assert.Equal(TileState.Solid, m.GetCellState(x, Floor));
        Assert.Equal(0, m.Blight.DoomedCount);
    }

    // A half-grown player block in a zone is never a foothold: the sprout is cancelled
    // before it ages, while the same request outside the zone grows to Solid.
    [Fact]
    public void PlayerSprout_InZone_NeverStands_OutsideItGrows()
    {
        var m = Map();
        Assert.NotNull(m.TryRequestTile(5, Floor - 1, TileType.Dirt, owner: P1));
        Assert.NotNull(m.TryRequestTile(30, Floor - 1, TileType.Dirt, owner: P1));
        Tick(m, 1);
        Assert.Equal(TileState.Empty, m.GetCellState(5, Floor - 1));
        Assert.False(m.Graph.TryGet(5, Floor - 1, out _));
        Tick(m, 60);
        Assert.Equal(TileState.Empty, m.GetCellState(5, Floor - 1));
        Assert.Equal(TileState.Solid, m.GetCellState(30, Floor - 1));
    }

    // A cancelled sprout leaves a snatch entry for the renderer: quiet (no break event),
    // the cell never solid while it lives, gone after its lifetime, refreshed not
    // duplicated when the same cell is painted again.
    [Fact]
    public void CancelledSprout_LeavesSnatch_ThatExpires_CellNeverSolid()
    {
        var m = Map();
        int breaks = 0;
        m.OnTileBroken = (_, _) => breaks++;
        Assert.NotNull(m.TryRequestTile(5, Floor - 1, TileType.Dirt, owner: P1));
        Tick(m, 1);
        Assert.True(m.Blight.TryGetSnatch(5, Floor - 1, out var s));
        Assert.Equal(TileType.Dirt, s.Type);
        Assert.Equal(m.TerrainFrame, s.Frame);
        Assert.Equal(0, breaks);

        // Re-paint the same cell: the entry refreshes in place.
        Assert.NotNull(m.TryRequestTile(5, Floor - 1, TileType.Dirt, owner: P1));
        Tick(m, 1);
        Assert.Equal(1, m.Blight.SnatchedCount);
        Assert.True(m.Blight.TryGetSnatch(5, Floor - 1, out s));
        Assert.Equal(m.TerrainFrame, s.Frame);

        for (int i = 0; i < RootBlight.SnatchLifetimeFrames - 1; i++)
        {
            Tick(m, 1);
            Assert.NotEqual(TileState.Solid, m.GetCellState(5, Floor - 1));
            Assert.False(m.Graph.TryGet(5, Floor - 1, out _));
            Assert.True(m.Blight.TryGetSnatch(5, Floor - 1, out _));
        }
        Tick(m, 1);
        Assert.Equal(0, m.Blight.SnatchedCount);
        Assert.Equal(TileState.Empty, m.GetCellState(5, Floor - 1));
    }

    [Fact]
    public void Root_ResistsDamageThatBreaksStone_AndFollowsHardenedRules()
    {
        var m = Map();
        m.EditorSetCell(25, Floor - 1, TileState.Solid, TileType.Stone);
        m.EditorSetCell(27, Floor - 1, TileState.Solid, TileType.Root);
        float stoneHP = TileDamage.MaxHPFor(TileType.Stone);
        Assert.True(m.DamageCell(25, Floor - 1, stoneHP * 2f));
        Assert.False(m.DamageCell(27, Floor - 1, stoneHP * 2f));
        Assert.Equal(TileState.Solid, m.GetCellState(27, Floor - 1));

        Assert.False(TileTypes.IsPlaceable(TileType.Root));
        Assert.False(TileTypes.IsGrabbable(TileType.Root));
        var t = new Tile { IsSolid = true, Type = TileType.Root };
        Assert.Equal('R', StageSaver.TileChar(in t));
    }

    [Fact]
    public void Snapshot_MidEat_ReplaysToSameChecksum()
    {
        var terrain = AsciiTerrain.FromAscii(string.Join("\n", Rows()));
        var sim = new Simulation(terrain, new Vector2(200f, (Floor - 2) * Chunk.TileSize));
        sim.Chunks.Blight.AddZone(new Rectangle(0, 0, 10, Floor));
        OwnedSolid(sim.Chunks, 3, Floor - 1, P1);
        OwnedSolid(sim.Chunks, 4, Floor - 1, P1);

        int half = RootBlight.EatDelayFrames / 2;
        for (int i = 0; i < half; i++) sim.Step(default(PlayerInput));
        Assert.True(sim.Chunks.Blight.IsDoomed(3, Floor - 1));

        var snap = sim.Snapshot();
        var sums = new List<ulong>();
        for (int i = 0; i < RootBlight.EatDelayFrames; i++) { sim.Step(default(PlayerInput)); sums.Add(sim.Checksum()); }
        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(3, Floor - 1));

        sim.Restore(snap);
        Assert.Equal(TileState.Solid, sim.Chunks.GetCellState(3, Floor - 1));
        Assert.True(sim.Chunks.Blight.IsDoomed(3, Floor - 1));
        for (int i = 0; i < RootBlight.EatDelayFrames; i++)
        {
            sim.Step(default(PlayerInput));
            Assert.Equal(sums[i], sim.Checksum());
        }
        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(3, Floor - 1));
    }

    [Fact]
    public void Snapshot_MidSnatch_ReplaysToSameChecksum()
    {
        var terrain = AsciiTerrain.FromAscii(string.Join("\n", Rows()));
        var sim = new Simulation(terrain, new Vector2(200f, (Floor - 2) * Chunk.TileSize));
        sim.Chunks.Blight.AddZone(new Rectangle(0, 0, 10, Floor));
        Assert.NotNull(sim.Chunks.TryRequestTile(3, Floor - 1, TileType.Stone, owner: P1));
        sim.Step(default(PlayerInput));
        sim.Step(default(PlayerInput));
        Assert.True(sim.Chunks.Blight.TryGetSnatch(3, Floor - 1, out _));

        var snap = sim.Snapshot();
        ulong at = sim.Checksum();
        var sums = new List<ulong>();
        for (int i = 0; i < RootBlight.SnatchLifetimeFrames; i++) { sim.Step(default(PlayerInput)); sums.Add(sim.Checksum()); }
        Assert.Equal(0, sim.Chunks.Blight.SnatchedCount);

        sim.Restore(snap);
        Assert.Equal(at, sim.Checksum());
        Assert.True(sim.Chunks.Blight.TryGetSnatch(3, Floor - 1, out _));
        for (int i = 0; i < RootBlight.SnatchLifetimeFrames; i++)
        {
            sim.Step(default(PlayerInput));
            Assert.Equal(sums[i], sim.Checksum());
        }
        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(3, Floor - 1));
    }

    private static IEnumerable<string> Rows()
    {
        for (int r = 0; r < Floor; r++) yield return new string('.', 40);
        yield return new string('X', 40);
        yield return new string('X', 40);
    }
}
