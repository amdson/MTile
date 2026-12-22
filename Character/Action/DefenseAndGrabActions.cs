using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// ---------- Guard — hold Shift to parry incoming hits ---------------------------

// Defensive posture. Held while Shift is down on the ground (movement is allowed at
// half walk speed, with facing locked to the entry direction so the player can walk
// backwards while shielding forwards). Calls Combat.BeginGuard so PlayerCharacter.OnHit's
// guard path can run; applies a slowdown to walk/air speeds; draws a small shield
// indicator aimed at the cursor within the front hemisphere — the block cone is centred
// on that aim (CombatState.GuardDir).
//
// Guard is a TIMED parry, not a shield (CombatState.ResolveGuard): the stance only
// absorbs a hit outright in the brief window right after it comes up, and leaks
// progressively more the longer Shift is held, saturating at three quarters of the
// percent and half the knockback. Anything that leaks through also BREAKS the guard,
// which is why entry is refused while Combat.GuardBroken — the recovery countdown
// after a break, which additionally requires the button to be released, so holding
// Shift through a break can't farm fresh perfect windows. A shorter cooldown
// (Combat.GuardOnCooldown) follows every ordinary deactivation for the mirror-image
// reason: without it, mashing Shift would hand out a fresh window per press.
//
// A clean block spends the stance too — but it is the one deactivation that refunds
// the cooldown (Combat.GuardBlockRefund), so guard can come straight back up for the
// next hit. Blocking a flurry is a sequence of reads, not one button held down.
//
// A weak in-cone hit absorbed inside the perfect window sets Combat.GuardCharged,
// arming GuardRetaliateAction (LMB-press while charged → fast forward slash).
// Ground-only (2026-10-20, the user's call — reverses roadmap §9's "allow guard in
// air"): the air belongs to the dash. Guard uses DashState.Airborne, where any jump
// state counts as air, so a jump drops the stance on its first frame and a guard
// held into Shift+Space hands straight over to the dash.
public class GuardAction : ActionState
{
    // Guard's early-entry window: it may fire with up to this much recovery OR hit
    // disadvantage (hitstun/stun) left, through the unified EnvironmentContext.RecoveryIndex()
    // law (max of own recovery countdown and hit disadvantage).
    // 5f (was 0.2 s / 12f until 2026-11-06). Sized against the ground string: S2 lands
    // with 6f of S1's hitstun left as the entry check counts it (a raise on S2's own
    // landing frame still parries), S3 with ~1f of S2's - so a window under 6 makes
    // S1 -> S2 true against guard while S2 -> S3 stays guardable.
    private const float MaxEntrySeconds = 5f / 60f;

    // Passive step-off grace: walking or backpedalling down a 1-2 tile step briefly
    // leaves the ground probe (~10-19f at FallGravityScale); tolerate FallingState for
    // this long before dropping guard. Jumps, dashes, and wall/ledge states still drop
    // immediately so Shift+Space hands straight over to the dash.
    private const float AirborneDropGraceSeconds = 0.35f;

    public override int ActivePriority  => 35;   // beats slash candidates (30)
    public override int PassivePriority => 40;
    public override bool LocksFacing => true;   // walk backwards while shielding forwards

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Input.Shift)        return false;
        if (ctx.Input.RightClick)    return false;            // Shift+RMB is the build gesture
        if (DashState.Airborne(ctx, ctx.CurrentMovement)) return false;           // ground-only
        if (ctx.Combat?.BlocksAttack == true) return false;
        if (ctx.Combat?.GuardBroken  == true) return false;   // still recovering from a break
        // ...and a brief lockout after ANY deactivation, so guard can't be mashed into
        // continuous perfect-window coverage.
        if (ctx.Combat?.GuardOnCooldown(ctx.CurrentFrame) == true) return false;
        // Strict from-set: neutral or recovery/hitstun within MaxEntrySeconds — never over a
        // live action (reaching one is the eviction lookahead's call, not a priority race).
        if (ctx.RecoveryIndex() is not int idx || idx > SimFrames.FromSeconds(MaxEntrySeconds, ctx.Dt))
            return false;
        return true;
    }

    // Guard yields to Shift+RMB in both directions. Without this, Guard's Passive 40
    // buries BlockReadyAction (Passive 10) — which is capped low on purpose so an attack
    // can always cancel a charge — and the eruption gesture could never start. Building
    // isn't a guard stance, so declining is the honest reading rather than a workaround.
    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (!ctx.Input.Shift) return false;
        if (ctx.Input.RightClick) return false;
        // Ground-only: jumps, dashes, and wall/ledge/tumble states drop the stance at once.
        // Passive step-offs (Standing/Crouched transients across a lip + FallingState) get
        // AirborneDropGraceSeconds so descending a step doesn't break guard, while walking
        // off a real cliff still drops it.
        if (DashState.Airborne(ctx, ctx.CurrentMovement))
        {
            if (ctx.CurrentMovement is not (StandingState or CrouchedState or FallingState))
                return false;
            if (vars.GuardAirTime >= AirborneDropGraceSeconds) return false;
        }
        if (ctx.Combat?.BlocksAttack == true) return false;
        // A break drops the stance the same frame it happens, so the shield indicator
        // disappears on contact instead of lingering over a guard that isn't guarding.
        if (ctx.Combat?.GuardBroken  == true) return false;
        // ...and so does a clean block, which spends the stance rather than holding it.
        // The refund it leaves behind means the precondition scan can bring guard back
        // on the very next frame while Shift is still down.
        if (ctx.Combat?.GuardActive  == false) return false;
        return true;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ctx.Combat?.BeginGuard(ctx.CurrentFrame);
        // Cancelling a bare LMB wind-up into Guard claims that hold (and clears any
        // buffered LongClick) so dropping LMB or Guard never fires a stale slash or
        // auto-triggers GuardRetaliate. Shift-opened presses stay unclaimed so a
        // Shift+LMB counter tap on a parry-refund re-guard frame still fires.
        ctx.ClaimBareActivePress();
        ctx.Intents?.Consume(IntentType.LongClick, ctx.CurrentFrame);
        vars.Facing       = ab.Facing == 0 ? 1 : ab.Facing;
        vars.GuardAirTime = 0f;
        Aim(ctx, ab, ref vars);
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ctx.Combat?.EndGuard(ctx.CurrentFrame, ctx.Dt);
    }

    // Slow walk, slower air. Gravity normal — guard doesn't levitate.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed *= 0.5f;
        m.WalkAccel    *= 0.5f;
        m.MaxAirSpeed  *= 0.8f;
        m.AirAccel     *= 0.8f;
    }

    // The shield follows the cursor every frame: guard is directional, and the aim can
    // be re-read mid-stance (the timing window doesn't care where it points).
    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (DashState.Airborne(ctx, ctx.CurrentMovement))
            vars.GuardAirTime += ctx.Dt;
        else
            vars.GuardAirTime = 0f;
        Aim(ctx, ab, ref vars);
    }

    // The shield arm follows the shield: the animator re-aims the authored (horizontal-forward)
    // guard pose onto GuardDir, the way a stab follows its StabDir. Render-only.
    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    { dir = vars.GuardDir; return dir.LengthSquared() > 1e-6f; }

    // Point the shield from the body toward the cursor, clamped to the locked facing
    // hemisphere (ClampAimToFacing, matching Slash/Stab/Grab), and publish it to
    // CombatState so the cone ResolveGuard tests matches the arc drawn. Facing stays
    // locked to the entry direction for the whole stance (neither L/R movement nor cursor
    // crossing behind the body turns the player), so backpedalling while shielding
    // forwards works cleanly and the shield is never held behind the back.
    private static void Aim(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        int facing = vars.Facing != 0 ? vars.Facing : (ab.Facing == 0 ? 1 : ab.Facing);
        ab.Facing  = facing;
        Vector2 dir = ClampAimToFacing(ctx.Input.MouseWorldPosition - ctx.Body.Position, facing);
        vars.Facing   = facing;
        vars.GuardDir = dir;
        if (ctx.Combat != null) ctx.Combat.GuardDir = dir;
    }

    // Placeholder shield: a thick bronze slice of a circle hugging the body on the side
    // the cursor is, ~14px tall — the size of the buckler art it stands in for. Its arc
    // stays inside the guarded cone (CombatState.GuardConeHalfAngle) around GuardDir, so
    // it still says "covered here".
    // Radius and lift put the arc on the circle the shield hand sweeps about the shoulder
    // (the guard clip aims shoulder → hand along GuardDir), so the hand sits on the shield.
    private const float ShieldRadius    = PlayerCharacter.Radius * 1.05f;
    private const float ShieldHalfAngle = 0.7f;   // radians; chord ≈ 2·r·sin(0.7) ≈ 14px
    private const float ShieldThickness = 4f;
    private const float ShieldLift      = -4f;    // shoulder height: a touch BELOW the body centre
    private static readonly Color ShieldColor = new(205, 127, 50);   // bronze

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        int   facing = vars.Facing == 0 ? 1 : vars.Facing;
        float centre = vars.GuardDir.LengthSquared() > 1e-6f
            ? MathF.Atan2(vars.GuardDir.Y, vars.GuardDir.X)
            : (facing < 0 ? MathF.PI : 0f);
        t.Arc(body.Position - new Vector2(0f, ShieldLift), ShieldRadius, centre, ShieldHalfAngle,
              ShieldColor, segments: 8, thickness: ShieldThickness);
    }
}

// ---------- Block Grab — Shift + LMB on terrain: peel blocks out, throw them -----

// The mirror of the RMB build/eruption gesture: instead of pushing terrain out of the
// world, this pulls it in. Shift+LMB press with the cursor on a solid cell within
// reach starts a grab.
//
// The action is deliberately THIN (Plans/BLOCK_THROW_PLAN.md §4.3). On the press it
// spawns a PullPointEntity and keeps its id; every held frame it DRIVES the point
// (writes the cursor — or, once a clod is in hand, the held rest position — as
// TargetPos and the body as OwnerPos) and mirrors a summary back into ActionVars; on
// release it HANDS THE POINT OFF with the cursor's velocity and exits that frame. All
// the mechanics — the paint kernel, the spring, tether/glue wear, the break-out, the
// legacy drag-rip — live on the entity, and the ball is a LobbedAreaProjectile of its
// own from the moment it breaks out, so nothing that must outlive the button is ever
// inside this action.
//
// THE THROW (§4.1/§4.2): the ball follows the point with a velocity-matching tracker.
// Let go with the mouse still and the point stops, the ball is already on it, it drops.
// Swipe and let go and the point flies at the swipe velocity — an EMA of the raw
// cursor's world velocity, measured on the unclamped cursor even though the held ball
// is clamped to GrabHoldReach — and the ball converges to that velocity and detaches. Same
// rule whether the clod was in hand or still in the ground when the button came up.
//
// Keep holding and the clod dissipates over GrabDissipateSeconds; at zero the ball is
// gone, the point dies, the action ends. Carrying terrain has a cost.
//
// Priority 46/46, above the old Beam (removed 2026-11-04) — it also lived on Shift+LMB, and
// this has to win the press frame AND still be holding the button when they'd
// otherwise fire on release. The cursor-in-solid gate is what keeps the three from
// fighting: on terrain you grab, off terrain you beam. The split with GrabAction is
// one shared predicate, PressIsBlockGrab: terrain under the cursor wins even with a
// body nearby; only a cursor directly on a body hands the press to the entity grab.
// Nothing preempts the carry
// (46 Active), which is intentional — the orb is a commitment. A preempting exit
// (GrabAction 48 / GuardRetaliate 55) hands the point off like a release.
public class BlockGrabAction : ActionState
{
    // Internal because GrabAction defers to this exact reach when deciding whether a
    // Shift+LMB press is aimed at terrain — one knob, so the two can't disagree.
    internal static float GrabReach => PullPointEntity.GrabReach;
    // Cursor travel from the press point that counts as "a drag" (legacy rip). Under
    // this it's a click, and the action lapses without taking anything.
    // Px, deliberately independent of tile size.
    private const float DragThreshold   = 12f;
    // How long the press waits for that drag / the first tethered cell before giving up.
    private const float GrabWindow      = FrameData.BlockGrabAction.Active;
    private const float RecoverySeconds = FrameData.BlockGrabAction.EndLag;
    // The ball body's radius — the held target keeps that much clear of terrain.
    private const float BallRadius      = 5f;

    public override int ActivePriority  => 46;
    public override int PassivePriority => 46;

    // Only the carry phase has a meaningful arc, and its length is player-controlled,
    // so decline and let the overlay clip play at its authored rate.
    public override float AnimationProgress(in ActionVars vars) => -1f;

    // The hauling arm points at the cursor, where the tether leads. Render-only.
    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    { dir = vars.GrabDir; return dir.LengthSquared() > 1e-6f; }

    // Debug: GrabReach, the radius PressIsBlockGrab tests the cursor against.
    public override void DebugQueryShapes(TelegraphList t, PhysicsBody body, in ActionVars vars)
        => t.Ring(body.Position, GrabReach, Color.Magenta * 0.6f, segments: 32);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Input.Shift || !ctx.Input.LeftClick) return false;
        if (ctx.Controller == null || Waiting(ctx, ab)) return false;
        if (ab.Condition.RecoveryActive) return false;
        // Handed the press by a GrabAction that ended this frame with nobody to catch.
        if (FromGrabMiss(ctx)) return true;
        // From-set: neutral/recovery, or over a live Guard (Shift is already down).
        if (ctx.RecoveryIndex() == null && ctx.PreviousAction(0) is not GuardAction) return false;
        // Terrain-only gesture: the press must be aimed at grabbable terrain.
        return ClaimsPress(ctx, ab);
    }

    // Still inside the wait after this player's last thrown clod (MovementConfig.GrabRepeatSeconds).
    internal static bool Waiting(EnvironmentContext ctx, PlayerAbilityState ab)
        => ctx.CurrentFrame < ab.Condition.BlockGrabReadyFrame;

    private static bool FromGrabMiss(EnvironmentContext ctx)
        => ctx.CurrentFrame > 0 && ctx.CurrentActionVars.GrabMissFrame == ctx.CurrentFrame;

    // Does the live Shift+LMB press belong to the block grab? On the press edge that is
    // PressIsBlockGrab. A press made during the wait stays ours while it is held, so the grab
    // starts the moment the wait ends instead of the press being lost.
    private const int HeldPressSlackFrames = 6;
    internal static bool ClaimsPress(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!PressIsBlockGrab(ctx)) return false;
        if (!ctx.Controller.GetPrevious(1).LeftClick) return true;
        int ready = ab.Condition.BlockGrabReadyFrame;
        int press = ctx.InputParser?.UnclaimedShiftPressFrame ?? -1;
        return press >= 0 && press < ready && ctx.CurrentFrame < ready + HeldPressSlackFrames;
    }

    // THE Shift+LMB arbitration rule, shared verbatim by GrabAction so the two actions
    // can never disagree about who owns a press. The press is a BLOCK grab when the
    // cursor is on a solid cell within GrabReach of the body — regardless of how many
    // grabbable bodies happen to be standing nearby — unless the cursor is directly ON
    // an opposing body's hurtbox (an enemy standing in front of the wall the cursor is
    // on). Everything else (open air, terrain out of reach, a body under the cursor)
    // belongs to GrabAction. Pointing at the block is the stronger statement of intent
    // than proximity; pointing at the body is stronger still.
    internal static bool PressIsBlockGrab(EnvironmentContext ctx)
    {
        // The grab is an entity; without a spawner (some headless harnesses) it can't exist.
        if (ctx.Spawner == null) return false;
        if (!IsCursorOnBlock(ctx)) return false;
        if ((ctx.Input.MouseWorldPosition - ctx.Body.Position).LengthSquared() > GrabReach * GrabReach)
            return false;
        return !CursorOnBody(ctx);
    }

    // Is the cursor over a mid-plane (z = 0) solid block? Leaves (+1) and trunks (-1)
    // are ignored so Shift+LMB under trees/shrubs cleanly grabs opponents instead of peeling
    // foliage. Not the build helper's IsCursorInSolid: that one asks about the layer the
    // selected build material goes on.
    private static bool IsCursorOnBlock(EnvironmentContext ctx)
    {
        var (gtx, gty) = BlockEruptionHelpers.CursorCell(ctx);
        return ctx.Chunks.GetCellState(gtx, gty) == TileState.Solid;
    }

    // A few px of slop around the cursor point, so a cursor resting on the edge of a
    // body's hurtbox still reads as "on" it. Px, tile-size independent.
    private const float CursorBodySlop = 3f;

    // Is the cursor directly over a body this player could grab? Same filter as
    // GrabAction.PickVictim (own faction and self excluded), so "on a body" here means
    // exactly "a body the entity grab could latch".
    private static bool CursorOnBody(EnvironmentContext ctx)
    {
        if (ctx.Hurtboxes == null) return false;
        var c = ctx.Input.MouseWorldPosition;
        var probe = new BoundingBox(c.X - CursorBodySlop, c.Y - CursorBodySlop,
                                    c.X + CursorBodySlop, c.Y + CursorBodySlop);
        foreach (var hb in ctx.Hurtboxes.Overlapping(probe, exclude: ctx.Faction))
            if (hb.Target != ctx.SelfId) return true;
        return false;
    }

    // The point this activation spawned, or null once it has died (cancelled, bled out,
    // swept). Looked up by id every time — the object is replaced by a rollback restore.
    private static PullPointEntity Point(EnvironmentContext ctx, in ActionVars vars)
        => ctx.Spawner?.Resolve(vars.PullPointId) as PullPointEntity;

    // The ball in hand: the point's ball, alive and still tracking a driven point.
    private static LobbedAreaProjectile HeldBall(EnvironmentContext ctx, PullPointEntity point)
    {
        if (point == null || !point.HasBall) return null;
        var ball = ctx.Spawner.Resolve(point.BallId) as LobbedAreaProjectile;
        return ball != null && !ball.IsDead && ball.Tracking ? ball : null;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Release always ends the state — Exit hands the point off either way.
        if (!ctx.Input.LeftClick) return false;
        var point = Point(ctx, in vars);
        if (point == null) return false;                           // cancelled / bled out
        if (point.HasBall) return HeldBall(ctx, point) != null;    // carrying until it bleeds out
        if (MovementConfig.Current.BlockPeelEnabled)
        {
            // A live group keeps the state open past the press window — the pull takes
            // as long as it takes.
            return point.PeelCount > 0 || vars.TimeInState < GrabWindow;
        }
        return vars.TimeInState < GrabWindow;                      // still waiting for the drag
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ctx.ClaimActivePress();
        ctx.Intents?.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        vars.TimeInState   = 0f;
        vars.FromGrabMiss  = FromGrabMiss(ctx);
        vars.OrbHeld       = false;
        vars.OrbMass       = 0f;
        vars.PeelCount     = 0;
        vars.PeelStrain    = 0f;
        vars.SwipeVel      = Vector2.Zero;
        vars.PrevCursor    = ctx.Input.MouseGesturePosition;
        vars.CursorAtPress = ctx.Input.MouseWorldPosition;
        vars.IsGrounded    = ctx.GroundedForActions;
        vars.GrabDir       = new Vector2(ab.Facing == 0 ? 1f : ab.Facing, 0f);

        // One pull at a time: whatever this player still has out from an earlier grab
        // (a released contest auto-pulling, a clod chasing its flying point) lets go.
        if (MovementConfig.Current.GrabSinglePull)
            foreach (var e in ctx.Spawner.LiveEntities)
                if (e is PullPointEntity old && !old.IsDead && old.ThrowerId == ctx.SelfId)
                    old.Cancel();

        var point = new PullPointEntity(ctx.Input.MouseWorldPosition, ctx.Faction, ctx.ActiveBlockType, ctx.SelfId)
        {
            OwnerPos = ctx.Body.Position,
            Team     = ctx.Team,
        };
        ctx.Spawner.SpawnEntity(point);      // assigns the id
        vars.PullPointId = point.Id;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        var cursor = ctx.Input.MouseWorldPosition;

        // Live aim, and the swipe estimate: an EMA of the raw cursor's world velocity,
        // read off the gesture position so a throw's speed does not depend on zoom.
        // World frame on purpose — the camera follows the player, so a running
        // player's static mouse already carries the run (plan §4.2).
        var aim = cursor - ctx.Body.Position;
        if (aim.LengthSquared() > 1e-4f) vars.GrabDir = Vector2.Normalize(aim);
        Vector2 instVel = Vector2.Zero;
        if (ctx.Dt > 0f)
        {
            instVel = (ctx.Input.MouseGesturePosition - vars.PrevCursor) / ctx.Dt;
            vars.SwipeVel = Vector2.Lerp(vars.SwipeVel, instVel, MovementConfig.Current.GrabSwipeSmoothing);
        }
        vars.PrevCursor = ctx.Input.MouseGesturePosition;

        var point = Point(ctx, in vars);
        if (point == null) return;                                 // CheckConditions ends the state next frame

        // Drive: peel at the raw cursor; once a clod is in hand, the point becomes the
        // held rest position and the ball tracks it there.
        var ball   = HeldBall(ctx, point);
        var target = ball != null
            ? RestPosition(ctx, ab, cursor, MovementConfig.Current.GrabHoldReach, BallRadius)
            : cursor;
        point.TargetPos     = target;
        point.OwnerPos      = ctx.Body.Position;
        // Fast-attack / smooth-release cursor velocity for auto-throw on break-out so a
        // crisp 2-frame yank off a loose block reads its real speed without EMA lag.
        float velAlpha = instVel.LengthSquared() > point.SwipeVel.LengthSquared()
            ? 0.65f
            : MovementConfig.Current.GrabSwipeSmoothing;
        point.SwipeVel      = Vector2.Lerp(point.SwipeVel, instVel, velAlpha);
        point.Body.Position = target;
        point.Body.Velocity = Vector2.Zero;

        if (ball == null && !point.HasBall && !MovementConfig.Current.BlockPeelEnabled)
        {
            // Legacy drag-rip. The harvest is centered on CursorAtPress, not the
            // current cursor — the player marks the site with the press and the
            // drag is just the commit gesture, so a fast flick can't smear the dig.
            var travel = cursor - vars.CursorAtPress;
            if (travel.LengthSquared() >= DragThreshold * DragThreshold)
                point.RipBlocks(ctx.Spawner, vars.CursorAtPress);
        }

        // Mirror (one frame behind the entities' own updates, which run after the FSMs).
        vars.OrbHeld    = ball != null;
        vars.OrbMass    = ball != null ? ball.ClodMass : 0f;
        vars.PeelCount  = point.PeelCount;
        vars.PeelStrain = point.PeelStrain;
        if (ball != null) vars.BallPos = ball.Body.Position;
    }

    // Where the held clod goes: the cursor itself, in both axes, out to GrabHoldReach
    // from the body (tanh-saturated, so it is ~1:1 near the body and eases onto the
    // reach instead of stopping dead at it). The throw is still the cursor's velocity,
    // so a tight hold still throws hard.
    //
    // The target is then pulled back along the body→cursor line to the last point the
    // ball could sit without overlapping a solid cell. The ball is a tile-colliding body
    // and would slide along terrain anyway; this keeps the tracker from GRINDING it into
    // the wall the cursor is behind — which is what would otherwise leave a big contact
    // impulse on the ball at the moment of release. It is a pure geometry query on the
    // current terrain, so it adds no state.
    internal static Vector2 RestPosition(EnvironmentContext ctx, PlayerAbilityState ab, Vector2 cursor,
                                         float holdReach, float clearRadius)
    {
        var body   = ctx.Body.Position;
        var target = HoldTarget(ctx, ab, cursor, holdReach);
        var d      = target - body;
        float rho  = d.Length();
        if (rho <= 1e-3f) return target;
        var dir = d / rho;
        return body + dir * ClearDistance(ctx.Chunks, body, dir, rho, clearRadius);
    }

    // The unclamped half of RestPosition: the cursor, tanh-saturated onto holdReach
    // around the body. GrabAction carries a body on this directly — terrain is left to
    // collision, so a hold aimed into the floor drives the victim INTO it (the slam)
    // rather than setting them down a body-width short.
    internal static Vector2 HoldTarget(EnvironmentContext ctx, PlayerAbilityState ab, Vector2 cursor,
                                       float holdReach)
    {
        var body = ctx.Body.Position;
        var d    = cursor - body;
        float r  = d.Length();
        var dir  = r > 1e-3f ? d / r : new Vector2(ab.Facing == 0 ? 1f : ab.Facing, 0f);
        float reach = MathF.Max(1e-3f, holdReach);
        return body + dir * (reach * MathF.Tanh(r / reach));
    }

    // March step for the line-of-sight clamp, px. Fine enough that a clamped target
    // never lands more than this short of the surface.
    private const float HoldClearStep = 2f;

    // Furthest distance t ≤ maxDist along dir from `from` at which a ball of `radius`
    // (probed at its leading point and both flanks) overlaps no solid cell. Fixed-step
    // march from the body outward — deterministic, no allocation.
    private static float ClearDistance(ChunkMap chunks, Vector2 from, Vector2 dir, float maxDist, float radius)
    {
        if (chunks == null) return maxDist;
        var side = new Vector2(-dir.Y, dir.X) * (radius * 0.7f);
        var lead = dir * radius;
        float clear = 0f;
        for (float t = 0f; ; t += HoldClearStep)
        {
            float tt = MathF.Min(t, maxDist);
            var c = from + dir * tt;
            if (Solid(chunks, c + lead) || Solid(chunks, c + side) || Solid(chunks, c - side))
                return clear;
            clear = tt;
            if (tt >= maxDist) return maxDist;
        }
    }

    private static bool Solid(ChunkMap chunks, Vector2 p)
        => chunks.GetCellState((int)MathF.Floor(p.X / Chunk.TileSize),
                               (int)MathF.Floor(p.Y / Chunk.TileSize)) == TileState.Solid;

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        var point = Point(ctx, in vars);
        if (point != null)
        {
            // Hand-off: if a held clod is already outside its spawn control zone, release
            // directly at its live velocity (no artificial speed boost or clamp). Inside
            // the zone, clamp the swipe velocity to the clod's mass-scaled cap so fast
            // flicks detach cleanly into ballistic flight. Mid-peel (T5), leave the swipe
            // unclamped for the spring contest; the ball converges to the clamped speed.
            var handoffVel = vars.SwipeVel;
            var heldBall   = HeldBall(ctx, point);
            if (heldBall != null)
            {
                if (heldBall.OutsideControlZone)
                {
                    handoffVel = heldBall.Body.Velocity;
                }
                else
                {
                    float cap = heldBall.MaxThrowSpeed;
                    float spd = handoffVel.Length();
                    if (spd > cap && spd > 1e-6f) handoffVel *= cap / spd;
                }
            }
            point.Release(handoffVel);

            // Recovery only for a grab that actually took something — a lapsed press
            // shouldn't cost the player lag.
            // A release while the group is still sliding out (PeelGive > 0) is the same
            // throw, landing a little later: it owes the rest of the slide plus the
            // ordinary lag, or letting go early would be a way to skip both.
            if (point.HarvestBlocks > 0)
                ab.Condition.StampRecoveryForSeconds(RecoverySeconds, ctx.CurrentFrame, ctx.Dt);
            else if (point.PeelGive > 0f)
                ab.Condition.StampRecoveryForSeconds(
                    RecoverySeconds + (1f - point.PeelGive) * MovementConfig.Current.PeelBreakoutSeconds,
                    ctx.CurrentFrame, ctx.Dt);
        }

        // A missed grab that turned to the ground and took nothing is still a missed grab:
        // sweeping onto a block must not be a way out of the whiff.
        if (vars.FromGrabMiss && !(point != null && (point.HarvestBlocks > 0 || point.PeelGive > 0f)))
            ab.Condition.StampRecoveryForSeconds(FrameData.GrabAction.EndLag, ctx.CurrentFrame, ctx.Dt);

        // Spend the gesture either way, so the release frame can't also route a Click
        // or LongClick intent into a slash.
        ctx.Intents.Consume(IntentType.Click, ctx.CurrentFrame);
        ctx.Intents.Consume(IntentType.LongClick, ctx.CurrentFrame);
        ctx.Intents.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        vars.OrbHeld     = false;
        vars.OrbMass     = 0f;
        vars.PullPointId = EntityId.None;
    }

    // Carrying terrain is heavy: hauling a clod slows the walk and drags in air, scaled
    // by the clod's mass relative to GrabReferenceMass. The peel phase leaves movement
    // alone, since nothing's been picked up yet.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        if (!vars.OrbHeld) return;
        var   cfg     = MovementConfig.Current;
        float refMass = MathF.Max(0.1f, cfg.GrabReferenceMass);
        float ratio   = vars.OrbMass > 0f ? Math.Clamp(vars.OrbMass / refMass, 0.25f, 4f) : 1f;
        float sqrtR   = MathF.Sqrt(ratio);
        float slow    = cfg.GrabCarrySlowdown;
        m.MaxWalkSpeed *= Math.Clamp(1f - slow * sqrtR, 0.35f, 0.92f);
        m.WalkAccel    *= Math.Clamp(1f - slow * 0.8f * sqrtR, 0.40f, 0.94f);
        m.MaxAirSpeed  *= Math.Clamp(1f - slow * 0.8f * sqrtR, 0.45f, 0.94f);
        m.AirDrag      *= Math.Clamp(1f + slow * 0.8f * sqrtR, 1.05f, 1.80f);
    }

    // Tether tint is drawn by the PullPointEntity's overlay; the ball draws itself.
}

// ---------- Grab — Shift + LMB: hold an opponent, then throw ---------------------
//
// COMBAT_FEEL_PLAN Phase 6: the grab completes the RPS triangle (grab beats guard,
// attack beats grab, guard beats attack). It's the Phase 2 hold-field turned up — a
// strong short-range ForceField in front of the grabber that flags whoever it holds
// `GrabbedActive` (so their normal attacks/jump gate off; only struggle attacks fire).
// It is stateless like every field: the "grab" persists only while this action keeps
// broadcasting. The action leads with a StartupSeconds windup during which it is the
// live action state but holds nobody — no field goes out, so the grab is a read the
// opponent can jump or hit out of rather than an instant snap. What it is NOT is an area effect — a grab holds ONE body. The action
// latches a single victim (vars.GrabVictim) and stamps it on the field (ForceField.Only)
// so the hold, the pull and the throw all land on exactly that one opponent. The latch
// box is short (contact plus a little — see LatchHalfX); the carry box it then holds
// within is the generous one. It IGNORES guard for free (a field never goes
// through the OnHit/parry path). Releasing RMB (or hitting the hold cap) flings the victim with a brief
// high-speed directional field — hard enough into terrain and the crush path bills them.
//
// Grab-break is a strength contest: the hold starts at GrabStrengthMax, and each
// connecting struggle slash erodes it (the struggle hit deliberately deals no stun —
// see GrabbedSlash). CheckConditions releases the grab once GrabStrength hits 0, which
// clears the victim's GrabbedActive a couple frames later. A heavier hit on the grabber
// (real hitstun, e.g. a third party) still drops the hold immediately. A whiffed grab
// runs its hold→throw→recovery, so an opponent who reads it punishes the lag.
public class GrabAction : ActionState
{
    // Startup: the grab is committed and on screen, but holds NOTHING yet — no field is
    // published, so no body is flagged, pulled or latched until it elapses. An instant
    // hold made the grab an unreactable snap; this is the window the opponent reads.
    private const float StartupSeconds     = FrameData.GrabAction.Startup;
    private const float LatchWindowSeconds = FrameData.GrabAction.LatchWindow;
    private const float LatchEndSeconds    = StartupSeconds + LatchWindowSeconds;
    private const float GrabHoldMaxSeconds = FrameData.GrabAction.Active;    // auto-throw if held this long AFTER startup
    // Wall-clock end of the hold phase. TimeInState runs across startup and hold both, so
    // the cap has to include the windup or the startup would eat 0.2s of the hold.
    private const float HoldEndSeconds     = StartupSeconds + GrabHoldMaxSeconds;
    // Grounded step-forward lunge from frame 1 through the latch window (stops as soon
    // as a victim is latched). Covers ~20-22 px over 11f — enough to reach past Slash 1's
    // tip (~53 px) and close block pushback on shield-grab, while staying well under Stab's
    // ~35 px lunge.
    private const float LungeStartSeconds  = 1f / 60f;
    private const float LungeEndSeconds    = LatchEndSeconds;                // through the 6f active latch window
    private const float LungeSpeed         = 120f;                           // px/s horizontal target along facing
    // Grab strength the hold starts with; each connecting struggle slash erodes it by
    // GrabbedSlash.GrabStrengthDamage (1.0), so a fresh grab survives 2 struggles and
    // breaks on the 3rd. Bump for a stickier grab, lower for an easier mash-out.
    private const float GrabStrengthMax    = 3f;
    // Absorbed dv at which a held victim's terrain impact is a slam that releases the hold:
    // the player body's own bounce threshold (ImpactProfiles 300), so the release and the
    // bounce coincide; a hold dragging its victim along the floor presses at ~100-200.
    // PlayerCharacter.HeldSlamImpulse mirrors it for the slam's stun.
    private const float SlamReleaseImpulse = 300f;
    private const float RecoverySeconds    = FrameData.GrabAction.EndLag;    // lag after a grab (the whiff-punish window)
    // Carry (2026-10-18, the block throw's mechanism): the held victim tracks the
    // cursor out to PlayerGrabHoldReach — NOT clamped clear of terrain like a clod, so
    // collision is what stops a victim pulled into the floor — and stays held while
    // inside the grabber-centred box of half-size PlayerGrabHoldReach + CarrySlack.
    private const float CarrySlack        = PlayerCharacter.Radius * 3f;
    // The holder is rooted (2026-12-21, Plans/PVP_IDEAS.md): no walking, jumping, dashing or
    // turning while someone is held, and the victim is never carried closer than this ahead,
    // so it can't be swung round behind and dropped. That, with ThrowVelocity's weak backward
    // throw, is what makes standing between an opponent and the ledge worth something.
    private const float HoldMinAhead      = FocusDist;
    // The latch box — the grab's REACH. A short-range grab: body contact plus a little,
    // shorter than a Slash 1 (whose tip sits 1.5 × ArcRadius ≈ 47 px out, so it tags a
    // body centred ~53 px away). The box spans x ∈ [+4.8, +31.2] px ahead of the
    // grabber's centre and ±12 px vertically, so it latches a victim whose centre is
    // within ~37 px ahead and ±~24 px up/down (hurtbox half-extents ≈ 5.8 × 12): a
    // ~25 px gap between bodies. GrabManeuver's Reach/VerticalReach (36/24) is that.
    //
    // Was a ±28.8 px square (Radius × 2.4) centred 19.2 px ahead — a box sized for the
    // ORIGINAL grab, whose hold field was this same region pulling the victim to the
    // focus (so it was kept generous to not drop a struggling victim). Since the carry
    // got its own box (PlayerGrabHoldReach + CarrySlack, below) the region only
    // latches, and the leftover generosity read as a grab that caught from ~54 px
    // ahead, ~41 px above/below, and from behind.
    //
    // Aimed (2026-11-24): the box centre sits FocusDist along the CURSOR direction from
    // the grabber, not straight ahead, so aiming up/down/diagonally moves where the grab
    // catches. Straight-ahead aim is the box described above. The aim is hemisphere-
    // clamped to the facing side the same way SlashLikeAction.ComputeSlashDir and
    // StabAction.Enter clamp theirs: a cursor behind the grabber has its x zeroed, so it
    // reaches straight up/down rather than backwards (the grab never catches behind).
    // The box stays axis-aligned and the same size; only its centre moves.
    private const float LatchHalfX  = PlayerCharacter.Radius * 1.1f;   // latch box half-width
    private const float LatchHalfY  = PlayerCharacter.Radius * 1.0f;   // latch box half-height
    private const float FocusDist   = PlayerCharacter.Radius * 1.5f;   // latch-box centre distance along the aim

    // The latch aim: cursor direction from the body, hemisphere-clamped to `facing` (the
    // slash/stab rule — x zeroed when the cursor is behind), degenerate → (facing, 0).
    public static Vector2 LatchDir(Vector2 bodyPos, Vector2 cursor, int facing)
        => ClampAimToFacing(cursor - bodyPos, facing);

    // The latch box PickVictim tests for a grabber at `bodyPos` aiming at `cursor`.
    // Public so a bot can place its cursor so the box lands on its target.
    public static BoundingBox LatchRegion(Vector2 bodyPos, Vector2 cursor, int facing)
        => RegionAround(bodyPos + LatchDir(bodyPos, cursor, facing) * FocusDist);

    // Four clips, one per phase (CharacterAnimator's phase clips + settle successors):
    //   GrabAction        — the telegraphed wind-up, swept once over the startup, then held
    //                       on its open-handed reach while the latch is live and empty;
    //   GrabAction.Hold   — loops on the action clock once a victim is latched;
    //   GrabAction.Throw  — the hold clip's SettleClip: plays over the end-lag after a hold;
    //   GrabAction.Whiff  — the start clip's SettleClip: plays over the end-lag after a miss.
    // The ending is chosen by which clip was bound when the action exited, so the sim needs
    // no post-exit state for it. Render-only: nothing here is read by the sim.
    public override float AnimationProgress(in ActionVars vars)
        => vars.GrabVictim.IsNone ? MathHelper.Clamp(vars.TimeInState / StartupSeconds, 0f, 1f) : -1f;

    public override string AnimationVariant(in ActionVars vars)
        => vars.GrabVictim.IsNone ? null : "Hold";

    // Once a victim is held the arms follow it: it is carried toward the cursor, so the
    // cursor direction is where it hangs. The windup reaches straight ahead (no aim).
    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    { dir = vars.GrabDir; return !vars.GrabVictim.IsNone && dir.LengthSquared() > 1e-6f; }

    // 48/48 — above BlockGrabAction (46/46), which shares the Shift+LMB press. They
    // never actually compete on priority: both gate on BlockGrabAction.PressIsBlockGrab
    // (this one negated), so exactly one of them is a candidate on any press. Cursor on
    // reachable terrain → block grab; anywhere else, or directly on a body → this.
    // Still below GuardRetaliate(55).
    public override int ActivePriority  => 48;
    public override int PassivePriority => 48;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Input.Shift || !ctx.Input.LeftClick) return false;
        // The press edge, or a press the guard was left holding: after a parry a TAP is the
        // counter, so the edge is refused below, and once the press outlives a tap it is a grab.
        bool edge = !ctx.Controller.GetPrevious(1).LeftClick;
        if (!edge && !(ctx.PreviousAction(0) is GuardAction && ctx.ShiftPressIsHold)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;             // not while stunned/grabbed
        if (ctx.Combat?.HitstunActive == true) return false;            // not while in hitstun
        if (ab.Condition.RecoveryActive) return false;
        // A charged parry owns a Shift+LMB press that may still be a tap: that is the counter
        // (GuardRetaliate, which reads the Click on release), not a grab (2026-11-06).
        if (edge && ctx.Combat?.GuardCharged == true) return false;
        // From-set: neutral/recovery, or over a live Guard (Shift is already down).
        if (ctx.RecoveryIndex() == null && ctx.PreviousAction(0) is not GuardAction) return false;
        // Yield the press to BlockGrabAction exactly when its own rule claims it: the
        // cursor on a block inside its reach, and not directly on a body. A body merely
        // NEARBY no longer steals a press aimed at terrain. Aim at open air and the grab
        // still fires and WHIFFS — which preserves the punish window (the unconditional
        // recovery in Exit is the whole punish, see the header).
        // A hold is only the block grab's when it was pressed on a block during the wait
        // after a thrown clod.
        return !BlockGrabAction.ClaimsPress(ctx, ab);
    }

    // The field's AABB, from its focus. One helper so the latch query and the published
    // field are the same box by construction.
    private static BoundingBox RegionAround(Vector2 focus)
        => new BoundingBox(focus.X - LatchHalfX, focus.Y - LatchHalfY, focus.X + LatchHalfX, focus.Y + LatchHalfY);

    // Which single body this grab has hold of. `current` is last frame's victim: it wins
    // as long as it is still inside the region, so the hold never hops to whoever happens
    // to drift closer mid-grab. Otherwise (a fresh grab, or the victim escaped) the
    // nearest hurtbox to the focus is latched, which is also what re-lets a whiffing grab
    // catch someone who walks into it. Nearest-to-focus with first-wins ties keeps the
    // pick deterministic: it reads only published hurtbox geometry in registry order.
    private static EntityId PickVictim(EnvironmentContext ctx, BoundingBox region, EntityId current)
    {
        if (ctx.Hurtboxes == null) return EntityId.None;
        var focus  = new Vector2(region.CenterX, region.CenterY);
        var best   = EntityId.None;
        float bestD = float.MaxValue;
        foreach (var hb in ctx.Hurtboxes.Overlapping(region, exclude: ctx.Faction))
        {
            if (hb.Target == ctx.SelfId) continue;
            if (hb.Target == current) return current;        // keep hold of who we already have
            if (hb.Helpless) continue;                       // never regrab a flying / stunned / hitstunned victim
            var center = new Vector2(hb.Region.CenterX, hb.Region.CenterY);
            float d = (center - focus).LengthSquared();
            if (d < bestD) { bestD = d; best = hb.Target; }
        }
        return best;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Grab-break: a hard hit on the grabber (hitstun) drops the hold outright, and
        // the struggle attack wears the hold down — once the victim's struggles have
        // eroded GrabStrength to 0, the grab releases (the new primary break path).
        if (ctx.Combat?.HitstunActive == true) return false;
        if (ctx.Combat != null && ctx.Combat.GrabStrength <= 0f) return false;
        // A slam ends the hold (2026-11-05): once the held victim has been driven into
        // terrain hard enough to bill (their LastCrushImpulse past the damage line), let go -
        // they bounce off it (PhysicsBody.HeldBounce) and the throw hand-off below keeps
        // that bounce, instead of the field pulling them straight back onto the floor.
        if (!vars.GrabVictim.IsNone && ctx.Spawner?.ResolveBody(vars.GrabVictim) is { } slammed
            && slammed.LastCrushImpulse >= SlamReleaseImpulse)
        {
            vars.SlamReleased = true;
            return false;
        }
        // Finite grab attack window: windup + LatchWindow run to completion while no victim
        // is caught, then whiff into recovery even if LMB stays held. Once latched, carry
        // lasts while LMB stays down for FrameData.GrabAction.Active frames after startup.
        int start = FrameData.Frames(StartupSeconds, ctx.Dt);
        if (vars.GrabVictim.IsNone)
        {
            bool open = vars.FrameInState < start + FrameData.Frames(LatchWindowSeconds, ctx.Dt);
            // A misclick: pressed in open air, swept onto a block, and nobody for the grab to
            // catch. It becomes the block grab the player meant - at once when no one is near,
            // after the latch window has had its chance when someone is.
            if (ctx.Input.Shift && ctx.Input.LeftClick && !BlockGrabAction.Waiting(ctx, ab)
                && BlockGrabAction.PressIsBlockGrab(ctx) && (!open || !AnyoneNear(ctx)))
            {
                vars.GrabMissFrame = ctx.CurrentFrame;
                return false;
            }
            return open;
        }
        return ctx.Input.LeftClick && vars.FrameInState < start + FrameData.Frames(GrabHoldMaxSeconds, ctx.Dt);
    }

    // Somebody this grab could still catch before its latch window closes: a grabbable body
    // within the latch box's furthest reach in any direction, plus what the two of us can
    // close in the meantime.
    private const float NearMargin = PlayerCharacter.Radius * 2f;
    private static bool AnyoneNear(EnvironmentContext ctx)
    {
        var   me   = ctx.Body.Position;
        float half = FocusDist + LatchHalfX + NearMargin;
        return !PickVictim(ctx, new BoundingBox(me.X - half, me.Y - half, me.X + half, me.Y + half),
                           EntityId.None).IsNone;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ctx.ClaimActivePress();
        ctx.Intents?.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.GrabMissFrame = 0;
        vars.ChargeTime   = 0f;
        vars.IsGrounded   = ctx.GroundedForActions;
        vars.Facing       = ab.Facing == 0 ? 1 : ab.Facing;
        vars.GrabDir      = AimDir(ctx, ab);
        vars.GrabVictim   = EntityId.None;   // latched in Update, off the field's own region
        vars.SlamReleased = false;
        vars.SwipeVel     = Vector2.Zero;
        vars.PrevCursor   = ctx.Input.MouseGesturePosition;
        vars.BallPos      = ctx.Body.Position;
        if (ctx.Combat != null)
        {
            ctx.Combat.GrabStrength = GrabStrengthMax;
            ctx.Combat.GuardCharged = false;   // a parry pays for one follow-up: this one, not a counter after the throw too
        }
    }

    // The throw a release at swipe velocity `swipe` makes: the swipe itself, except that its
    // top speed falls from PlayerGrabMaxSpeed (straight up, straight down, anything forward)
    // to PlayerGrabBackThrowSpeed straight backward. A backward throw swaps sides; it is
    // not a ring-out. Public so a bot predicts the throw it will really get.
    public static Vector2 ThrowVelocity(Vector2 swipe, int facing)
    {
        float speed = swipe.Length();
        if (speed < 1e-3f) return swipe;
        float back = -swipe.X * facing / speed;     // 0 = straight up/down .. 1 = straight back
        if (back <= 0f) return swipe;
        var cfg = MovementConfig.Current;
        float cap = MathHelper.Lerp(cfg.PlayerGrabMaxSpeed, cfg.PlayerGrabBackThrowSpeed, back);
        return speed > cap ? swipe * (cap / speed) : swipe;
    }

    // Holds someone: the facing they were caught on is kept (vars.Facing, stamped at the latch).
    public override bool LocksFacingNow(in ActionVars vars) => !vars.GrabVictim.IsNone;

    private static Vector2 AimDir(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        Vector2 raw = ctx.Input.MouseWorldPosition - ctx.Body.Position;
        return raw.LengthSquared() > 1e-2f ? Vector2.Normalize(raw) : new Vector2(facing, 0f);
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        var cfg    = MovementConfig.Current;
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;

        // The swipe estimate, as BlockGrabAction: an EMA of the raw cursor's world
        // velocity (gesture position: zoom-independent). It is the throw.
        var cursor = ctx.Input.MouseWorldPosition;
        if (ctx.Dt > 0f)
        {
            var inst = (ctx.Input.MouseGesturePosition - vars.PrevCursor) / ctx.Dt;
            vars.SwipeVel = Vector2.Lerp(vars.SwipeVel, inst, cfg.PlayerGrabSwipeSmoothing);
        }
        vars.PrevCursor = ctx.Input.MouseGesturePosition;
        var aim = cursor - ctx.Body.Position;
        if (aim.LengthSquared() > 1e-4f) vars.GrabDir = Vector2.Normalize(aim);

        // Windup. Nothing is grabbed yet: no field, so no GrabbedActive and no carry.
        // BallPos tracks where the latch box WILL sit (telegraph + debug box only). The
        // box follows the live cursor angle through windup and latch window alike.
        var focus = ctx.Body.Position + LatchDir(ctx.Body.Position, cursor, facing) * FocusDist;
        int start = FrameData.Frames(StartupSeconds, ctx.Dt);
        if (vars.FrameInState < start) { vars.BallPos = focus; return; }

        if (vars.GrabVictim.IsNone)
        {
            // Latch window is exactly LatchWindow frames: [start, start + latch).
            int latchEnd = start + FrameData.Frames(LatchWindowSeconds, ctx.Dt);
            if (vars.FrameInState >= latchEnd) { vars.BallPos = focus; return; }
            vars.GrabVictim = PickVictim(ctx, RegionAround(focus), EntityId.None);
            vars.BallPos    = focus;
            if (vars.GrabVictim.IsNone) return;
            vars.Facing = facing;
        }
        if (ctx.Combat != null) ctx.Combat.HoldingVictim = true;

        // Carry: the victim follows the cursor's rest position on the clod tracker, kept at
        // least HoldMinAhead in front. One victim, locked on the field; the box around the
        // grabber is how far the hold reaches — a victim knocked out of it is free until it
        // comes back in.
        var me     = ctx.Body.Position;
        var target = BlockGrabAction.HoldTarget(ctx, ab, cursor, cfg.PlayerGrabHoldReach);
        if ((target.X - me.X) * vars.Facing < HoldMinAhead) target.X = me.X + vars.Facing * HoldMinAhead;
        vars.BallPos = target;
        vars.GrabDir = Vector2.Normalize(target - me);   // the arms follow the victim, not a cursor behind
        float half = cfg.PlayerGrabHoldReach + CarrySlack;
        ctx.ForceFields?.Publish(new ForceField(
            new BoundingBox(me.X - half, me.Y - half, me.X + half, me.Y + half),
            target, 0f, cfg.PlayerGrabMaxAccel, ctx.Faction, ctx.SelfId,
            Color.Magenta, isGrab: true, only: vars.GrabVictim,
            trackSmoothTime: cfg.PlayerGrabSmoothTime, trackMaxSpeed: cfg.PlayerGrabMaxSpeed));
    }

    // Heavy stance while reaching — the grabber is committed. Rooted once someone is held
    // (jump and dash are gated by CombatState.HoldingVictim).
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        if (!vars.GrabVictim.IsNone)
        {
            m.MaxWalkSpeed *= 0f;
            m.MaxAirSpeed  *= 0f;
            return;
        }
        m.MaxWalkSpeed *= 0.4f;
        m.WalkAccel    *= 0.5f;
        m.MaxAirSpeed  *= 0.6f;
    }

    // Grounded step-forward lunge while reaching for a latch (same ensure-at-least
    // pattern as StabAction.ApplyActionForces). Scaled by the horizontal aim share so
    // forward/diagonal grabs step in while a straight-up grab stays under its vertical box.
    // Stops as soon as a victim is latched.
    public override void ApplyActionForces(EnvironmentContext ctx, in ActionVars vars)
    {
        if (!vars.IsGrounded || !vars.GrabVictim.IsNone
            || vars.TimeInState < LungeStartSeconds || vars.TimeInState >= LungeEndSeconds)
            return;
        int facing = vars.Facing == 0 ? 1 : vars.Facing;
        float horiz = MathF.Abs(LatchDir(ctx.Body.Position, ctx.Input.MouseWorldPosition, facing).X);
        float targetSpeed = LungeSpeed * horiz;
        if (targetSpeed > 1f && ctx.Body.Velocity.X * facing < targetSpeed)
            ctx.Body.Velocity = new Vector2(facing * targetSpeed, ctx.Body.Velocity.Y);
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Handed over to the block grab: the whiff lag is its to pay, if it takes nothing.
        if (vars.GrabMissFrame != ctx.CurrentFrame || ctx.CurrentFrame == 0)
            ab.Condition.StampRecoveryForSeconds(RecoverySeconds, ctx.CurrentFrame, ctx.Dt);
        if (ctx.Combat != null) ctx.Combat.HoldingVictim = false;

        // The throw: hand the victim off to a flying point at the swipe velocity (weakened
        // backward — ThrowVelocity; a slam's own bounce is not), as BlockGrabAction releases
        // its PullPointEntity. Not when the hold was broken —
        // struggled out (strength 0) or the grabber hit — and not on a whiff.
        bool broken = ctx.Combat?.HitstunActive == true
                   || (ctx.Combat != null && ctx.Combat.GrabStrength <= 0f);
        if (!vars.GrabVictim.IsNone && !broken && ctx.Spawner != null)
        {
            // A slam hand-off flies at the victim's own (bounced) velocity, so the chase
            // converges at once and the bounce is what they keep.
            var handoff = ThrowVelocity(vars.SwipeVel, vars.Facing);
            if (vars.SlamReleased && ctx.Spawner.ResolveBody(vars.GrabVictim) is { } vb) handoff = vb.Velocity;
            ctx.Spawner.SpawnEntity(new GrabThrowEntity(vars.BallPos, handoff, vars.GrabVictim, ctx.Faction)
            {
                Team = ctx.Team,
            });
        }
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        // The hold point: the latch-box centre (along the aim) while latching, the carry target once
        // a body is held. Dim through the windup so the cue reads as "winding up".
        bool startup = vars.TimeInState < StartupSeconds;
        t.Rect(vars.BallPos, 6f, Color.Magenta * (startup ? 0.35f : 0.8f));
    }

    // The latch box PickVictim tests (RegionAround the focus Update last used): dashed-dim
    // through the windup, where it is not live yet, solid once the latch window is open.
    // Once a victim is held, the carry box instead — the hold breaks outside it.
    public override void DebugQueryShapes(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (vars.GrabVictim.IsNone)
        {
            var r = RegionAround(vars.BallPos);
            bool live = vars.TimeInState >= StartupSeconds;
            var c = Color.Magenta * (live ? 1f : 0.45f);
            t.OutlinedBox(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, c * (live ? 0.18f : 0.1f), c);
            return;
        }
        float half = MovementConfig.Current.PlayerGrabHoldReach + CarrySlack;
        var me = body.Position;
        t.OutlinedBox(me.X - half, me.Y - half, half * 2f, half * 2f, Color.Magenta * 0.06f, Color.Magenta * 0.5f);
    }
}
