using System;
using Microsoft.Xna.Framework;

namespace MTile;

// ---------- Enter a doorway ----------------------------------------------------------
//
// A fresh Up press while standing on the floor of an open StagePortal (Entities/StagePortal.cs)
// with the body centre inside its opening: the character turns into the doorway, dips its
// head and takes one short step in (clip "enterdoor", drawn by Gemini through the
// sprite-anim pipeline). On its last frame it sets PlayerAbilityState.DoorEntered; the door
// the player is still standing in raises the travel request in the same step.
//
// "In a doorway" is the door's own mark (ab.DoorwayFrames, set by the door each step the
// body centre is inside it), so the action never looks entities up. The press is the Up
// EDGE of this step (ab.UpJustPressed): a held Up carried in from outside never counts, and
// neither does one held across a stage load (the first step after a load runs before any
// door has marked the player). Enter consumes the buffered UpPress intent, so the same press
// cannot later start a ledge grab / pull from the buffer.
//
// Interruptible, not armored: a hit's flinch (RecoveryAction's bid) evicts it, and leaving
// the floor or the opening (a jump, knockback) ends it — either way DoorEntered is never
// set and nothing travels. It holds the character still through MovementModifiers only.
public class EnterDoorAction : ActionState
{
    // ~26 frames: long enough to read as a step into the dark, short enough not to drag.
    public const float Duration = 0.43f;

    // Above the build holds (8) and Recovery's own 10 so it starts from neutral or a held
    // paint; at 30 an ordinary attack press (passive 30) does not cut it off, a hit does.
    public override int ActivePriority  => 30;
    public override int PassivePriority => 20;

    public override bool LocksFacing => true;

    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    public static int DurationFrames(float dt) => SimFrames.FromSeconds(Duration, dt);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => ab.DoorwayFrames > 0
           && ab.UpJustPressed
           && ctx.GroundedForActions
           && EntryOk(ctx)
           && ctx.Combat?.BlocksAttack != true;

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.FrameInState < DurationFrames(ctx.Dt)
           && ab.DoorwayFrames > 0
           && ctx.GroundedForActions
           && ctx.Combat?.HitstunActive != true;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.Facing       = ab.Facing == 0 ? 1 : ab.Facing;
        ctx.Intents.Consume(IntentType.UpPress, ctx.CurrentFrame, ctx.UpBufferFrames);
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        if (vars.FrameInState >= DurationFrames(ctx.Dt)) ab.DoorEntered = true;
    }

    // Stand still in the doorway: no walking, the floor brakes any drift.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed *= 0f;
        m.MaxAirSpeed  *= 0f;
    }

    // Render-only: how far the character has faded into the dark of the opening, 0..1.
    // Game1 darkens the player's skin by it (SpriteSkin.Draw's shade).
    public const float MaxDarken = 0.85f;
    public static float DarkenFor(ActionState action, in ActionVars vars)
    {
        if (action is not EnterDoorAction) return 0f;
        float u = Math.Clamp(vars.TimeInState / Duration, 0f, 1f);
        return MaxDarken * u * u;   // eases in: the step starts lit, ends in shadow
    }
}
