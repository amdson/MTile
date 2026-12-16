using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Render-only per-player health-bar visual snapshot produced by HudHealthBarTracker.
public readonly struct HealthBarVisual
{
    public readonly float   LiveFrac;
    public readonly float   GhostFrac;
    public readonly float   FlashAlpha;
    public readonly Vector2 ShakeOffset;

    public HealthBarVisual(float liveFrac, float ghostFrac, float flashAlpha, Vector2 shakeOffset)
    {
        LiveFrac    = liveFrac;
        GhostFrac   = ghostFrac;
        FlashAlpha  = flashAlpha;
        ShakeOffset = shakeOffset;
    }
}

// Render-only per-player HUD health-bar state (delayed ghost damage chunk, border hit
// flash, and damage-scaled micro-shake). Keyed by EntityId and pruned when unseen; never
// mutates sim state. Safe under rollback: if a rewind restores HP upward, the ghost bar
// snaps cleanly to match.
public sealed class HudHealthBarTracker
{
    public const float HoldSeconds        = 0.22f; // beat before the ghost chunk starts draining
    public const float GhostDrainHpPerSec = 1.8f;  // minimum linear drain speed (HP/s)
    public const float GhostEaseRate      = 6.0f;  // exponential ease rate for large chunks
    public const float FlashSeconds       = 0.14f; // crisp hit border/fill flash duration
    public const float MinShakeSeconds    = 0.12f;
    public const float MaxShakeSeconds    = 0.20f;
    public const float MinShakePx         = 0.8f;  // tiny tap on a 0.25 HP poke
    public const float MaxShakePx         = 3.2f;  // unmistakable rattle on a 2.34 HP Perfect Stab
    public const float HeavyChunkHp       = 2.25f;

    private sealed class BarState
    {
        public float LastFrac;
        public float GhostFrac;
        public float HoldRemaining;
        public float FlashRemaining;
        public float ShakeRemaining;
        public float ShakeDuration;
        public float ShakeAmp;
        public float ShakePhase;
        public int   HitCount;
    }

    private readonly Dictionary<EntityId, BarState> _bars  = new();
    private readonly HashSet<EntityId>              _seen  = new();
    private readonly List<EntityId>                 _stale = new();

    public int Count => _bars.Count;

    public void Clear()
    {
        _bars.Clear();
        _seen.Clear();
        _stale.Clear();
    }

    public void BeginFrame() => _seen.Clear();

    public void EndFrame()
    {
        if (_bars.Count <= _seen.Count) return;
        _stale.Clear();
        foreach (var id in _bars.Keys)
            if (!_seen.Contains(id)) _stale.Add(id);
        for (int i = 0; i < _stale.Count; i++)
            _bars.Remove(_stale[i]);
    }

    public HealthBarVisual Sample(EntityId id, float health, float maxHealth, float dt)
    {
        _seen.Add(id);
        float frac = maxHealth > 0f ? MathHelper.Clamp(health / maxHealth, 0f, 1f) : 0f;

        if (!_bars.TryGetValue(id, out var st))
        {
            st = new BarState { LastFrac = frac, GhostFrac = frac };
            _bars[id] = st;
            return new HealthBarVisual(frac, frac, 0f, Vector2.Zero);
        }

        float drop = st.LastFrac - frac;
        bool dropped = drop > 0.0005f;
        if (dropped)
        {
            float dropHp = drop * (maxHealth > 0f ? maxHealth : 5f);
            float weight = MathHelper.Clamp(dropHp / HeavyChunkHp, 0f, 1f);

            // Preserve any already-held ghost chunk across rapid multi-hit strings.
            st.GhostFrac      = MathF.Max(st.GhostFrac, st.LastFrac);
            st.HoldRemaining  = HoldSeconds;
            st.FlashRemaining = FlashSeconds;

            float amp = MathHelper.Lerp(MinShakePx, MaxShakePx, weight);
            float dur = MathHelper.Lerp(MinShakeSeconds, MaxShakeSeconds, weight);
            st.ShakeAmp       = MathF.Max(st.ShakeAmp * 0.65f, amp);
            st.ShakeDuration  = MathF.Max(st.ShakeDuration, dur);
            st.ShakeRemaining = dur;
            st.ShakePhase     = 0f;
            st.HitCount++;
        }
        else if (frac > st.LastFrac + 0.0005f)
        {
            // Heal or respawn upward: snap the ghost bar up cleanly.
            if (frac >= st.GhostFrac || (frac - st.LastFrac) > 0.25f)
            {
                st.GhostFrac     = frac;
                st.HoldRemaining = 0f;
            }
        }
        st.LastFrac = frac;

        // Tick timers on non-trigger frames so frame 0 of a hit displays peak flash & kick.
        if (!dropped && dt > 0f)
        {
            if (st.GhostFrac > frac)
            {
                if (st.HoldRemaining > 0f)
                {
                    st.HoldRemaining = MathF.Max(0f, st.HoldRemaining - dt);
                }
                else
                {
                    float minFracRate = maxHealth > 0f ? (GhostDrainHpPerSec / maxHealth) : 0.36f;
                    float expStep     = (st.GhostFrac - frac) * (1f - MathF.Exp(-GhostEaseRate * dt));
                    float step        = MathF.Max(minFracRate * dt, expStep);
                    st.GhostFrac      = MathF.Max(frac, st.GhostFrac - step);
                }
            }
            else
            {
                st.GhostFrac     = frac;
                st.HoldRemaining = 0f;
            }

            if (st.FlashRemaining > 0f)
                st.FlashRemaining = MathF.Max(0f, st.FlashRemaining - dt);

            if (st.ShakeRemaining > 0f)
            {
                st.ShakePhase    += dt;
                st.ShakeRemaining = MathF.Max(0f, st.ShakeRemaining - dt);
                if (st.ShakeRemaining <= 0f) st.ShakeAmp = 0f;
            }
            else
            {
                st.ShakeAmp = 0f;
            }
        }

        float flashAlpha = FlashSeconds > 0f
            ? MathHelper.Clamp(st.FlashRemaining / FlashSeconds, 0f, 1f) : 0f;

        Vector2 shake = Vector2.Zero;
        if (st.ShakeRemaining > 0f && st.ShakeDuration > 0f && st.ShakeAmp > 0f)
        {
            float decay = MathHelper.Clamp(st.ShakeRemaining / st.ShakeDuration, 0f, 1f);
            float seed  = MathF.PI * 0.5f + st.HitCount * 2.1f;
            float ox    = MathF.Sin(st.ShakePhase * 85f + seed) * st.ShakeAmp * decay;
            float oy    = MathF.Cos(st.ShakePhase * 110f + seed * 1.7f) * (st.ShakeAmp * 0.65f) * decay;
            shake       = new Vector2(ox, oy);
        }

        float ghost = MathHelper.Clamp(MathF.Max(st.GhostFrac, frac), 0f, 1f);
        return new HealthBarVisual(frac, ghost, flashAlpha, shake);
    }
}

// Screen-space HUD: the always-on player panel (health / blocks) bottom-left,
// plus the cursor marker, state/action/anim debug text, the block-picker swatches and
// the build-meter bars. Draws into the caller's open screen-space SpriteBatch.
public sealed class HudRenderer
{
    private static readonly TileType[] PickableTypes = { TileType.Stone, TileType.Dirt, TileType.Sand, TileType.Foam };
    private static readonly SeedKind[] AllSeeds = (SeedKind[])Enum.GetValues(typeof(SeedKind));
    private static readonly string[]   SlotDigits = { "1", "2", "3", "4", "5", "6", "7", "8", "9" };

    private readonly DrawContext         _draw;
    private readonly SpriteBatch         _spriteBatch;
    private readonly Texture2D           _pixel;
    private readonly SpriteFont          _debugFont;
    private readonly HudHealthBarTracker _healthBars = new();
    private float _pendingDt;

    public HudHealthBarTracker HealthBars => _healthBars;

    public HudRenderer(DrawContext draw, SpriteFont debugFont)
    {
        _draw        = draw;
        _spriteBatch = draw.SpriteBatch;
        _pixel       = draw.Pixel;
        _debugFont   = debugFont;
    }

    public void Clear()
    {
        _healthBars.Clear();
        _pendingDt = 0f;
    }

    // Accumulates wall-clock dt from Game1.Update so Draw can advance HUD health-bar
    // animations (delayed ghost chunk drain, flash, hit jiggle) without mutating sim.
    public void Update(float dt)
    {
        if (dt > 0f) _pendingDt = MathF.Min(_pendingDt + dt, 0.1f);
    }

    public void Draw(Viewport vp, PlayerCharacter player, CharacterAnimator animator, Point mouseScreen,
                     IReadOnlyList<(string Label, PlayerCharacter Player)> others = null,
                     bool debugText = true, float dt = 0f)
    {
        float stepDt = dt > 0f ? MathF.Min(dt, 0.1f) : _pendingDt;
        _pendingDt = 0f;

        _healthBars.BeginFrame();
        _spriteBatch.Draw(_pixel, new Rectangle(mouseScreen.X - 2, mouseScreen.Y - 2, 5, 5), Color.Red);
        DrawAvalancheCharge(player, mouseScreen);
        DrawCrystalCooldown(player, mouseScreen);
        DrawPlayerHud(vp, player, stepDt);
        int top = DrawOtherPlayers(others, stepDt);
        _healthBars.EndFrame();

        if (debugText)
        {
            _spriteBatch.DrawString(_debugFont, player.CurrentStateName,  new Vector2(8, top +  8), Color.White);
            _spriteBatch.DrawString(_debugFont, player.CurrentActionName, new Vector2(8, top + 24), Color.White);
            _spriteBatch.DrawString(_debugFont, $"Anim: {animator.State.Clip}", new Vector2(8, top + 40), Color.Aqua);
        }
        DrawBlockPickerHud(vp, player);
        DrawBuildMetersHud(vp, player);
    }

    private void DrawBuildMetersHud(Viewport vp, PlayerCharacter player)
    {
        var m = player.Abilities.Meters;

        const int BarW = 126, BarH = 7, Gap = 4;
        const int RightPadding = 12;
        int x = vp.Width - RightPadding - BarW;
        // Below the picker swatches (8 + 24), their key digits (+4) and the bar's name line
        // (+16, ~16 tall): at 8 + 24 + 18 the bars sat ON the name line ("Dirt" / "Seed:
        // Spitter (19)"), and the "res"/"mov" tags over its first letters.
        int y = 8 + 24 + 4 + 16 + 22;

        void Bar(int yy, float frac, Color fill, string label)
        {
            _spriteBatch.Draw(_pixel, new Rectangle(x, yy, BarW, BarH), new Color(24, 24, 28));
            int w = (int)(BarW * MathHelper.Clamp(frac, 0f, 1f));
            if (w > 0) _spriteBatch.Draw(_pixel, new Rectangle(x, yy, w, BarH), fill);
            _spriteBatch.Draw(_pixel, new Rectangle(x, yy, BarW, 1), new Color(70, 70, 78));
            _spriteBatch.Draw(_pixel, new Rectangle(x, yy + BarH - 1, BarW, 1), new Color(70, 70, 78));
            _spriteBatch.DrawString(_debugFont, label, new Vector2(x - 34, yy - 3), new Color(150, 150, 160));
        }

        Bar(y,                     m.Build     / BuildMeters.BuildMax, new Color(90, 130, 200),  "res");
        Bar(y + BarH + Gap,        m.BuildMove / BuildMeters.MoveMax,  new Color(120, 200, 235), "mov");
    }

    // Top-right block-picker indicator: 24x24 swatches in a row, one per pickable
    // TileType plus a fifth for the spike overlay, the selected one brightened and
    // outlined, with 1-5 labels.
    private void DrawBlockPickerHud(Viewport vp, PlayerCharacter player)
    {
        var types = PickableTypes;
        const int Slots = 5;   // the four materials + spikes

        const int SwatchSize    = 24;
        const int SwatchGap     = 6;
        const int RightPadding  = 12;
        const int TopPadding    = 8;
        const int LabelOffset   = SwatchSize + 4;

        int viewportW = vp.Width;
        int totalW    = Slots * SwatchSize + (Slots - 1) * SwatchGap;
        int x0        = viewportW - RightPadding - totalW;
        int y0        = TopPadding;

        if (player.SeedBarActive) { DrawSeedPickerHud(player, x0, y0, SwatchSize, SwatchGap, LabelOffset); return; }

        var activeBlockType = player.ActiveBlockType;
        bool spikes = player.SpikesSelected;
        for (int i = 0; i < Slots; i++)
        {
            int x = x0 + i * (SwatchSize + SwatchGap);
            bool isSpikeSlot = i == types.Length;
            bool selected = isSpikeSlot ? spikes : !spikes && types[i] == activeBlockType;

            var col = isSpikeSlot ? TilePalette.SpikeColor(player.Team)
                                  : TilePalette.BaseColor(types[i]);
            var fill = selected ? col : new Color((int)(col.R * 0.4f), (int)(col.G * 0.4f), (int)(col.B * 0.4f));
            _spriteBatch.Draw(_pixel, new Rectangle(x, y0, SwatchSize, SwatchSize), fill);

            Frame(x, y0, SwatchSize, SwatchSize, selected ? Color.White : new Color(80, 80, 80));
            if (isSpikeSlot) SpikeGlyph(x, y0, SwatchSize, selected ? Color.White : new Color(150, 150, 150));

            _spriteBatch.DrawString(_debugFont, SlotDigits[i],
                new Vector2(x + SwatchSize / 2f - 4, y0 + LabelOffset),
                selected ? Color.White : new Color(160, 160, 160));
        }

        _spriteBatch.DrawString(_debugFont, spikes ? "Thorns" : activeBlockType.ToString(),
            new Vector2(x0, y0 + LabelOffset + 16), Color.White);
    }

    private void DrawSeedPickerHud(PlayerCharacter player, int x0, int y0, int size, int gap, int labelOffset)
    {
        var seeds = AllSeeds;
        var team = PlantPalette.Team(player.Team);
        for (int i = 0; i < seeds.Length; i++)
        {
            var k = seeds[i];
            int x = x0 + i * (size + gap);
            bool selected = k == player.SelectedSeed;
            var col = PlantPalette.SeedSwatch(k);
            var fill = selected ? col : new Color((int)(col.R * 0.4f), (int)(col.G * 0.4f), (int)(col.B * 0.4f));
            _spriteBatch.Draw(_pixel, new Rectangle(x, y0, size, size), fill);
            Frame(x, y0, size, size, selected ? team : new Color(80, 80, 80));
            SeedGlyph(k, x, y0, size, selected ? Color.White : new Color(150, 150, 150));
            if (!SeedPlanting.IsImplemented(k))
                for (int d = 2; d < size - 2; d++)
                    _spriteBatch.Draw(_pixel, new Rectangle(x + d, y0 + d, 1, 1), new Color(40, 40, 40));
            _spriteBatch.DrawString(_debugFont, SlotDigits[i],
                new Vector2(x + size / 2f - 4, y0 + labelOffset),
                selected ? Color.White : new Color(160, 160, 160));
        }
        var sel = player.SelectedSeed;
        // Right-aligned to the swatch row: left-aligned at x0, "Seed: BlockEater  (23)" ran
        // off the right edge of the screen.
        string label = $"Seed: {sel}  ({PlantTuning.CostFor(sel):0})";
        int right = x0 + seeds.Length * (size + gap) - gap;
        float lx = MathF.Min(x0, right - _debugFont.MeasureString(label).X);
        _spriteBatch.DrawString(_debugFont, label, new Vector2(lx, y0 + labelOffset + 16), Color.White);
    }

    // One pictogram per seed, so the five swatches differ by SHAPE and not only by tint
    // (the shared stem-and-bud glyph read as a row of identical down-arrows): a pod with a
    // spout, open jaws, a barbed cane, a bulb with its aim line, a block with a vine bud.
    // Each sits on a little soil line, so the seed bar never reads as more materials.
    private void SeedGlyph(SeedKind kind, int x, int y, int size, Color c)
    {
        int cx = x + size / 2, bot = y + size - 4;
        void Px(int px, int py, int w = 1, int h = 1) => _spriteBatch.Draw(_pixel, new Rectangle(px, py, w, h), c);
        void Ln(int x0, int y0, int x1, int y1)
        {
            int n = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
            for (int i = 0; i <= n; i++)
                Px(x0 + (int)MathF.Round((x1 - x0) * (n == 0 ? 0f : i / (float)n)),
                   y0 + (int)MathF.Round((y1 - y0) * (n == 0 ? 0f : i / (float)n)));
        }
        Px(x + 5, bot + 1, size - 10, 1);                       // soil line
        switch (kind)
        {
            case SeedKind.Spitter:
                Px(cx, y + 11, 1, bot - y - 10);                 // stem
                Px(cx - 3, y + 5, 7, 6);                         // pod
                Px(cx + 4, y + 4, 2, 2);                         // spout
                Ln(cx, bot - 3, cx - 3, bot - 6); Ln(cx, bot - 3, cx + 3, bot - 6);
                break;
            case SeedKind.Snapper:
                Px(cx, y + 12, 2, bot - y - 11);                 // thick stalk
                Ln(cx, y + 12, cx - 6, y + 5); Ln(cx + 1, y + 12, cx + 7, y + 5);   // open jaws
                Px(cx - 4, y + 9); Px(cx - 2, y + 11); Px(cx + 3, y + 11); Px(cx + 5, y + 9);   // teeth
                break;
            case SeedKind.Thorns:
                Ln(x + 5, bot - 2, cx, y + 8); Ln(cx, y + 8, x + size - 6, bot - 3);   // arched cane
                Ln(x + 7, bot - 5, x + 5, bot - 8); Ln(cx - 2, y + 11, cx - 4, y + 8);
                Ln(cx + 3, y + 11, cx + 5, y + 8); Ln(x + size - 8, bot - 6, x + size - 6, bot - 9);
                break;
            case SeedKind.SiegePod:
                Px(cx, bot - 5, 1, 5);                           // stub stem
                Px(cx - 4, bot - 12, 9, 7);                      // swollen bulb
                Ln(cx + 4, bot - 11, x + size - 4, y + 3);       // aim line
                break;
            default:   // BlockEater
                Px(cx - 6, y + 9, 12, 1); Px(cx - 6, bot - 1, 12, 1);
                Px(cx - 6, y + 9, 1, bot - y - 9); Px(cx + 5, y + 9, 1, bot - y - 9);   // the block
                Ln(cx - 5, bot - 2, cx - 1, y + 12); Ln(cx - 1, y + 12, cx + 2, bot - 4);   // vine in it
                Px(cx - 2, y + 5, 3, 3);                         // bud on top
                break;
        }
    }

    // Three little teeth along the bottom of a swatch, so the spike slot reads as
    // "spikes" rather than as a fifth material.
    private void SpikeGlyph(int x, int y, int size, Color color)
    {
        const int Teeth = 3;
        int baseW = (size - 4) / Teeth;
        int h     = size / 2;
        for (int k = 0; k < Teeth; k++)
        {
            int bx = x + 2 + k * baseW;
            for (int r = 0; r < h; r++)
            {
                int w = Math.Max(1, baseW * (h - r) / h);
                _spriteBatch.Draw(_pixel, new Rectangle(bx + (baseW - w) / 2, y + size - 3 - r, w, 1), color);
            }
        }
    }

    // ── Avalanche charge ─────────────────────────────────────────────────────────
    //
    // The eruption charge (BuildMeters.EruptMove) as a ring that expands around the
    // cursor, rather than a bar in a corner. It belongs at the mouse because that is
    // where the mechanic is: the charge only builds while the cursor is biting into
    // terrain, and it is the cursor that decides where the avalanche goes — a corner bar
    // asked the player to watch the wrong half of the screen at the one moment they
    // could least afford to.
    //
    // Everything here is a pure function of this frame's sim state, the flash included:
    // it reads its own progress out of BuildMeters.ChargeHeld instead of latching a
    // render-side timer, so a rollback that rewinds the charge rewinds the indicator
    // with it, and a mid-charge desync correction can't leave a flash stuck on.
    private const float RingMinRadius = 10f;
    private const float RingMaxRadius = 64f;
    private const int   RingSegments  = 40;
    // How far the flash's second ring races past the charge ring as it fades.
    private const float FlashSpread   = 26f;

    private void DrawAvalancheCharge(PlayerCharacter player, Point mouse)
    {
        var m = player.Abilities.Meters;
        float frac = MathHelper.Clamp(m.ChargeFraction, 0f, 1f);
        if (frac <= 0.001f) return;      // nothing banked and nothing building

        var center = new Vector2(mouse.X, mouse.Y);
        float radius = MathHelper.Lerp(RingMinRadius, RingMaxRadius, frac);

        // The release gate: under EruptMinToFire a release paints instead of erupting.
        // A fixed faint ring makes the charge visibly cross a line — the same number the
        // corner bar marked with a tick, in the same units, just bent into a circle.
        float gate = MathHelper.Lerp(RingMinRadius, RingMaxRadius,
                                     BuildMeters.EruptMinToFire / BuildMeters.EruptMax);
        _draw.Ring(center, gate, new Color(120, 120, 130) * 0.45f, RingSegments);

        // Colour-coded by phase, because the timing window is the mechanic: below the gate
        // is dim (a release does nothing yet), armed is amber, Peak is the sweet spot, and
        // Overheld is money burning.
        var (color, thickness) = m.Phase switch
        {
            ChargePhase.Peak     => (Color.Lerp(Color.Gold, Color.White, PeakFlash(m)), 3f),
            ChargePhase.Overheld => (new Color(215, 85, 45), 2f),
            _ => m.CanFireEruption ? (new Color(235, 175, 80), 2f)
                                   : (new Color(150, 120, 80), 1f),
        };
        _draw.Ring(center, radius, color, RingSegments, thickness);

        // The flash. Peak lasts only PlateauSeconds, so the plateau IS the flash: a second
        // ring breaks outward from the charge ring and fades as the release window closes,
        // which reads from the corner of the eye instead of needing to be looked at.
        if (m.Phase == ChargePhase.Peak)
        {
            float f = PeakFlash(m);
            _draw.Ring(center, radius + (1f - f) * FlashSpread,
                       Color.White * (f * 0.7f), RingSegments, 2f);
        }
    }

    // ── Crystal-wave cooldown ────────────────────────────────────────────────────
    //
    // While it runs, a spikes-selected RMB hold can only place spikes (BlockPaintAction's
    // spike mode never offers the charge), so without this the wave just silently fails to
    // charge. With spikes selected: a faint ring at the cursor and an ice-blue arc of the
    // time left, unwinding clockwise from 12 o'clock. Pure function of the snapshotted
    // BuildMeters.CrystalCooldown, like the charge ring.
    private const float CooldownRadius = 9f;
    private const int   CooldownSegments = 32;

    private void DrawCrystalCooldown(PlayerCharacter player, Point mouse)
    {
        if (!player.SpikesSelected) return;
        var m = player.Abilities.Meters;
        if (m.CrystalWaveReady) return;
        float left = MathHelper.Clamp(m.CrystalCooldown / CrystalWave.CooldownSeconds, 0f, 1f);
        var center = new Vector2(mouse.X, mouse.Y);
        _draw.Ring(center, CooldownRadius, new Color(120, 140, 160) * 0.5f, CooldownSegments);
        int n = Math.Max(1, (int)MathF.Ceiling(CooldownSegments * left));
        float start = -MathHelper.PiOver2, sweep = MathHelper.TwoPi * left;
        var prev = center + CooldownRadius * new Vector2(MathF.Cos(start), MathF.Sin(start));
        for (int i = 1; i <= n; i++)
        {
            float a = start + sweep * i / n;
            var p = center + CooldownRadius * new Vector2(MathF.Cos(a), MathF.Sin(a));
            _draw.Line(prev, p, new Color(190, 235, 255), 2f);
            prev = p;
        }
    }

    // 1 at the instant the plateau opens, 0 as it closes. Pure function of sim state, so
    // the flash needs no render-side clock of its own.
    private static float PeakFlash(BuildMeters m)
    {
        float t = (m.ChargeHeld - BuildMeters.ChargeRampSeconds) / BuildMeters.PlateauSeconds;
        return MathHelper.Clamp(1f - t, 0f, 1f);
    }

    // ── The player panel ─────────────────────────────────────────────────────────
    //
    // Health and blocks-in-hand, stacked bottom-left. Laid out bottom-up from a single
    // cursor so a row can change height (the blocks row with the swatch) without any
    // row below it moving.
    //
    // There used to be a third row here, a big escalation-percent readout above the
    // health bar. It went with the percent model itself: hits chip HP directly now, so
    // the health bar IS the damage meter and a second number would just be the same
    // information with the wrong units.
    private const int   PanelX       = 12;
    private const int   PanelBottom  = 12;
    private const int   PanelW       = 132;
    private const int   RowGap       = 6;
    private const int   HealthBarH   = 12;
    private const int   SwatchS      = 14;

    private void DrawPlayerHud(Viewport vp, PlayerCharacter player, float dt)
    {
        int blocksH  = Math.Max(SwatchS, _debugFont.LineSpacing);

        int y = vp.Height - PanelBottom - blocksH;
        DrawBlocksRow(player, PanelX, y, blocksH);

        y -= RowGap + HealthBarH;
        DrawHealthRow(player, PanelX, y, dt);
    }

    // The other players' health, one labelled row each, stacked down from the top-left
    // corner — the opponent's bar in a duel, every other player in a bigger match.
    // Returns the height used, so the debug readouts below it start underneath.
    private const int OthersTop = 12, LabelW = 28;
    private int DrawOtherPlayers(IReadOnlyList<(string Label, PlayerCharacter Player)> others, float dt)
    {
        if (others == null || others.Count == 0) return 0;
        int rowH = Math.Max(HealthBarH, _debugFont.LineSpacing) + RowGap;
        int y = OthersTop;
        foreach (var (label, p) in others)
        {
            int barY = y + (rowH - RowGap - HealthBarH) / 2;
            _spriteBatch.DrawString(_debugFont, label, new Vector2(PanelX, barY - 2), new Color(200, 200, 210));
            DrawHealthRow(p, PanelX + LabelW, barY, dt);
            y += rowH;
        }
        return y;
    }

    // Health is the whole damage model now: every landed hit comes off it (a stock
    // slash is 0.5 of MaxHealth 5), plus crush impact into terrain. There is little
    // enough of it that a smooth bar reads as noise, so it is segmented at 1 HP — a
    // lost point is a visibly lost chunk — and the slow out-of-combat regen is what
    // makes the leading segment partial.
    private void DrawHealthRow(PlayerCharacter p, int x, int y, float dt)
    {
        var vis = _healthBars.Sample(p.Id, p.Health, p.MaxHealth, dt);

        int bx = x + (int)MathF.Round(vis.ShakeOffset.X);
        int by = y + (int)MathF.Round(vis.ShakeOffset.Y);

        _spriteBatch.Draw(_pixel, new Rectangle(bx, by, PanelW, HealthBarH), new Color(24, 24, 28));

        int ghostW = (int)MathF.Round(PanelW * vis.GhostFrac);
        int liveW  = (int)(PanelW * vis.LiveFrac);
        if (ghostW > liveW)
        {
            // Delayed ghost damage chunk: bright warm-white on impact, settling to warm crimson as it drains.
            var ghostColor = Color.Lerp(new Color(235, 78, 68), new Color(255, 244, 224), vis.FlashAlpha);
            _spriteBatch.Draw(_pixel, new Rectangle(bx + liveW, by, ghostW - liveW, HealthBarH), ghostColor);
        }

        if (liveW > 0)
        {
            var liveColor = Color.Lerp(new Color(200, 60, 55), new Color(95, 205, 110), vis.LiveFrac);
            if (vis.FlashAlpha > 0f)
                liveColor = Color.Lerp(liveColor, new Color(255, 240, 235), vis.FlashAlpha * 0.45f);
            _spriteBatch.Draw(_pixel, new Rectangle(bx, by, liveW, HealthBarH), liveColor);
        }

        // Separators at each whole HP. Guarded on segment count so a future MaxHealth of
        // 100 degrades to a plain bar instead of a solid wall of ticks.
        int segments = (int)MathF.Round(p.MaxHealth);
        if (segments > 1 && segments <= 12)
            for (int i = 1; i < segments; i++)
            {
                int sx = bx + (int)(PanelW * (i / (float)segments));
                _spriteBatch.Draw(_pixel, new Rectangle(sx, by, 1, HealthBarH), new Color(24, 24, 28));
            }

        var frameColor = vis.FlashAlpha > 0f
            ? Color.Lerp(new Color(245, 85, 75), Color.White, vis.FlashAlpha)
            : new Color(70, 70, 78);
        Frame(bx, by, PanelW, HealthBarH, frameColor);
        if (vis.FlashAlpha > 0.35f)
            Frame(bx - 1, by - 1, PanelW + 2, HealthBarH + 2, Color.White * ((vis.FlashAlpha - 0.35f) * 0.85f));

        var textColor = vis.FlashAlpha > 0f
            ? Color.Lerp(new Color(200, 200, 210), new Color(255, 190, 175), vis.FlashAlpha)
            : new Color(200, 200, 210);
        _spriteBatch.DrawString(_debugFont, $"HP {p.Health:0.#}/{p.MaxHealth:0.#}",
            new Vector2(x + PanelW + 8, y - 2), textColor);
    }

    // Blocks in hand: the reservoir converted into placeable tiles of the CURRENTLY
    // selected material, so the number answers "how many of these can I put down"
    // instead of reporting an abstract meter unit. It jumps when you switch material —
    // foam is 16x cheaper than stone — which is exactly the thing worth seeing.
    //
    // Only the reservoir (BuildMeters.Build) is counted, not the working pool or the
    // banked eruption charge. Those two are the fast tiers and both refill out of this
    // one, so the reservoir is what actually caps a long build; the three-bar breakdown
    // top-right stays for the moment-to-moment detail.
    private void DrawBlocksRow(PlayerCharacter player, int x, int y, int rowH)
    {
        var type   = player.ActiveBlockType;
        bool spikes = player.SpikesSelected;
        var meters = player.Abilities.Meters;
        float cost = spikes ? MaterialStrengths.SpikeBuildCost : MaterialStrengths.BuildCostFor(type);
        int blocks = cost > 0f ? (int)(meters.Build / cost) : 0;

        int sy = y + (rowH - SwatchS) / 2;
        _spriteBatch.Draw(_pixel, new Rectangle(x, sy, SwatchS, SwatchS),
            spikes ? TilePalette.SpikeColor(player.Team) : TilePalette.BaseColor(type));
        Frame(x, sy, SwatchS, SwatchS, new Color(30, 30, 34));

        // The count comes from the reservoir, but the warning tint asks the pool that
        // actually pays for a placement (CanAfford spends working + charge). Colouring
        // off the reservoir instead would flash red while you still had a full working
        // pool to place from.
        bool affordable = spikes ? meters.BuildMove + meters.EruptMove >= cost : meters.CanAfford(type);
        var textColor = affordable ? new Color(225, 225, 235) : new Color(205, 90, 70);
        _spriteBatch.DrawString(_debugFont, $"x {blocks}",
            new Vector2(x + SwatchS + 8, y + (rowH - _debugFont.LineSpacing) / 2f), textColor);
    }

    private void Frame(int x, int y, int w, int h, Color? color = null)
    {
        var c = color ?? new Color(70, 70, 78);
        _spriteBatch.Draw(_pixel, new Rectangle(x,         y,         w, 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(x,         y + h - 1, w, 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(x,         y,         1, h), c);
        _spriteBatch.Draw(_pixel, new Rectangle(x + w - 1, y,         1, h), c);
    }
}
