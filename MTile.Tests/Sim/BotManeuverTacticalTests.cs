using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Net.Tactical;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Tactical modular bot architecture tests (Net/Bot/Tactical + TacticianBot):
// Pins generic graph search, local terrain/void grid, Bellman SpaceField + BlockImpactMap,
// ballistic wall-slam/void-KO probes, strictly delayed opponent habit adaptation,
// synchronized dual-track aerial execution through raw PlayerInput, human press-rate cap
// + determinism, ablation knobs, and end-to-end combat & void survival.
public class BotManeuverTacticalTests(ITestOutputHelper output)
{
    private const float Tile = Chunk.TileSize;

    // 1. GenericAStar: shortest path over detours + exact bounded Dijkstra distances.
    [Fact]
    public void GenericAStar_FindsShortestPathAndDijkstraDistances()
    {
        // Graph:
        //   0 -> 3 (cost 10, direct expensive)
        //   0 -> 1 (2), 1 -> 2 (3), 2 -> 3 (2)  => total 7 (shortest)
        //   1 -> 4 (1), 4 -> 3 (5)              => total 8
        //   3 -> 5 (20)                         => total 27 (beyond maxCost=12)
        var adj = new Dictionary<int, (int To, float Cost)[]>
        {
            [0] = new[] { (3, 10f), (1, 2f) },
            [1] = new[] { (2, 3f),  (4, 1f) },
            [2] = new[] { (3, 2f) },
            [3] = new[] { (5, 20f) },
            [4] = new[] { (3, 5f) },
            [5] = Array.Empty<(int, float)>(),
        };

        void Expand(int u, List<(int To, float Cost)> edges)
        {
            if (adj.TryGetValue(u, out var list))
                for (int i = 0; i < list.Length; i++) edges.Add(list[i]);
        }

        // Admissible heuristic toward node 3.
        float Heuristic(int u) => u switch { 0 => 5f, 1 => 4f, 2 => 2f, 4 => 3f, _ => 0f };

        var search = new GraphSearch<int, (int To, float Cost)>();
        var path   = new List<(int To, float Cost)>();
        bool found = search.FindPath(
            start: 0,
            isGoal: n => n == 3,
            heuristic: Heuristic,
            expand: Expand,
            targetOf: e => e.To,
            costOf: e => e.Cost,
            outPath: path);

        Assert.True(found);
        Assert.Equal(new[] { (1, 2f), (2, 3f), (3, 2f) }, path);

        var dist   = new Dictionary<int, float>();
        var parent = new Dictionary<int, (int Parent, (int To, float Cost) Edge)>();
        search.RunDijkstra(
            start: 0,
            expand: Expand,
            targetOf: e => e.To,
            costOf: e => e.Cost,
            outDist: dist,
            outParent: parent,
            maxExpansions: 64,
            maxCost: 12f);

        Assert.Equal(0f, dist[0]);
        Assert.Equal(2f, dist[1]);
        Assert.Equal(5f, dist[2]);
        Assert.Equal(7f, dist[3]);
        Assert.Equal(3f, dist[4]);
        Assert.False(dist.ContainsKey(5), "node 5 exceeds maxCost=12 and must be pruned");
        Assert.Equal(2, parent[3].Parent);
    }

    // 2. LocalGrid + TacticalNav + SpaceField detect island void rims and propagate Bellman value.
    [Fact]
    public void LocalGrid_And_SpaceField_DetectVoidRimAndPropagateValue()
    {
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
        var bot = new TacticianBot(seed: 7, selfIndex: 0);

        // Place P2 at col 89 (37 tiles from left rim 52, 18 tiles from right rim 107 -> both within 40-tile scan)
        // and P1 at col 93 so the 40-tile local window spans both stage center (col 80) and the right void drop (col 108+).
        var p1 = sim.Player;
        var p2 = sim.SecondaryPlayers[0].Player;
        float surfaceY = p2.Body.Position.Y;
        p1.Body.Position = new Vector2(93f * Tile, surfaceY);
        p2.Body.Position = new Vector2(89f * Tile, surfaceY);

        for (int f = 0; f < 30; f++)
            sim.Step(default, bot.Poll(sim, f));

        var grid = bot.Board.Get<LocalGridData>();
        var nav  = bot.Board.Get<TacticalNavData>();
        var sf   = bot.Board.Get<SpaceFieldData>();

        Assert.NotNull(grid);
        Assert.NotNull(nav);
        Assert.NotNull(sf);

        output.WriteLine($"LocalGrid OnVoid={grid.OnVoidStage} X0={grid.X0}..{grid.X0 + grid.W - 1} " +
                         $"SelfRimL={grid.SelfRimLeft:F1} SelfRimR={grid.SelfRimRight:F1} CenterX={grid.StageCenterX:F1} " +
                         $"NavNodes={nav.NodeCount}");

        Assert.True(grid.OnVoidStage);
        Assert.True(!float.IsPositiveInfinity(grid.SelfRimLeft)  && grid.SelfRimLeft  > 0f, "SelfRimLeft should be finite on island");
        Assert.True(!float.IsPositiveInfinity(grid.SelfRimRight) && grid.SelfRimRight > 0f, "SelfRimRight should be finite on island");
        Assert.True(nav.NodeCount > 10, $"Expected > 10 nav nodes, got {nav.NodeCount}");

        Assert.InRange(sf.SelfNode, 0, sf.NodeCount - 1);
        Assert.InRange(sf.OppNode,  0, sf.NodeCount - 1);
        Assert.Equal(0f, sf.DistMe[sf.SelfNode]);
        Assert.Equal(0f, sf.DistOpp[sf.OppNode]);

        int finiteMe = 0, finiteOpp = 0;
        for (int i = 0; i < sf.NodeCount; i++)
        {
            if (!float.IsPositiveInfinity(sf.DistMe[i]))  finiteMe++;
            if (!float.IsPositiveInfinity(sf.DistOpp[i])) finiteOpp++;
        }
        Assert.True(finiteMe  > 10, $"Expected > 10 reachable nodes in DistMe, got {finiteMe}");
        Assert.True(finiteOpp > 10, $"Expected > 10 reachable nodes in DistOpp, got {finiteOpp}");

        // Compare Bellman ValMe at stage center vs right at the void rim.
        float valCenter = sf.SampleValMe(nav, new Vector2(grid.StageCenterX, surfaceY));
        float valRim    = sf.SampleValMe(nav, new Vector2(107f * Tile, surfaceY));
        output.WriteLine($"ValMe center={valCenter:F3} vs rim={valRim:F3}");
        Assert.True(valCenter > valRim, $"Expected ValMe at center ({valCenter:F3}) > ValMe at rim ({valRim:F3})");
    }

    // 3. SpaceField BlockImpactMap finds valid, in-reach, supported constraining strokes without overlapping bodies.
    [Fact]
    public void SpaceField_BlockImpactMap_FindsConstrainingStrokeForCrateredTarget()
    {
        // Build a flat arena with a 4-tile-wide, 2-tile-deep crater pocket at cols 12..15.
        var rows = new List<string>();
        for (int y = 0; y < 12; y++)
        {
            var chars = new char[40];
            for (int x = 0; x < 40; x++)
            {
                bool border = x == 0 || x == 39;
                bool floor  = y >= 8 && !(y < 10 && x >= 12 && x <= 15);
                chars[x] = (border || floor) ? 'X' : 'O';
            }
            rows.Add(new string(chars));
        }
        var chunks = SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);

        // Opponent in the crater (x ~ 13.5 tiles), Tactician standing on the right rim (x ~ 18.5 tiles, within build reach).
        var oppSpawn  = new Vector2(13.5f * Tile, 8.5f * Tile);
        var selfSpawn = new Vector2(18.5f * Tile, 6.5f * Tile);
        var sim = new Simulation(chunks, oppSpawn);
        sim.AddSecondaryPlayer(selfSpawn);

        // Let both players settle onto the floor before polling Tactician.
        for (int i = 0; i < 20; i++) sim.Step(default, default);

        var bot = new TacticianBot(seed: 5, selfIndex: 0);
        // Disable active block/attack proposers so players stay in place while SpaceField analyzes the crater.
        bot.Set("Combat", false);
        bot.Set("CoordinatedAerial", false);
        bot.Set("BlockConstrain", false);
        bot.Set("Positional", false);

        for (int f = 0; f < 16; f++)
            sim.Step(default, bot.Poll(sim, f));

        var sf = bot.Board.Get<SpaceFieldData>();
        var v  = bot.View;
        Assert.NotNull(sf);
        Assert.NotEmpty(sf.Candidates);

        var meBox  = BarrierPlanner.BodyBox(v, v.Me,        pad: 2f);
        var oppBox = BarrierPlanner.BodyBox(v, v.TargetPos, pad: 2f, padTop: -1f);

        bool anyUseful = false;
        foreach (var cand in sf.Candidates)
        {
            output.WriteLine($"Candidate {cand.Kind} ({cand.TileType}) cells={cand.Cells.Count} " +
                             $"cut={cand.MobilityCut:F2} backstop={cand.BackstopValue:F2} cost={cand.MeterCost:F1} score={cand.Score:F2}");

            Assert.InRange(cand.Cells.Count, 2, 4);
            Assert.True(cand.MeterCost > 0f);
            if (cand.MobilityCut > 0f || cand.BackstopValue > 0f) anyUseful = true;

            var earlier = new List<Point>();
            foreach (var c in cand.Cells)
            {
                Assert.True(BarrierPlanner.InReach(v.Me, c), $"Cell {c} outside BarrierPlanner.InReach from {v.Me}");
                Assert.False(c.X >= meBox.minX  && c.X <= meBox.maxX  && c.Y >= meBox.minY  && c.Y <= meBox.maxY,
                    $"Cell {c} overlaps self body box");
                Assert.False(c.X >= oppBox.minX && c.X <= oppBox.maxX && c.Y >= oppBox.minY && c.Y <= oppBox.maxY,
                    $"Cell {c} overlaps opponent body box");

                bool supported = v.Solid(c.X, c.Y + 1) || v.Solid(c.X, c.Y - 1)
                              || v.Solid(c.X - 1, c.Y) || v.Solid(c.X + 1, c.Y)
                              || earlier.Any(p => Math.Abs(p.X - c.X) + Math.Abs(p.Y - c.Y) == 1);
                Assert.True(supported, $"Cell {c} lacks 4-neighbor solid/sequential support in {cand.Kind}");
                earlier.Add(c);
            }
        }
        Assert.True(anyUseful, "At least one constraining candidate should provide MobilityCut or BackstopValue");
    }

    // 4. BallisticProbes detects VoidRingOut over an open island rim and WallSlam with vs without extraSolidCells.
    [Fact]
    public void BallisticProbes_DetectsWallSlamAndVoidRingOut()
    {
        // Part A: VoidRingOut on island near the right rim (island surface spans x in [52..107]).
        {
            var islandSim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
            var p1 = islandSim.Player;
            var p2 = islandSim.SecondaryPlayers[0].Player;
            var v = new BotView { Sim = islandSim, Self = p2, Target = p1, Me = p2.Body.Position };

            var nearRimPos = new Vector2(106.5f * Tile, p1.Body.Position.Y);
            var kickOut = BallisticProbes.ProbeAirWhipKick(v, nearRimPos, new Vector2(1f, -0.1f), sweetSpot: true);
            var stabOut = BallisticProbes.ProbeStab(v, nearRimPos, new Vector2(1f, 0f), sweetSpot: true);

            output.WriteLine($"Void probe: kick RingOut={kickOut.VoidRingOut} travel={kickOut.TravelPx:F1}; " +
                             $"stab RingOut={stabOut.VoidRingOut} travel={stabOut.TravelPx:F1}");

            Assert.True(kickOut.VoidRingOut, "AirWhipKick outward near island rim should predict VoidRingOut");
            Assert.True(stabOut.VoidRingOut, "Stab outward near island rim should predict VoidRingOut");
        }

        // Part B: WallSlam with a hypothetical extraSolidCells backstop wall vs open space behind target.
        {
            var flatSim = new Simulation(BotArena.Flat(), new Vector2(160f, BotArena.FloorBodyY));
            var (p2, _) = flatSim.AddSecondaryPlayer(new Vector2(110f, BotArena.FloorBodyY));
            for (int i = 0; i < 15; i++) flatSim.Step(default, default);

            var targetPos = flatSim.Player.Body.Position;
            var v = new BotView
            {
                Sim    = flatSim,
                Self   = p2,
                Target = flatSim.Player,
                Me     = p2.Body.Position,
            };

            var tCell = BotView.Cell(targetPos);
            var wallCells = new List<Point>
            {
                new(tCell.X + 2, tCell.Y + 1),
                new(tCell.X + 2, tCell.Y),
                new(tCell.X + 2, tCell.Y - 1),
            };

            var stabOpen = BallisticProbes.ProbeStab(v, targetPos, Vector2.UnitX, sweetSpot: true);
            var stabWall = BallisticProbes.ProbeStab(v, targetPos, Vector2.UnitX, extraSolidCells: wallCells, sweetSpot: true);

            var kickOpen = BallisticProbes.ProbeAirWhipKick(v, targetPos, Vector2.UnitX, sweetSpot: true);
            var kickWall = BallisticProbes.ProbeAirWhipKick(v, targetPos, Vector2.UnitX, sweetSpot: true, extraSolidCells: wallCells);

            output.WriteLine($"WallSlam probe: stab open={stabOpen.WallSlam} wall={stabWall.WallSlam}; " +
                             $"kick open={kickOpen.WallSlam} wall={kickWall.WallSlam}");

            Assert.False(stabOpen.WallSlam, "Open center should not report Stab WallSlam");
            Assert.True(stabWall.WallSlam,  "Hypothetical wall 2 tiles behind target should report Stab WallSlam");
            Assert.False(kickOpen.WallSlam, "Open center should not report AirWhipKick WallSlam");
            Assert.True(kickWall.WallSlam,  "Hypothetical wall 2 tiles behind target should report AirWhipKick WallSlam");
        }
    }

    // 5. OpponentHabits adapts GuardParry weight upward strictly from 6f-delayed observations.
    [Fact]
    public void OpponentHabits_AdaptsToGuardingOpponent()
    {
        var sim = BotDuel.BuildArena("plain_close");
        var bot = new TacticianBot(seed: 9, selfIndex: 0);

        // Keep bot passive on offense so opponent reliably cycles GuardAction in CloseNeutral/MidRange
        // without getting KO'd or knocked across the stage, while all sensors run normally.
        bot.Set("Combat", false);
        bot.Set("CoordinatedAerial", false);
        bot.Set("BlockConstrain", false);

        var baseline = new OpponentHabitsData();
        float priorClose = baseline.GetReplyWeight(HabitSituation.CloseNeutral, OpponentReply.GuardParry);
        float priorMid   = baseline.GetReplyWeight(HabitSituation.MidRange,     OpponentReply.GuardParry);

        // Scripted opponent repeatedly brings up GuardAction (Shift held while standing still).
        static PlayerInput GuardScript(int f) => new() { Shift = (f % 24) < 16 };

        // Strictly delayed: during the first ReactionFrames frames, Sense is not ready and no habits are observed.
        for (int f = 0; f < ApexSense.ReactionFrames; f++)
        {
            var botIn = bot.Poll(sim, f);
            Assert.Null(bot.Board.Get<OpponentHabitsData>());
            sim.Step(GuardScript(f), botIn);
        }

        for (int f = ApexSense.ReactionFrames; f < 180; f++)
            sim.Step(GuardScript(f), bot.Poll(sim, f));

        var habits = bot.Board.Get<OpponentHabitsData>();
        Assert.NotNull(habits);
        Assert.True(habits.SamplesObserved > 40, $"Expected > 40 habit samples, got {habits.SamplesObserved}");

        float adaptedClose = habits.GetReplyWeight(HabitSituation.CloseNeutral, OpponentReply.GuardParry);
        float adaptedMid   = habits.GetReplyWeight(HabitSituation.MidRange,     OpponentReply.GuardParry);
        float adaptedCur   = habits.GetReplyWeight(habits.CurrentSituation,     OpponentReply.GuardParry);
        float priorCur     = baseline.GetReplyWeight(habits.CurrentSituation,   OpponentReply.GuardParry);

        output.WriteLine($"Habits samples={habits.SamplesObserved} curSit={habits.CurrentSituation} " +
                         $"GuardParry cur={adaptedCur:F3} (prior {priorCur:F3}) " +
                         $"close={adaptedClose:F3} (prior {priorClose:F3}) mid={adaptedMid:F3} (prior {priorMid:F3})");

        Assert.True(adaptedCur > priorCur + 0.10f,
            $"Expected GuardParry probability in {habits.CurrentSituation} to rise substantially above prior ({priorCur:F3}), got {adaptedCur:F3}");
    }

    // 6. CoordinatedExecutor(RarHopMoveTrack, AirWhipKickActTrack) enters real AirWhipKick via raw PlayerInput.
    [Fact]
    public void CoordinatedAerial_RarAirWhipKick_ExecutesRealAirWhipKickAction()
    {
        var sim = new Simulation(BotArena.Flat(), new Vector2(140f, BotArena.FloorBodyY));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(200f, BotArena.FloorBodyY)); // 60 px gap

        // Settle both players grounded, facing each other.
        for (int i = 0; i < 12; i++)
            sim.Step(new PlayerInput { Right = i == 0 }, new PlayerInput { Left = i == 0 });

        var view  = new BotView { Sim = sim, Self = p2, Target = sim.Player, Rng = new Random(1) };
        var sense = new ApexSense { WaitForHistory = false };
        var ctx   = new BotContext(view, new BotBlackboard(), sense, null);
        var exec  = new CoordinatedExecutor("RarAirWhipKick", new RarHopMoveTrack(), new AirWhipKickActTrack(), maxFrames: 55);

        PlayerInput prev = default;
        bool started = false;
        bool sawAirWhipKick = false;
        var seenActions = new List<string>();

        for (int f = 0; f < 65; f++)
        {
            view.Frame    = f;
            view.Me       = p2.Body.Position;
            view.MyVel    = p2.Body.Velocity;
            view.Previous = prev;
            sense.Record(view);

            var input = new PlayerInput { MouseWorldPosition = view.TargetPos };
            if (!started)
            {
                exec.Begin(ctx);
                started = true;
            }
            bool running = exec.Step(ctx, ref input);
            prev = input;

            // Opponent guards in place.
            sim.Step(new PlayerInput { Shift = true }, input);

            if (!seenActions.Contains(p2.CurrentActionName))
                seenActions.Add(p2.CurrentActionName);
            if (p2.CurrentActionName == nameof(AirWhipKick))
                sawAirWhipKick = true;

            if (!running && sawAirWhipKick) break;
        }

        output.WriteLine($"RarAirWhipKick actions=[{string.Join(",", seenActions)}] completed={exec.CompletedSuccessfully} " +
                         $"p1Dmg={sim.Player.Combat.DamageTaken:F2}");
        Assert.True(sawAirWhipKick, $"Expected P2 to enter AirWhipKick via raw PlayerInput; saw [{string.Join(",", seenActions)}]");
        Assert.True(exec.CompletedSuccessfully, "Expected CoordinatedExecutor to report CompletedSuccessfully");
    }

    // 7. CoordinatedExecutor(DoubleJumpApexMoveTrack, AirHammerActTrack) enters real AirHammerAction from flat ground.
    [Fact]
    public void CoordinatedAerial_DoubleJumpAirHammer_ExecutesRealAirHammerAction()
    {
        var sim = new Simulation(BotArena.Flat(), new Vector2(160f, BotArena.FloorBodyY));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(196f, BotArena.FloorBodyY)); // 36 px gap on flat ground

        for (int i = 0; i < 12; i++)
            sim.Step(default, new PlayerInput { Left = i == 0 });

        var view  = new BotView { Sim = sim, Self = p2, Target = sim.Player, Rng = new Random(2) };
        var sense = new ApexSense { WaitForHistory = false };
        var ctx   = new BotContext(view, new BotBlackboard(), sense, null);
        var exec  = new CoordinatedExecutor("DoubleJumpAirHammer", new DoubleJumpApexMoveTrack(), new AirHammerActTrack(), maxFrames: 68);

        PlayerInput prev = default;
        bool started = false;
        bool sawAirHammer = false;
        var seenActions = new List<string>();

        for (int f = 0; f < 80; f++)
        {
            view.Frame    = f;
            view.Me       = p2.Body.Position;
            view.MyVel    = p2.Body.Velocity;
            view.Previous = prev;
            sense.Record(view);

            var input = new PlayerInput { MouseWorldPosition = view.TargetPos };
            if (!started)
            {
                exec.Begin(ctx);
                started = true;
            }
            bool running = exec.Step(ctx, ref input);
            prev = input;

            sim.Step(default, input);

            if (!seenActions.Contains(p2.CurrentActionName))
                seenActions.Add(p2.CurrentActionName);
            if (p2.CurrentActionName == nameof(AirHammerAction))
                sawAirHammer = true;

            if (!running && sawAirHammer) break;
        }

        output.WriteLine($"DoubleJumpAirHammer actions=[{string.Join(",", seenActions)}] completed={exec.CompletedSuccessfully} " +
                         $"p1Dmg={sim.Player.Combat.DamageTaken:F2}");
        Assert.True(sawAirHammer, $"Expected P2 to enter AirHammerAction via raw PlayerInput; saw [{string.Join(",", seenActions)}]");
        Assert.True(exec.CompletedSuccessfully, "Expected CoordinatedExecutor to report CompletedSuccessfully");
    }

    // 8. TacticianBot produces bit-identical input streams for the same seed and obeys the 5f press-edge rate cap on all 14 buttons.
    [Fact]
    public void Tactician_RespectsHumanRateCap_And_Determinism()
    {
        const int frames = 900;
        var simA = BotDuel.BuildArena("plain_close");
        var simB = BotDuel.BuildArena("plain_close");
        var botA = new TacticianBot(seed: 13, selfIndex: 0);
        var botB = new TacticianBot(seed: 13, selfIndex: 0);
        var foeA = BotDuel.Brawler(-1, 14);
        var foeB = BotDuel.Brawler(-1, 14);

        var buttonFields = typeof(PlayerInput).GetFields().Where(f => f.FieldType == typeof(bool)).ToArray();
        Assert.True(buttonFields.Length >= 14, $"Expected at least 14 boolean input buttons, found {buttonFields.Length}");
        var lastPress = new int[buttonFields.Length];
        Array.Fill(lastPress, -100);

        PlayerInput prevA = default;
        int totalEdges = 0;

        for (int f = 0; f < frames; f++)
        {
            var fa = foeA.Poll(simA, f);
            var fb = foeB.Poll(simB, f);
            var ia = botA.Poll(simA, f);
            var ib = botB.Poll(simB, f);

            Assert.Equal(ia, ib);

            for (int k = 0; k < buttonFields.Length; k++)
            {
                bool cur = buttonFields[k].GetValue(ia) is true;
                bool was = buttonFields[k].GetValue(prevA) is true;
                if (cur && !was)
                {
                    int gap = f - lastPress[k];
                    Assert.True(gap >= 5, $"{buttonFields[k].Name} press edge too close on frame {f} (gap {gap})");
                    lastPress[k] = f;
                    totalEdges++;
                }
            }

            prevA = ia;
            simA.Step(fa, ia);
            simB.Step(fb, ib);
        }

        output.WriteLine($"Determinism & 14-button rate cap verified across {frames}f ({totalEdges} press edges, dealt={botA.TotalDealt:F1})");
        Assert.Equal(simA.Player.Body.Position, simB.Player.Body.Position);
        Assert.Equal(simA.SecondaryPlayers[0].Player.Body.Position, simB.SecondaryPlayers[0].Player.Body.Position);
        Assert.True(totalEdges > 20, "Tactician should be actively pressing inputs during a 900f fight");
    }

    // 9. TacticianBot ablation knobs toggle cleanly without throwing and update Disabled accurately.
    [Fact]
    public void Tactician_AblationKnobs_ToggleCleanly()
    {
        var bot = new TacticianBot(seed: 21, selfIndex: 0);

        bot.Set("spacefield", false);
        bot.Set("blockconstrain", false);
        bot.Set("aerials", false);
        bot.Set("habits", false);

        Assert.Contains("SpaceField", bot.Disabled);
        Assert.Contains("BlockConstrain", bot.Disabled);
        Assert.Contains("CoordinatedAerial", bot.Disabled);
        Assert.Contains("OpponentHabits", bot.Disabled);

        // Run a short bout with all four ablated to guarantee zero null-reference exceptions.
        var sim = BotDuel.BuildArena("plain_close");
        var foe = BotDuel.Brawler(-1, 22);
        for (int f = 0; f < 180; f++)
            sim.Step(foe.Poll(sim, f), bot.Poll(sim, f));

        Assert.Null(bot.Board.Get<SpaceFieldData>());
        Assert.Null(bot.Board.Get<OpponentHabitsData>());

        // Re-enable all knobs cleanly and verify sensors resume populating the blackboard.
        bot.Set("spacefield", true);
        bot.Set("blockconstrain", true);
        bot.Set("aerials", true);
        bot.Set("habits", true);

        Assert.DoesNotContain("SpaceField", bot.Disabled);
        Assert.DoesNotContain("BlockConstrain", bot.Disabled);
        Assert.DoesNotContain("CoordinatedAerial", bot.Disabled);
        Assert.DoesNotContain("OpponentHabits", bot.Disabled);

        for (int f = 180; f < 200; f++)
            sim.Step(foe.Poll(sim, f), bot.Poll(sim, f));

        Assert.NotNull(bot.Board.Get<SpaceFieldData>());
        Assert.NotNull(bot.Board.Get<OpponentHabitsData>());
    }

    // 10. Tactician beats/pressures Brawler on plain_close and never self-KOs off the island void.
    [Fact]
    public void Tactician_BeatsBrawler_And_SurvivesIslandVoid()
    {
        // Part A: 900-frame bout on plain_close vs Brawler.
        var duel = BotDuel.Run("plain_close", BotDuel.Brawler, TacticianBot.Create, seed: 7, frames: 900);
        output.WriteLine($"plain_close vs Brawler (Tactician=P2): {duel}");
        Assert.True(duel.DamageToP1 > 1.0f, $"Tactician should deal solid damage to Brawler (dealt {duel.DamageToP1:F1})");
        Assert.True(duel.KillsByP1 == 0 || duel.DamageToP1 >= duel.DamageToP2,
            $"Tactician should stay competitive/ahead vs Brawler ({duel})");

        // Part B: 600-frame bout on island vs AFK opponent — Tactician must never walk off the void by itself.
        var islandSim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
        var bot = new TacticianBot(seed: 7, selfIndex: 0);
        var self = islandSim.SecondaryPlayers[0].Player;
        float startX = self.Body.Position.X;
        float prevDmg = 0f;
        int selfDeaths = 0;

        for (int f = 0; f < 600; f++)
        {
            var input = bot.Poll(islandSim, f);
            islandSim.Step(default, input);

            float d = self.Combat.DamageTaken;
            if (d < prevDmg) selfDeaths++;
            prevDmg = d;
            Assert.True(self.Body.Position.Y < islandSim.VoidY,
                $"Tactician fell into the island void on frame {f} at {self.Body.Position}");
        }

        float movedX = MathF.Abs(self.Body.Position.X - startX);
        output.WriteLine($"island survival: selfDeaths={selfDeaths} movedX={movedX:F1} finalPos={self.Body.Position} dealt={bot.TotalDealt:F1}");
        Assert.Equal(0, selfDeaths);
        Assert.True(self.IsAlive);
        Assert.True(movedX > 20f || bot.TotalDealt > 0.5f,
            $"Tactician should actively take stage control on island rather than freezing in place (movedX={movedX:F1})");
    }
}
