using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The per-context channel membership table (CORRECTOR_CONSOLIDATION_PLAN §3.5)
// — the actuation half of the corrector's capability model, in ONE place.
// Capability is expressed by restricting channels (masks + caps), never by
// casework in the solve: a context that can't do something simply has no
// channel that could do it. Driven by movement state + the coast only — never
// by action state (the movement/action firewall).
//
//   Fold states  (Standing/Falling/Crouched)  → BuildFold.
//   Maneuvers    (the corrector climb family) → BuildManeuver.
//   Non-fold ambient assists keep a redirect-only shape (near-ground grazes)
//                via AmbientCorrector's channel setup.
//
// PHYSICAL SEMANTICS (uniform across contexts): actuation depends on what the
// body can push against.
//   Near the ground (floor within LegReach): LEGS — LegServo (strong push
//     up), Tuck (pull down onto the floor), Redirect (the Thales disc: a
//     plant-and-deflect, only meaningful with ground to push against),
//     Drive/CornerAssist.
//   In flight: AIR CONTROL only — lateral authority plus a TINY vertical
//     nudge. No redirect in flight: momentum cannot be deflected against
//     nothing.
public static class CorrectorChannels
{
    // Fold-stack tuning. LegReach = the standing ground probe's reach
    // (floatHeight + ProbeSlack below the feet = the same distance above the
    // C-space envelope), so "the legs can act" and "StandingState claims the
    // body" are the same condition — Falling never has live legs (decided
    // 2026-08-24; it was HoverDist + 20 = 42 px, and a falling body could
    // hang at leg reach for 25 px of height where Standing was not yet
    // active).
    // Fold-stack leg reach in C-space (above the C-obstacle floor): ~hover (13.0) + 3.5 px,
    // nearly 2× the half-band above hover so flat standing/bumping never flickers while
    // jumping/arcing over a lip stays honestly airborne instead of being caught 9 px high.
    internal const float LegReach    = 16.5f;
    private const float WeakTraction = 800f;             // scenario: deliberately underpowered legs-forward
    // Channel authority caps live in MovementConfig (Fold*Force — the hot-
    // reloadable tuning surface); the constants left here are structural.
    internal const float CatchFadeBand = 60f;   // px/s — catch authority ramps out across
                                               // MaxGroundEngageVnRel ± this window
    private const float RedirectEpsilon = 1e-6f;         // uniqueness regularizer, not a knob

    // Dimensionless channel regularization normalized to a tick-0 hard hinge
    // (HingeWeight · dt⁴ for Force channels). Keeping Weight proportional to dt⁴
    // preserves the hard-row delivery ratio 1 / (1 + relWeight) across step rates
    // (30 vs 60 Hz) instead of collapsing by 16× when dt halves.
    internal const float LegRelWeight      = 0.001f;   // primary vertical actuators (LegServo, Jump, Grip, Slide)
    internal const float DriveRelWeight    = 0.005f;   // horizontal drive & contact push (5× LegServo)
    internal const float TuckRelWeight     = 0.01f;    // downward tuck (10× LegServo, 2× Drive — still 99% on tick 0)
    internal const float RedirectRelWeight = 0.02f;    // plant-and-deflect (4× Drive — yields to primary actuators)

    internal static float ForceWeight(float relWeight, float dt)
    {
        float dt2 = dt * dt;
        return relWeight * PathTracker.HingeWeight * dt2 * dt2;
    }

    // The fold channel stack (the lattice tracker's). Masks come from the
    // resource layer and nothing else (Plans/MOVEMENT_RESOURCE_MODEL.md §3.2):
    // `granted` = the resources available (probes) AND used by the state.
    // Within Hands, each channel needs its own surface (a corner to plant on,
    // a face on its side to shove off) — the hand probes' geometry, held in
    // s.CornerPlant / s.ContactPushLeft / s.ContactPushRight. No channel reads
    // the path. Caps stay velocity-conditioned on the held state.
    // Returns the channel count; slots: 0 LegServo, 1 Drive, 2 Redirect,
    // 3 Tuck, then CornerPlant (if enabled) and ContactPush L/R (if enabled).
    // Drive (plan §9): two-way in x with ONE cap (`driveCap`: grip or slip,
    // times the WalkAccel modifier), built as two unilateral sides so each can
    // stop adding at walk speed: a side's cap is at most the room left this
    // tick between the body's speed relative to the floor in its direction
    // and `walk` — the legs cannot add past walk speed — while the other side
    // (braking) keeps the cap. Not conditioned on the path: the axis is x,
    // the mask is the Legs grant.
    public static int BuildFold(CorrectorScratch s, int n, int dir, float supportVy, MovementResource granted,
                                float driveCap, float vRelX, float walk,
                                int jumpTicks = 0, float jumpRiseCap = 0f)
    {
        var cfg = MovementConfig.Current;
        float LegForce = cfg.FoldLegForce, WalkForce = cfg.FoldDriveForce;
        float TuckForce = cfg.FoldTuckForce;
        float VPushMax = cfg.FoldLegPushFadeSpeed;
        // The rise ceiling every lifting channel obeys: the fastest rise a
        // DELIBERATE jump can author, support-relative (BACKLOG 5.8): the
        // frame's own rise raises the world-frame ceiling on a rising floor.
        float frameRise = MathF.Max(0f, -supportVy);
        float RiseMax = cfg.MaxAssistRiseSpeed + frameRise;
        bool legs  = granted.Has(MovementResource.Legs);
        bool hands = granted.Has(MovementResource.Hands);
        var ch = s.Problem.Channels;

        // Dev/test capability-probing harness: limited channel sets, hot-swapped
        // via movement_config.json "CorrectorScenario" (see MovementConfig).
        switch (cfg.CorrectorScenario)
        {
            // Redirect disc (all ticks, free) + weak forward traction, nothing
            // else: can momentum-steering alone deliver the body onto a ledge?
            case "redirect-traction":
                for (int k = 0; k < n; k++)
                {
                    s.ChannelMask[0][k] = legs;
                    s.ChannelMask[1][k] = true;
                }
                ch[0] = new ChannelDef { Id = CorrectionChannel.Drive,
                    Lever = LeverKind.Force, Weight = 0.05f, AxisOnly = true,
                    Axis = new Vector2(1f, 0f), Cap = WeakTraction, ActiveMask = s.ChannelMask[0] };
                ch[1] = new ChannelDef { Id = CorrectionChannel.Redirect,
                    Lever = LeverKind.VelocityUpdate, Weight = RedirectEpsilon, Redirect = true,
                    ActiveMask = s.ChannelMask[1] };
                return 2;

            // Ground actuation only — no air authority at all: does pure leg
            // servo + traction hold hover and refuse everything aerial?
            case "legs-only":
                for (int k = 0; k < n; k++)
                {
                    s.ChannelMask[0][k] = legs;
                    s.ChannelMask[1][k] = legs;
                    float sepL = MathF.Max(0f, -s.Samples[k].Vel.Y);
                    s.ChannelCap[0][k] = LegForce * Math.Clamp(1f - sepL / VPushMax, 0f, 1f);
                }
                ch[0] = new ChannelDef { Id = CorrectionChannel.LegServo,
                    Lever = LeverKind.Force, Weight = 0.01f, AxisOnly = true, Unilateral = true,
                    Axis = new Vector2(0f, -1f), CapPerTick = s.ChannelCap[0], ActiveMask = s.ChannelMask[0] };
                ch[1] = new ChannelDef { Id = CorrectionChannel.Drive,
                    Lever = LeverKind.Force, Weight = 0.05f, AxisOnly = true,
                    Axis = new Vector2(1f, 0f), Cap = WalkForce, ActiveMask = s.ChannelMask[1] };
                return 2;
        }

        // "full": the whole stack.
        for (int k = 0; k < n; k++)
        {
            s.ChannelMask[0][k] = legs && jumpTicks == 0;                 // LegServo (the jump replaces it)
            s.ChannelMask[1][k] = legs;                                   // Drive
            // Redirect: floor deflection is off while the jump channel owns the takeoff
            // (prevents floor Redirect from cannibalizing running-jump vx into vy);
            // hand corner-plants stay active so ceiling/lip bevels still work mid-jump.
            s.ChannelMask[2][k] = cfg.FoldRedirectEnabled
                                  && ((legs && jumpTicks == 0) || (hands && s.CornerPlant[k]));
            s.ChannelMask[3][k] = legs;                                   // Tuck
            s.ChannelMask[4][k] = legs;                                   // Drive, −x side

            // LegServo cap fades on BOTH velocity senses:
            //  - rising: authority tapers to zero at VPushMax;
            //  - descending: the landing-catch authority dies at
            //    MaxGroundEngageVnRel — a plunge past the gate hits the tiles
            //    RAW, which the impact-materials spec is tuned against.
            float sep = MathF.Max(0f, -(s.Samples[k].Vel.Y - supportVy));
            float catchScale = Math.Clamp(
                (cfg.MaxGroundEngageVnRel + CatchFadeBand - s.Samples[k].Vel.Y)
                    / CatchFadeBand, 0f, 1f);
            s.ChannelCap[0][k] = LegForce * Math.Clamp(1f - sep / VPushMax, 0f, 1f) * catchScale;
        }

        float dt = s.Problem.Dt > 0f ? s.Problem.Dt : Simulation.FixedDt;
        float wLeg   = ForceWeight(LegRelWeight, dt);
        float wDrive = ForceWeight(DriveRelWeight, dt);
        float wTuck  = ForceWeight(TuckRelWeight, dt);

        // LegServo is masked off during jumps (jumpTicks == 0), so it only serves
        // grounded support/step-ups. Cap its rise just below SpringMaxRiseSpeed so
        // standing up from a crouch or low spawn never self-launches into Falling.
        float legRiseCap = MathF.Max(1f, cfg.SpringMaxRiseSpeed - 1f) + frameRise;

        ch[0] = new ChannelDef {   // LegServo: strong, up-only
            Id = CorrectionChannel.LegServo,
            Lever = LeverKind.Force, Weight = wLeg, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, -1f), CapPerTick = s.ChannelCap[0], RiseCap = legRiseCap,
            ActiveMask = s.ChannelMask[0] };
        ch[1] = new ChannelDef {   // Drive, +x side
            Id = CorrectionChannel.Drive,
            Lever = LeverKind.Force, Weight = wDrive, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(1f, 0f), Cap = DriveSideCap(driveCap, walk - vRelX, dt), ActiveMask = s.ChannelMask[1] };
        ch[2] = new ChannelDef {   // Redirect: Thales disc, a bounded plant-and-deflect.
                                   // Grounded/jumping: serves hard rows + soft vertical refs.
                                   // Free-air (!legs && jumpTicks == 0): serves ONLY real
                                   // terrain clearance rows (!row.Reference) so it deflects
                                   // actual corner grazes without cancelling gravity against
                                   // FoldProfile.Fall's level horizontal band.
            Id = CorrectionChannel.Redirect,
            Lever = LeverKind.VelocityUpdate, Weight = RedirectEpsilon, Redirect = true,
            Cap = cfg.FoldRedirectForce,
            // The corner force obeys the launch's ceiling: at a corner the disc
            // converts forward speed into rise, and unbounded that outran the
            // legs' own ceiling.
            RiseCap = RiseMax,
            ActiveMask = s.ChannelMask[2],
            SkipSoftHorizontal = true,
            SkipReference = !legs && jumpTicks == 0 };
        ch[3] = new ChannelDef {   // Tuck: down-only (legs pull down)
            Id = CorrectionChannel.Tuck,
            Lever = LeverKind.Force, Weight = wTuck, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, 1f), Cap = TuckForce, ActiveMask = s.ChannelMask[3] };
        ch[4] = new ChannelDef {   // Drive, −x side (the same cap)
            Id = CorrectionChannel.Drive,
            Lever = LeverKind.Force, Weight = wDrive, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(-1f, 0f), Cap = DriveSideCap(driveCap, walk + vRelX, dt), ActiveMask = s.ChannelMask[4] };
        return AddJump(s, n, jumpTicks, jumpRiseCap,
            AddContactPush(s, n, dir, hands, AddCornerPlant(s, n, hands, 5)));
    }

    // The jump channel (Plans/MOVEMENT_RESOURCE_MODEL.md §11): up-only, capped
    // at JumpPushForce, never taking the rise past `riseCap` (the top speed
    // relative to the launch surface — the RiseCap mechanism, so it sustains
    // the top speed against gravity and fades as the rise approaches it).
    // Gated at creation only: live on the ticks the hold has left, whatever
    // the environment. Priced like the legs it replaces.
    private static int AddJump(CorrectorScratch s, int n, int jumpTicks, float riseCap, int slot)
    {
        if (jumpTicks <= 0) return slot;
        float dt = s.Problem.Dt > 0f ? s.Problem.Dt : Simulation.FixedDt;
        for (int k = 0; k < n; k++) s.ChannelMask[slot][k] = k < jumpTicks;
        s.Problem.Channels[slot] = new ChannelDef {
            Id = CorrectionChannel.Jump,
            Lever = LeverKind.Force, Weight = ForceWeight(LegRelWeight, dt), AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, -1f), Cap = MovementConfig.Current.JumpPushForce, RiseCap = riseCap,
            ActiveMask = s.ChannelMask[slot] };
        return slot + 1;
    }

    // A Drive side's cap: the one cap, but never more than adds `room` px/s
    // (the speed left before walk speed in that direction) this tick.
    private static float DriveSideCap(float cap, float room, float dt)
        => dt > 0f ? MathF.Max(0f, MathF.Min(cap, room / dt)) : 0f;

    // Contact push: an airborne hand shove off an exposed wall face or lower
    // corner within hand reach (MarkContactPush). Two unilateral lateral
    // channels — each surface can only push the body AWAY from itself, so
    // between two (a 1-wide hole's corners) the solve can only center. The
    // anti-autopilot rule holds: the side that would push AGAINST a held
    // direction is masked, so a body pressed into a wall stays on it (the
    // wall rows otherwise shoved a held wall slide off its face, and it fell
    // at 121 px/s instead of the slide's 80). Neutral, both sides. Lateral only:
    // it never adds rise or brakes a fall. The solve decides when — the
    // wall rows and the path band — never a centering rule. Cap 0 → omitted.
    private static int AddContactPush(CorrectorScratch s, int n, int dir, bool hands, int slot)
    {
        float cap = MovementConfig.Current.FoldContactPushForce;
        if (cap <= 0f) return slot;
        float dt = s.Problem.Dt > 0f ? s.Problem.Dt : Simulation.FixedDt;
        float wPush = ForceWeight(DriveRelWeight, dt);
        var ch = s.Problem.Channels;
        ch[slot] = new ChannelDef {
            Id = CorrectionChannel.ContactPushLeft,
            Lever = LeverKind.Force, Weight = wPush, AxisOnly = true, Unilateral = true,
            SkipSoftHorizontal = true,
            Axis = new Vector2(-1f, 0f), Cap = cap, ActiveMask = s.ChannelMask[slot] };
        ch[slot + 1] = new ChannelDef {
            Id = CorrectionChannel.ContactPushRight,
            Lever = LeverKind.Force, Weight = wPush, AxisOnly = true, Unilateral = true,
            SkipSoftHorizontal = true,
            Axis = new Vector2(1f, 0f), Cap = cap, ActiveMask = s.ChannelMask[slot + 1] };
        for (int k = 0; k < n; k++)
        {
            s.ChannelMask[slot][k]     = hands && s.ContactPushLeft[k]  && dir <= 0;
            s.ChannelMask[slot + 1][k] = hands && s.ContactPushRight[k] && dir >= 0;
        }
        return slot + 2;
    }

    // Wall-shove reach (center → exposed vertical face): arm reach ahead of facing
    // (~6 px past HalfW = 5.04), tight shoulder-brush behind (~2.5 px past HalfW) so
    // 1-wide shafts still center cleanly without ghost-pushing off walls behind the back.
    public const float ContactPushFrontReach = 11f;
    public const float ContactPushBackReach  = 7.5f;

    // Scalar contact-push surface scan: is an EXPOSED vertical tile face
    // (open on the body's side) within facing-aware hand/shoulder reach of `pos`?
    // A face on the right lets the body push left, and vice versa.
    public static void CheckContactPush(ChunkMap chunks, Vector2 pos, out bool pushLeft, out bool pushRight,
                                        int facing = 0)
    {
        pushLeft = pushRight = false;
        float rLeftFace  = facing < 0 ? ContactPushFrontReach : facing > 0 ? ContactPushBackReach  : ContactPushFrontReach;
        float rRightFace = facing > 0 ? ContactPushFrontReach : facing < 0 ? ContactPushBackReach  : ContactPushFrontReach;
        float rMax = MathF.Max(rLeftFace, rRightFace);
        float rLeft2  = rLeftFace  * rLeftFace;
        float rRight2 = rRightFace * rRightFace;
        const float ts = Chunk.TileSize;
        int gx0 = (int)MathF.Floor((pos.X - rMax) / ts), gx1 = (int)MathF.Ceiling((pos.X + rMax) / ts) - 1;
        int gy0 = (int)MathF.Floor((pos.Y - rMax) / ts), gy1 = (int)MathF.Ceiling((pos.Y + rMax) / ts) - 1;
        for (int gy = gy0; gy <= gy1; gy++)
        {
            float y0 = gy * ts, y1 = y0 + ts;
            float dy = pos.Y < y0 ? y0 - pos.Y : pos.Y > y1 ? pos.Y - y1 : 0f;
            float dy2 = dy * dy;
            if (dy2 > rMax * rMax) continue;
            for (int gx = gx0; gx <= gx1; gx++)
            {
                if (!chunks.IsSolidCell(gx, gy)) continue;
                float faceR = gx * ts + ts, faceL = gx * ts;
                // Right face of tile on body's LEFT → shove right (uses rLeftFace).
                if (!pushRight && faceR < pos.X
                    && (pos.X - faceR) * (pos.X - faceR) + dy2 <= rLeft2
                    && !chunks.IsSolidCell(gx + 1, gy))
                    pushRight = true;
                // Left face of tile on body's RIGHT → shove left (uses rRightFace).
                if (!pushLeft && faceL > pos.X
                    && (faceL - pos.X) * (faceL - pos.X) + dy2 <= rRight2
                    && !chunks.IsSolidCell(gx - 1, gy))
                    pushLeft = true;
                if (pushLeft && pushRight) return;
            }
        }
    }

    public static void MarkContactPush(ChunkMap chunks, CoastSample[] samples, int n,
                                       bool[] outLeft, bool[] outRight, int facing = 0)
    {
        for (int k = 0; k < n; k++)
            CheckContactPush(chunks, samples[k].Pos, out outLeft[k], out outRight[k], facing);
    }

    // TEMP EXPERIMENT: an UNRESTRICTED 2D force channel at convex-corner plant
    // ticks (MarkCornerPlants) — no axis, no unilateral rule, no soft-row skip.
    // Deliberately breaks the anti-autopilot structure to see what a corner
    // plant could do with arbitrary authority. Cap 0 → channel omitted.
    private static int AddCornerPlant(CorrectorScratch s, int n, bool hands, int slot)
    {
        float cap = MovementConfig.Current.FoldCornerPlantForce;
        if (cap <= 0f) return slot;
        for (int k = 0; k < n; k++)
            s.ChannelMask[slot][k] = hands && s.CornerPlant[k];
        s.Problem.Channels[slot] = new ChannelDef {
            Id = CorrectionChannel.CornerPlant,
            Lever = LeverKind.Force, Weight = 0.05f,
            Cap = cap, RiseCap = MovementConfig.Current.MaxAssistRiseSpeed,
            ActiveMask = s.ChannelMask[slot] };
        return slot + 1;
    }

    // The maneuver channel set — the same physical semantics as the fold,
    // shaped for a committed arc: near the ground (approach/landing, and the
    // guided coast marks these with its spring-engagement flag) the legs act
    // (LegServo/Tuck/Redirect); in flight, air control only (two-sided lateral
    // — a committed maneuver may pull BACK toward its line, best-effort
    // mid-commitment is the maneuver contract — plus the tiny vertical nudge).
    // No Drive: the maneuver's authored guided feedforward owns x propulsion;
    // the solver corrects around it.
    public static int BuildManeuver(CorrectorScratch s, int n, int rowCount, int dir,
                                    float entrySpeed)
    {
        var cfg = MovementConfig.Current;
        var ch = s.Problem.Channels;
        // Speed-cap principle (movement_todo #5): a committed maneuver may
        // MAINTAIN its entry speed but never add beyond it — forward lateral
        // authority fades to zero as vx-along-dir approaches the cap
        // (velocity-conditioned per-tick caps frozen from the coast, the
        // LegServo idiom). Backward (damping toward the reference) stays
        // unrestricted — slowing an overshoot is always legal.
        float vxCap = MathF.Max(cfg.MaxWalkSpeed, entrySpeed);
        const float VxFadeBand = 25f;
        for (int k = 0; k < n; k++)
        {
            bool near = !float.IsPositiveInfinity(s.Samples[k].FloorY)
                        && s.Samples[k].FloorY - s.Samples[k].Pos.Y <= LegReach;
            s.ChannelMask[0][k] = near;    // LegServo
            // Redirect: near ground + dynamic, or corner-plant (BuildFold's note).
            s.ChannelMask[2][k] = (near || s.CornerPlant[k]) && !s.Samples[k].Grounded;
            s.ChannelMask[3][k] = near;    // Tuck
            s.ChannelMask[4][k] = !near;   // AirLateral forward (fade-capped)
            s.ChannelMask[5][k] = !near;   // AirLateral backward (damping)
            s.ChannelMask[6][k] = !near;   // AirVertical
            float sep = MathF.Max(0f, -s.Samples[k].Vel.Y);
            s.ChannelCap[0][k] = cfg.FoldLegForce * Math.Clamp(1f - sep / cfg.FoldLegPushFadeSpeed, 0f, 1f);
            float vAlong = dir * s.Samples[k].Vel.X;
            s.ChannelCap[4][k] = cfg.FoldAirLateralForce
                * Math.Clamp((vxCap - vAlong) / VxFadeBand, 0f, 1f);
        }
        // CornerAssist: near hard rows (the lip) — lift-only.
        for (int k = 0; k < n; k++) s.ChannelMask[1][k] = false;
        for (int j = 0; j < rowCount; j++)
        {
            if (s.Rows[j].HingeScale < 1f || s.Rows[j].Reference) continue;
            for (int k = Math.Max(0, s.Rows[j].Tick - 2); k <= Math.Min(n - 1, s.Rows[j].Tick + 2); k++)
                s.ChannelMask[1][k] = true;
        }
        // Feature-anchored redirect: same rule as BuildFold — any non-floor
        // hard row (wall face, lip underside) is a plantable anchor for
        // airborne ticks.
        for (int j = 0; j < rowCount; j++)
        {
            if (s.Rows[j].HingeScale < 1f || s.Rows[j].Reference || s.Rows[j].Normal.Y < -0.3f) continue;
            for (int k = Math.Max(0, s.Rows[j].Tick - 2); k <= Math.Min(n - 1, s.Rows[j].Tick + 2); k++)
                if (!s.Samples[k].Grounded) s.ChannelMask[2][k] = true;
        }

        ch[0] = new ChannelDef {   // LegServo
            Id = CorrectionChannel.LegServo,
            Lever = LeverKind.Force, Weight = 0.01f, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, -1f), CapPerTick = s.ChannelCap[0], ActiveMask = s.ChannelMask[0] };
        ch[1] = new ChannelDef {   // CornerAssist (lip lift)
            Id = CorrectionChannel.CornerAssist,
            Lever = LeverKind.Force, Weight = 0.5f, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, -1f), Cap = cfg.FoldCornerForce, ActiveMask = s.ChannelMask[1] };
        ch[2] = new ChannelDef {   // Redirect (plant-and-deflect, near ground)
            Id = CorrectionChannel.Redirect,
            Lever = LeverKind.VelocityUpdate, Weight = RedirectEpsilon, Redirect = true,
            // Forward-bounded (movement_todo #5): a deflection may keep the
            // speed the maneuver arrived with but never grow forward speed
            // past the cap — that's how the disc was minting 175 px/s vx from
            // hop energy. Fold redirects stay unbounded (redirect-traction is
            // the ambient layer's feature, pinned by its own scenarios).
            ForwardAxis = new Vector2(dir, 0f), ForwardCap = vxCap,
            ActiveMask = s.ChannelMask[2] };
        ch[3] = new ChannelDef {   // Tuck (near ground)
            Id = CorrectionChannel.Tuck,
            Lever = LeverKind.Force, Weight = 0.5f, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, 1f), Cap = cfg.FoldTuckForce, ActiveMask = s.ChannelMask[3] };
        ch[4] = new ChannelDef {   // AirLateral forward: fades out at the vx cap
            Id = CorrectionChannel.AirLateral,
            Lever = LeverKind.Force, Weight = 0.05f, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(dir, 0f), CapPerTick = s.ChannelCap[4], ActiveMask = s.ChannelMask[4] };
        ch[5] = new ChannelDef {   // AirLateral backward: unrestricted damping
            Id = CorrectionChannel.AirLateralBack,
            Lever = LeverKind.Force, Weight = 0.05f, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(-dir, 0f), Cap = cfg.FoldAirLateralForce, ActiveMask = s.ChannelMask[5] };
        ch[6] = new ChannelDef {   // AirVertical: tiny two-sided nudge in flight
            Id = CorrectionChannel.AirVertical,
            Lever = LeverKind.Force, Weight = 0.2f, AxisOnly = true,
            Axis = new Vector2(0f, 1f), Cap = cfg.FoldAirVerticalForce, ActiveMask = s.ChannelMask[6] };
        int count = AddCornerPlant(s, n, true, 7);
        for (int k = 0; k < n && count > 7; k++) s.ChannelMask[7][k] &= !s.Samples[k].Grounded;
        return count;
    }

    // Hand-plant reach for convex-corner redirect anchors (body center →
    // corner point): ~10 px arm reach past HalfW (5.04 px), deliberately shorter
    // than LegReach (16.5 px) and directional along Facing — a plant is a forward
    // touch, never grabbing a shelf 20 px away or behind the character's back.
    public const float CornerPlantReach = 15f;

    // Convex-corner plant scan (cave-mouth entry, movement_todo #2): the
    // This scan marks airborne predicted ticks
    // within hand reach of a CONVEX tile corner — a solid tile whose
    // underside, one side, and that diagonal are all open (the lip's
    // lower-left/right corner; never a flat wall face, never a slab run) —
    // as plantable: BuildFold/BuildManeuver expose the Redirect disc there.
    //
    // risingLips (the lattice tracker, 2026-09-30): a RISING tick may plant
    // too, but only on a corner above the body's center — a ceiling lip. A
    // body that meets a corridor mouth too high meets it rising (that is why
    // it is high), and the lip is the one thing it can push down against;
    // the descending-only rule below is about corners underfoot (bump-hops,
    // ledges), which a lip above the head is not. The mirror holds for a
    // DESCENDING tick: only corners at or below the center.
    public static bool HasCornerPlant(ChunkMap chunks, Vector2 pos, Vector2 vel,
                                      bool grounded, bool risingLips = false, int facing = 0)
    {
        const float R = CornerPlantReach;
        const float r2 = R * R;
        float plunge = MovementConfig.Current.MaxGroundEngageVnRel;
        // A hand-plant is a DESCENDING maneuver (unless risingLips allows lips above center);
        // plunging ticks can't plant at all (impact honesty).
        bool rising = vel.Y <= 0f;
        if (grounded || (rising && !risingLips) || vel.Y > plunge)
            return false;
        const float ts = Chunk.TileSize;
        int gx0 = (int)MathF.Floor((pos.X - R) / ts), gx1 = (int)MathF.Ceiling((pos.X + R) / ts) - 1;
        int gy0 = (int)MathF.Floor((pos.Y - R) / ts), gy1 = (int)MathF.Ceiling((pos.Y + R) / ts) - 1;
        for (int gy = gy0; gy <= gy1; gy++)
        {
            float cornerY = gy * ts + ts;
            if (rising && cornerY >= pos.Y) continue;
            if (!rising && cornerY < pos.Y) continue;
            float dy = pos.Y - cornerY;
            float dy2 = dy * dy;
            if (dy2 > r2) continue;
            for (int gx = gx0; gx <= gx1; gx++)
            {
                if (!chunks.IsSolidCell(gx, gy)) continue;
                if (chunks.IsSolidCell(gx, gy + 1)) continue;   // underside must be open
                float cornerXL = gx * ts;
                float dxL = pos.X - cornerXL;
                if ((facing == 0 || facing * (cornerXL - pos.X) >= -2f)
                    && dxL * dxL + dy2 <= r2
                    && !chunks.IsSolidCell(gx - 1, gy) && !chunks.IsSolidCell(gx - 1, gy + 1))
                    return true;
                float cornerXR = gx * ts + ts;
                float dxR = pos.X - cornerXR;
                if ((facing == 0 || facing * (cornerXR - pos.X) >= -2f)
                    && dxR * dxR + dy2 <= r2
                    && !chunks.IsSolidCell(gx + 1, gy) && !chunks.IsSolidCell(gx + 1, gy + 1))
                    return true;
            }
        }
        return false;
    }

    public static void MarkCornerPlants(ChunkMap chunks, CoastSample[] samples, int n,
                                        bool[] outMask, bool risingLips = false, int facing = 0)
    {
        for (int k = 0; k < n; k++)
            outMask[k] = HasCornerPlant(chunks, samples[k].Pos, samples[k].Vel, samples[k].Grounded, risingLips, facing);
    }

    // The grip channel set — hands on a gripped corner, the ledge family's
    // actuator as the legs are the fold's. Four unilateral channels:
    //   LIFT  up (the pull-up below the lip, the press above it);
    //   PULL  over the lip, along overDir;
    //   HOLD  tension toward the corner — the hands keep hold of it. Below
    //         the lip that is up and in; once the body is above the corner it
    //         is DOWN and in, which is what stops a pull that arrives at the
    //         crest still rising (nothing else can push down there, and the
    //         band would have no actuator to answer it);
    //   BRACE away from the wall — the feet pushing off its face, so only
    //         while the body is still below the lip. Without it nothing could
    //         undo drift INTO the wall (HOLD pulls that way from below): the
    //         body ground up the corner, and the band, with no actuator to
    //         answer it, choked the lift until the pull timed out.
    // Each is capped (LipLiftForce for the two arm-strength channels,
    // LipPushForce for the over-the-lip push) and FADES to zero as the body's
    // speed approaches `pace` along that channel's own axis OR along the path
    // (PaceFade, whichever binds first) — the LegServo / BuildManeuver idiom:
    // the arms cannot push faster than the pace, but never brake speed the
    // body arrived with. The axis term: at a crest the path runs flat, and a
    // path-speed fade alone left the lift at full authority on a body already
    // rising past the lip. The path term: the channels' diagonals (HOLD) add
    // to the axis pushes, and a climb's arc ran at ~1.5× the pace without it.
    // Active while the corner is within arm's reach. Returns the channel count.
    public const float GripReach     = 3f * PlayerCharacter.Radius;
    public const float SpeedFadeBand = 25f;   // px/s — pace-fade window (BuildManeuver's VxFadeBand)

    public static bool InGripReach(Vector2 pos, Vector2 corner)
        => Vector2.DistanceSquared(pos, corner) <= GripReach * GripReach;

    // HOLD's axis from a held position: toward the corner (zero at the corner).
    public static Vector2 GripHoldAxis(Vector2 pos, Vector2 corner)
    {
        var d = corner - pos;
        return d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : Vector2.Zero;
    }

    public static int BuildGrip(CorrectorScratch s, int n, Vector2 corner, int overDir,
                                Vector2 pathDir, float pace)
    {
        var cfg = MovementConfig.Current;
        // Held state (every tick's sample is the body's current state), so
        // one axis serves the horizon, as the masks and caps do.
        var hold = GripHoldAxis(s.Samples[0].Pos, corner);
        for (int k = 0; k < n; k++)
        {
            bool reach = InGripReach(s.Samples[k].Pos, corner);
            var v = s.Samples[k].Vel;
            s.ChannelMask[0][k] = reach;
            s.ChannelMask[1][k] = reach;
            s.ChannelMask[2][k] = reach && hold != Vector2.Zero;
            s.ChannelMask[3][k] = reach && s.Samples[k].Pos.Y > corner.Y;
            s.ChannelCap[0][k] = cfg.LipLiftForce * PaceFade(pace, v, new Vector2(0f, -1f), pathDir);
            s.ChannelCap[1][k] = cfg.LipPushForce * PaceFade(pace, v, new Vector2(overDir, 0f), pathDir);
            s.ChannelCap[2][k] = cfg.LipLiftForce * PaceFade(pace, v, hold, pathDir);
            s.ChannelCap[3][k] = cfg.LipPushForce * PaceFade(pace, v, new Vector2(-overDir, 0f), pathDir);
        }
        float dt = s.Problem.Dt > 0f ? s.Problem.Dt : Simulation.FixedDt;
        float wGrip = ForceWeight(LegRelWeight, dt);
        var ch = s.Problem.Channels;
        ch[0] = new ChannelDef {
            Id = CorrectionChannel.GripLift,
            Lever = LeverKind.Force, Weight = wGrip, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, -1f), CapPerTick = s.ChannelCap[0], ActiveMask = s.ChannelMask[0] };
        ch[1] = new ChannelDef {
            Id = CorrectionChannel.GripPull,
            Lever = LeverKind.Force, Weight = wGrip, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(overDir, 0f), CapPerTick = s.ChannelCap[1], ActiveMask = s.ChannelMask[1] };
        ch[2] = new ChannelDef {
            Id = CorrectionChannel.GripHold,
            Lever = LeverKind.Force, Weight = wGrip, AxisOnly = true, Unilateral = true,
            Axis = hold, CapPerTick = s.ChannelCap[2], ActiveMask = s.ChannelMask[2] };
        ch[3] = new ChannelDef {
            Id = CorrectionChannel.GripBrace,
            Lever = LeverKind.Force, Weight = wGrip, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(-overDir, 0f), CapPerTick = s.ChannelCap[3], ActiveMask = s.ChannelMask[3] };
        return 4;
    }

    // The slide channel set — feet on a platform the body is slipping off
    // (DropdownState): LEGS up and TUCK down while the floor is in leg reach
    // (the band's two vertical sides — lesson 1 of the unification plan), and
    // DRIVE along the slide, unilateral. The movers fade at `pace` along their
    // own axis AND along the path (pathDir), whichever binds first
    // (PaceFade) — so the feet never push the body faster than the authored
    // pace and never brake a faster entry. Unfaded, the tuck yanked the body
    // off the edge at twice the old exit speed; faded per axis only, the
    // diagonal slip-off reached the pace on both axes (√2 × pace). Off the
    // floor: nothing — the fold's "no actuators in free air".
    // Caps are the fold's (FoldLegForce with its push fade, FoldTuckForce,
    // FoldDriveForce). Returns the channel count.
    public static int BuildSlide(CorrectorScratch s, int n, int dir, Vector2 pathDir, float pace)
    {
        var cfg = MovementConfig.Current;
        for (int k = 0; k < n; k++)
        {
            bool near = IsNearFloor(s.Samples[k]);
            var v = s.Samples[k].Vel;
            s.ChannelMask[0][k] = near;
            s.ChannelMask[1][k] = near;
            s.ChannelMask[2][k] = near;
            s.ChannelCap[0][k] = cfg.FoldLegForce * Math.Clamp(1f - MathF.Max(0f, -v.Y) / cfg.FoldLegPushFadeSpeed, 0f, 1f);
            s.ChannelCap[1][k] = cfg.FoldTuckForce  * PaceFade(pace, v, new Vector2(0f, 1f), pathDir);
            s.ChannelCap[2][k] = cfg.FoldDriveForce * PaceFade(pace, v, new Vector2(dir, 0f), pathDir);
        }
        float dt = s.Problem.Dt > 0f ? s.Problem.Dt : Simulation.FixedDt;
        float wSlide = ForceWeight(LegRelWeight, dt);
        var ch = s.Problem.Channels;
        ch[0] = new ChannelDef {
            Id = CorrectionChannel.LegServo,
            Lever = LeverKind.Force, Weight = wSlide, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, -1f), CapPerTick = s.ChannelCap[0], ActiveMask = s.ChannelMask[0] };
        ch[1] = new ChannelDef {
            Id = CorrectionChannel.Tuck,
            Lever = LeverKind.Force, Weight = wSlide, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(0f, 1f), CapPerTick = s.ChannelCap[1], ActiveMask = s.ChannelMask[1] };
        ch[2] = new ChannelDef {
            Id = CorrectionChannel.Drive,
            Lever = LeverKind.Force, Weight = wSlide, AxisOnly = true, Unilateral = true,
            Axis = new Vector2(dir, 0f), CapPerTick = s.ChannelCap[2], ActiveMask = s.ChannelMask[2] };
        return 3;
    }

    // The fold's "legs can act" test on a held sample: floor within LegReach.
    public static bool IsNearFloor(in CoastSample sample)
        => !float.IsPositiveInfinity(sample.FloorY) && sample.FloorY - sample.Pos.Y <= LegReach;

    private static float Fade(float pace, float speedAlong)
        => Math.Clamp((pace - speedAlong) / SpeedFadeBand, 0f, 1f);

    // A path actuator's pace fade: no channel pushes the body past the pace in
    // any direction it pushes. It fades (the tightest of):
    //   - on its own axis;
    //   - on each WORLD axis its push has a component along — a diagonal (the
    //     grip's HOLD) must not add x or y speed past the pace the axis-aligned
    //     channels respect (it ran a fast vault to 200 px/s of x past a 150 entry);
    //   - on the PATH, if it pushes along it (axis · pathDir > 0) — per-axis alone
    //     lets a diagonal path run at √2 × pace.
    // A channel pointing across or against the path only answers the band, which
    // adds no path speed: fading it on path speed switched off the climb's HOLD
    // exactly when a vault, moving at pace over the top, needed it to come down
    // onto the step. The axis terms keep a flat crest's lift honest (BuildGrip).
    private static float PaceFade(float pace, Vector2 v, Vector2 axis, Vector2 pathDir)
    {
        float fade = Fade(pace, Vector2.Dot(v, axis));
        if (MathF.Abs(axis.X) > 1e-3f) fade = MathF.Min(fade, Fade(pace, MathF.Sign(axis.X) * v.X));
        if (MathF.Abs(axis.Y) > 1e-3f) fade = MathF.Min(fade, Fade(pace, MathF.Sign(axis.Y) * v.Y));
        if (Vector2.Dot(axis, pathDir) > 0f) fade = MathF.Min(fade, Fade(pace, Vector2.Dot(v, pathDir)));
        return fade;
    }

    // Cross-frame Δ-anchor leak shared by every corrector loop: continuity
    // without DC memory (a full-strength anchor lets a force channel sustain
    // thrust with no remaining demand).
    public const float AnchorLeak = 0.7f;

    // Per-tick total δv of the solved plan (velocity-update z is a δv; force z
    // contributes z·dt), summed across channels into s.TickDv.
    public static void ComputeTickDv(CorrectorScratch s, CorrectionProblem p, int n, float dt)
    {
        Span<double> sx = stackalloc double[n];
        Span<double> sy = stackalloc double[n];
        for (int c = 0; c < p.ChannelCount; c++)
        {
            bool vu = p.Channels[c].Lever == LeverKind.VelocityUpdate;
            int baseIdx = c * n;
            for (int k = 0; k < n; k++)
            {
                var zk = s.Z[baseIdx + k];
                sx[k] += vu ? zk.X : (double)zk.X * dt;
                sy[k] += vu ? zk.Y : (double)zk.Y * dt;
            }
        }
        for (int k = 0; k < n; k++) s.TickDv[k] = new Vector2((float)sx[k], (float)sy[k]);
    }
}
