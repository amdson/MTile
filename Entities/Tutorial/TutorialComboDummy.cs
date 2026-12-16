using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Training dummy for the three-hit ground combo (Plans/TUTORIAL_PLAN.md §4, parcel C).
// Three pips. A player hit removes one; if the next hit does not arrive inside the
// combo window the dummy heals to full instantly. The third hit of an unbroken chain
// defeats it. Defeated, it stays in the sim as an unhittable grey husk (it must not be
// swept: Health never reaches 0) and reports SignalActive on its channel.
//
// Rooted and with a huge Health that is refilled after every hit: no knockback or S3
// launch can move it (Entity.PreStep zeroes a rooted body each step).
//
// One slash = one OnHit: CombatSystem dedupes per (HitId, target) via its alreadyHit set,
// so a multi-frame active window lands exactly once per swing.
//
// Rollback slots (EntityData.Tutorial): Channel = signal channel, I0 = pips left,
// I1 = frames since the last counted hit, B0 = defeated.
public sealed class TutorialComboDummy : Entity, ITelegraphSource, ISignalSource
{
    // ── Starting points, tuned by feel ───────────────────────────────────────────
    public const int   Pips = 3;
    private const float BodyW = 18f, BodyH = 32f;

    // Derivation of the combo window. Slash2/Slash3 become ready for 1.0 s after the
    // previous swing EXITS (GroundSlash1/2.OnExitSetFlags: SetForSeconds(..., 1.0f)),
    // and a chain step can start at any point inside that. The longest hit-to-hit gap a
    // real chain can produce is therefore
    //     (Total - Startup of the swing that landed)   // swing tail until its exit
    //   + 1.0 s                                        // the ready flag's lifetime
    //   + Startup of the next swing                    // click-to-hit
    // taking the larger of the S1->S2 and S2->S3 steps. Past that the flag has expired and
    // the next press is a fresh S1, i.e. a dropped chain - so three separate S1s can only
    // ever be further apart than this window. Hitstop is frame-neutral for the attacker
    // (ConditionState.ShiftExpiries pushes the flag out by the frozen frames), so a
    // hitstop margin is added on top. The 1.0 literal mirrors ActionStates' own literal.
    private const float ComboFlagSeconds = 1.0f;
    private const float HitstopMarginSeconds = 0.2f;
    public static readonly float WindowSeconds =
        ComboFlagSeconds + HitstopMarginSeconds
        + Math.Max(
            (FrameData.GroundSlash1.Total - FrameData.GroundSlash1.Startup) + FrameData.GroundSlash2.Startup,
            (FrameData.GroundSlash2.Total - FrameData.GroundSlash2.Startup) + FrameData.GroundSlash3.Startup);

    private static readonly Color Fresh  = new(200, 150, 90);
    private static readonly Color Husk   = new(110, 110, 110);
    private static readonly Color PipOn  = new(255, 215, 80);
    private static readonly Color PipOff = new(70, 60, 50);

    private int  _pips = Pips;
    private int  _sinceHit;
    private bool _defeated;
    private int  _channel;

    public override EntityKind Kind => EntityKind.TutorialComboDummy;
    public int  SignalChannel => _channel;
    public bool SignalActive  => _defeated;
    public bool Defeated      => _defeated;
    public int  PipsLeft      => _pips;

    // pos = body centre; channel = the signal channel the dummy sources once defeated.
    public static TutorialComboDummy Create(Vector2 pos, int channel = TutorialSignals.NoChannel)
        => new(new PhysicsBody(Polygon.CreateRectangle(BodyW, BodyH), pos), channel);

    public static TutorialComboDummy FromState(in EntityData d, Vector2 pos)
        => new(new PhysicsBody(d.Polygon, pos) { Impact = d.Impact }, d.Tutorial.Channel);

    private TutorialComboDummy(PhysicsBody body, int channel) : base(body, 1000f)
    {
        _channel     = channel;
        Faction      = Faction.Enemy;
        Rooted       = true;
        GravityScale = 0f;
        Mass         = 8f;
        Color        = Fresh;
        Sprite       = new TrainingDummySprite(TrainingDummySprite.Style.Combo, BodyW, BodyH);
    }

    public override void SyncSprite()
    {
        if (Sprite is TrainingDummySprite d) d.SyncFrom(this);
        else base.SyncSprite();
    }

    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (!_defeated) base.PublishHurtboxes(world);
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt)
    {
        if (_defeated) return Vector2.Zero;
        var impulse = base.OnHit(in hit, in hurt);
        Health = MaxHealth;   // damage is cosmetic here; the pips are the real counter
        _pips--;
        _sinceHit = 0;
        if (_pips <= 0) { _pips = 0; _defeated = true; Color = Husk; }
        return impulse;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (_defeated) return;
        if (_pips >= Pips) return;
        if (++_sinceHit > SimFrames.FromSeconds(WindowSeconds, dt)) { _pips = Pips; _sinceHit = 0; }
    }

    public void Telegraph(TelegraphList t)
    {
        var top = Body.Position + new Vector2(0f, -BodyH * 0.5f - 8f);
        for (int i = 0; i < Pips; i++)
        {
            bool on = !_defeated && i < _pips;
            t.Rect(top + new Vector2((i - 1) * 8f, 0f), 5f, on ? PipOn : PipOff);
        }
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.Channel = _channel;
        s.Tutorial.I0 = _pips;
        s.Tutorial.I1 = _sinceHit;
        s.Tutorial.B0 = _defeated;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _channel  = s.Tutorial.Channel;
        _pips     = s.Tutorial.I0;
        _sinceHit = s.Tutorial.I1;
        _defeated = s.Tutorial.B0;
    }
}
