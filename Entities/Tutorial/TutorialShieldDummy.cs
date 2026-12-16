using Microsoft.Xna.Framework;

namespace MTile;

// Training dummy for parry -> retaliate (Plans/TUTORIAL_PLAN.md §4, parcel C). Ignores
// every hit except one that carries Hitbox.StunSeconds > 0 - the guard-retaliate slash
// is the one slash that stuns (StunSeconds => DefaultStunSeconds) - which defeats it.
// Ignored hits decline like WardenEnemy's armor: no damage, no knockback, but the
// authored impulse is echoed back so the attacker gets a clank recoil.
// Defeated, it stays as an unhittable husk and reports SignalActive.
//
// Rollback slots: Channel = signal channel, B0 = defeated.
public sealed class TutorialShieldDummy : Entity, ITelegraphSource, ISignalSource
{
    private const float BodyW = 18f, BodyH = 32f;
    private const float ShieldRingRadius = 24f;   // starting point

    private static readonly Color Shielded = new(90, 140, 200);
    private static readonly Color Husk     = new(110, 110, 110);

    private bool _defeated;
    private int  _channel;
    // Render-only clank recoil stamp (never read by sim or snapshots).
    private int     _clankGen;
    private Vector2 _clankDir;

    public override EntityKind Kind => EntityKind.TutorialShieldDummy;
    public int  SignalChannel => _channel;
    public bool SignalActive  => _defeated;
    public bool Defeated      => _defeated;

    public static TutorialShieldDummy Create(Vector2 pos, int channel = TutorialSignals.NoChannel)
        => new(new PhysicsBody(Polygon.CreateRectangle(BodyW, BodyH), pos), channel);

    public static TutorialShieldDummy FromState(in EntityData d, Vector2 pos)
        => new(new PhysicsBody(d.Polygon, pos) { Impact = d.Impact }, d.Tutorial.Channel);

    private TutorialShieldDummy(PhysicsBody body, int channel) : base(body, 1000f)
    {
        _channel     = channel;
        Faction      = Faction.Enemy;
        Rooted       = true;
        GravityScale = 0f;
        Mass         = 8f;
        Color        = Shielded;
        Sprite       = new TrainingDummySprite(TrainingDummySprite.Style.Shield, BodyW, BodyH);
    }

    public override void SyncSprite()
    {
        if (Sprite is TrainingDummySprite d) d.SyncFrom(this, _clankGen, _clankDir);
        else base.SyncSprite();
    }

    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (!_defeated) base.PublishHurtboxes(world);
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt)
    {
        if (_defeated) return Vector2.Zero;
        if (hit.StunSeconds <= 0f)
        {
            _clankGen++;
            _clankDir = hit.KnockbackImpulse.LengthSquared() > 1e-4f
                ? Vector2.Normalize(hit.KnockbackImpulse) : new Vector2(1f, 0f);
            return hit.KnockbackImpulse;   // clank: decline, echo the recoil
        }
        var impulse = base.OnHit(in hit, in hurt);
        Health = MaxHealth;
        _defeated = true;
        Color = Husk;
        return impulse;
    }

    public void Telegraph(TelegraphList t)
    {
        if (!_defeated) t.Ring(Body.Position, ShieldRingRadius, Shielded * 0.7f, 20, 2f);
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.Channel = _channel;
        s.Tutorial.B0 = _defeated;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _channel  = s.Tutorial.Channel;
        _defeated = s.Tutorial.B0;
    }
}
