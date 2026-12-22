using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The per-frame cosmetic update pass: cursor ribbon, sprite↔body sync, procedural
// skeleton animators (primary + one per secondary player, grown lazily), the knife
// trail, particle stepping, the air→ground landing puff, and camera tracking. All of
// it reads sim state but never writes it. Holds the shared render systems by reference
// (Game1 also draws through them) and owns only the landing-puff edge state.
public sealed class CosmeticUpdateSystem
{
    private readonly CharacterAnimator        _animator;
    private readonly List<CharacterAnimator>  _secondaryAnimators;
    private readonly List<AnimationDocument>  _skeletonAnims;
    private readonly float                    _skeletonScale;
    private readonly Camera                   _camera;
    private readonly ParticleSystem           _particles;
    private readonly Trail                     _cursorTrail;
    private readonly AttackGlowSystem         _attackGlow;

    // Optional per-pass timing (Game1.DebugFrameTimings). The animation solver is the
    // single most expensive cosmetic sub-pass and the one most likely to dominate a WASM
    // frame, so it gets its own slot rather than hiding inside the cosmetic lump.
    public FrameProfiler Profiler;
    // Entity art (sheets etc.) — null leaves every entity on its procedural sprite.
    public EntityArtSystem Art;
    // Movement/attack particles (GameConfig.MotionParticles). Null → legacy landing puff.
    public MotionFxSystem MotionFx;
    // The absorb heal (Drawing/AbsorbRenderer.cs). Null → not drawn.
    public AbsorbRenderer Absorb;
    public int AnimSlot = -1;

    // Tracked frame-to-frame so the fallback landing puff fires once on physical
    // air→ground contact (never on spawn, pre-contact hover, or a missed landing).
    private bool  _landingSeen;
    private bool  _wasGroundedLastFrame;
    private float _localAirTime;
    private float _localPeakFallSpeed;
    private float _localPeakFallAge;

    // Render-only per-body submersion tracker for water/lava entry/exit splashes & swim bubbles.
    private readonly Dictionary<EntityId, float> _prevSubmersion = new();
    private readonly Dictionary<EntityId, bool>  _prevInLava     = new();
    private float _swimBubbleAccum;

    // Reused scratch for terrain no-penetration half-planes (TerrainSurfaces.Extract).
    // Safe to share across characters: each sample is built and consumed by its
    // animator's Update before the next extraction overwrites it.
    private readonly SolverSurface[] _terrainScratch = new SolverSurface[SolveProblem.MaxSurfaces];

    // Step-planner prediction adapters (Drawing/LatticePathSampler.cs) — one per
    // animator so each delegate is allocated once and rebound per frame.
    private readonly LatticePathSampler       _pathSampler       = new();
    private readonly List<LatticePathSampler> _secondarySamplers = new();

    public CosmeticUpdateSystem(CharacterAnimator animator, List<CharacterAnimator> secondaryAnimators,
                                List<AnimationDocument> skeletonAnims, float skeletonScale,
                                Camera camera, ParticleSystem particles, Trail cursorTrail,
                                AttackGlowSystem attackGlow)
    {
        _animator           = animator;
        _secondaryAnimators = secondaryAnimators;
        _skeletonAnims      = skeletonAnims;
        _skeletonScale      = skeletonScale;
        _camera             = camera;
        _particles          = particles;
        _cursorTrail        = cursorTrail;
        _attackGlow         = attackGlow;
    }

    // Cosmetic-only systems; they read sim state but never write it. Call once per frame
    // after the sim has stepped. `localPlayer` is the camera/landing-puff target (the
    // joiner controls P2), `mouseWorldPos`/`screenCenter` come from the input pass.
    // `dt` is RENDER time (drives screen-space feel: cursor ribbon, particles, camera);
    // `simDt` is the SIM time advanced this frame (stepsRun × FixedDt; 0 when the sim
    // didn't step, e.g. 9 of 10 frames under TimeScale 0.1) — the animators tick on it
    // so animation and physics share one timeline. Feeding the animator render-dt while
    // the body moves in sim steps made the cadence solver see stop-jump-stop body motion:
    // phase stalls + MaxPhaseStep catch-up snaps under slow-mo (manual_183352 trace).
    public void Update(Simulation sim, GameConfig config, float dt, float simDt,
                       Vector2 mouseWorldPos, Vector2 screenCenter, PlayerCharacter localPlayer)
    {
        // Cursor ribbon in world-space from the residue of the cursor's recent motion.
        if (config.MouseTrail)
        {
            _cursorTrail.Tick(dt);
            _cursorTrail.Push(mouseWorldPos);
        }
        else _cursorTrail.Clear();

        // Sync sprites to their physics bodies + advance animations.
        var player = sim.Player;
        if (player.Sprite != null)
        {
            player.Sprite.Position = player.Body.Position;
            player.Sprite.Update(dt);
        }

        // Procedural skeleton: pull a read-only sample of the player and advance the
        // animator in LOCKSTEP WITH THE SIM — only on frames the sim stepped, by the sim
        // time it advanced. One-way — the sim is unaware this happens. The rig is drawn
        // only under DebugDrawSkeleton, but the pose runs always so render effects (the
        // knife-anchored slash glow) can read animated bone positions.
        while (_secondaryAnimators.Count < sim.SecondaryPlayers.Count)
            _secondaryAnimators.Add(new CharacterAnimator(
                SkeletonExamples.Load(_animator.Skeleton.Name), _skeletonScale, _skeletonAnims));
        if (config.RunAnimationSolver && simDt > 0f)
        {
            long tAnim = Profiler != null && AnimSlot >= 0 ? Profiler.Begin() : 0;
            // Terrain no-penetration: extract nearby exposed tile faces around LAST frame's
            // pose (must run before this animator's Update) and ride them into the sample.
            int tc = TerrainSurfaces.Extract(sim.Chunks, _animator, player.Body.Position,
                                             _animator.DisplayFacing, _skeletonScale, _terrainScratch,
                                             out bool near);
            _pathSampler.Bind(player);
            _animator.Update(CharacterAnimSample.From(player, simDt, _terrainScratch, tc, near,
                                                      sim.Chunks, _pathSampler.PredictAt));
            // Secondary players (training dummy, P2) get their own animators so
            // each rig tracks its own body, facing, and action timing.
            while (_secondarySamplers.Count < sim.SecondaryPlayers.Count)
                _secondarySamplers.Add(new LatticePathSampler());
            for (int i = 0; i < sim.SecondaryPlayers.Count; i++)
            {
                var sp = sim.SecondaryPlayers[i].Player;
                tc = TerrainSurfaces.Extract(sim.Chunks, _secondaryAnimators[i], sp.Body.Position,
                                             _secondaryAnimators[i].DisplayFacing, _skeletonScale, _terrainScratch, out near);
                _secondarySamplers[i].Bind(sp);
                _secondaryAnimators[i].Update(
                    CharacterAnimSample.From(sp, simDt, _terrainScratch, tc, near,
                                             sim.Chunks, _secondarySamplers[i].PredictAt));
            }
            if (Profiler != null && AnimSlot >= 0) Profiler.End(AnimSlot, tAnim);
        }
        _attackGlow.Update(player, dt);
        foreach (var (p, _) in sim.SecondaryPlayers)
        {
            if (p.Sprite == null) continue;
            p.Sprite.Position = p.Body.Position;
            p.Sprite.Update(dt);
        }
        foreach (var e in sim.Entities)
        {
            // First: may give a catalogued kind its art (even one drawn sprite-less) and
            // feeds the art this frame's VisualState.
            Art?.Sync(e);
            if (e.Sprite == null) continue;
            e.SyncSprite();
            e.Sprite.Update(dt);
            // A flying clod sheds crumbs in proportion to its speed. Re-derived from
            // state every rendered frame, so a rollback needs nothing (the landing
            // splash is the edge-triggered half — see PresentationKind.MassLand).
            if (e is LobbedAreaProjectile ball && !ball.IsDead)
            {
                float speed = ball.Body.Velocity.Length();
                if (speed > 80f)
                {
                    int n = (int)System.MathF.Min(3f, speed / 180f);
                    Effects.DirtTrail(_particles, ball.Body.Position, ball.Body.Velocity, ball.DrawRadius,
                                      TilePalette.BaseColor(ball.TileType), n);
                }
            }
        }

        if (simDt > 0f) Absorb?.Update(sim, simDt, _animator, _secondaryAnimators, _skeletonScale, _particles);

        // Movement/attack particles for every player (jump dust, air-jump ring, landing,
        // speed lines, dash, blade sparks …). Ticks on SIM time so a paused or slowed sim
        // doesn't keep spraying level-triggered effects at render rate. Off → the legacy
        // local-player landing puff only.
        if (MotionFx != null && config.MotionParticles)
        {
            if (simDt > 0f) MotionFx.Update(sim, simDt);
            _landingSeen = false;
        }
        else if (simDt > 0f)
        {
            // Physical air→ground contact: small dust puff at the local player's feet
            // (gated on real contact so missed landings never show an early puff).
            bool grounded = MotionFxSystem.HasPhysicalGroundContact(localPlayer, sim.Chunks, simDt);
            if (!_landingSeen)
            {
                _landingSeen = true;
                _wasGroundedLastFrame = grounded;
                _localAirTime = 0f;
                _localPeakFallSpeed = 0f;
                _localPeakFallAge = 0f;
            }
            else if (!grounded)
            {
                _localAirTime += simDt;
                float vy = localPlayer.Body.Velocity.Y;
                bool launching = localPlayer.CurrentState is JumpingState or RunningJumpState
                                 or DoubleJumpingState or WallJumpingState or LedgeJumpState
                                 or ZTrunkJumpState or WaterJumpState;
                if (launching)
                {
                    _localPeakFallSpeed = 0f;
                    _localPeakFallAge = 0f;
                }
                else if (vy >= _localPeakFallSpeed)
                {
                    _localPeakFallSpeed = vy;
                    _localPeakFallAge = 0f;
                }
                else
                {
                    _localPeakFallAge += simDt;
                    if (_localPeakFallAge > AnimHistory.PeakVyWindow)
                    {
                        _localPeakFallSpeed = MathF.Max(0f, vy);
                        _localPeakFallAge = 0f;
                    }
                }
                _wasGroundedLastFrame = false;
            }
            else
            {
                if (!_wasGroundedLastFrame
                    && (_localAirTime >= AnimHistory.BlipSeconds || _localPeakFallSpeed >= 60f))
                {
                    var feet = new Vector2(localPlayer.Body.Position.X,
                                           localPlayer.Body.Position.Y - PlayerCharacter.Radius + PlayerCharacter.StandingHeight);
                    int count = _localPeakFallSpeed >= LandingDriver.HardLandSpeed ? 6 : 3;
                    Effects.Puff(_particles, feet, new Color(180, 160, 120), count);
                }
                _wasGroundedLastFrame = true;
                _localAirTime = 0f;
                _localPeakFallSpeed = 0f;
                _localPeakFallAge = 0f;
            }
        }

        if (simDt > 0f)
        {
            EmitWaterSplashes(sim, simDt);
            EmitPineconeSpores(sim, simDt);
        }

        _particles.Update(dt);

        _camera.TrackTarget(CameraTarget?.Invoke() ?? localPlayer.Body.Position, screenCenter, dt);
    }

    // Render-only water entry/exit splashes and swim bubbles for players. Reads live
    // sim state without modifying it, so rollback stays unaffected.
    private void EmitWaterSplashes(Simulation sim, float simDt)
    {
        _swimBubbleAccum += simDt;
        bool emitBubble = _swimBubbleAccum >= 0.14f;
        if (emitBubble) _swimBubbleAccum -= 0.14f;

        EmitPlayerWaterFx(sim.Player, sim.Chunks, emitBubble);
        foreach (var (p, _) in sim.SecondaryPlayers)
            EmitPlayerWaterFx(p, sim.Chunks, emitBubble);
    }

    private void EmitPlayerWaterFx(PlayerCharacter p, ChunkMap chunks, bool emitBubble)
    {
        if (p == null) return;
        var sample = FluidForces.Sample(p.Body, chunks);
        float prev = _prevSubmersion.TryGetValue(p.Id, out float s) ? s : 0f;
        bool prevLava = _prevInLava.TryGetValue(p.Id, out bool l) && l;
        _prevSubmersion[p.Id] = sample.Submersion;
        _prevInLava[p.Id]     = sample.InLava;

        float speed = p.Body.Velocity.Length();
        if (prev < 0.18f && sample.Submersion >= 0.18f && speed > 28f)
        {
            float surfaceY = float.IsFinite(sample.SurfaceY) ? sample.SurfaceY : p.Body.Position.Y;
            Effects.WaterSplash(_particles, new Vector2(p.Body.Position.X, surfaceY), speed,
                                entering: true, lava: sample.InLava);
        }
        else if (prev >= 0.25f && sample.Submersion < 0.10f && p.Body.Velocity.Y < -35f)
        {
            Effects.WaterSplash(_particles, new Vector2(p.Body.Position.X, p.Body.Bounds.Bottom),
                                MathF.Abs(p.Body.Velocity.Y), entering: false, lava: sample.InLava || prevLava);
        }
        else if (emitBubble && sample.Submersion >= 0.35f && speed > 12f)
        {
            Effects.SwimBubble(_particles, p.Body.Position, p.Body.Velocity, lava: sample.InLava);
        }
    }

    // Render-only drifting spore particles emitted from live pinecone explosives and
    // from players currently conjuring/charging one in TntSummonAction. Reads live sim
    // state without mutating it, so rollback stays unaffected.
    private void EmitPineconeSpores(Simulation sim, float simDt)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not TntExplosive tnt || tnt.IsDead || tnt.Detonated) continue;
            float u           = tnt.FuseFraction;
            float radius      = BombRenderer.LiveRadius(tnt);
            float intensity   = MathHelper.Clamp(0.20f + 0.78f * u + 0.14f * tnt.Charge, 0f, 1f);
            Effects.PineconeSporeStream(_particles, tnt.Body.Position, radius, intensity, tnt.Body.Velocity, simDt);
        }

        EmitHeldPineconeSpores(sim.Player, simDt);
        var secondaries = sim.SecondaryPlayers;
        for (int i = 0; i < secondaries.Count; i++)
            EmitHeldPineconeSpores(secondaries[i].Player, simDt);
    }

    private void EmitHeldPineconeSpores(PlayerCharacter p, float simDt)
    {
        if (p == null || p.CurrentAction is not TntSummonAction) return;
        var vars = p.CurrentActionVars;
        if (vars.TntSpawned) return;

        var   handPos     = TntSummonAction.HeldExplosivePos(p.Body, in vars);
        float startupFrac = MathHelper.Clamp(vars.TimeInState / MathF.Max(TntSummonAction.StartupSeconds, 1e-4f), 0f, 1f);
        float charge      = MathHelper.Clamp(vars.ChargeTime, 0f, 1f);
        float sizeScale   = startupFrac < 1f
            ? MathHelper.Lerp(0.45f, 0.90f, startupFrac)
            : MathHelper.Lerp(0.90f, 1.15f, charge);
        float radius      = TntExplosive.HalfSize * sizeScale;
        float intensity   = MathHelper.Clamp(0.15f + 0.45f * charge, 0f, 1f);
        Effects.PineconeSporeStream(_particles, handPos, radius, intensity, p.Body.Velocity, simDt);
    }

    // Optional camera subject. Null (the default) follows the local player; the fight
    // viewer points it at the fighters instead, since the player is parked off-screen.
    public Func<Vector2> CameraTarget { get; set; }
}
