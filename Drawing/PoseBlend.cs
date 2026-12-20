using System;

namespace MTile;

// Render-side cross-fade between the discrete poses of a code-built figure (PrismArt,
// QuillbackArt, ZeusArt): the owning sprite calls Set with the pose its entity's state
// implies every rendered frame and Advance from Sprite.Update. Pose/Prev/Blend feed the
// art builder's PrevPose → Pose lerp, so a phase change eases over `seconds` instead of
// popping. Changing pose mid-blend restarts from the pose that was being blended TO
// (a small pop, kept on purpose: tracking a three-way blend buys nothing at 1x).
// Render-only and wall-clock driven; nothing here is sim state.
public struct PoseBlend
{
    public int   Pose;
    public int   Prev;
    public float Blend;
    private float _seconds;
    private bool  _started;

    public void Set(int pose, float seconds)
    {
        if (!_started) { _started = true; Pose = Prev = pose; Blend = 1f; return; }
        if (pose == Pose) return;
        Prev     = Pose;
        Pose     = pose;
        Blend    = 0f;
        _seconds = seconds;
    }

    public void Advance(float dt)
    {
        if (Blend >= 1f) return;
        Blend = _seconds <= 1e-4f ? 1f : MathF.Min(1f, Blend + dt / _seconds);
    }
}

// An entity sprite that reads its owner's public state each rendered frame. Enemies
// built from a blueprint (BlueprintEnemy) have no subclass to override SyncSprite in,
// so BlueprintEnemy.SyncSprite hands itself to any sprite implementing this; a sprite
// must only READ the enemy (render-only).
public interface IEnemySpriteSync
{
    void Sync(EnemyEntity owner);
}
