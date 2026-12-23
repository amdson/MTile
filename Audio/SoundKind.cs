using System;
using System.Text;

namespace MTile;

// The logical sound vocabulary. One entry per *sound*, not per file — variants
// (tile_break_01..06) live under a single kind and are chosen round-robin by the mixer.
//
// Adding a sound is two steps: an entry here, and clips named <stem>_01.ogg.. in
// Assets/Sounds (then `pwsh scripts/sync-sounds.ps1`). The stem is derived from the
// enum name, so there is no second list to keep in sync — HitConnect is "hit_connect".
// A kind with no clips on disk is silent, not an error — the whole bank is optional.
//
// The acquisition list these track is Plans/AUDIO_ASSET_LIST.md.
public enum SoundKind
{
    None = 0,

    // Dev: a generated 440 Hz tone, committed so the mixer can be verified by ear
    // (and pan/pitch checked on the web backend) before any real clip exists.
    DevTone,

    // Tier 1 — the vertical slice.
    TileBreak,
    TilePlace,
    WallScrape,     // loop
    Land,
    Footstep,
    HitConnect,
    Eruption,
    Jump,
    DoubleJump,
    Grunt,        // climb effort
    Throw,        // victim flung by a grab throw — see GameAudio.Throw
    Swing,        // attack whoosh — see GameAudio.Swing
    GuardBlock,   // a LATE guard took part of a hit and broke — see GameAudio.GuardBlock
    GuardParry,   // a PERFECT guard absorbed a hit outright — see GameAudio.GuardParry

    // Tier 3, but already flowing through the presentation seam.
    Respawn,

    // The swing split (GameAudio.SwingKind). Each falls back to the generic Swing set,
    // so a family with no clips of its own still whooshes.
    SwingHeavy,   // combo finishers: GroundSlash3, AirSlash2
    Stab,
    AirHammer,
    DashSlash,
    WhipKick,
    SwipeThrump,  // UpSwipe / BackSwipe: the two-fist blast of force

    Dash,           // DashState entry
    TerrainStrike,  // PresentationKind.TerrainStrike — an attack hit terrain
    ChargedBlast,   // PresentationKind.ChargedBlast — an explosion went off
    ClankMetal,     // PresentationKind.Clank, two blades met
    ClankBlast,     // PresentationKind.Clank, something blunt in the pair
    ClodBurst,      // PresentationKind.MassLand with the body-hit bit — a clod burst on a player/enemy
    WallJump,       // WallJumpingState entry (falls back to Jump until sourced)
    LedgeJump,      // LedgeJumpState entry (falls back to Jump until sourced)
    MassLand,       // PresentationKind.MassLand without body-hit bit — mound landed on terrain
    ShotBurst,      // PresentationKind.ShotBurst — a spitter's shot burst on body/terrain
    GroundBrace,    // loop: grounded movement shoving back against a significant force

    // Combat & movement polish (derivable off snapshotted sim state).
    GuardRetaliate, // GuardRetaliateAction counter slash
    Pulse,          // PulseAction circle shockwave
    Burst,          // BurstAction wind-up shove
    GrabWhiff,      // GrabAction reach/attempt
    GrabLatch,      // GrabbedState entry on victim
    CrushDamage,    // PlayerCharacter.LastCrushFrame / LastWavePinFrame terrain crush
    LedgeGrab,      // LedgeGrabState hand slap on stone
    Tumble,         // TumbleState entry
    SweetSpotPing,  // RecoveryAction.InSweetSpot window opening
    ChargeLoop,     // loop: RecoveryAction LMB charge wind-up

    // Terrain & building loops/cues.
    EruptCharge,    // loop: BlockPaintAction / BuildMeters eruption charge (Ramping/Peak/Overheld)
    PaintHiss,      // loop: BlockPaintAction active granular deposition
    PeelTension,    // loop: BlockGrabAction PeelStrain (0..1)
    PeelSnap,       // LobbedAreaProjectile tear-free snap
    AbsorbHum,      // loop: the absorb heal winding up (AbsorbState), shield up or not

    // World contraptions & enemy lifecycle.
    TutorialPlate,   // TutorialPlate pressed
    TutorialDoor,    // TutorialDoor latched open
    TutorialCrystal, // TutorialCrystal lit
    EnemyDeath,      // EnemyEntity defeated
    BirdCaw,         // DiveBird entering dive-windup telegraph (stop + flap up + caw)

    // Shield & plant cues.
    GuardRaise,      // GuardAction stance up
    SeedPlant,       // Planting a seed (Spitter/Snapper/SiegePod/Thorns/BlockEater)
    SpitterFire,     // SpitterPlant launching SpitProjectile
    SnapperBite,     // SnapperPlant entering Biting phase
    SiegeCharge,     // loop: SiegePodPlant final charge-up rumble
    SiegeBlast,      // SiegePodPlant firing SiegeBlast explosion
    ThornGrow,       // Thorn sprouting, rooting into a block, or spreading rot/spikes
    ThornCrumble,    // Thorn-infested block fracturing and crumbling under rot

    // Ambient outdoor soundscape loops (level-triggered, camera-centered).
    AmbientWind,     // loop: real outdoor wind & rustling leaves/grass recording
    AmbientNature,   // loop: real sunlit woodland/meadow ambience recording

    // Hazard hurt cues.
    SpikeHurt,       // player pricked/damaged by ground/wall spikes
}

public static class SoundKinds
{
    public const int Count = (int)SoundKind.SpikeHurt + 1;

    // Stems, derived once from the enum names: PascalCase -> snake_case. This used to be
    // a hand-maintained parallel array, which silently mis-mapped every kind after the
    // first insertion into the middle of the enum. Deriving them makes that impossible.
    private static readonly string[] _stems = BuildStems();

    private static string[] BuildStems()
    {
        var names = Enum.GetNames(typeof(SoundKind));
        var stems = new string[names.Length];
        var sb = new StringBuilder(24);
        for (int i = 0; i < names.Length; i++)
        {
            sb.Clear();
            string n = names[i];
            for (int c = 0; c < n.Length; c++)
            {
                if (char.IsUpper(n[c]) && c > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(n[c]));
            }
            stems[i] = sb.ToString();
        }
        stems[(int)SoundKind.None] = "";
        return stems;
    }

    public static string Stem(SoundKind k) => _stems[(int)k];

    // Clip fallback: a kind with no clips of its own borrows another's. Land reuses the
    // footsteps (played louder at the call site) — a landing is a heavier version of the
    // same contact, and sharing avoids two copies of the same audio on disk. Cutting a
    // real land_01.ogg later takes over automatically, with no code change.
    public static SoundKind Fallback(SoundKind k) => k switch
    {
        SoundKind.Land => SoundKind.Footstep,
        SoundKind.WallJump or SoundKind.LedgeJump => SoundKind.Jump,
        // Both guard clips are synthesized (scripts/gen-guard-sfx.py). Should either set
        // go missing, a block is still a contact and a parry is still a block, so each
        // borrows the nearest thing rather than going silent.
        SoundKind.GuardBlock => SoundKind.HitConnect,
        SoundKind.GuardParry => SoundKind.GuardBlock,
        // No clank clips are cut yet: a blade clank borrows the parry's metallic ping,
        // a blunt one the explosion boom.
        SoundKind.ClankMetal => SoundKind.GuardParry,
        SoundKind.ClankBlast => SoundKind.ChargedBlast,
        SoundKind.ClodBurst  => SoundKind.ChargedBlast,
        SoundKind.SwingHeavy or SoundKind.Stab or SoundKind.AirHammer or SoundKind.DashSlash or SoundKind.WhipKick or SoundKind.SwipeThrump => SoundKind.Swing,
        SoundKind.GuardRetaliate => SoundKind.SwingHeavy,
        SoundKind.Pulse          => SoundKind.Eruption,
        SoundKind.Burst          => SoundKind.ChargedBlast,
        SoundKind.GrabWhiff      => SoundKind.Swing,
        SoundKind.GrabLatch      => SoundKind.GuardBlock,
        SoundKind.CrushDamage    => SoundKind.HitConnect,
        SoundKind.LedgeGrab      => SoundKind.Land,
        SoundKind.Tumble         => SoundKind.Dash,
        SoundKind.SiegeBlast     => SoundKind.Eruption,
        SoundKind.ThornGrow      => SoundKind.SeedPlant,
        SoundKind.ThornCrumble   => SoundKind.TileBreak,
        SoundKind.SpikeHurt      => SoundKind.Grunt,
        _              => SoundKind.None,
    };

    // Per-frame fire cap for AudioMixer coalescing: excess triggers of the same kind in
    // one rendered frame fold into louder gain + a position centroid instead of stacking
    // identical overlapping copies on the same millisecond.
    public static int MaxPerFrame(SoundKind k) => k switch
    {
        SoundKind.TileBreak or SoundKind.TilePlace
            or SoundKind.ThornGrow or SoundKind.ThornCrumble
            or SoundKind.BirdCaw => 1,
        SoundKind.HitConnect or SoundKind.SpikeHurt or SoundKind.Footstep or SoundKind.ShotBurst => 2,
        _ => 3,
    };

    // True for kinds authored as seamless loops (level-triggered — AUDIO_PLAN.md §2).
    // Drives IsLooped on the voice; a one-shot retires itself, a loop is retired by
    // the frame it stops being sustained.
    public static bool IsLoop(SoundKind k) => k is
        SoundKind.WallScrape or SoundKind.GroundBrace or SoundKind.ChargeLoop
        or SoundKind.EruptCharge or SoundKind.PaintHiss or SoundKind.PeelTension or SoundKind.AbsorbHum
        or SoundKind.SiegeCharge or SoundKind.AmbientWind or SoundKind.AmbientNature;
}
