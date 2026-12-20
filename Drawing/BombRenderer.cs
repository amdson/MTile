using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Draws the TNT explosive (TntExplosive, and the one held in TntSummonAction's hands)
// as the code-built bomb in BombArt, through DrawContext.FillTriangles. Render-only:
// reads public sim state after Step, writes nothing back. Game1 calls Draw right after
// TelegraphRenderer, so the bomb sits on top of its own danger ring / charge arc / aim
// line — the same layering the old telegraph-built pinecone had.
//
// The visual parameters (blink tempo, pre-detonation swell, heat tint) are pure functions
// of the explosive's snapshotted state, exposed as LiveState / HeldState so the spore
// emitter (CosmeticUpdateSystem) and tests read the same numbers the renderer draws.
public sealed class BombRenderer
{
    private readonly Vector2[] _verts  = new Vector2[BombArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[BombArt.MaxTriangles];

    public void Draw(DrawContext ctx, Simulation sim)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not TntExplosive tnt || tnt.IsDead || tnt.Detonated) continue;
            var s = LiveState(tnt, out var center, out float radius);
            DrawOne(ctx, in s, center, radius);
        }

        DrawHeld(ctx, sim.Player);
        var secondaries = sim.SecondaryPlayers;
        for (int i = 0; i < secondaries.Count; i++)
            DrawHeld(ctx, secondaries[i].Player);
    }

    private void DrawHeld(DrawContext ctx, PlayerCharacter p)
    {
        if (!HeldState(p, out var s, out var center, out float radius)) return;
        DrawOne(ctx, in s, center, radius);
    }

    private void DrawOne(DrawContext ctx, in BombArtState s, Vector2 center, float radius)
    {
        int n = BombArt.Build(in s, center, radius, _verts, _colors);
        ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
    }

    // ── State → art inputs ────────────────────────────────────────────────────

    // A live explosive: fuse burns down with FuseFraction; the white blink accelerates
    // from 2 Hz to 12 Hz and saturates over the last 10%; the body swells over the last 20%.
    public static BombArtState LiveState(TntExplosive tnt, out Vector2 center, out float radius)
    {
        float u = tnt.FuseFraction;
        float phase = MathHelper.TwoPi * tnt.FuseDuration * (2.0f * u + (10.0f / 3.0f) * u * u * u);
        float wave  = 0.5f + 0.5f * MathF.Sin(phase);
        float flash = MathHelper.Clamp(MathF.Pow(wave, 1.8f) * (0.68f + 0.32f * u), 0f, 1f);
        if (u > 0.90f) flash = MathF.Max(flash, (u - 0.90f) / 0.10f);

        center = tnt.Body.Position;
        radius = LiveRadius(tnt);
        return new BombArtState
        {
            Fuse  = u,
            Time  = tnt.FuseElapsed,
            Flash = flash,
            Heat  = MathHelper.Clamp(u * u + 0.25f * tnt.Charge, 0f, 1f),
            Lit   = true,
        };
    }

    public static float LiveRadius(TntExplosive tnt)
    {
        float u = tnt.FuseFraction;
        float chargeScale = MathHelper.Lerp(0.90f, 1.12f, tnt.Charge);
        float swell = u > 0.80f ? 1f + 0.30f * MathF.Pow((u - 0.80f) / 0.20f, 1.6f) : 1f;
        return TntExplosive.HalfSize * chargeScale * swell;
    }

    // The bomb conjured in a player's hands during TntSummonAction (until it spawns as an
    // entity): grows in over startup with a fading white flash, then swells and pulses
    // with charge. The fuse is full and lit once startup completes.
    public static bool HeldState(PlayerCharacter p, out BombArtState s, out Vector2 center, out float radius)
    {
        s = default; center = default; radius = 0f;
        if (p == null || p.CurrentAction is not TntSummonAction) return false;
        var vars = p.CurrentActionVars;
        if (vars.TntSpawned) return false;

        float startupFrac = MathHelper.Clamp(vars.TimeInState / MathF.Max(TntSummonAction.StartupSeconds, 1e-4f), 0f, 1f);
        float charge      = MathHelper.Clamp(vars.ChargeTime, 0f, 1f);
        float sizeScale   = startupFrac < 1f
            ? MathHelper.Lerp(0.45f, 0.90f, startupFrac)
            : MathHelper.Lerp(0.90f, 1.15f, charge);
        float pulseFreq  = MathHelper.Lerp(2.5f, 7.0f, charge);
        float pulseWave  = 0.5f + 0.5f * MathF.Sin(vars.TimeInState * MathHelper.TwoPi * pulseFreq);
        float flash      = startupFrac < 1f
            ? (1f - startupFrac) * 0.75f
            : pulseWave * (0.18f + 0.48f * charge);

        center = TntSummonAction.HeldExplosivePos(p.Body, in vars);
        radius = TntExplosive.HalfSize * sizeScale;
        s = new BombArtState
        {
            Fuse  = 0f,
            Time  = vars.TimeInState,
            Flash = flash,
            Heat  = 0.45f * charge,
            Lit   = startupFrac >= 1f,
        };
        return true;
    }
}
