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
        public bool    Grabbed;
    }

    private readonly Sample[] _ring = new Sample[Ring];
    private int _seen;

    // ── Delayed opponent snapshot ──────────────────────────────────────────
    public Vector2 TargetPos;
    public Vector2 TargetVel;
    public Vector2 TargetVelSmooth;
    public string  Action = "NullAction";
    public string  Move   = "StandingState";
    public int     TargetFacing = 1;
    public bool    TargetGrounded = true;
    public bool    TargetHelpless;
    public bool    TargetGrabbed;

    public bool    TargetAttacking;
    public bool    TargetGuarding;
    public bool    TargetDashing;
    public bool    TargetRecovering;
    public bool    TargetRanged;
    public int     ActionAge;
    public string  LastMelee = "";
    public int     SinceMelee = 999;

    // ── Adaptive opponent read (derived strictly from delayed samples) ─────
    public float   Aggression;      // swings per second while near
    public float   CampScore;       // 0..1: opponent holding ground / fortifying
    public float   GuardRate;       // 0..1: how often opponent guards when near
    private int    _nearFrames, _swingsNear, _guardFrames, _campFrames, _midFrames;
    private bool   _prevAtk;

    // ── Fort state ─────────────────────────────────────────────────────────
    public float   HomeX;
    public bool    HomeSet;

    // ── Live visible projectiles (seen for >= ReactionFrames) ──────────────
    public Entity  IncomingProj;       // SpitProjectile or LobbedAreaProjectile
    public bool    IncomingProjIsSpit;
    public float   ProjEtaFrames = float.MaxValue;
    public Vector2 ProjOrigin;
    private readonly System.Collections.Generic.Dictionary<EntityId, int> _projFirstSeen = new();

    // ── Live visible opposing plants & hazards ─────────────────────────────
    public PlantEntity OpposingSpitter;
    public bool        OpposingSpitterHasLos;
    public bool        EnemyHasSpikesAhead;

    public static bool IsMelee(string a)
        => a.Contains("Slash") || a == "StabAction" || a == "AirWhipKick"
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
            Grounded = t.IsGrounded,
            Helpless = c.HitstunActive || c.StunActive || c.GrabbedActive,
            Grabbed  = c.GrabbedActive,
        };
        _seen++;

        int now    = Idx(ReactionFrames);
        int before = Idx(ReactionFrames + 1);
        int far    = Idx(ReactionFrames + 6);
        var s      = _ring[now];

        TargetPos       = s.Pos;
        TargetVel       = _seen > ReactionFrames + 1 ? (s.Pos - _ring[before].Pos) / Simulation.FixedDt : Vector2.Zero;
        TargetVelSmooth = _seen > ReactionFrames + 6 ? (s.Pos - _ring[far].Pos) / (6f * Simulation.FixedDt) : Vector2.Zero;
        TargetFacing    = s.Facing;
        TargetGrounded  = s.Grounded;
        TargetHelpless  = s.Helpless;
        TargetGrabbed   = s.Grabbed;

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
        IncomingProj       = null;
        IncomingProjIsSpit = false;
        ProjEtaFrames      = float.MaxValue;
        foreach (var e in v.Sim.Entities)
        {
            if (e.IsDead) continue;
            bool isSpit = e is SpitProjectile;
            bool isClod = e is LobbedAreaProjectile lp && !lp.Detonated && !lp.Tracking;
            if (!isSpit && !isClod) continue;
            if (e.Faction == v.Self.Faction || !SpikeContactSystem.Opposes(e.Team, v.Self.Team)) continue;
            if (!_projFirstSeen.TryGetValue(e.Id, out int first)) { _projFirstSeen[e.Id] = v.Frame; continue; }
            if (v.Frame - first < ReactionFrames) continue;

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
                    ProjEtaFrames      = eta;
                    IncomingProj       = e;
                    IncomingProjIsSpit = true;
                    ProjOrigin         = e.Body.Position;
                }
            }
            else
            {
                // Ballistic prediction for flying LobbedAreaProjectile (gravity = 600 px/s^2).
                var p = e.Body.Position;
                var vel = e.Body.Velocity;
                if (vel.LengthSquared() < 400f) continue;
                const float dt = Simulation.FixedDt;
                for (int k = 1; k <= 14; k++)
                {
                    vel.Y += 600f * dt;
                    p += vel * dt;
                    float dist = Vector2.Distance(p, v.Me);
                    bool hitFloor = v.Solid(p);
                    if (dist <= 32f || (hitFloor && dist <= 52f))
                    {
                        if (k < ProjEtaFrames)
                        {
                            ProjEtaFrames      = k;
                            IncomingProj       = e;
                            IncomingProjIsSpit = false;
                            ProjOrigin         = p;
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

    public bool WallBehind(BotView v)
        => v.Solid(v.Me + new Vector2(-v.Toward * (Chunk.TileSize * 2f), 0f));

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
