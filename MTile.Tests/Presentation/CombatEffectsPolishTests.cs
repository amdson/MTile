using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests.Presentation;

// Pass 9 (§5A Clean swings, §5B Readable impacts, and §7F ShakeScale/ReducedFlashes hooks).
// Class name includes "Combat" so `scripts/test-group.py combat` picks it up automatically.
public class CombatEffectsPolishTests
{
    private const float Dt = Simulation.FixedDt;
    private static readonly EntityId EntityA = new(101);

    private static string StatesDir(string rig)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string path = Path.Combine(dir.FullName, "SkeletonStates", rig);
            if (Directory.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException($"SkeletonStates/{rig} not found from {AppContext.BaseDirectory}");
    }

    private static (Simulation sim, PlayerCharacter p1, PlayerCharacter p2) FlatArena(float gapPx = 36f)
    {
        var chunks = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        float floorTop = 4f * Chunk.TileSize;
        float y = floorTop - 2f * PlayerCharacter.Radius;
        float midX = 20f * Chunk.TileSize;
        var sim = new Simulation(chunks, new Vector2(midX - gapPx * 0.5f, y));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(midX + gapPx * 0.5f, y));
        p2.Faction = Faction.Player2;

        for (int f = 0; f < 15; f++)
            sim.Step(new PlayerInput { MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { MouseWorldPosition = sim.Player.Body.Position });
        sim.Player.Body.Velocity = Vector2.Zero;
        p2.Body.Velocity = Vector2.Zero;
        return (sim, sim.Player, p2);
    }

    // ── §5B.2–3: HitFlash dedup, rendered-time decay during hitstop, SpriteSkin FlashGain ─

    [Fact]
    public void HitFlash_DecouplesPeakDurationFromLongHitstop_AndPreservesDedupAndConsecutiveHits()
    {
        var tracker = new HitFlashTracker { Seconds = 0.10f, Peak = 0.9f };

        // Start a heavy 15-frame (0.25s) hitstop hit with stamp 100.
        tracker.Stamp(EntityA, 100, holdActive: true, holdSeconds: 0.25f, refreshHold: true);
        Assert.Equal(0.9f, tracker.Intensity(EntityA), 3);

        // Frame 1 (~16.7 ms): still inside the 17-33 ms peak hold window.
        tracker.Tick(Dt);
        tracker.Stamp(EntityA, 100, holdActive: true, holdSeconds: 0.233f, refreshHold: true);
        Assert.Equal(0.9f, tracker.Intensity(EntityA), 3);

        // Frame 2 (~33.3 ms): past PeakHoldSeconds (28 ms) while hitstop is STILL active.
        // Flash must step down cleanly so scarf, ears, and dark contours stay readable!
        tracker.Tick(Dt);
        tracker.Stamp(EntityA, 100, holdActive: true, holdSeconds: 0.216f, refreshHold: true);
        float afterPeak = tracker.Intensity(EntityA);
        Assert.True(afterPeak > 0f && afterPeak < 0.35f,
            $"Expected flash to step down below 0.35 after ~33 ms during hitstop, got {afterPeak:F3}");

        // Continue re-stamping the same stamp through the remaining hitstop frames:
        // must decay to 0 and NEVER restart.
        for (int f = 3; f <= 14; f++)
        {
            tracker.Tick(Dt);
            tracker.Stamp(EntityA, 100, holdActive: true, holdSeconds: (15 - f) * Dt, refreshHold: true);
        }
        Assert.Equal(0f, tracker.Intensity(EntityA), 4);

        // Re-stamping after thaw still stays dark.
        tracker.Tick(Dt);
        tracker.Stamp(EntityA, 100, holdActive: false, holdSeconds: 0f, refreshHold: true);
        Assert.Equal(0f, tracker.Intensity(EntityA), 4);

        // A consecutive REAL hit (stamp advances 100 -> 120) immediately registers a fresh full peak!
        tracker.Stamp(EntityA, 120, holdActive: true, holdSeconds: 0.20f, refreshHold: true);
        Assert.Equal(0.9f, tracker.Intensity(EntityA), 3);
    }

    [Fact]
    public void SpriteSkin_FlashGainIsLowered_AndReducedFlashesCapsAdditiveDiffuse()
    {
        Assert.InRange(SpriteSkin.FlashGain, 0.8f, 1.0f);
        Assert.Equal(0.9f, SpriteSkin.FlashGain, 3);

        float normal = SpriteSkin.ComputeFlashDiffuse(0.9f, reducedFlashes: false);
        float reduced = SpriteSkin.ComputeFlashDiffuse(0.9f, reducedFlashes: true);
        Assert.Equal(0.81f, normal, 3);
        Assert.True(reduced > 0f && reduced <= SpriteSkin.ReducedFlashMaxDiffuse + 1e-4f,
            $"Expected reduced diffuse to be capped cleanly, got {reduced:F3}");
        Assert.True(reduced < normal * 0.6f,
            $"Reduced diffuse ({reduced:F3}) should be clearly gentler than normal ({normal:F3})");
        Assert.Equal(0f, SpriteSkin.ComputeFlashDiffuse(0f, reducedFlashes: false));
        Assert.Equal(0f, SpriteSkin.ComputeFlashDiffuse(0f, reducedFlashes: true));
    }

    [Fact]
    public void HitFlashSystem_ReducedFlashes_ScalesAndCapsIntensity_DuringLiveSimHit()
    {
        var (sim, p1, p2) = FlatArena(30f);
        var normalFlash  = new HitFlashSystem { ReducedFlashes = false };
        var reducedFlash = new HitFlashSystem { ReducedFlashes = true };

        // Deliver a heavy hit to P2 so both trackers see the same fresh hit + hitstop.
        var heavyHit = new Hitbox(p2.Body.Bounds, sim.HitIds.Next(), 1.0f,
                                  new Vector2(360f, -40f), Faction.Player1, p1.Id,
                                  bodyDamage: 1.0f);
        p2.OnHit(in heavyHit, default);

        normalFlash.Collect(sim, Dt);
        reducedFlash.Collect(sim, Dt);

        float n0 = normalFlash.Intensity(p2);
        float r0 = reducedFlash.Intensity(p2);
        Assert.True(n0 > 0.7f, $"Expected full hit flash on impact, got {n0:F3}");
        Assert.True(r0 > 0f && r0 <= HitFlashSystem.ReducedFlashPeakCap + 1e-4f,
            $"ReducedFlashes should cap intensity <= {HitFlashSystem.ReducedFlashPeakCap}, got {r0:F3}");
        Assert.True(r0 < n0 * 0.6f, $"Reduced ({r0:F3}) should be substantially dimmer than normal ({n0:F3})");

        // Even while P2 remains frozen in 12f hitstop, rendered-time decay drops intensity
        // within ~50-67 ms so the costume stays clear during the freeze.
        for (int i = 0; i < 4; i++)
        {
            normalFlash.Collect(sim, Dt);
            reducedFlash.Collect(sim, Dt);
        }
        Assert.True(normalFlash.Intensity(p2) < n0 * 0.25f,
            $"Expected normal flash to decay well below peak during freeze, got {normalFlash.Intensity(p2):F3}");
    }

    // ── §5A.2–3: BladeSparks arc suppression, fallback preservation, tip reset ───

    [Fact]
    public void MotionFx_BladeSparks_SuppressedWhenArcRenders_PreservedForFallbackOrSparksStyle()
    {
        Assert.False(MotionFxSystem.ShouldEmitBladeSparks(hasRenderedSwingArc: true,  VfxRenderStyle.Clipsheet));
        Assert.False(MotionFxSystem.ShouldEmitBladeSparks(hasRenderedSwingArc: true,  VfxRenderStyle.Sprites));
        Assert.True (MotionFxSystem.ShouldEmitBladeSparks(hasRenderedSwingArc: false, VfxRenderStyle.Clipsheet));
        Assert.True (MotionFxSystem.ShouldEmitBladeSparks(hasRenderedSwingArc: false, VfxRenderStyle.Sprites));
        Assert.True (MotionFxSystem.ShouldEmitBladeSparks(hasRenderedSwingArc: true,  VfxRenderStyle.Sparks));
        Assert.True (MotionFxSystem.ShouldEmitBladeSparks(hasRenderedSwingArc: false, VfxRenderStyle.Sparks));
    }

    [Fact]
    public void MotionFx_LiveSwing_SuppressesBladeSparksWhenArcReplacesSlash_AndKeepsShortFallbackInSparksStyle()
    {
        var savedStyle = VfxVariants.Style;
        try
        {
            var clips = AnimationStore.LoadAll(StatesDir("biped_rabbit"));
            var skel  = SkeletonExamples.Load("biped_rabbit");

            int RunSlashCountLineSparks(VfxRenderStyle style, bool hasRenderedArc, out float maxLineLife)
            {
                VfxVariants.Style = style;
                var (sim, p1, p2) = FlatArena(96f); // whiff slash (far from p2)
                var anim = new CharacterAnimator(skel, Game1.SkeletonScale, clips);
                var particles = new ParticleSystem(512);
                var motionFx = new MotionFxSystem(particles, anim, new List<CharacterAnimator>(), Game1.SkeletonScale)
                {
                    HasRenderedSwingArc = (_, _) => hasRenderedArc,
                };

                int totalLines = 0;
                maxLineLife = 0f;
                for (int f = 0; f < 22; f++)
                {
                    var inp = new PlayerInput
                    {
                        LeftClick = f == 2,
                        MouseWorldPosition = p1.Body.Position + new Vector2(80f, 0f),
                    };
                    sim.Step(inp, default);
                    anim.Update(CharacterAnimSample.From(p1, Dt, default, 0, false, sim.Chunks));
                    int before = particles.Count;
                    motionFx.Update(sim, Dt);
                    var active = particles.Active;
                    for (int i = before; i < active.Length; i++)
                    {
                        if (active[i].Kind == ParticleKind.Line)
                        {
                            totalLines++;
                            if (active[i].MaxLife > maxLineLife) maxLineLife = active[i].MaxLife;
                        }
                    }
                }
                return totalLines;
            }

            // 1. Clipsheet style with rendered crescent arc -> 0 independent BladeSparks lines!
            int clipsheetWithArc = RunSlashCountLineSparks(VfxRenderStyle.Clipsheet, hasRenderedArc: true, out _);
            Assert.Equal(0, clipsheetWithArc);

            // 2. Clipsheet style with missing asset -> readable BladeSparks fallback fires with short life!
            int clipsheetMissing = RunSlashCountLineSparks(VfxRenderStyle.Clipsheet, hasRenderedArc: false, out float missingMaxLife);
            Assert.True(clipsheetMissing > 0, "Missing swing asset should fall back to BladeSparks.");
            Assert.InRange(missingMaxLife, 0.045f, 0.095f);

            // 3. Sparks VFX style -> BladeSparks fallback fires even when arc predicate is true!
            int sparksStyle = RunSlashCountLineSparks(VfxRenderStyle.Sparks, hasRenderedArc: true, out float sparksMaxLife);
            Assert.True(sparksStyle > 0, "Sparks VFX style should preserve BladeSparks fallback.");
            Assert.InRange(sparksMaxLife, 0.045f, 0.095f);
        }
        finally
        {
            VfxVariants.Style = savedStyle;
        }
    }

    [Fact]
    public void MotionFx_TipContinuity_ResetsOnStopActionChangeFacingFlipRewindAndJump()
    {
        var p0 = new Vector2(100f, 50f);
        var p1 = new Vector2(112f, 44f);

        // Normal continuous swing frame
        Assert.True(MotionFxSystem.IsTipSegmentContinuous(
            wasActive: true, nameof(GroundSlash1), +1, 0.05f, p0,
            nameof(GroundSlash1), +1, 0.0667f, p1));

        // Emission stopped on previous frame
        Assert.False(MotionFxSystem.IsTipSegmentContinuous(
            wasActive: false, nameof(GroundSlash1), +1, 0.05f, p0,
            nameof(GroundSlash1), +1, 0.0667f, p1));

        // Action changed (GroundSlash1 -> GroundSlash2)
        Assert.False(MotionFxSystem.IsTipSegmentContinuous(
            wasActive: true, nameof(GroundSlash1), +1, 0.18f, p0,
            nameof(GroundSlash2), +1, 0.0167f, p1));

        // Facing flipped (+1 -> -1): must never draw a connecting line across the body!
        Assert.False(MotionFxSystem.IsTipSegmentContinuous(
            wasActive: true, nameof(GroundSlash1), +1, 0.05f, new Vector2(125f, 50f),
            nameof(GroundSlash1), -1, 0.0667f, new Vector2(75f, 50f)));

        // Action clock rewound (new instance of same action)
        Assert.False(MotionFxSystem.IsTipSegmentContinuous(
            wasActive: true, nameof(GroundSlash1), +1, 0.15f, p0,
            nameof(GroundSlash1), +1, 0.0167f, p1));

        // Discontinuous jump (teleport / respawn)
        Assert.False(MotionFxSystem.IsTipSegmentContinuous(
            wasActive: true, nameof(GroundSlash1), +1, 0.05f, p0,
            nameof(GroundSlash1), +1, 0.0667f, p0 + new Vector2(120f, 0f)));
    }

    [Fact]
    public void MotionFx_LiveFacingFlipBetweenSwings_NeverSpawnsConnectingSparksAcrossBody()
    {
        var savedStyle = VfxVariants.Style;
        try
        {
            VfxVariants.Style = VfxRenderStyle.Sparks;
            var clips = AnimationStore.LoadAll(StatesDir("biped_rabbit"));
            var skel  = SkeletonExamples.Load("biped_rabbit");
            var (sim, p1, _) = FlatArena(160f);
            var anim = new CharacterAnimator(skel, Game1.SkeletonScale, clips);
            var particles = new ParticleSystem(512);
            var motionFx = new MotionFxSystem(particles, anim, new List<CharacterAnimator>(), Game1.SkeletonScale);

            // Swing right (+X) first so TipPrev is established on the right side of the body.
            for (int f = 0; f < 8; f++)
            {
                sim.Step(new PlayerInput { LeftClick = f == 1, MouseWorldPosition = p1.Body.Position + new Vector2(80f, 0f) }, default);
                anim.Update(CharacterAnimSample.From(p1, Dt, default, 0, false, sim.Chunks));
                motionFx.Update(sim, Dt);
            }

            // Flip facing left (-X) and click to chain into the opposite direction; on the
            // frame facing changes, zero connecting sparks may spawn spanning the body.
            particles.Clear();
            int prevFacing = anim.DisplayFacing;
            for (int f = 0; f < 20; f++)
            {
                sim.Step(new PlayerInput { Left = true, LeftClick = f == 5 || f == 12, MouseWorldPosition = p1.Body.Position + new Vector2(-80f, 0f) }, default);
                anim.Update(CharacterAnimSample.From(p1, Dt, default, 0, false, sim.Chunks));
                int before = particles.Count;
                motionFx.Update(sim, Dt);
                if (anim.DisplayFacing != prevFacing)
                {
                    // On the exact facing-flip frame, the tip trail resets and must emit 0 BladeSparks!
                    int flipLines = 0;
                    var active = particles.Active;
                    for (int i = before; i < active.Length; i++)
                        if (active[i].Kind == ParticleKind.Line) flipLines++;
                    Assert.Equal(0, flipLines);
                }
                prevFacing = anim.DisplayFacing;
            }
        }
        finally
        {
            VfxVariants.Style = savedStyle;
        }
    }

    // ── §5A.4: Forward-step ankle debris reduction (GroundBrace.cs untouched!) ─

    [Fact]
    public void MotionFx_SuppressesAnkleGravelOnOrdinaryForwardAttackSteps_KeepsRealShoveBack()
    {
        var (sim, p1, p2) = FlatArena(140f); // wide gap so P2 is untouched and only P1's forward steps run
        var particles = new ParticleSystem(512);
        var motionFx  = new MotionFxSystem(particles, null, new List<CharacterAnimator>(), Game1.SkeletonScale);

        // Run a standstill S1 -> S2 -> S3 combo (forward micro-steps at 85..105 px/s) without
        // taking any hit/shove: no ankle gravel squares should spray off ordinary forward swings.
        int attackerGravelSquares = 0;
        for (int f = 0; f < 55; f++)
        {
            bool click = f % 6 == 0 && f < 40;
            sim.Step(new PlayerInput { LeftClick = click, MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { MouseWorldPosition = p1.Body.Position });
            int before = particles.Count;
            motionFx.Update(sim, Dt);
            var active = particles.Active;
            for (int i = before; i < active.Length; i++)
            {
                if (active[i].Kind == ParticleKind.Square)
                    attackerGravelSquares++;
            }
        }
        Assert.Equal(0, attackerGravelSquares);

        // Direct check: ordinary forward step speeds (e.g. 105 px/s GroundSlash3) without
        // external shove suppress brace gravel, while genuine high-speed sliding (>=135 px/s)
        // and external combat shove-backs still emit gravel.
        p1.Body.Velocity = new Vector2(105f, 0f);
        Assert.False(MotionFxSystem.ShouldEmitBraceGravel(p1, +1f, out bool shoveDuringStep));
        Assert.False(shoveDuringStep);

        p1.Body.Velocity = new Vector2(160f, 0f);
        Assert.True(MotionFxSystem.ShouldEmitBraceGravel(p1, +1f, out bool shoveDuringFastSlide));
        Assert.False(shoveDuringFastSlide);

        // Now deliver a genuine external shove-back to P1 while P1 holds forward:
        // GroundBrace.TrySample AND MotionFxSystem must still emit gravel!
        p1.Body.Velocity = new Vector2(-180f, 0f);
        p1.Combat.OnHitRegistered(p1.Frame, impulse: 180f, dt: Dt);
        p1.Combat.LastHitDir = new Vector2(-1f, 0f);
        sim.Step(new PlayerInput { Right = true, MouseWorldPosition = p2.Body.Position }, default);

        Assert.True(GroundBrace.TrySample(p1, out _, out float slideDir));
        Assert.True(MotionFxSystem.ShouldEmitBraceGravel(p1, slideDir, out bool externalShove));
        Assert.True(externalShove);
    }

    // ── §5B.1 & §5B.4: Contact offset, sprite scale, contact chips, body+terrain overlap ─

    [Fact]
    public void HitFeel_OffsetsContactToIncomingSide_ScalesHeavyAndSweetCompactly_AndEmitsShortChips()
    {
        var bodyPos = new Vector2(200f, 100f);
        var knockDir = Vector2.UnitX; // attacker was to the left, pushing victim +X
        var contact = HitFeelSystem.ImpactContactPoint(bodyPos, knockDir);
        float offsetRadii = (bodyPos.X - contact.X) / PlayerCharacter.Radius;
        Assert.InRange(offsetRadii, 0.8f, 1.0f);
        Assert.Equal(bodyPos.Y, contact.Y, 4);

        // Heavy and sweet sprite scales moved down cleanly from 1.00+0.20t / 1.15+0.15t
        float finisher = HitFeelSystem.ImpactSpriteScale(0.6f, CombatState.FinisherHitstopSeconds, wasSweet: false);
        float heavy    = HitFeelSystem.ImpactSpriteScale(0.8f, CombatState.HeavyHitstopSeconds,    wasSweet: false);
        float sweet    = HitFeelSystem.ImpactSpriteScale(1.0f, CombatState.SweetSpotHitstopSeconds, wasSweet: true);
        Assert.InRange(heavy, 0.50f, 0.75f);
        Assert.InRange(sweet, 0.62f, 0.82f);
        Assert.True(finisher < heavy && heavy < sweet,
            $"Expected monotonic impact sprite scaling (finisher={finisher:F2} < heavy={heavy:F2} < sweet={sweet:F2})");

        // ContactChips: 2–4 tapered lines lasting 50–90 ms
        var ps = new ParticleSystem(64);
        Effects.ContactChips(ps, contact, knockDir, Color.White, Color.Transparent, count: 3);
        Assert.Equal(3, ps.Count);
        foreach (var p in ps.Active)
        {
            Assert.Equal(ParticleKind.Line, p.Kind);
            Assert.InRange(p.MaxLife, 0.050f, 0.090f);
            Assert.True(Vector2.Dot(p.Velocity, knockDir) > 0f);
        }
    }

    [Fact]
    public void PresentTileBreaks_AttenuatesOnlyNearbyOverlappingTerrainFlashAndPlume_LeavesDistantBreaksCrisp()
    {
        var nearPos    = new Vector2(100f, 100f);
        var bodyHitPos = new Vector2(114f, 100f); // within BodyOverlapRadius (56 px)
        var farPos     = new Vector2(420f, 100f); // far away (> 300 px)

        var events = new List<PresentationEvent>
        {
            new(10, new PresentationId(PresentationKind.TileBreak, 6, 6), nearPos, (int)TileType.Dirt, Vector2.UnitX, 1.05f),
            new(10, new PresentationId(PresentationKind.TileBreak, 26, 6), farPos, (int)TileType.Dirt, Vector2.UnitX, 1.05f),
        };

        // Baseline: no body hit -> both clusters emit full flash + dust plume.
        var psBaseline = new ParticleSystem(512);
        Effects.PresentTileBreaks(psBaseline, events, bodyHits: null);

        // Coinciding body hit near nearPos ONLY -> nearPos flash/plume attenuated, farPos unchanged!
        var psOverlap = new ParticleSystem(512);
        Effects.PresentTileBreaks(psOverlap, events, bodyHits: new[] { bodyHitPos });

        static (int squares, int additiveFlashGlows, int dustClouds, int rings) Bucket(ParticleSystem ps, Vector2 center)
        {
            int sq = 0, flashes = 0, dust = 0, rings = 0;
            foreach (var p in ps.Active)
            {
                if (Vector2.Distance(p.Position, center) > 64f) continue;
                if (p.Kind == ParticleKind.Square) sq++;
                else if (p.Kind == ParticleKind.Ring) rings++;
                else if (p.Kind == ParticleKind.Glow)
                {
                    if (p.StartColor.A == 0) flashes++;
                    else dust++;
                }
            }
            return (sq, flashes, dust, rings);
        }

        var nearBase = Bucket(psBaseline, nearPos);
        var nearOvl  = Bucket(psOverlap,  nearPos);
        var farBase  = Bucket(psBaseline, farPos);
        var farOvl   = Bucket(psOverlap,  farPos);

        // Near cluster: keeps material-colored broken squares, removes competing core flash,
        // and clearly reduces dust plume + rings.
        Assert.Equal(nearBase.squares, nearOvl.squares);
        Assert.True(nearBase.additiveFlashGlows >= 2, "Baseline big-hit break should emit core flash");
        Assert.Equal(0, nearOvl.additiveFlashGlows);
        Assert.True(nearOvl.dustClouds < nearBase.dustClouds,
            $"Overlapping terrain dust ({nearOvl.dustClouds}) should be reduced below baseline ({nearBase.dustClouds})");
        Assert.True(nearOvl.rings <= 1);

        // Distant cluster: completely untouched (retains full core flash, rings, and dust plume!).
        Assert.Equal(farBase.squares, farOvl.squares);
        Assert.Equal(farBase.additiveFlashGlows, farOvl.additiveFlashGlows);
        Assert.Equal(farBase.dustClouds, farOvl.dustClouds);
        Assert.Equal(farBase.rings, farOvl.rings);
    }

    // ── §7F Settings Hooks: ShakeScale & ReducedFlashes ────────────────────────

    [Fact]
    public void HitFeel_ShakeScale_ScalesCameraShakeAndZoomPunchSmoothlyToZero()
    {
        static (float shakeMag, float zoomPunch) TriggerSweetHit(float shakeScale)
        {
            var (sim, p1, p2) = FlatArena(30f);
            var cam = new Camera();
            var ps  = new ParticleSystem(512);
            var hf  = new HitFeelSystem(ps, cam) { ShakeScale = shakeScale };

            var sweetHit = new Hitbox(p2.Body.Bounds, sim.HitIds.Next(), 1.5f,
                                      new Vector2(480f, -60f), Faction.Player1, p1.Id,
                                      bodyDamage: 1.5f, sweetSpot: true);
            p2.OnHit(in sweetHit, default);

            // Peek pending body hits first (as Game1.PresentThisFrame does) — must NOT consume hit!
            hf.CollectPendingBodyHits(sim);
            Assert.Single(hf.FrameBodyHits);
            Assert.True(hf.HasBodyHitNear(p2.Body.Position));

            hf.Collect(sim, Dt);
            return (cam.ShakeOffset.Length(), cam.ZoomPunchAmount);
        }

        var full = TriggerSweetHit(1.0f);
        var half = TriggerSweetHit(0.5f);
        var zero = TriggerSweetHit(0.0f);

        Assert.True(full.shakeMag > 2.0f, $"Full shake should kick camera, got {full.shakeMag:F3}");
        Assert.True(full.zoomPunch > 0.04f, $"Full sweet hit should zoom-punch camera, got {full.zoomPunch:F4}");

        Assert.InRange(half.shakeMag, full.shakeMag * 0.35f, full.shakeMag * 0.65f);
        Assert.Equal(full.zoomPunch * 0.5f, half.zoomPunch, 4);

        Assert.Equal(0f, zero.shakeMag, 5);
        Assert.Equal(0f, zero.zoomPunch, 5);

        // Also verify ShakeCamera / ZoomPunchCamera helpers (used by KO & ChargedBlast in Game1)
        var camDirect = new Camera();
        var hfZero = new HitFeelSystem(new ParticleSystem(32), camDirect) { ShakeScale = 0f };
        hfZero.ShakeCamera(0.95f, Vector2.UnitX);
        hfZero.ZoomPunchCamera(0.06f);
        Assert.Equal(Vector2.Zero, camDirect.ShakeOffset);
        Assert.Equal(0f, camDirect.ZoomPunchAmount);
    }

    [Fact]
    public void HitFeel_ReducedFlashes_DimsAndShrinksAdditiveImpactFlashes()
    {
        static (float maxFlashSize, int maxFlashRgb) RunHeavyHitFlashes(bool reducedFlashes)
        {
            var (sim, p1, p2) = FlatArena(30f);
            var cam = new Camera();
            var ps  = new ParticleSystem(512);
            var hf  = new HitFeelSystem(ps, cam) { ReducedFlashes = reducedFlashes };

            var heavyHit = new Hitbox(p2.Body.Bounds, sim.HitIds.Next(), 1.0f,
                                      new Vector2(360f, -40f), Faction.Player1, p1.Id,
                                      bodyDamage: 1.0f);
            p2.OnHit(in heavyHit, default);
            hf.Collect(sim, Dt);

            float maxSize = 0f;
            int maxRgb = 0;
            foreach (var p in ps.Active)
            {
                // Inspect the additive Flash particles (StartSize > 8; excludes small 2.5-4.5px embers).
                if (p.Kind == ParticleKind.Glow && p.StartColor.A == 0 && p.StartSize > 8f)
                {
                    if (p.StartSize > maxSize) maxSize = p.StartSize;
                    int rgb = Math.Max(p.StartColor.R, Math.Max(p.StartColor.G, p.StartColor.B));
                    if (rgb > maxRgb) maxRgb = rgb;
                }
            }
            return (maxSize, maxRgb);
        }

        var normal  = RunHeavyHitFlashes(reducedFlashes: false);
        var reduced = RunHeavyHitFlashes(reducedFlashes: true);

        Assert.True(normal.maxFlashSize > 25f && normal.maxFlashRgb >= 250);
        Assert.True(reduced.maxFlashSize < normal.maxFlashSize * 0.75f,
            $"Reduced flash size ({reduced.maxFlashSize:F1}) should be smaller than normal ({normal.maxFlashSize:F1})");
        Assert.True(reduced.maxFlashRgb < normal.maxFlashRgb * 0.6f,
            $"Reduced flash brightness ({reduced.maxFlashRgb}) should be dimmer than normal ({normal.maxFlashRgb})");
    }
}
