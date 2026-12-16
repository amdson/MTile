using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Nested under BotManeuverLadder so FullyQualifiedName matches BOTH "BotManeuver"
// (automatically included in `scripts/test-group.py bot`) AND "BotDifficultyLadderTests".
public static class BotManeuverLadder
{
    public class BotDifficultyLadderTests(ITestOutputHelper output)
    {
        // Minimal synthetic IRemoteInputSource that deliberately does NOT implement
        // IAttackPacedBot — proves SkillCappedBot caps any bot purely at the input seam.
        private sealed class ScriptedBot(Func<Simulation, int, PlayerInput> poll) : IRemoteInputSource
        {
            public PlayerInput Poll(Simulation sim, int frame) => poll(sim, frame);
        }

        private static Simulation BuildIsland()
            => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));

        [Fact]
        public void Profiles_AreMonotonicFromNoviceToMaster()
        {
            Assert.Equal(4, BotDifficultyProfile.All.Count);
            Assert.Equal(4, BotDifficultyLadder.RosterChoices.Length);

            var novice  = BotDifficultyProfile.Novice;
            var fighter = BotDifficultyProfile.Fighter;
            var veteran = BotDifficultyProfile.Veteran;
            var master  = BotDifficultyProfile.Master;

            Assert.False(novice.IsUncapped);
            Assert.False(fighter.IsUncapped);
            Assert.False(veteran.IsUncapped);
            Assert.True(master.IsUncapped);

            // Reaction latency decreases cleanly toward Master.
            Assert.True(novice.ExtraReactionFrames > fighter.ExtraReactionFrames);
            Assert.True(fighter.ExtraReactionFrames > veteran.ExtraReactionFrames);
            Assert.True(veteran.ExtraReactionFrames > master.ExtraReactionFrames);
            Assert.Equal(0, master.ExtraReactionFrames);

            Assert.True(novice.DecisionHoldFrames > fighter.DecisionHoldFrames);
            Assert.True(fighter.DecisionHoldFrames > veteran.DecisionHoldFrames);
            Assert.True(veteran.DecisionHoldFrames > master.DecisionHoldFrames);

            // Attack pacing & move-spam limits relax cleanly toward Master.
            Assert.True(novice.AttackCooldownScale > fighter.AttackCooldownScale);
            Assert.True(fighter.AttackCooldownScale > veteran.AttackCooldownScale);
            Assert.True(veteran.AttackCooldownScale > master.AttackCooldownScale);
            Assert.Equal(1f, master.AttackCooldownScale);

            Assert.True(novice.MinAttackGapFrames > fighter.MinAttackGapFrames);
            Assert.True(fighter.MinAttackGapFrames > veteran.MinAttackGapFrames);
            Assert.True(veteran.MinAttackGapFrames > master.MinAttackGapFrames);

            Assert.True(novice.BurstRestFrames > fighter.BurstRestFrames);
            Assert.True(fighter.BurstRestFrames > veteran.BurstRestFrames);
            Assert.True(veteran.BurstRestFrames > master.BurstRestFrames);

            // Habits & defensive imperfection fade monotonically to zero at Master.
            Assert.True(novice.HabitLockChance > fighter.HabitLockChance);
            Assert.True(fighter.HabitLockChance > veteran.HabitLockChance);
            Assert.True(veteran.HabitLockChance > master.HabitLockChance);

            Assert.True(novice.DefenseDropChance > fighter.DefenseDropChance);
            Assert.True(fighter.DefenseDropChance > veteran.DefenseDropChance);
            Assert.True(veteran.DefenseDropChance > master.DefenseDropChance);

            // Aim precision & build rate sharpen toward Master.
            Assert.True(novice.AimLagAlpha < fighter.AimLagAlpha);
            Assert.True(fighter.AimLagAlpha < veteran.AimLagAlpha);
            Assert.True(veteran.AimLagAlpha < master.AimLagAlpha);
            Assert.Equal(1f, master.AimLagAlpha);

            Assert.True(novice.AimJitterPx > fighter.AimJitterPx);
            Assert.True(fighter.AimJitterPx > veteran.AimJitterPx);
            Assert.True(veteran.AimJitterPx > master.AimJitterPx);

            Assert.True(novice.BlockBuildRateScale < fighter.BlockBuildRateScale);
            Assert.True(fighter.BlockBuildRateScale < veteran.BlockBuildRateScale);
            Assert.True(veteran.BlockBuildRateScale < master.BlockBuildRateScale);

            // Roster keys and friendly aliases parse cleanly.
            foreach (var p in BotDifficultyProfile.All)
            {
                Assert.True(BotDifficultyLadder.TryParse(p.RosterName, out var parsed));
                Assert.Equal(p.Level, parsed);
                Assert.True(BotDifficultyLadder.TryCreateByRosterName(p.RosterName, out var bot, selfIndex: 0, seed: 7));
                var capped = Assert.IsType<SkillCappedBot>(bot);
                Assert.Equal(p.Level, capped.Profile.Level);
            }
            Assert.True(BotDifficultyLadder.TryParse("easy", out var easy) && easy == BotDifficulty.Novice);
            Assert.True(BotDifficultyLadder.TryParse("medium", out var med) && med == BotDifficulty.Fighter);
            Assert.True(BotDifficultyLadder.TryParse("hard", out var hard) && hard == BotDifficulty.Veteran);
            Assert.True(BotDifficultyLadder.TryParse("tier4", out var t4) && t4 == BotDifficulty.Master);
            Assert.False(BotDifficultyLadder.TryParse("UnknownBot", out _));
        }

        [Theory]
        [InlineData("plain_close")]
        [InlineData("island")]
        public void Master_IsBitIdenticalToUncappedChampion(string arena)
        {
            Simulation Build() => arena == "island" ? BuildIsland() : BotDuel.BuildArena(arena);

            var simA = Build();
            var simB = Build();
            var master   = BotDifficultyLadder.Create(BotDifficulty.Master, selfIndex: 0, seed: 42, voidAware: true);
            var champion = BotDifficultyLadder.DefaultVoidChampion(0, 42);
            var oppA     = BotDuel.Brawler(-1, 9);
            var oppB     = BotDuel.Brawler(-1, 9);

            for (int f = 0; f < 600; f++)
            {
                var ia = master.Poll(simA, f);
                var ib = champion.Poll(simB, f);
                Assert.Equal(ib, ia);
                simA.Step(oppA.Poll(simA, f), ia);
                simB.Step(oppB.Poll(simB, f), ib);
            }

            Assert.Equal(simB.SecondaryPlayers[0].Player.Body.Position, simA.SecondaryPlayers[0].Player.Body.Position);
            Assert.Equal(simB.Checksum(), simA.Checksum());
        }

        [Fact]
        public void Deterministic_AllFourTiers_BothSides()
        {
            foreach (var level in new[] { BotDifficulty.Novice, BotDifficulty.Fighter, BotDifficulty.Veteran, BotDifficulty.Master })
            {
                DuelBot bot = BotDifficultyLadder.Factory(level, voidAware: true);

                var r1 = BotDuel.Run("plain_close", bot, BotDuel.Brawler, seed: 13, frames: 600);
                var r2 = BotDuel.Run("plain_close", bot, BotDuel.Brawler, seed: 13, frames: 600);
                Assert.Equal(r1.ToString(), r2.ToString());

                var i1 = BotDuel.Run(BuildIsland(), "island", BotDuel.Brawler, bot, seed: 17, frames: 600);
                var i2 = BotDuel.Run(BuildIsland(), "island", BotDuel.Brawler, bot, seed: 17, frames: 600);
                Assert.Equal(i1.ToString(), i2.ToString());
                output.WriteLine($"{level}: plain=({r1}) island=({i1})");
            }
        }

        [Fact]
        public void Pluggable_WrapsMultipleBaseBotsIncludingNonPaced()
        {
            // 1. Wraps Apex, Pivot, and Brawler seamlessly via championOverride.
            var apexFighter   = BotDifficultyLadder.Create(BotDifficulty.Fighter, selfIndex: 0, seed: 5, championOverride: ApexBot.Create);
            var pivotFighter  = BotDifficultyLadder.Create(BotDifficulty.Fighter, selfIndex: 0, seed: 5, championOverride: PivotBot.Create);
            var brawlFighter  = BotDifficultyLadder.Create(BotDifficulty.Fighter, selfIndex: 0, seed: 5, championOverride: BotDuel.Brawler);

            Assert.IsType<ApexBot>(apexFighter.Inner);
            Assert.IsType<PivotBot>(pivotFighter.Inner);
            Assert.IsType<BrawlerBotInputSource>(brawlFighter.Inner);

            // External stage AttackCooldownScale composes multiplicatively without erasing profile scale.
            var innerApex = (ApexBot)apexFighter.Inner;
            Assert.Equal(BotDifficultyProfile.Fighter.AttackCooldownScale, innerApex.AttackCooldownScale, 3);
            apexFighter.AttackCooldownScale = 1.0f;   // what Game1 does on standard stages
            Assert.Equal(BotDifficultyProfile.Fighter.AttackCooldownScale, innerApex.AttackCooldownScale, 3);
            apexFighter.AttackCooldownScale = 1.5f;   // tutorial stage scaling
            Assert.Equal(BotDifficultyProfile.Fighter.AttackCooldownScale * 1.5f, innerApex.AttackCooldownScale, 3);

            // Run a short bout with wrapped PivotBot to prove zero crashes and real play.
            var pivotRes = BotDuel.Run("plain_close",
                BotDifficultyLadder.Factory(BotDifficulty.Veteran, championOverride: PivotBot.Create),
                BotDuel.Brawler, seed: 3, frames: 600);
            Assert.True(pivotRes.DamageToP1 + pivotRes.DamageToP2 > 0f, "Wrapped PivotBot should actively fight.");

            // 2. Non-IAttackPacedBot custom bot still gets move-spam & reaction caps.
            DuelBot spammer = (self, seed) => new ScriptedBot((sim, frame) => new PlayerInput
            {
                LeftClick          = frame % 4 == 0,
                Shift              = frame % 6 == 2,
                MouseWorldPosition = BotDuel.Opponent(sim, self).Body.Position,
            });

            var sim = BotDuel.BuildArena("plain_close");
            var cappedSpammer = BotDifficultyLadder.Create(BotDifficulty.Novice, selfIndex: 0, seed: 11, voidAware: false, championOverride: spammer);
            Assert.False(cappedSpammer.Inner is IAttackPacedBot);

            int lmbEdges = 0;
            bool prevLmb = false;
            for (int f = 0; f < 300; f++)
            {
                var inp = cappedSpammer.Poll(sim, f);
                if (inp.LeftClick && !prevLmb) lmbEdges++;
                prevLmb = inp.LeftClick;
                sim.Step(default, inp);
            }
            output.WriteLine($"Non-paced spammer under Novice cap: lmbEdges={lmbEdges}, accepted={cappedSpammer.AttacksAccepted}, suppressed={cappedSpammer.AttacksSuppressed}, guardsDropped={cappedSpammer.GuardsDropped}");
            Assert.True(cappedSpammer.AttacksSuppressed > 20, "Input-level cap must suppress move spam even on non-IAttackPacedBot bots.");
            Assert.True(lmbEdges <= 10, $"Expected Novice cap to restrict 75 raw presses to <=10 over 5s, got {lmbEdges}.");
        }

        [Fact]
        public void ReactionLatency_DelaysNonSurvivalInputsByConfiguredFrames()
        {
            foreach (var level in new[] { BotDifficulty.Master, BotDifficulty.Veteran, BotDifficulty.Fighter, BotDifficulty.Novice })
            {
                var profile = BotDifficultyProfile.For(level);
                const int triggerFrame = 30;
                // Synthetic bot reacts continuously once the opening appears at frame 30
                // (modeling how real brains keep requesting a guard/counter while a threat exists).
                DuelBot synthetic = (self, seed) => new ScriptedBot((sim, frame) =>
                {
                    var me = BotDuel.Self(sim, self).Body.Position;
                    return new PlayerInput
                    {
                        LeftClick          = frame >= triggerFrame,
                        MouseWorldPosition = me + new Vector2(80f, 0f),
                    };
                });

                // Disable habits/aim-jitter/defense-drop in isolation? No — use actual profile!
                // On a single isolated bare-LMB tap at frame 30 (well after warmup, no Shift),
                // LeftClick is always allowed (first attack, no burst rest, no active habit).
                var sim = BotDuel.BuildArena("plain_close");
                var bot = BotDifficultyLadder.Create(level, selfIndex: 0, seed: 5, voidAware: false, championOverride: synthetic);

                int observedFrame = -1;
                for (int f = 0; f < 90; f++)
                {
                    var inp = bot.Poll(sim, f);
                    if (inp.LeftClick && observedFrame < 0) observedFrame = f;
                    sim.Step(default, inp);
                }

                int expected = triggerFrame + profile.ExtraReactionFrames;
                output.WriteLine($"{level}: trigger={triggerFrame}, expected={expected}, observed={observedFrame}");
                Assert.Equal(expected, observedFrame);
            }
        }

        [Fact]
        public void MoveSpamLimiter_EnforcesMinGapBurstRestAndPreservesContinuousHolds()
        {
            var profile = new BotDifficultyProfile
            {
                Level               = BotDifficulty.Novice,
                Id                  = "test_spam",
                MinAttackGapFrames  = 20,
                MaxBurstAttacks     = 2,
                BurstWindowFrames   = 100,
                BurstRestFrames     = 45,
                AimLagAlpha         = 1f,
                BlockBuildRateScale = 1f,
            };

            // Inner bot issues 16-frame holds (like a Stab) separated by rapid 5-frame spam taps.
            DuelBot inner = (self, seed) => new ScriptedBot((sim, frame) =>
            {
                var me = BotDuel.Self(sim, self).Body.Position;
                bool holdStab = frame is (>= 10 and < 26) or (>= 40 and < 56) or (>= 120 and < 136);
                bool rapidTap = !holdStab && frame >= 28 && frame % 5 == 0;
                return new PlayerInput
                {
                    LeftClick          = holdStab || rapidTap,
                    MouseWorldPosition = me + new Vector2(60f, 0f),
                };
            });

            var sim = BotDuel.BuildArena("plain_close");
            var bot = BotDifficultyLadder.Create(profile, selfIndex: 0, seed: 1, voidAware: false, championOverride: inner);

            var pressStarts = new List<int>();
            int activeHoldLength = 0;
            var holdLengths = new List<int>();
            bool prev = false;
            for (int f = 0; f < 220; f++)
            {
                var inp = bot.Poll(sim, f);
                if (inp.LeftClick && !prev)
                {
                    pressStarts.Add(f);
                    activeHoldLength = 1;
                }
                else if (inp.LeftClick)
                {
                    activeHoldLength++;
                }
                else if (prev)
                {
                    holdLengths.Add(activeHoldLength);
                }
                prev = inp.LeftClick;
                sim.Step(default, inp);
            }

            output.WriteLine($"pressStarts=[{string.Join(",", pressStarts)}], holdLengths=[{string.Join(",", holdLengths)}], rests={bot.BurstRestsTriggered}, suppressed={bot.AttacksSuppressed}");
            Assert.True(pressStarts.Count >= 3, "Should accept multiple attacks across the window.");
            Assert.True(bot.BurstRestsTriggered >= 1, "Burst limiter should trigger a natural breathing pause.");
            Assert.True(bot.AttacksSuppressed > 10, "Rapid taps should be suppressed.");

            for (int i = 1; i < pressStarts.Count; i++)
                Assert.True(pressStarts[i] - pressStarts[i - 1] >= profile.MinAttackGapFrames,
                    $"Attack gap too short between frame {pressStarts[i - 1]} and {pressStarts[i]}.");

            // The 16-frame hold that began at frame 10 (or first accepted hold) must not be sliced mid-hold!
            Assert.Contains(holdLengths, len => len == 16);
        }

        [Fact]
        public void AimSoftening_SmoothsCursorAndAddsGentleDriftOnLowerTiers()
        {
            // Synthetic bot snaps cursor +100 px -> -100 px at frame 25.
            // Master tracks instantaneously; Novice trails smoothly with deterministic drift.
            DuelBot snapper = (self, seed) => new ScriptedBot((sim, frame) =>
            {
                var me = BotDuel.Self(sim, self).Body.Position;
                float xOff = frame < 25 ? 100f : -100f;
                return new PlayerInput { MouseWorldPosition = me + new Vector2(xOff, 0f) };
            });

            var simM = BotDuel.BuildArena("plain_close");
            var simN = BotDuel.BuildArena("plain_close");
            var master = BotDifficultyLadder.Create(BotDifficulty.Master, selfIndex: 0, seed: 9, voidAware: false, championOverride: snapper);
            var novice = BotDifficultyLadder.Create(BotDifficulty.Novice, selfIndex: 0, seed: 9, voidAware: false, championOverride: snapper);

            float masterErrSum = 0f, noviceErrSum = 0f;
            float maxSingleFrameJumpNovice = 0f;
            Vector2 prevNoviceRel = Vector2.Zero;
            for (int f = 0; f < 90; f++)
            {
                var im = master.Poll(simM, f);
                var ino = novice.Poll(simN, f);
                var meM = simM.SecondaryPlayers[0].Player.Body.Position;
                var meN = simN.SecondaryPlayers[0].Player.Body.Position;
                var targetRel = new Vector2(f < 25 ? 100f : -100f, 0f);

                var mRel = im.MouseWorldPosition - meM;
                var nRel = ino.MouseWorldPosition - meN;
                if (f >= 26)
                {
                    masterErrSum += Vector2.Distance(mRel, targetRel);
                    noviceErrSum += Vector2.Distance(nRel, targetRel);
                    if (f > 26)
                        maxSingleFrameJumpNovice = MathF.Max(maxSingleFrameJumpNovice, Vector2.Distance(nRel, prevNoviceRel));
                }
                prevNoviceRel = nRel;
                simM.Step(default, im);
                simN.Step(default, ino);
            }

            output.WriteLine($"Aim error sum (f=26..89): Master={masterErrSum:F1}px, Novice={noviceErrSum:F1}px, Novice max step={maxSingleFrameJumpNovice:F1}px");
            Assert.True(masterErrSum < 0.01f, "Master cursor aim must be exact.");
            Assert.True(noviceErrSum > 100f, "Novice cursor aim should show smooth lag & gentle drift.");
            Assert.True(maxSingleFrameJumpNovice < 80f, $"Novice aim should glide smoothly rather than snapping 200 px in 1 frame (got {maxSingleFrameJumpNovice:F1}).");
        }

        [Fact]
        public void BehavioralCaps_SeparateAttackRateGuardRateAndHabitsAcrossTiers()
        {
            var stats = new Dictionary<BotDifficulty, (int LmbEdges, int GuardFrames, int Habits, int GuardsDropped, int Suppressed)>();

            foreach (var level in new[] { BotDifficulty.Novice, BotDifficulty.Fighter, BotDifficulty.Veteran, BotDifficulty.Master })
            {
                var sim = BotDuel.BuildArena("plain_close");
                var bot = BotDifficultyLadder.Create(level, selfIndex: 0, seed: 21, voidAware: true);
                var opp = BotDuel.Brawler(-1, 22);

                int lmbEdges = 0, guardFrames = 0;
                bool prevLmb = false;
                for (int f = 0; f < 1800; f++)
                {
                    var ia = opp.Poll(sim, f);
                    var ib = bot.Poll(sim, f);
                    if (ib.LeftClick && !prevLmb) lmbEdges++;
                    if (ib.Shift && !ib.LeftClick && !ib.Space) guardFrames++;
                    prevLmb = ib.LeftClick;
                    sim.Step(ia, ib);
                }

                stats[level] = (lmbEdges, guardFrames, bot.HabitsTriggered, bot.GuardsDropped, bot.AttacksSuppressed);
                output.WriteLine($"{level,-8}: lmbEdges={lmbEdges,3}, guardFrames={guardFrames,4}, habits={bot.HabitsTriggered,2} ({bot.HabitFramesActive}f), guardsDropped={bot.GuardsDropped,2}, suppressed={bot.AttacksSuppressed,3}");
            }

            // Novice must attack noticeably less frequently than Master (move-spam cap working).
            Assert.True(stats[BotDifficulty.Novice].LmbEdges < stats[BotDifficulty.Master].LmbEdges,
                $"Expected Novice attacks ({stats[BotDifficulty.Novice].LmbEdges}) < Master ({stats[BotDifficulty.Master].LmbEdges}).");
            Assert.True(stats[BotDifficulty.Novice].LmbEdges > 0, "Novice must still actively attack.");

            // Lower tiers exhibit readable habits & dropped guards; Master has zero handicap.
            Assert.True(stats[BotDifficulty.Novice].Habits > 0, "Novice should trigger readable habits.");
            Assert.True(stats[BotDifficulty.Fighter].Habits > 0, "Fighter should trigger readable habits.");
            Assert.Equal(0, stats[BotDifficulty.Master].Habits);
            Assert.Equal(0, stats[BotDifficulty.Master].GuardsDropped);
            Assert.Equal(0, stats[BotDifficulty.Master].Suppressed);
        }

        [Fact]
        public void Novice_OnIsland_StaysOnStageFightsAndRecoversWithoutSuiciding()
        {
            // 1. Novice vs AFK on island: 0 self-void deaths AND actively engages & deals damage!
            {
                var sim = BuildIsland();
                var novice = BotDifficultyLadder.Create(BotDifficulty.Novice, selfIndex: 0, seed: 31, voidAware: true);
                int noviceVoidDeaths = 0;
                sim.OnPlayerKo += (idx, pos) => { if (idx == 1 && pos.Y > sim.VoidY) noviceVoidDeaths++; };
                var p1 = sim.Player;
                float dealtToAfk = 0f, prevAfkDmg = 0f;
                int afkDeaths = 0;

                for (int f = 0; f < 1800; f++)
                {
                    var ib = novice.Poll(sim, f);
                    sim.Step(default, ib);
                    float d = p1.Combat.DamageTaken;
                    if (d < prevAfkDmg) { afkDeaths++; prevAfkDmg = 0f; }
                    dealtToAfk += d - prevAfkDmg;
                    prevAfkDmg = d;
                }

                output.WriteLine($"Novice vs AFK on island: noviceVoidDeaths={noviceVoidDeaths}, afkDeaths={afkDeaths}, dealtToAfk={dealtToAfk:F2}, voidStops={novice.VoidGuardStops}");
                Assert.Equal(0, noviceVoidDeaths);
                Assert.True(dealtToAfk >= 0.8f || afkDeaths >= 1,
                    $"Novice should actively fight and damage an AFK opponent (dealt={dealtToAfk:F2}, KOs={afkDeaths}).");
            }

            // 1b. Novice vs AFK on fractured_island (with internal fissures): 0 self-void deaths!
            {
                var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("fractured_island"));
                var novice = BotDifficultyLadder.Create(BotDifficulty.Novice, selfIndex: 0, seed: 35, voidAware: true);
                int noviceVoidDeaths = 0;
                sim.OnPlayerKo += (idx, pos) => { if (idx == 1 && pos.Y > sim.VoidY) noviceVoidDeaths++; };
                for (int f = 0; f < 1200; f++)
                    sim.Step(default, novice.Poll(sim, f));
                output.WriteLine($"Novice vs AFK on fractured_island: noviceVoidDeaths={noviceVoidDeaths}, voidStops={novice.VoidGuardStops}, voidRecoveries={novice.VoidGuardRecoveries}");
                Assert.Equal(0, noviceVoidDeaths);
            }

            // 2. Novice wrapping a NON-void-aware bot (Brawler) on island still has 0 self-void deaths!
            {
                var sim = BuildIsland();
                var noviceBrawler = BotDifficultyLadder.Create(BotDifficulty.Novice, selfIndex: 0, seed: 33, voidAware: true, championOverride: BotDuel.Brawler);
                int voidDeaths = 0;
                sim.OnPlayerKo += (idx, pos) => { if (idx == 1 && pos.Y > sim.VoidY) voidDeaths++; };
                for (int f = 0; f < 1200; f++)
                    sim.Step(default, noviceBrawler.Poll(sim, f));
                Assert.Equal(0, voidDeaths);
            }

            // 3. Novice placed 3 tiles off the island rim recovers cleanly despite 20f reaction latency!
            foreach (int side in new[] { -1, 1 })
            {
                var sim = BuildIsland();
                for (int i = 0; i < 30; i++) sim.Step(default, default);
                var p2 = sim.SecondaryPlayers[0].Player;
                int gy = (int)MathF.Floor(p2.Body.Position.Y / Chunk.TileSize) + 2;
                int gx = (int)MathF.Floor(p2.Body.Position.X / Chunk.TileSize);
                while (sim.Chunks.GetCellState(gx + side, gy) == TileState.Solid) gx += side;
                p2.Body.Position = new Vector2((gx + side * 3) * Chunk.TileSize + Chunk.TileSize * 0.5f, p2.Body.Position.Y);
                p2.Body.Velocity = Vector2.Zero;

                var novice = BotDifficultyLadder.Create(BotDifficulty.Novice, selfIndex: 0, seed: 37, voidAware: true);
                int voidDeaths = 0;
                bool recoveredToGround = false;
                sim.OnPlayerKo += (idx, pos) => { if (idx == 1 && pos.Y > sim.VoidY) voidDeaths++; };
                for (int f = 0; f < 360; f++)
                {
                    sim.Step(default, novice.Poll(sim, f));
                    if (p2.IsGrounded && p2.Body.Position.Y < sim.VoidY) recoveredToGround = true;
                }

                Assert.Equal(0, voidDeaths);
                Assert.True(recoveredToGround, $"Novice should recover onto the island from side {side}.");
                Assert.True(novice.VoidGuardRecoveries > 0);
            }
        }

        [Fact]
        public void LadderStrength_HigherTiersBeatLowerTiers()
        {
            // Run balanced both-sides bouts across flat arena and island for adjacent rungs + extremes.
            // Uses 2 seeds x 2 sides x 2 arenas = 8 bouts per matchup (32 bouts total, 30s each),
            // executed in parallel across isolated Simulation instances so the whole test stays ~15s in Debug.
            static (float HighPts, int Games, int HighKills, int LowKills, int LowVoidDeaths, int HighVoidDeaths) Matchup(
                BotDifficulty high, BotDifficulty low, string[] arenas, int[] seeds, int frames)
            {
                DuelBot hiBot = BotDifficultyLadder.Factory(high, voidAware: true);
                DuelBot loBot = BotDifficultyLadder.Factory(low, voidAware: true);
                var jobs = new List<(string Arena, int Seed, bool HighIsP1)>();
                foreach (var arena in arenas)
                foreach (int seed in seeds)
                {
                    jobs.Add((arena, seed, true));
                    jobs.Add((arena, seed, false));
                }

                var outcomes = new ConcurrentBag<(float Pts, int HiKills, int LoKills, int HiVoid, int LoVoid)>();
                Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, j =>
                {
                    var sim = j.Arena == "island" ? BuildIsland() : BotDuel.BuildArena(j.Arena);
                    int[] ko = new int[2], vko = new int[2];
                    sim.OnPlayerKo += (idx, pos) =>
                    {
                        ko[idx]++;
                        if (pos.Y > sim.VoidY) vko[idx]++;
                    };
                    var a = (j.HighIsP1 ? hiBot : loBot)(-1, j.Seed * 2 + 1);
                    var b = (j.HighIsP1 ? loBot : hiBot)(0, j.Seed * 2 + 2);
                    var pa = sim.Player;
                    var pb = sim.SecondaryPlayers[0].Player;
                    float da = 0f, db = 0f, la = pa.Health, lb = pb.Health;
                    for (int f = 0; f < frames; f++)
                    {
                        var ia = a.Poll(sim, f);
                        var ib = b.Poll(sim, f);
                        sim.Step(ia, ib);
                        if (pa.Health < la) da += la - pa.Health;
                        la = pa.Health;
                        if (pb.Health < lb) db += lb - pb.Health;
                        lb = pb.Health;
                    }
                    // Winner: more KOs (including full-HP ring-outs); else >= 0.5 HP damage margin.
                    int p1Win = ko[1] != ko[0] ? (ko[1] > ko[0] ? 1 : -1)
                                : db - da >= 0.5f ? 1 : db - da <= -0.5f ? -1 : 0;
                    int highResult = j.HighIsP1 ? p1Win : -p1Win;
                    float pts = highResult > 0 ? 1f : highResult == 0 ? 0.5f : 0f;
                    outcomes.Add((
                        pts,
                        j.HighIsP1 ? ko[1] : ko[0],
                        j.HighIsP1 ? ko[0] : ko[1],
                        j.HighIsP1 ? vko[0] : vko[1],
                        j.HighIsP1 ? vko[1] : vko[0]));
                });

                float highPts = 0f;
                int hiKills = 0, loKills = 0, hiVoid = 0, loVoid = 0;
                foreach (var o in outcomes)
                {
                    highPts += o.Pts;
                    hiKills += o.HiKills;
                    loKills += o.LoKills;
                    hiVoid  += o.HiVoid;
                    loVoid  += o.LoVoid;
                }
                return (highPts, jobs.Count, hiKills, loKills, loVoid, hiVoid);
            }

            string[] arenas = { "plain_close", "island" };
            int[] seeds = { 1, 2 };
            const int frames = 1800;   // 30 s per bout

            var mVsN = Matchup(BotDifficulty.Master,  BotDifficulty.Novice,  arenas, seeds, frames);
            var mVsV = Matchup(BotDifficulty.Master,  BotDifficulty.Veteran, arenas, seeds, frames);
            var vVsF = Matchup(BotDifficulty.Veteran, BotDifficulty.Fighter, arenas, seeds, frames);
            var fVsN = Matchup(BotDifficulty.Fighter, BotDifficulty.Novice,  arenas, seeds, frames);

            output.WriteLine($"Master  vs Novice : {mVsN.HighPts,4:F1}/{mVsN.Games} ({100f * mVsN.HighPts / mVsN.Games:F0}%) K/D {mVsN.HighKills}/{mVsN.LowKills} voidD {mVsN.HighVoidDeaths}/{mVsN.LowVoidDeaths}");
            output.WriteLine($"Master  vs Veteran: {mVsV.HighPts,4:F1}/{mVsV.Games} ({100f * mVsV.HighPts / mVsV.Games:F0}%) K/D {mVsV.HighKills}/{mVsV.LowKills} voidD {mVsV.HighVoidDeaths}/{mVsV.LowVoidDeaths}");
            output.WriteLine($"Veteran vs Fighter: {vVsF.HighPts,4:F1}/{vVsF.Games} ({100f * vVsF.HighPts / vVsF.Games:F0}%) K/D {vVsF.HighKills}/{vVsF.LowKills} voidD {vVsF.HighVoidDeaths}/{vVsF.LowVoidDeaths}");
            output.WriteLine($"Fighter vs Novice : {fVsN.HighPts,4:F1}/{fVsN.Games} ({100f * fVsN.HighPts / fVsN.Games:F0}%) K/D {fVsN.HighKills}/{fVsN.LowKills} voidD {fVsN.HighVoidDeaths}/{fVsN.LowVoidDeaths}");

            Assert.True(mVsN.HighPts >= mVsN.Games * 0.80f, $"Master should dominate Novice ({mVsN.HighPts}/{mVsN.Games}).");
            Assert.True(mVsV.HighPts >  mVsV.Games * 0.50f, $"Master should beat Veteran ({mVsV.HighPts}/{mVsV.Games}).");
            Assert.True(vVsF.HighPts >  vVsF.Games * 0.50f, $"Veteran should beat Fighter ({vVsF.HighPts}/{vVsF.Games}).");
            Assert.True(fVsN.HighPts >  fVsN.Games * 0.50f, $"Fighter should beat Novice ({fVsN.HighPts}/{fVsN.Games}).");
        }
    }
}
