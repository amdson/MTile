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
    public readonly float   PendingFrac;   // how far the unfinished heal has got; >= LiveFrac
    public readonly float   FlashAlpha;
    public readonly Vector2 ShakeOffset;

    public HealthBarVisual(float liveFrac, float ghostFrac, float pendingFrac, float flashAlpha, Vector2 shakeOffset)
    {
        LiveFrac    = liveFrac;
        GhostFrac   = ghostFrac;
        PendingFrac = pendingFrac;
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
        public float LastPending;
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

    // pendingHealth = PlayerCharacter.PendingHealth; left out, the bar has no heal running.
    public HealthBarVisual Sample(EntityId id, float health, float maxHealth, float dt, float pendingHealth = 0f)
    {
        _seen.Add(id);
        float frac = maxHealth > 0f ? MathHelper.Clamp(health / maxHealth, 0f, 1f) : 0f;
        float pending = maxHealth > 0f ? MathHelper.Clamp(pendingHealth / maxHealth, frac, 1f) : frac;

        if (!_bars.TryGetValue(id, out var st))
        {
            st = new BarState { LastFrac = frac, LastPending = pending, GhostFrac = frac };
            _bars[id] = st;
            return new HealthBarVisual(frac, frac, pending, 0f, Vector2.Zero);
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
        // An unfinished heal that was knocked back to the start (with or without HP lost)
        // drains away as part of the same chunk.
        if (pending < st.LastPending - 0.0005f && frac <= st.LastFrac + 0.0005f)
        {
            st.GhostFrac     = MathF.Max(st.GhostFrac, st.LastPending);
            st.HoldRemaining = HoldSeconds;
        }
        st.LastFrac    = frac;
        st.LastPending = pending;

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
        return new HealthBarVisual(frac, ghost, pending, flashAlpha, shake);
    }
}

// What the duel strip shows, gathered by Game1 when exactly two players share a versus
// stage. Names are null on a host that has none (desktop). Mark = the colour of the
// character each player is wearing, not of their seat.
public readonly record struct DuelHudInfo(PlayerCharacter P1, PlayerCharacter P2, string Name1, string Name2,
                                          bool LocalIsP2, MatchView Match, Color Mark1, Color Mark2);

// Screen-space HUD. Bottom-left: blocks and build meters (plus health outside a duel).
// Top: the duel strip (P1 left, P2 right, KOs and clock) or, in other modes, the other
// players' health rows. Also the cursor, its charge rings and the debug text. The
// bottom-right corner is left free for the web page's buttons. Draws into the caller's
// open screen-space SpriteBatch, in logical points.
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
                     bool debugText = true, float dt = 0f, DuelHudInfo? duel = null, bool drawCursor = true)
    {
        float stepDt = dt > 0f ? MathF.Min(dt, 0.1f) : _pendingDt;
        _pendingDt = 0f;

        _healthBars.BeginFrame();
        DrawPlayerPanel(vp, player, stepDt, withHealth: duel == null);
        int top = duel is { } d ? DrawDuelStrip(vp, d, stepDt) : DrawOtherPlayers(others, stepDt);
        _healthBars.EndFrame();

        if (debugText)
        {
            _spriteBatch.DrawString(_debugFont, player.CurrentStateName,  new Vector2(8, top +  8), Color.White);
            _spriteBatch.DrawString(_debugFont, player.CurrentActionName, new Vector2(8, top + 24), Color.White);
            _spriteBatch.DrawString(_debugFont, $"Anim: {animator.State.Clip}", new Vector2(8, top + 40), Color.Aqua);
        }
        DrawAvalancheCharge(player, mouseScreen);
        DrawCrystalCooldown(player, mouseScreen);
        if (drawCursor) DrawCursor(mouseScreen);
    }

    // A hollow diamond: the centre stays clear, so it never hides the tile it points at.
    private void DrawCursor(Point mouse)
    {
        const float R = 5f;
        var c = new Vector2(mouse.X, mouse.Y);
        void Diamond(Color color, float thickness)
        {
            Vector2 n = c - new Vector2(0f, R), e = c + new Vector2(R, 0f), so = c + new Vector2(0f, R), w = c - new Vector2(R, 0f);
            _draw.Line(n, e, color, thickness); _draw.Line(e, so, color, thickness);
            _draw.Line(so, w, color, thickness); _draw.Line(w, n, color, thickness);
        }
        Diamond(UiPalette.Ink900, 3.5f);
        Diamond(UiPalette.Linen, 1.25f);
    }

    // ── The local player's panel, bottom-left ────────────────────────────────────
    //
    // Top to bottom: health (outside a duel, where the strip has it), the block or seed
    // slots, the selected material with how many of it are in hand, and the two build
    // meters. Reserve is the slow reservoir that caps a long build; Ready is the working
    // pool that pays for the next placement.
    private const int PanelX = 12, PanelBottom = 12, Pad = 8, RowGap = 6;
    private const int SlotSize = 24, SlotGap = 6, Slots = 5;   // four materials + spikes; five seeds
    private const int HealthBarH = 12, HealthBarW = 132;
    private const int SlotsW = Slots * SlotSize + (Slots - 1) * SlotGap;

    private int Text => _debugFont.LineSpacing;

    private void DrawPlayerPanel(Viewport vp, PlayerCharacter player, float dt, bool withHealth)
    {
        int healthH = withHealth ? Math.Max(HealthBarH, Text) + RowGap : 0;
        int innerH  = healthH + SlotSize + 2 + Text + 2 + Text + Text;
        int hpW     = withHealth ? HealthBarW + 8 + HpTextW : 0;
        int innerW  = Math.Max(SlotsW, hpW);
        int x = PanelX + Pad;
        int y = vp.Height - PanelBottom - Pad - innerH;
        _spriteBatch.Draw(_pixel, new Rectangle(PanelX, y - Pad, innerW + 2 * Pad, innerH + 2 * Pad), UiPalette.Panel);

        if (withHealth)
        {
            DrawHealthRow(player, x, y + (healthH - RowGap - HealthBarH) / 2, HealthBarW, dt, rightAligned: false);
            y += healthH;
        }
        if (player.SeedBarActive) DrawSeedSlots(player, x, y); else DrawBlockSlots(player, x, y);
        y += SlotSize + 2;
        DrawSelection(player, x, y);
        y += Text + 2;

        var m = player.Abilities.Meters;
        Meter(x, y,        m.Build     / BuildMeters.BuildMax, UiPalette.Slate,   "Reserve");
        Meter(x, y + Text, m.BuildMove / BuildMeters.MoveMax,  UiPalette.SlateHi, "Ready");
    }

    private void Meter(int x, int y, float frac, Color fill, string label)
    {
        const int BarH = 7;
        int labelW = (int)_debugFont.MeasureString("Reserve").X + 8, barW = SlotsW - labelW;
        _spriteBatch.DrawString(_debugFont, label, new Vector2(x, y), UiPalette.LinenDim);
        int bx = x + labelW, by = y + (Text - BarH) / 2;
        _spriteBatch.Draw(_pixel, new Rectangle(bx, by, barW, BarH), UiPalette.Ink900);
        int w = (int)(barW * MathHelper.Clamp(frac, 0f, 1f));
        if (w > 0) _spriteBatch.Draw(_pixel, new Rectangle(bx, by, w, BarH), fill);
        Frame(bx, by, barW, BarH, UiPalette.Line);
    }

    private static Color Dimmed(Color c) => Color.Lerp(UiPalette.Ink900, c, 0.45f);

    // Selected = an ink edge with a honey outline inside it; the rest keep a quiet border.
    private void SlotFrame(int x, int y, bool selected)
    {
        Frame(x, y, SlotSize, SlotSize, selected ? UiPalette.Ink900 : UiPalette.Line);
        if (!selected) return;
        Frame(x - 1, y - 1, SlotSize + 2, SlotSize + 2, UiPalette.Honey);
        Frame(x - 2, y - 2, SlotSize + 4, SlotSize + 4, UiPalette.Honey);
    }

    private void SlotDigit(int i, int x, int y, bool selected)
    {
        const float Scale = 0.72f;
        var pos = new Vector2(x + 3, y + 1);
        _spriteBatch.DrawString(_debugFont, SlotDigits[i], pos + Vector2.One, UiPalette.Ink900, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
        _spriteBatch.DrawString(_debugFont, SlotDigits[i], pos, selected ? Color.White : UiPalette.LinenDim, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
    }

    private void DrawBlockSlots(PlayerCharacter player, int x0, int y0)
    {
        var types = PickableTypes;
        bool spikes = player.SpikesSelected;
        for (int i = 0; i < Slots; i++)
        {
            int x = x0 + i * (SlotSize + SlotGap);
            bool isSpikeSlot = i == types.Length;
            bool selected = isSpikeSlot ? spikes : !spikes && types[i] == player.ActiveBlockType;
            var col = isSpikeSlot ? TilePalette.SpikeColor(player.Team) : TilePalette.BaseColor(types[i]);
            _spriteBatch.Draw(_pixel, new Rectangle(x, y0, SlotSize, SlotSize), selected ? col : Dimmed(col));
            SlotFrame(x, y0, selected);
            if (isSpikeSlot) SpikeGlyph(x, y0, SlotSize, selected ? Color.White : UiPalette.LinenDim);
            SlotDigit(i, x, y0, selected);
        }
    }

    private void DrawSeedSlots(PlayerCharacter player, int x0, int y0)
    {
        for (int i = 0; i < AllSeeds.Length; i++)
        {
            var k = AllSeeds[i];
            int x = x0 + i * (SlotSize + SlotGap);
            bool selected = k == player.SelectedSeed;
            var col = PlantPalette.SeedSwatch(k);
            _spriteBatch.Draw(_pixel, new Rectangle(x, y0, SlotSize, SlotSize), selected ? col : Dimmed(col));
            SlotFrame(x, y0, selected);
            SeedGlyph(k, x, y0, SlotSize, selected ? Color.White : UiPalette.LinenDim);
            if (!SeedPlanting.IsImplemented(k))
                for (int d = 2; d < SlotSize - 2; d++)
                    _spriteBatch.Draw(_pixel, new Rectangle(x + d, y0 + d, 1, 1), UiPalette.Ink900);
            SlotDigit(i, x, y0, selected);
        }
    }

    // The selected material and how many of it the reservoir would buy, so the number
    // answers "how many of these can I put down" rather than reporting a meter unit. It
    // jumps when you switch material (foam is 16x cheaper than stone), which is the thing
    // worth seeing. For a seed: its name and cost.
    private void DrawSelection(PlayerCharacter player, int x, int y)
    {
        var meters = player.Abilities.Meters;
        string name; int number; bool affordable;
        if (player.SeedBarActive)
        {
            name = player.SelectedSeed.ToString();
            float cost = PlantTuning.CostFor(player.SelectedSeed);
            number = (int)MathF.Round(cost);
            affordable = true;
        }
        else
        {
            var type    = player.ActiveBlockType;
            bool spikes = player.SpikesSelected;
            float cost  = spikes ? MaterialStrengths.SpikeBuildCost : MaterialStrengths.BuildCostFor(type);
            name   = spikes ? "Thorns" : type.ToString();
            number = cost > 0f ? (int)(meters.Build / cost) : 0;
            // The warning tint asks the pool that actually pays for a placement, not the
            // reservoir, which would flash while there was still a full working pool.
            affordable = spikes ? meters.BuildMove + meters.EruptMove >= cost : meters.CanAfford(type);
        }
        _spriteBatch.DrawString(_debugFont, name, new Vector2(x, y), UiPalette.Linen);
        string n = player.SeedBarActive ? $"cost {number}" : $"x{number}";
        _spriteBatch.DrawString(_debugFont, n, new Vector2(x + SlotsW - _debugFont.MeasureString(n).X, y),
                                affordable ? UiPalette.Linen : UiPalette.MadderHi);
    }

    // ── The duel strip ───────────────────────────────────────────────────────────
    //
    //   [| name  You    o o . ]   [ 4:42 ]   [ . . o    name |]
    //   [| =====health===== 4.5]             [4.5 ====health===|]
    //
    // P1 is always on the left, matching the spawn sides. The local side carries a honey
    // edge and "You". Returns the y below the strip.
    private const int StripTop = 12, SideMaxW = 250, CenterW = 76, StripGap = 8, MarkW = 4, HpTextW = 28;

    private int DrawDuelStrip(Viewport vp, in DuelHudInfo d, float dt)
    {
        int sideW = Math.Min(SideMaxW, (vp.Width - 2 * PanelX - CenterW - 2 * StripGap) / 2);
        int h = Pad + Text + 4 + HealthBarH + Pad;
        DrawDuelSide(new Rectangle(PanelX, StripTop, sideW, h), d.P1, d.Name1, "P1", !d.LocalIsP2, d.Match, d.Match.KosP1, d.Mark1, false, dt);
        DrawDuelSide(new Rectangle(vp.Width - PanelX - sideW, StripTop, sideW, h), d.P2, d.Name2, "P2", d.LocalIsP2, d.Match, d.Match.KosP2, d.Mark2, true, dt);

        if (d.Match.Active && d.Match.SecondsLeft >= 0)
        {
            string clock = $"{d.Match.SecondsLeft / 60}:{d.Match.SecondsLeft % 60:00}";
            var size = _debugFont.MeasureString(clock);
            var box = new Rectangle((vp.Width - CenterW) / 2, StripTop, CenterW, Text + Pad);
            _spriteBatch.Draw(_pixel, box, UiPalette.Panel);
            _spriteBatch.DrawString(_debugFont, clock,
                new Vector2(MathF.Round(box.X + (box.Width - size.X) / 2f), box.Y + Pad / 2),
                d.Match.SecondsLeft <= 30 ? UiPalette.Honey : UiPalette.Linen);
        }
        return StripTop + h;
    }

    private void DrawDuelSide(Rectangle r, PlayerCharacter p, string name, string seat, bool local,
                              in MatchView match, int kos, Color mark, bool mirrored, float dt)
    {
        _spriteBatch.Draw(_pixel, r, UiPalette.Panel);
        _spriteBatch.Draw(_pixel, new Rectangle(mirrored ? r.Right - MarkW : r.X, r.Y, MarkW, r.Height), mark);
        if (local) _spriteBatch.Draw(_pixel, new Rectangle(r.X, r.Bottom - 2, r.Width, 2), UiPalette.Honey);

        int left = r.X + Pad + (mirrored ? 0 : MarkW), right = r.Right - Pad - (mirrored ? MarkW : 0);
        int textY = r.Y + Pad - 2;

        // KOs, nearest the clock. Past the winning score (both fell at 2-2) pips run out.
        int koW = 0;
        if (match.Active)
        {
            int need = MatchRules.Duel.KosToWin;
            if (Math.Max(match.KosP1, match.KosP2) > need)
            {
                string n = kos.ToString();
                koW = (int)_debugFont.MeasureString(n).X;
                _spriteBatch.DrawString(_debugFont, n, new Vector2(mirrored ? left : right - koW, textY), UiPalette.Honey);
            }
            else
            {
                const int Pip = 8, PipGap = 5;
                koW = need * Pip + (need - 1) * PipGap;
                int py = textY + (Text - Pip) / 2;
                for (int i = 0; i < need; i++)
                {
                    int px = mirrored ? left + i * (Pip + PipGap) : right - Pip - i * (Pip + PipGap);
                    if (i < kos) _spriteBatch.Draw(_pixel, new Rectangle(px, py, Pip, Pip), UiPalette.Honey);
                    Frame(px, py, Pip, Pip, i < kos ? UiPalette.Honey : UiPalette.LineStrong);
                }
            }
            koW += 10;
        }

        // Name, then "You" for the local side. With no name the local side is just "You".
        bool named = !string.IsNullOrEmpty(name);
        string you = local ? "You" : "";
        float youW = you.Length > 0 ? _debugFont.MeasureString(you).X : 0f;
        float room = right - left - koW - (named && local ? youW + 8 : 0);
        string shown = named ? Fit(name, room) : local ? "" : seat;
        float shownW = shown.Length > 0 ? _debugFont.MeasureString(shown).X : 0f;
        float gap = shown.Length > 0 && local ? 8f : 0f;
        float nx = mirrored ? right - shownW : left;
        if (shown.Length > 0) _spriteBatch.DrawString(_debugFont, shown, new Vector2(MathF.Round(nx), textY), UiPalette.Linen);
        if (local)
            _spriteBatch.DrawString(_debugFont, you,
                new Vector2(MathF.Round(mirrored ? nx - gap - youW : nx + shownW + gap), textY), UiPalette.Honey);

        int barW = right - left - HpTextW - 6;
        int barY = r.Y + Pad + Text + 2;
        DrawHealthRow(p, mirrored ? right - barW : left, barY, barW, dt, rightAligned: mirrored);
    }

    // Full name if it fits, else without its #TAG, else cut short.
    private string Fit(string name, float room)
    {
        if (_debugFont.MeasureString(name).X <= room) return name;
        int hash = name.IndexOf('#');
        if (hash > 0) name = name.Substring(0, hash);
        while (name.Length > 1 && _debugFont.MeasureString(name).X > room) name = name.Substring(0, name.Length - 1);
        return name;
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
        _draw.Ring(center, gate, UiPalette.LinenDim * 0.45f, RingSegments);

        // Colour-coded by phase, because the timing window is the mechanic: below the gate
        // is dim (a release does nothing yet), armed is amber, Peak is the sweet spot, and
        // Overheld is money burning.
        var (color, thickness) = m.Phase switch
        {
            ChargePhase.Peak     => (Color.Lerp(UiPalette.Honey, Color.White, PeakFlash(m)), 3f),
            ChargePhase.Overheld => (UiPalette.MadderHi, 2f),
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

    // Outside a duel: the other players' health, one labelled row each, stacked down from the top-left
    // corner.
    // Returns the height used, so the debug readouts below it start underneath.
    private const int OthersTop = 12, LabelW = 28;
    private int DrawOtherPlayers(IReadOnlyList<(string Label, PlayerCharacter Player)> others, float dt)
    {
        if (others == null || others.Count == 0) return 0;
        int rowH = Math.Max(HealthBarH, _debugFont.LineSpacing) + RowGap;
        int y = OthersTop + Pad;
        _spriteBatch.Draw(_pixel, new Rectangle(PanelX, OthersTop,
            LabelW + HealthBarW + 8 + HpTextW + 2 * Pad, others.Count * rowH - RowGap + 2 * Pad), UiPalette.Panel);
        foreach (var (label, p) in others)
        {
            int barY = y + (rowH - RowGap - HealthBarH) / 2;
            _spriteBatch.DrawString(_debugFont, label, new Vector2(PanelX + Pad, y), UiPalette.Linen);
            DrawHealthRow(p, PanelX + Pad + LabelW, barY, HealthBarW, dt, rightAligned: false);
            y += rowH;
        }
        return y + Pad;
    }

    // Health is the whole damage model now: every landed hit comes off it (a poke is
    // ~0.25 of MaxHealth 4), plus crush impact into terrain. There is little
    // enough of it that a smooth bar reads as noise, so it is segmented at 1 HP — a
    // lost point is a visibly lost chunk. The pale part is the heal being absorbed, not
    // yours until the ring fills (PlayerCharacter.PendingHealth); the number is real health.
    // rightAligned mirrors the row for the right side of
    // the duel strip: the bar drains toward the screen edge and the number sits on its left.
    private void DrawHealthRow(PlayerCharacter p, int x, int y, int width, float dt, bool rightAligned)
    {
        var vis = _healthBars.Sample(p.Id, p.Health, p.MaxHealth, dt, p.PendingHealth);

        int bx = x + (int)MathF.Round(vis.ShakeOffset.X);
        int by = y + (int)MathF.Round(vis.ShakeOffset.Y);

        _spriteBatch.Draw(_pixel, new Rectangle(bx, by, width, HealthBarH), UiPalette.Ink900);

        int ghostW = (int)MathF.Round(width * vis.GhostFrac);
        int liveW  = (int)(width * vis.LiveFrac);
        if (ghostW > liveW)
        {
            // Delayed ghost damage chunk: bright warm-white on impact, settling to warm crimson as it drains.
            var ghostColor = Color.Lerp(new Color(235, 78, 68), new Color(255, 244, 224), vis.FlashAlpha);
            _spriteBatch.Draw(_pixel, new Rectangle(rightAligned ? bx + width - ghostW : bx + liveW, by, ghostW - liveW, HealthBarH), ghostColor);
        }

        int pendingW = (int)(width * vis.PendingFrac);
        if (pendingW > liveW)
            _spriteBatch.Draw(_pixel, new Rectangle(rightAligned ? bx + width - pendingW : bx + liveW, by, pendingW - liveW, HealthBarH), AbsorbAction.Glow);

        if (liveW > 0)
        {
            var liveColor = Color.Lerp(new Color(200, 60, 55), new Color(95, 205, 110), vis.LiveFrac);
            if (vis.FlashAlpha > 0f)
                liveColor = Color.Lerp(liveColor, new Color(255, 240, 235), vis.FlashAlpha * 0.45f);
            _spriteBatch.Draw(_pixel, new Rectangle(rightAligned ? bx + width - liveW : bx, by, liveW, HealthBarH), liveColor);
        }

        // Separators at each whole HP. Guarded on segment count so a future MaxHealth of
        // 100 degrades to a plain bar instead of a solid wall of ticks.
        int segments = (int)MathF.Round(p.MaxHealth);
        if (segments > 1 && segments <= 12)
            for (int i = 1; i < segments; i++)
            {
                int sx = bx + (int)(width * (i / (float)segments));
                _spriteBatch.Draw(_pixel, new Rectangle(sx, by, 1, HealthBarH), UiPalette.Ink900);
            }

        var frameColor = vis.FlashAlpha > 0f
            ? Color.Lerp(new Color(245, 85, 75), Color.White, vis.FlashAlpha)
            : UiPalette.Line;
        Frame(bx, by, width, HealthBarH, frameColor);
        if (vis.FlashAlpha > 0.35f)
            Frame(bx - 1, by - 1, width + 2, HealthBarH + 2, Color.White * ((vis.FlashAlpha - 0.35f) * 0.85f));

        var textColor = vis.FlashAlpha > 0f
            ? Color.Lerp(UiPalette.Linen, new Color(255, 190, 175), vis.FlashAlpha)
            : UiPalette.Linen;
        string hp = p.Health.ToString("0.0");
        float hpX = rightAligned ? x - 6 - _debugFont.MeasureString(hp).X : x + width + 6;
        _spriteBatch.DrawString(_debugFont, hp, new Vector2(MathF.Round(hpX), y + (HealthBarH - Text) / 2), textColor);
    }

    private void Frame(int x, int y, int w, int h, Color? color = null)
    {
        var c = color ?? UiPalette.Line;
        _spriteBatch.Draw(_pixel, new Rectangle(x,         y,         w, 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(x,         y + h - 1, w, 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(x,         y,         1, h), c);
        _spriteBatch.Draw(_pixel, new Rectangle(x + w - 1, y,         1, h), c);
    }
}
