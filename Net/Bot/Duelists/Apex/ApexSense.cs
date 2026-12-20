using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Apex's perception and opponent tracking.
//
// Fairness contract (matches Plans/DUELIST_LEAGUE.md):
//   * Everything about the opponent's body, velocity, action, movement pose, facing,
//     grounded, grabbed and helpless state is recorded into a ring and read strictly
//     ReactionFrames (6) behind live sim state.
//   * Opponent HP is read live (it is on the HUD).
//   * Own state, terrain, spikes, crystals, rooted plants and aged projectiles
//     (Age >= ReactionFrames * FixedDt) are read live — all visible on screen.
public sealed class ApexSense
{
    public const int ReactionFrames = 6;
    private const int Ring = 64;

    private struct Sample
    {
        public Vector2 Pos;
        public string  Action;
        public string  Move;
        public int     Facing;
        public bool    Grounded;
        public bool    Helpless;
        public bool    Ungrabbable;
        public bool    Grabbed;
        public bool    Charging;
    }

    private readonly Sample[] _ring = new Sample[Ring];
    private int _seen;
    // Stock Apex bootstraps with the initial spawn. A strict reader waits for a full sample.
    internal bool WaitForHistory;
    internal bool Ready => !WaitForHistory || _seen > ReactionFrames;

    // ── Delayed opponent snapshot ──────────────────────────────────────────
    public Vector2 TargetPos;
    public Vector2 TargetVel;
    public Vector2 TargetVelSmooth;
    public string  Action = "NullAction";
    public string  Move   = "StandingState";
    public int     TargetFacing = 1;
    public bool    TargetGrounded = true;
    public bool    TargetHelpless;
    public bool    TargetUngrabbable;
    public bool    TargetGrabbed;

    public bool    TargetAttacking;
    public bool    TargetGuarding;
    public bool    TargetDashing;
    public bool    TargetRecovering;
    public bool    TargetRanged;
    public bool    TargetCharging;
    public int     ActionAge;
    public string  LastMelee = "";
    public int     SinceMelee = 999;

    // ── Adaptive opponent read (derived strictly from delayed samples) ─────
    public float   Aggression;      // swings per second while near
    public float   CampScore;       // 0..1: opponent holding ground / fortifying
    public float   GuardRate;       // 0..1: how often opponent guards when near
    public bool    OpponentUsesClods; // true once opponent is observed peeling or throwing a clod (delayed/aged)
    private int    _nearFrames, _swingsNear, _guardFrames, _campFrames, _midFrames;
    private bool   _prevAtk;

    // ── Fort state ─────────────────────────────────────────────────────────
    public float   HomeX;
    public bool    HomeSet;

    // ── Live visible projectiles (seen for >= ReactionFrames) ──────────────
    public Entity  IncomingProj;       // SpitProjectile or LobbedAreaProjectile
    public bool    IncomingProjIsSpit;
    public bool    IncomingClodCharged;
    public float   ProjEtaFrames = float.MaxValue;
    public Vector2 ProjOrigin;         // shield aim point (oncoming vector for direct hit, blast center for splash)
    public Point?  ClodInterceptCell;  // open cell >=54 px away on the incoming clod's trajectory for 1-block Foam intercept
    private readonly System.Collections.Generic.Dictionary<EntityId, int> _projFirstSeen = new();

    // ── Live visible opposing plants & hazards ─────────────────────────────
    public PlantEntity  OpposingSpitter;
    public bool         OpposingSpitterHasLos;
    public bool         EnemyHasSpikesAhead;
    public TntExplosive NearestTnt;
    public float        TntDist = float.MaxValue;
    public bool         TntDanger;

    public static bool IsMelee(string a)
        => a.Contains("Slash") || a.Contains("Swipe") || a == "StabAction" || a == "AirWhipKick"
        || a == "AirHammerAction" || a == "PulseAction" || a == "BurstAction"
        || a == "GrabAction";

    public static bool IsRanged(string a)
        => a == "BlockPaintAction" || a == "BlockPlaceAction" || a == "LobbedAreaAction" || a == "BlockGrabAction";

    public void Record(BotView v)
    {
        var t = v.Target;
        var c = t.Combat;
        int w = _seen % Ring;
        _ring[w] = new Sample
        {
            Pos      = t.Body.Position,
            Action   = t.CurrentActionName,
            Move     = t.CurrentStateName,
            Facing   = t.Facing,
            Grounded    = t.IsGrounded,
            Helpless    = c.HitstunActive || c.StunActive || c.GrabbedActive,
            Ungrabbable = c.Helpless || c.GrabbedActive,
            Grabbed     = c.GrabbedActive,
            Charging    = t.CurrentActionName == "RecoveryAction" && t.CurrentActionVars.Charging,
        };
        _seen++;
        if (!Ready) return;

        int now    = Idx(ReactionFrames);
        int before = Idx(ReactionFrames + 1);
        int far    = Idx(ReactionFrames + 6);
        var s      = _ring[now];

        TargetPos       = s.Pos;
        TargetVel       = _seen > ReactionFrames + 1 ? (s.Pos - _ring[before].Pos) / Simulation.FixedDt : Vector2.Zero;
        TargetVelSmooth = _seen > ReactionFrames + 6 ? (s.Pos - _ring[far].Pos) / (6f * Simulation.FixedDt) : Vector2.Zero;
        TargetFacing    = s.Facing;
        TargetGrounded    = s.Grounded;
        TargetHelpless    = s.Helpless;
        TargetUngrabbable = s.Ungrabbable;
        TargetGrabbed     = s.Grabbed;

        if (s.Action == Action) ActionAge++;
        else { Action = s.Action; ActionAge = 0; }
        Move = s.Move;

        // Populate BotView's stale fields so shared maneuvers obey the same delay.
        v.TargetPos      = TargetPos;
        v.TargetVel      = TargetVel;
        v.TargetAction   = Action;
        v.TargetGrounded = TargetGrounded;
        v.TargetHelpless = TargetHelpless;
        v.TargetGrabbed  = TargetGrabbed;

        TargetAttacking = IsMelee(Action);
        TargetGuarding  = Action == "GuardAction";
        TargetDashing   = Move == "DashState";
        TargetRanged    = IsRanged(Action);
        TargetCharging  = s.Charging;
        if (Action == "BlockGrabAction") OpponentUsesClods = true;

        if (TargetAttacking) { LastMelee = Action; SinceMelee = 0; }
        else SinceMelee++;
        TargetRecovering = Action == "RecoveryAction" && SinceMelee < 32 && !TargetHelpless;

        // Update opponent habit model strictly from delayed samples.
        float adx = MathF.Abs(v.Dx);
        if (adx < 100f)
        {
            _nearFrames++;
            if (TargetAttacking && !_prevAtk) _swingsNear++;
            if (TargetGuarding) _guardFrames++;
            Aggression = _nearFrames >= 60 ? _swingsNear / (_nearFrames / 60f) : 0.8f;
            GuardRate  = _nearFrames >= 60 ? (float)_guardFrames / _nearFrames : 0.05f;
        }
        if (adx >= 80f && adx <= 320f)
        {
            _midFrames++;
            float closing = -TargetVelSmooth.X * v.Toward;
            if (closing < 18f) _campFrames++;
            CampScore = _midFrames >= 45 ? (float)_campFrames / _midFrames : 0.5f;
        }
        _prevAtk = TargetAttacking;

        ScanWorld(v);
    }

    private void ScanWorld(BotView v)
    {
        // 1. Incoming opposing projectiles (SpitProjectile & LobbedAreaProjectile),
        //    seen for >= ReactionFrames (6f) so reaction timing stays strictly human-fair.
        IncomingProj        = null;
        IncomingProjIsSpit  = false;
        IncomingClodCharged = false;
        ProjEtaFrames       = float.MaxValue;
        ClodInterceptCell   = null;
        foreach (var e in v.Sim.Entities)
        {
            if (e.IsDead) continue;
            bool isSpit = e is SpitProjectile;
            LobbedAreaProjectile clod = e as LobbedAreaProjectile;
            bool clodFlying = false;
            if (clod != null && !clod.Detonated)
            {
                if (!clod.Tracking)
                    clodFlying = true;
                else if (clod.PointId != EntityId.None)
                {
                    // Mid-range thrown clods remain Tracking for up to 15f (200 px!) while
                    // chasing the released PullPointEntity. Once Driven is false, the thrower
                    // has visibly released the clod and it is flying toward us.
                    foreach (var pe in v.Sim.Entities)
                    {
                        if (pe.Id == clod.PointId && pe is PullPointEntity pt)
                        {
                            clodFlying = !pt.Driven;
                            break;
                        }
                    }
                }
            }
            if (!isSpit && !clodFlying) continue;
            if (e.Faction == v.Self.Faction || !SpikeContactSystem.Opposes(e.Team, v.Self.Team)) continue;
            if (!_projFirstSeen.TryGetValue(e.Id, out int first)) { _projFirstSeen[e.Id] = v.Frame; continue; }
            if (v.Frame - first < ReactionFrames) continue;
            if (clodFlying) OpponentUsesClods = true;

            if (isSpit)
            {
                var toMe = v.Me - e.Body.Position;
                var vel  = e.Body.Velocity;
                float spd = vel.Length();
                if (spd < 20f) continue;
                var dir = vel / spd;
                float along = Vector2.Dot(toMe, dir);
                if (along < -8f) continue;
                float perp = MathF.Abs(toMe.X * dir.Y - toMe.Y * dir.X);
                if (perp > PlayerCharacter.Radius + 10f) continue;
                float eta = MathF.Max(0f, along - PlayerCharacter.Radius) / (spd * Simulation.FixedDt);
                if (eta < ProjEtaFrames)
                {
                    ProjEtaFrames       = eta;
                    IncomingProj        = e;
                    IncomingProjIsSpit  = true;
                    IncomingClodCharged = false;
                    ProjOrigin          = e.Body.Position;
                    ClodInterceptCell   = null;
                }
            }
            else
            {
                // Ballistic prediction for flying LobbedAreaProjectile (gravity = 600 px/s^2).
                // OnSensorContact fires on frame k (pinning terrain hits to Velocity = 0 with
                // ContactPending = true) and Detonate publishes the hitbox on k + 1.
                var p   = e.Body.Position;
                var vel = e.Body.Velocity;
                const float dt = Simulation.FixedDt;
                float radMul = 1f + 0.35f * clod!.ChargedBlocks;
                // True outer splash reach: ring radius (48*radMul) + segment half-size (9*radMul)
                // + player hurtbox radius + small safety margin (~73 px for a plain clod).
                float blastR = 48f * radMul + 9f * radMul + PlayerCharacter.Radius + 4f;
                if (clod.ContactPending)
                {
                    if (Vector2.Distance(p, v.Me) <= blastR + 4f && 0.5f < ProjEtaFrames)
                    {
                        ProjEtaFrames       = 0.5f;
                        IncomingProj        = e;
                        IncomingProjIsSpit  = false;
                        IncomingClodCharged = clod.ChargedBlocks > 0;
                        ProjOrigin          = p;
                        ClodInterceptCell   = null;
                    }
                    continue;
                }
                if (vel.LengthSquared() < 400f) continue;
                Point? intercept = null;
                var mePos = v.Me;
                var meVel = v.MyVel;
                float clodGrav = Simulation.WorldGravityY * (clod.Tracking
                    ? MovementConfig.Current.GrabClodGravityScale
                    : clod.GravityScale);
                for (int k = 1; k <= 26; k++)
                {
                    // While still chasing the released PullPointEntity, GravityScale is 0 briefly.
                    if (!clod.Tracking || k >= 5)
                        vel.Y += clodGrav * dt;
                    p += vel * dt;
                    var myEst = mePos + new Vector2(meVel.X * dt * MathF.Min(k, 6), 0f);
                    float dist = Vector2.Distance(p, myEst);
                    bool hitFloor = v.Solid(p);
                    if (!hitFloor && k >= 2 && intercept == null && dist >= blastR + 4f && dist <= 84f)
                    {
                        var cell = BotView.Cell(p);
                        if (!v.Solid(cell.X, cell.Y) && BarrierPlanner.InReach(v.Me, cell))
                            intercept = cell;
                    }
                    bool directHit = dist <= 26f;
                    bool splashHit = hitFloor && dist <= blastR;
                    if (directHit || splashHit)
                    {
                        if (k < ProjEtaFrames)
                        {
                            ProjEtaFrames       = k;
                            IncomingProj        = e;
                            IncomingProjIsSpit  = false;
                            IncomingClodCharged = clod.ChargedBlocks > 0;
                            // Core hit knockback follows vel (so shield aims at -vel); splash
                            // knockback radiates from p (so shield aims directly at p).
                            ProjOrigin = directHit && vel.LengthSquared() > 900f
                                ? myEst - Vector2.Normalize(vel) * 60f
                                : p;
                            ClodInterceptCell = intercept;
                        }
                        break;
                    }
                    if (hitFloor) break;
                }
            }
        }

        // 2. Opposing Spitter with clear line of sight to us.
        OpposingSpitter       = null;
        OpposingSpitterHasLos = false;
        float bestSpitDist    = float.MaxValue;
        foreach (var p in v.OpposingPlants)
        {
            if (p.Seed != SeedKind.Spitter || p.Dormant) continue;
            float d = Vector2.Distance(p.Body.Position, v.Me);
            if (d < bestSpitDist)
            {
                bestSpitDist    = d;
                OpposingSpitter = p;
                if (p is SpitterPlant sp && d <= PlantTuning.SpitterRange + 16f)
                    OpposingSpitterHasLos = TileReach.IsPointReachable(v.Sim.Chunks, sp.Mouth, v.Me);
            }
        }

        // 3. Opposing spikes on the floor in front of us (within 5 tiles toward target).
        EnemyHasSpikesAhead = false;
        var me = BarrierPlanner.BodyBox(v, v.Me, 0f);
        if (me.groundRow >= 0)
        {
            int edge = v.Toward > 0 ? me.maxX : me.minX;
            for (int k = 1; k <= 5; k++)
            {
                int gx = edge + v.Toward * k;
                if (SpikeGuard.Hostile(v, gx, me.groundRow)) { EnemyHasSpikesAhead = true; break; }
            }
        }

        // 4. Live visible TNT explosives (aged >= ReactionFrames for human fairness).
        NearestTnt = null;
        TntDist    = float.MaxValue;
        TntDanger  = false;
        float minAge = ReactionFrames * Simulation.FixedDt;
        foreach (var e in v.Sim.Entities)
        {
            if (e is not TntExplosive tnt || tnt.IsDead || tnt.Detonated) continue;
            if (tnt.FuseElapsed < minAge) continue;
            float d = Vector2.Distance(v.Me, tnt.Body.Position);
            if (d < TntDist) { TntDist = d; NearestTnt = tnt; }
            float safeR = tnt.BlastRadius + PlayerCharacter.Radius + 18f;
            if (d <= safeR && tnt.FuseRemaining <= 1.65f) TntDanger = true;
        }
    }

    // True when `pos` lies inside any visible TNT explosive's imminent blast radius.
    public static bool IsImminentTntDanger(BotView v, Vector2 pos, float windowSeconds = 1.65f)
    {
        float minAge = ReactionFrames * Simulation.FixedDt;
        foreach (var e in v.Sim.Entities)
        {
            if (e is not TntExplosive tnt || tnt.IsDead || tnt.Detonated) continue;
            if (tnt.FuseElapsed < minAge || tnt.FuseRemaining > windowSeconds) continue;
            float safeR = tnt.BlastRadius + PlayerCharacter.Radius + 18f;
            if (Vector2.Distance(pos, tnt.Body.Position) <= safeR) return true;
        }
        return false;
    }

    // Extrapolated target position accounting for perception lag + optional extra frames.
    public Vector2 Predicted(BotView v, float extraFrames = 0f)
    {
        float dt = (ReactionFrames + extraFrames) * Simulation.FixedDt;
        var p = TargetPos + TargetVelSmooth * dt;
        // Clamp Y to floor if target was grounded.
        if (TargetGrounded) p.Y = TargetPos.Y;
        return p;
    }

    // Closing speed of opponent toward us (px/s, positive = approaching).
    public float Closing(BotView v) => -TargetVelSmooth.X * v.Toward;

    // Velocity-compensated horizontal gap (center-to-center px) accounting for the 6-frame
    // perception lag plus optional extra lookahead frames. Clamped closing speed avoids
    // launch/respawn velocity spikes distorting spacing decisions.
    public float PredictedGap(BotView v, float extraFrames = 0f)
    {
        float closing = Math.Clamp(Closing(v), -130f, 130f);
        return MathF.Max(0f, MathF.Abs(v.Dx) - closing * ((ReactionFrames + extraFrames) * Simulation.FixedDt));
    }

    // Horizontal threat reach (center-to-center px) for an opponent's visible move, dash, or
    // held charge, calibrated to real hitboxes (BaseArcRadius = 31.5 px, outer = 1.5x, +6 px body):
    //   GroundSlash1 ~53, GroundSlash2 ~56, CrouchSlash/DashSlash ~60, GroundSlash3 ~67,
    //   Stab ~76 (with lunge), Grab ~52 (with lunge), Dash burst ~40 + slash.
    public static float ThreatReach(string action, bool dashing, bool charging)
    {
        float r = action switch
        {
            "StabAction"      => 80f,
            "GroundSlash3"    => 72f,
            "PulseAction"     => 74f,
            "BurstAction"     => 72f,
            "CrouchSlash"     => 65f,
            "DashSlash"       => 66f,
            "AirWhipKick"     => 64f,
            "AirHammerAction" => 66f,
            "GroundSlash2"    => 60f,
            "AirSlash2"       => 62f,
            "GroundSlash1"    => 57f,
            "AirSlash1"       => 54f,
            "AirTurnSlash"    => 54f,
            "GrabAction"      => 56f,
            _                 => 0f,
        };
        if (dashing)  r = MathF.Max(r, 94f);
        if (charging) r = MathF.Max(r, 84f);
        return r;
    }

    // Set on the island version (ApexBot.CreateIsland): a drop into the void behind us
    // counts as a wall, so spacing and retreats stop backing up at the rim.
    public VoidGuard Void;
    // Is the bot planting at all (ApexBot.Plants)?
    public bool Planting = true;

    // ── Edge play (void stages; filled by ApexBot.UpdateEdge, inert defaults elsewhere) ──
    // Walkable px from us to the rim on each side, from us to the rim behind us (away from
    // the target), and from the target to the rim behind THEM. TargetOffStage: nothing
    // under the target but the void.
    public float RimLeft = float.PositiveInfinity, RimRight = float.PositiveInfinity;
    public float MyBack = float.PositiveInfinity, TargetBack = float.PositiveInfinity;
    public bool  TargetOffStage;
    public bool  OnVoidStage;        // edge play is live this frame
    public bool  CraterBehind = true;       // ablation: dig clods on the side away from the target on void stages
    public const float PinnedPx   = 9f * Chunk.TileSize;    // the target's back this close: launch them out
    public const float ThrowRimPx = 16f * Chunk.TileSize;   // a rim this near is a throw destination
    // Sub-knobs (ablation): which edge behaviours are on.
    public bool EdgeThrow = true, EdgePin = true, EdgeGuard = true;
    public bool  TargetPinned => EdgePin && (TargetOffStage || TargetBack < PinnedPx);
    // Side (-1/+1) of the nearer rim if one is within ThrowRimPx, else 0.
    public int   ThrowRimSide => !EdgeThrow || MathF.Min(RimLeft, RimRight) > ThrowRimPx ? 0 : RimLeft <= RimRight ? -1 : 1;

    // Ablation flag mirrored from ApexBot.Spacing so ApexRetreat's back-dash & corner-hop
    // toggle together with WalkDirection's dynamic footsies spacing.
    public bool SpacingEnabled = true;

    public bool WallBehind(BotView v)
        => v.Solid(v.Me + new Vector2(-v.Toward * (Chunk.TileSize * 2f), 0f))
        || (Void != null && !Void.FloorAt(v, v.Me.X - v.Toward * (Chunk.TileSize * 3f), v.Self.Body.Bounds.Bottom));

    // Whether we can start a normal attack right now (or within `early` buffer frames).
    public static bool CanAttack(BotView v, int early = 2)
    {
        var c = v.Self.Combat;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        var cond = v.Self.Abilities.Condition;
        if (cond.RecoveryActive && cond.RecoveryExpireFrame - v.SelfFrame > early) return false;
        string a = v.Self.CurrentActionName;
        return a is "NullAction" or "RecoveryAction" or "None";
    }

    private int Idx(int lag)
    {
        lag = Math.Min(Math.Min(lag, Ring - 1), _seen - 1);
        return (_seen - 1 - lag) % Ring;
    }
}
