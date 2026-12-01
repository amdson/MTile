using Microsoft.Xna.Framework;

namespace MTile;

// Pulse / burst lesson pod (Plans/TUTORIAL_PLAN.md §4). Pops when hit - becomes unhittable
// and draws shrunken - and regrows after a fixed delay. SignalActive = currently popped.
// TutorialSignals.Active requires ALL sources on a channel to be active at once, so a
// ring (or a wide row) of these on one channel fires only when every pod is popped in the
// same instant: one pulse or burst, not a sequence of slashes.
//
// Rollback slots: Channel, I0 = frames until regrow (>0 means popped), I1 = regrow delay
// in frames (per instance).
public sealed class TutorialRegrowPod : Entity, ITelegraphSource, ISignalSource
{
    // ── Starting points, tuned by feel ───────────────────────────────────────────
    // Short enough that walking between pods and popping them one by one cannot work.
    public const float DefaultRegrowSeconds = 0.6f;
    private const float Radius      = 10f;
    private const float PoppedScale = 0.35f;

    private static readonly Color Grown  = new(240, 120, 200);
    private static readonly Color Popped = new(120, 70, 110);

    private int _regrowLeft;
    private int _delayFrames;
    private int _channel;

    public override EntityKind Kind => EntityKind.TutorialRegrowPod;
    public int  SignalChannel => _channel;
    public bool SignalActive  => _regrowLeft > 0;
    public bool IsPopped      => _regrowLeft > 0;

    public static TutorialRegrowPod Create(Vector2 pos, int channel, float regrowSeconds = DefaultRegrowSeconds)
        => new(new PhysicsBody(Polygon.CreateRegular(Radius, 10), pos), channel,
               SimFrames.FromSeconds(regrowSeconds, Simulation.FixedDt));

    public static TutorialRegrowPod FromState(in EntityData d, Vector2 pos)
        => new(new PhysicsBody(d.Polygon, pos) { Impact = d.Impact }, d.Tutorial.Channel, d.Tutorial.I1);

    private TutorialRegrowPod(PhysicsBody body, int channel, int delayFrames) : base(body, 1000f)
    {
        _channel     = channel;
        _delayFrames = delayFrames;
        Faction      = Faction.Enemy;
        Rooted       = true;
        GravityScale = 0f;
        Mass         = 8f;
        Color        = Color.Transparent;   // drawn through Telegraph
        Sprite       = new Sprite { Visible = false };
    }

    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (_regrowLeft <= 0) base.PublishHurtboxes(world);
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt)
    {
        if (_regrowLeft > 0) return Vector2.Zero;
        var r = base.OnHit(in hit, in hurt);
        Health      = MaxHealth;
        _regrowLeft = System.Math.Max(1, _delayFrames);
        return r;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        Health = MaxHealth;
        if (_regrowLeft > 0) _regrowLeft--;
    }

    public void Telegraph(TelegraphList t)
    {
        if (_regrowLeft > 0)
            t.Disc(Body.Position, Radius * PoppedScale, Popped);
        else
        {
            t.Disc(Body.Position, Radius, Grown);
            t.Ring(Body.Position, Radius + 2f, Grown * 0.6f, 16);
        }
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.Channel = _channel;
        s.Tutorial.I0 = _regrowLeft;
        s.Tutorial.I1 = _delayFrames;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _channel     = s.Tutorial.Channel;
        _regrowLeft  = s.Tutorial.I0;
        _delayFrames = s.Tutorial.I1;
    }
}
