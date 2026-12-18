using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Step ordering around KO / respawn / match end (Simulation.Step, Simulation.cs:752-787).
// A flat Hardened floor stage built through the REAL stage constructor (so SecondSpawn and
// VoidY are wired exactly as on a lobby stage) with the two players far apart.
[Collection("SweepSim")]
public class SweepSimRespawnTests(ITestOutputHelper output)
{
    private const float Ts = Chunk.TileSize;
    private const int FloorRow = SweepCombatRig.FloorRow;
    private static readonly float StandY = FloorRow * Ts - 14f;
    // Below the floor: anything this deep has fallen off the stage.
    private static readonly float Void = (FloorRow + 30) * Ts;

    internal static Simulation Duel(float p1x, float p2x, MatchRules rules = default, bool voidPlane = true)
    {
        var stage = new Stage
        {
            Name = "sweep_flat", Terrain = SweepCombatRig.Floor, Versus = true,
            PlayerSpawn = new Vector2(p1x, StandY), SecondSpawn = new Vector2(p2x, StandY),
            VoidY = voidPlane ? Void : null, Populate = _ => { },
        };
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, stage);
        if (rules.Active) sim.Rules = rules;
        for (int f = 0; f < 30; f++) sim.Step(default, default);
        return sim;
    }

    private static string Who(PlayerCharacter p) =>
        $"pos ({p.Body.Position.X:F1},{p.Body.Position.Y:F1}) vel ({p.Body.Velocity.X:F0},{p.Body.Velocity.Y:F0}) hp {p.Health:F2} " +
        $"{p.CurrentStateName}/{p.CurrentActionName} grabbed {p.Combat.GrabbedActive} holding {p.Combat.HoldingBody}";

    // FZ-3 consequence on match scoring. Spike damage lands after the respawn check
    // (Simulation.cs:810 vs :761), so a spike KO is only scored on the NEXT step. On the
    // frame-limit frame DecideMatch has already declared the draw, and the KO is never counted.
    // Grounding: Simulation.cs:250-251 "FrameLimit reached while still Running = Draw ...
    // (a win on that same frame stays a win)"; QUICK_MATCH_PLAN §1 "First to 3 KOs".
    [Fact]
    public void SweepSimMatch_SpikeKoOnTheLimitFrame_IsScored()
    {
        const int limit = 200;
        var sim = Duel(10 * Ts, 54 * Ts, new MatchRules(3, limit));
        var p2 = sim.SecondaryPlayers[0].Player;
        // P1 already has two KOs (two plain kills of P2).
        p2.Health = -1f; sim.Step(default, default);
        for (int f = 0; f < 5; f++) sim.Step(default, default);
        p2.Health = -1f; sim.Step(default, default);
        Assert.Equal(2, sim.KosScored(0));
        while (sim.Frame < limit - 1) sim.Step(default, default);
        // P1's armed spikes under P2, P2 at a sliver of HP: the limit-frame step kills it.
        int c = (int)MathF.Floor(p2.Body.Position.X / Ts);
        for (int gx = c - 2; gx <= c + 2; gx++) SpikeTiles.PlaceArmed(sim.Chunks, gx, FloorRow - 1, Teams.Player);
        p2.Health = 0.05f;
        sim.Step(default, default);
        output.WriteLine($"after the limit-frame step (frame {sim.Frame}): result {sim.Result}, KOs {sim.KosScored(0)}-{sim.KosScored(1)}, P2 {Who(p2)}");
        sim.Step(default, default);
        output.WriteLine($"one step later: result {sim.Result}, KOs {sim.KosScored(0)}-{sim.KosScored(1)}, P2 {Who(p2)}");
        Assert.True(sim.Result == MatchResult.P1Win,
            $"P2 died to spikes on the limit frame (P1 would have its third KO) but the match ended {sim.Result} {sim.KosScored(0)}-{sim.KosScored(1)}");
    }

    // Controls for the test above: the same spike KO one frame before the limit IS scored
    // (scored on the limit frame), and a void KO on the limit frame IS scored (the void
    // check runs before DecideMatch). Both should pass; they isolate the cause to ordering.
    [Theory]
    [InlineData("spike-one-frame-early")]
    [InlineData("void-on-limit-frame")]
    public void SweepSimMatch_LimitFrameControls_AreScored(string which)
    {
        const int limit = 200;
        var sim = Duel(10 * Ts, 54 * Ts, new MatchRules(3, limit));
        var p2 = sim.SecondaryPlayers[0].Player;
        p2.Health = -1f; sim.Step(default, default);
        for (int f = 0; f < 5; f++) sim.Step(default, default);
        p2.Health = -1f; sim.Step(default, default);
        if (which == "spike-one-frame-early")
        {
            while (sim.Frame < limit - 2) sim.Step(default, default);
            int c = (int)MathF.Floor(p2.Body.Position.X / Ts);
            for (int gx = c - 2; gx <= c + 2; gx++) SpikeTiles.PlaceArmed(sim.Chunks, gx, FloorRow - 1, Teams.Player);
            p2.Health = 0.05f;
            sim.Step(default, default);
            sim.Step(default, default);
        }
        else
        {
            while (sim.Frame < limit - 1) sim.Step(default, default);
            p2.Body.Position = new Vector2(p2.Body.Position.X, Void + 50f);
            sim.Step(default, default);
        }
        output.WriteLine($"{which}: frame {sim.Frame}, result {sim.Result}, KOs {sim.KosScored(0)}-{sim.KosScored(1)}");
        Assert.Equal(MatchResult.P1Win, sim.Result);
    }

    // CC-8 (unconfirmed in COMBAT_CODE_FINDINGS), confirmed here for the void channel: a
    // grabber KO'd by the kill plane respawns still holding its victim, and the hold drags
    // the victim across the stage to the grabber's respawn point. Grounding:
    // PlayerCharacter.Respawn's own contract "reset to a clean starting state"
    // (Character/PlayerCharacter.cs:452) and "no leaked state after something ends".
    [Fact]
    public void SweepSimRespawn_GrabberKoedByTheVoid_ReleasesItsVictim()
    {
        float p1x = 20 * Ts, p2x = 44 * Ts;
        var sim = Duel(p1x, p2x);
        var p1 = sim.Player; var p2 = sim.SecondaryPlayers[0].Player;
        // Walk P1 next to P2 and grab.
        p1.Body.Position = new Vector2(p2.Body.Position.X - 22f, p1.Body.Position.Y);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput { MouseWorldPosition = p2.Body.Position }, default);
        int latched = -1;
        for (int f = 0; f < 30 && latched < 0; f++)
        {
            sim.Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p2.Body.Position }, default);
            if (p2.Combat.GrabbedActive) latched = f;
        }
        output.WriteLine($"latched after {latched} frames: P1 {Who(p1)} | P2 {Who(p2)}");
        Assert.True(latched >= 0, "setup: the grab never latched");
        // P1 drops below the kill plane while holding (as if it had stepped off a rim).
        p1.Body.Position = new Vector2(p1.Body.Position.X, Void + 10f);
        var hold = new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p1.Body.Position };
        int deaths = sim.PlayerDeaths;
        sim.Step(hold, default);
        Assert.True(sim.PlayerDeaths > deaths, "setup: the void KO did not fire");
        var p2AtKo = p2.Body.Position;
        output.WriteLine($"respawn frame: P1 {Who(p1)} | P2 {Who(p2)}");
        for (int f = 0; f < 20; f++)
        {
            sim.Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p1.Body.Position + new Vector2(20f, 0f) }, default);
            if (f % 5 == 4) output.WriteLine($"+{f + 1}: P1 {Who(p1)} | P2 {Who(p2)}");
        }
        float dragged = Vector2.Distance(p2.Body.Position, p2AtKo);
        Assert.True(!p2.Combat.GrabbedActive && dragged < 4 * Ts,
            $"the grabber died and respawned at {p1.Body.Position}, yet P2 is still grabbed={p2.Combat.GrabbedActive} and was dragged {dragged:F0} px from {p2AtKo} to {p2.Body.Position}");
    }

    // Mirror case: the VICTIM is KO'd by the void while held. It respawns at its own start;
    // the grabber's hold must not keep it (or pull it back).
    [Fact]
    public void SweepSimRespawn_VictimKoedWhileHeld_IsFreeAtItsSpawn()
    {
        float p1x = 20 * Ts, p2x = 44 * Ts;
        var sim = Duel(p1x, p2x);
        var p1 = sim.Player; var p2 = sim.SecondaryPlayers[0].Player;
        // Meet in the middle, well away from P2's start.
        p2.Body.Position = new Vector2(32 * Ts, p2.Body.Position.Y);
        p1.Body.Position = new Vector2(p2.Body.Position.X - 22f, p1.Body.Position.Y);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput { MouseWorldPosition = p2.Body.Position }, default);
        int latched = -1;
        for (int f = 0; f < 30 && latched < 0; f++)
        {
            sim.Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p2.Body.Position }, default);
            if (p2.Combat.GrabbedActive) latched = f;
        }
        Assert.True(latched >= 0, "setup: the grab never latched");
        p2.Body.Position = new Vector2(p2.Body.Position.X, Void + 10f);
        var hold = new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p1.Body.Position + new Vector2(20f, 0f) };
        sim.Step(hold, default);
        output.WriteLine($"respawn frame: P1 {Who(p1)} | P2 {Who(p2)}");
        for (int f = 0; f < 20; f++)
        {
            sim.Step(hold, default);
            if (f % 5 == 4) output.WriteLine($"+{f + 1}: P1 {Who(p1)} | P2 {Who(p2)}");
        }
        var spawn = new Vector2(p2x, StandY);
        Assert.True(!p2.Combat.GrabbedActive && Vector2.Distance(p2.Body.Position, spawn) < 3 * Ts,
            $"P2 respawned but is grabbed={p2.Combat.GrabbedActive} at {p2.Body.Position} (its start is {spawn}); P1 {Who(p1)}");
    }

    // CC-8, slash variant: a player KO'd by the void mid-slash respawns with the slash still
    // running (its hitbox now out at the spawn point).
    [Fact]
    public void SweepSimRespawn_VoidKoMidSlash_RespawnsWithNoActionRunning()
    {
        var sim = Duel(20 * Ts, 44 * Ts);
        var p1 = sim.Player;
        var aim = p1.Body.Position + new Vector2(30f, 0f);
        sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim }, default);
        int started = -1;
        for (int f = 0; f < 8 && started < 0; f++)
        {
            if (p1.CurrentActionName != "NullAction") started = f;
            else sim.Step(new PlayerInput { MouseWorldPosition = aim }, default);
        }
        string action = p1.CurrentActionName;
        output.WriteLine($"P1 action before the KO: {action}");
        Assert.True(started >= 0, "setup: no action started");
        p1.Body.Position = new Vector2(p1.Body.Position.X, Void + 10f);
        sim.Step(new PlayerInput { MouseWorldPosition = aim }, default);
        output.WriteLine($"respawn frame: P1 {Who(p1)}, hitboxes by P1 this frame: {sim.Hitboxes.All.Count(h => h.Owner == p1.Faction)}");
        sim.Step(new PlayerInput { MouseWorldPosition = aim }, default);
        output.WriteLine($"next frame:    P1 {Who(p1)}, hitboxes by P1 this frame: {sim.Hitboxes.All.Count(h => h.Owner == p1.Faction)}");
        Assert.True(p1.CurrentActionName == "NullAction",
            $"P1 died mid-{action} and respawned still in {p1.CurrentActionName}");
    }

    // Simulation.cs:241: "Times the primary player has died and respawned." The secondary
    // respawn loop increments the same counter (Simulation.cs:782), so a P2 death reads as a
    // P1 death to every ticker keyed on it. fighter_gauntlet (Stage.cs:805) clears the room and
    // restarts from the first fighter whenever it changes; a P2 exists there offline whenever
    // the config spawns one (shipped game_config.json: SpawnSecondPlayer true, BotOpponent
    // Veteran).
    [Fact]
    public void SweepSim_PlayerDeaths_CountsOnlyThePrimary()
    {
        var sim = SweepStageTests.Build("fighter_gauntlet", new GameConfig { SpawnSecondPlayer = true });
        // Let the first fighter arrive (1.5 s queue delay).
        for (int f = 0; f < 150; f++) sim.Step(default, default);
        var fighter = sim.Entities.FirstOrDefault(e => !e.IsDead && EntityKinds.IsFighter(e.Kind));
        string before = fighter == null ? "none" : $"{fighter.Kind} id {fighter.Id.Index} hp {fighter.Health:F2}";
        int deaths = sim.PlayerDeaths;
        sim.SecondaryPlayers[0].Player.Health = -1f;   // P2 (a bot offline) dies
        sim.Step(default, default);
        sim.Step(default, default);
        var after = sim.Entities.FirstOrDefault(e => !e.IsDead && EntityKinds.IsFighter(e.Kind));
        output.WriteLine($"fighter in the room before P2's death: {before}; PlayerDeaths {deaths} -> {sim.PlayerDeaths}; fighter now: {(after == null ? "none (room cleared, queue restarted)" : $"{after.Kind} id {after.Id.Index}")}; P1 alive {sim.Player.IsAlive}");
        Assert.True(sim.PlayerDeaths == deaths,
            $"only P2 died, but PlayerDeaths went {deaths} -> {sim.PlayerDeaths} (fighter_gauntlet reads that as a P1 death and resets the room)");
    }
}
