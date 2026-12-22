using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace MTile;

// Render + input shell around the deterministic Simulation. Game1 gathers hardware
// input into a PlayerInput, hands it to Simulation.Step, then renders the resulting
// world and runs cosmetic-only systems (particles, cursor trail, camera, sprite
// animation) that must never feed back into the sim.
public class Game1 : Game
{
    // Boot timing — one console line per startup stage. On the interpreted WASM
    // runtime the whole boot runs synchronously inside the first render tick and
    // the tab freezes until it finishes, so this breakdown is the only visibility
    // into where that time goes.
    private static readonly System.Diagnostics.Stopwatch _bootSw = System.Diagnostics.Stopwatch.StartNew();
    private static void BootMark(string label)
        => Console.WriteLine($"[boot] {label} @ {_bootSw.ElapsedMilliseconds} ms");

    private GraphicsDeviceManager _graphics;
    private SpriteBatch _spriteBatch;
    private Texture2D _pixel;
    private SpriteFont _debugFont;

    private Simulation _sim;
    private GameConfig _config;

    // Stage-1 rollback bring-up: when the stage spawns a second player, a local bot
    // spoofs its input (stand-in for a future network peer — see GGPO_PLAN §G). Null
    // in solo play, in which case Step runs the primary-only path.
    private MTile.Net.IRemoteInputSource _botInput;

    // Networked match (GGPO_PLAN stage 5). When _net is supplied, Game1 drives a
    // RollbackSession over the transport instead of stepping the sim directly: the
    // local player's input feeds the session, remote packets arrive via _net, and the
    // session predicts/rolls back to stay in sync. _localInput is the sample the
    // session pulls each step (set at the top of Update). Null ⇒ offline play.
    private NetSetup _net;   // swapped by BeginMatch
    private MTile.Net.RollbackSession _session;
    private PlayerInput _localInput;

    public Game1(NetSetup net, string configPath = null) : this(configPath)
    {
        _net = net;
    }

    // Optional stage name that wins over game_config's "Stage" (the web lobby's level
    // selector; a networked match passes the host's choice so both peers build the same
    // world). Read once in Initialize, so set it before Run(). Null ⇒ the config decides,
    // which is the desktop default.
    public string StageOverride { get; set; }

    // Quick-match scoring (MatchRules.cs, Plans/QUICK_MATCH_PLAN.md §4) for the sim built in
    // Initialize; same contract as StageOverride (set before Run()). BeginMatch takes its
    // own rules. Every later LoadStage (F5, a stage exit) reuses the current rules.
    public MatchRules MatchRulesOverride { get; set; }
    private MatchRules _matchRules;
    private MatchTracker _match;
    // Which bot drives P2 offline: null = the stage's / config's choice (the Initialize
    // path), "" = none, else a BotRoster name. Set by BeginMatch.
    private string _botChoice;

    // Score, clock and end-of-match state of the running game (default when no rules).
    public MatchView Match
    {
        get
        {
            if (_match == null) return default;
            _match.Update();
            return _match.View;
        }
    }

    // Display names for the duel strip, P1 then P2 (render-only). Null = no names; the HUD
    // then says "You" and the other player's seat.
    public (string P1, string P2) PlayerNames { get; set; }

    // True while Update runs: a BeginMatch from inside it (an event handler) is deferred.
    private bool _inUpdate;
    private (NetSetup Net, string Stage, MatchRules Rules, string Bot)? _pendingBegin;

    // Swap the running game onto a fresh sim IN PLACE (no new Game1 / GraphicsDevice).
    // net null = offline; bot null/"" = no bot (offline only; a solo game). Takes effect
    // immediately, or at the start of the next Update if called from inside Update.
    public void BeginMatch(NetSetup net, string stage, MatchRules rules, string bot)
    {
        if (_inUpdate) { _pendingBegin = (net, stage, rules, bot); return; }
        ApplyBeginMatch(net, stage, rules, bot);
    }

    private void ApplyBeginMatch(NetSetup net, string stageName, MatchRules rules, string bot)
    {
        _pendingBegin = null;
        var stage = Stages.Get(stageName);
        _returnPortalTo = null;   // a fresh match is not a trip out of home
        _homeDoorLeftBy = null;
        _arriveFrom     = null;

        // Drop the old session and every piece of per-match netcode/HUD state.
        _session             = null;
        _net                 = net;
        _localInput          = default;
        _netAlert            = null;
        _netAlertColor       = Color.OrangeRed;
        _netLastFrame        = -1;
        _netFirstDesyncFrame = -1;
        _lastP1Input = _lastP2Input = default;
        Paused = false;

        // Offline dev modes that would otherwise outlive the old sim. Creative edits and
        // recorder playback mutate a sim outside Step; a paused stepper would freeze it.
        if (_creative.Active) _creative.Toggle(_camera, EffectiveCameraZoom() * _dpiScale);
        _recorder.Discard();
        _stepper.Reset();

        // Sim-affecting process state. Desktop hot-reload mutates MovementConfig.Current
        // at arbitrary moments: off for a networked match, back on for offline play, and
        // the file is re-read once so both peers start from what is on disk. A freeze-frame
        // scenario steps the sim on load, which a peer would never see.
        bool online = net != null;
        if (_movementConfigWatcher != null) _movementConfigWatcher.EnableRaisingEvents = !online;
        if (_refClipWatcher != null)        _refClipWatcher.EnableRaisingEvents        = !online;
        if (online && _movementConfigWatcher != null)
            MovementConfig.Load(Path.GetFullPath("configs/movement_config.json"));
        if (online) _config.FreezeFrame = false;

        // Players: a networked match always has two; offline, P2 exists only for a bot.
        _botChoice = online ? "" : (bot ?? "");
        _config.SpawnSecondPlayer = online || _botChoice.Length > 0;
        _matchRules = rules;

        LoadStage(stage);   // new sim + rules, bot, input log, presentation hooks, slow-mo, _simAccum
        if (online) CreateSession();
        _match = new MatchTracker(_sim, _session);
        SyncCameraZoom();
        ResetCamerasForStage();
    }

    // Optional override of game_config's "SpawnSecondPlayer", same contract as
    // StageOverride (set before Run()). The web host passes false so a solo browser
    // game has no bot-driven P2; a networked match still forces the second player on.
    public bool? SecondPlayerOverride { get; set; }

    // Optional override of game_config's "BotOpponent" (which bot drives an offline
    // second player), same contract again. The web lobby's "P2 AI" dropdown sets it.
    public string BotOpponentOverride { get; set; }

    // Set (browser only) when the player asks to quit — Escape / gamepad Back.
    public bool ExitRequested { get; private set; }

    // Host-side browser UX hooks (render/UI only — never feed into sim determinism):
    //   SuppressInput        — while a browser overlay (e.g. Controls help) is open, poll
    //                          neutral input so clicks/keys on the overlay don't act in-game
    //                          and Escape closes the overlay instead of exiting the match.
    //   OnNetDesync          — (firstDesyncFrame, ours, theirs, totalReports) for web desync UI.
    //   OnNetStallTimeout    — (confirmedFrame) when rollback stalls past StallTimeoutSteps.
    //   OnNetStallRecovered  — fired when the sim advances again after a stall timeout.
    public bool SuppressInput { get; set; }
    public event Action<int, ulong, ulong, int> OnNetDesync;
    public event Action<int> OnNetStallTimeout;
    public event Action OnNetStallRecovered;

    // Pause menu hooks (Plans/GAMEPLAY_VISUAL_POLISH.md §7F):
    //   Paused           — offline only: no Simulation.Step, presentation holds, loops fade
    //                      out, and paused wall time is discarded (_simAccum zeroed each
    //                      frame). Ignored while a network session exists, so an online match
    //                      never stalls. Reset by ApplyBeginMatch.
    //   OnMenuRequested  — browser Escape / gamepad Back (press edge, not while SuppressInput)
    //                      raises this instead of setting ExitRequested when it has a subscriber.
    public bool Paused { get; set; }
    public event Action OnMenuRequested;
    private bool OfflinePaused => Paused && _session == null;
    private bool _prevPadBack;

    // Volume slider as shown to the player (0..1); AudioVolume maps it to MasterVolume.
    // Independent of mute. EndFrame re-applies MasterVolume every frame, so live voices follow.
    public float AudioVolume { get; private set; } = MTile.AudioVolume.DefaultSlider;
    public void SetAudioVolume(float slider)
    {
        AudioVolume = MTile.AudioVolume.ClampSlider(slider);
        _audio.Mixer.MasterVolume = MTile.AudioVolume.ToMasterVolume(AudioVolume);
    }

    public bool AudioMuted => _audio.Mixer.Muted;
    public void SetAudioMuted(bool muted)
    {
        if (_audio.Mixer.Muted == muted) return;
        _audio.Mixer.Muted = muted;
        if (muted) _audio.StopAll();
    }

    // Visual comfort settings (Plans/GAMEPLAY_VISUAL_POLISH.md §7F — render-only,
    // never read by the simulation):
    //   ScreenShakeScale — 0..1 multiplier for camera shake trauma and micro-zoom punch (default 1).
    //   ReducedFlashes   — caps additive hit/impact/skin flash brightness gently (default false).
    public float ScreenShakeScale
    {
        get => _hitFeel.ShakeScale;
        set => _hitFeel.ShakeScale = value;
    }

    public bool ReducedFlashes
    {
        get => _hitFeel.ReducedFlashes;
        set
        {
            _hitFeel.ReducedFlashes = value;
            _hitFlash.ReducedFlashes = value;
            SpriteSkin.ReducedFlashes = value;
            if (_motionFx != null) _motionFx.ReducedFlashes = value;
            _absorb.ReducedFlashes = value;
        }
    }

    public readonly record struct NetStatsSnapshot(
        int Frame, int Rollbacks, int Stalls, int Desyncs, int FirstDesyncFrame, int WorstRollbackDepth);

    public NetStatsSnapshot NetStats => _session == null
        ? default
        : new NetStatsSnapshot(_session.Frame, _session.RollbackCount, _session.StallCount,
                               _session.DesyncCount, _netFirstDesyncFrame, _session.WorstRollbackDepth);

    private readonly Camera _camera = new();
    // Local-only shadow camera for MouseGesturePosition (GAMEPLAY_VISUAL_POLISH.md
    // "Who does what" + §3C.5): follows only LocalPlayer with zero opponent shift and
    // zero shake so two-player camera pans never drift gestures or trigger false swipes.
    private readonly Camera _gestureCamera = new() { Buffer = float.PositiveInfinity };
    private IBackdrop _background;

    // Read-only distant-opponent edge marker for HUD rendering (section 3C.4).
    // Null when the opponent is inside the play area or outside live 2P versus play.
    public Camera.OffscreenOpponentIndicator? OffscreenOpponent => _camera.OffscreenOpponent;

    // Active canonical versus play-area bounds in logical screen points (for edge HUD
    // placement inside ultrawide pillarbox bars); null outside canonical versus play.
    public Rectangle? VersusPlayAreaLogical => _versusView is { } v
        ? new Rectangle(
            (int)MathF.Round(v.PlayAreaPx.X / _dpiScale),
            (int)MathF.Round(v.PlayAreaPx.Y / _dpiScale),
            (int)MathF.Round(v.PlayAreaPx.Width / _dpiScale),
            (int)MathF.Round(v.PlayAreaPx.Height / _dpiScale))
        : null;

    private DrawContext _draw;
    private DebugOverlayRenderer _debugOverlay;
    // Render-side scratch for the DebugDrawCoast overlay's predictor rollout + rows.
    private readonly CoastSample[] _coastScratch = new CoastSample[BallisticPredictor.MaxHorizon];
    private readonly ClearanceRow[] _rowScratch  = new ClearanceRow[ClearanceConstraintBuilder.MaxEvents];
    private HudRenderer _hud;
    private readonly DepthsHud _depthsHud = new();
    private readonly BirdCliffHud _birdCliffHud = new();
    private readonly BossBarHud _bossBars = new();
    private readonly MarkerRenderer _markers = new();
    private PrimitiveBatch _prims;
    private DensityField _density;
    private SkeletonMetaballRenderer _metaballs;
    private GlowRenderer _glow;
    private DevDemoRenderer _devDemos;
    private ChunkRenderer _chunkRenderer;
    private BlobShadowRenderer _blobShadows;
    // Launched-avalanche fill zone (render-only look-ahead, offline only). _lastP2Input is
    // the bot's last sample, which the look-ahead holds frozen.
    private readonly AvalancheForecast _avalancheForecast = new();
    private PlayerInput _lastP2Input;
    private GlowTrailField _glowField;
    private AttackGlowSystem _attackGlow;
    private SpriteAttachmentRenderer _attachments;
    private readonly TelegraphList _playerTelegraphScratch = new(32);
    private SpriteSheetLibrary _sheets;
    private VfxPlayer _vfx;
    private CharacterElements _elements;   // always-on character elements (cloaks…)
    private Func<Vector2, bool> _elementSolid;   // their terrain contact (render-side read)
    // HitIds whose terrain-strike burst already played. The sim raises the strike every
    // frame the hitbox overlaps terrain; one burst per attack. Bounded FIFO.
    private readonly HashSet<int> _sparkedHitIds = new();
    private readonly Queue<int> _sparkedOrder = new();
    private readonly ParticleSystem _particles = new(capacity: 2048);
    // Edge-triggered sim events on their way to the render shell, deduped by
    // (sim frame, id) so a rollback replay doesn't re-present them. Particles and audio
    // are both consumers — see Plans/AUDIO_PLAN.md.
    private readonly PresentationEventLog _events = new();
    // Audio. Render-only, like the particle system beside it — see Plans/AUDIO_PLAN.md.
    // Level-triggered sounds are re-derived each frame from sim state; edge-triggered
    // ones arrive through _events, already deduped against rollback replay.
    private readonly GameAudio _audio = new();
    // Screen shake + directional/contact hit cosmetics (Plans/HIT_FEEL_PLAN.md phases
    // 4-6). Render-only, like _particles/_audio beside it — reads sim state each frame,
    // writes nothing back. Declared after _particles/_camera so this inline initializer
    // can reference them (C# runs field initializers in declaration order).
    private readonly HitFeelSystem _hitFeel;
    private readonly HitFlashSystem _hitFlash = new();
    private readonly KoSlowMoController _koSlowMo = new();
    private int _devToneSeq;
    // Cursor trail — a fading ribbon trailing the world-space mouse position.
    private readonly Trail _cursorTrail = new(capacity: 24, lifetime: 0.22f);
    // World-space overlay shapes declared by the players' actions and ITelegraphSource
    // entities this frame; cleared and refilled in Draw, rendered by TelegraphRenderer.
    private readonly TelegraphList _telegraphs = new();
    private readonly BombRenderer _bombs = new();
    private readonly DoorRenderer _doors = new();   // StagePortal doorways, behind the characters
    private readonly TelegraphList _debugQueries = new(32);   // DebugQueryShapes (hitbox overlay)
    private CosmeticUpdateSystem _cosmetics;
    private MotionFxSystem _motionFx;
    private readonly AbsorbRenderer _absorb = new();

    private FileSystemWatcher _movementConfigWatcher;
    private FileSystemWatcher _animConfigWatcher;
    private FileSystemWatcher _refClipWatcher;

    // Procedural skeleton animation for the primary player. Render-only, pull-model
    // (reads sim state via CharacterAnimSample; never writes back). Scale fits the
    // ~62px-tall rig to the player's ~19px body.
    private CharacterAnimator _animator;
    // MLS-deformed artwork drawn over each player's skeleton, resolved per player via
    // GameConfig.PlayerSpriteBindings (fallback: PlayerSpriteBinding). Lazily loaded and
    // cached by binding name; a name whose binding fails to load caches null — the game
    // falls back to the stick figure for that player.
    private readonly Dictionary<string, SpriteSkin> _spriteSkins = new();
    // One animator per secondary player (training dummy, second local player, …),
    // same pull-model. Grown lazily in Update to match the sim's secondary count;
    // index i animates SecondaryPlayers[i].
    private readonly List<CharacterAnimator> _secondaryAnimators = new();
    // The authored clip set, kept so secondary animators built after LoadContent
    // bind the same animations as the primary's.
    private List<AnimationDocument> _skeletonAnims = new();
    // Rig→world scale. Public so offline tooling (MTile.Probe `addcom`) bakes COM
    // anchors against the same value the renderer places the rig with.
    public const float SkeletonScale = 0.6f;
    // Real time -> whole Simulation.Step calls (and TimeScale slow-mo). StepPacer rather than a
    // bare float so frame-time jitter cannot alternate 0 and 2 steps - see StepPacer.cs.
    private readonly StepPacer _simAccum = new();
    // Longest wall interval one frame may hand the sim, in fixed steps. Past this, time is
    // DROPPED rather than banked: a hitch (stage load, alt-tab, breakpoint) would otherwise
    // queue a backlog whose catch-up costs more than the hitch did. Dropping shows up as the
    // world skipping slightly; banking shows up as a freeze followed by a fast-forward.
    private const float MaxCatchUpSteps = 4f;
    // Viewport center, recomputed once at the top of Update and reused in Draw — the
    // camera transform's pivot. Consistent within a frame.
    private Vector2 _screenCenter;

    // High-DPI. The host may supply a hook that switches the window's GL surface to
    // physical pixels and returns the backing scale (MTile.Desktop/MacRetina.cs). The
    // framework still thinks in points, so SyncHighDpi keeps the backbuffer at client
    // size x scale; the camera zoom carries the same factor so framing is unchanged,
    // mouse positions (still reported in points) are multiplied up before they meet the
    // camera, and the HUD is drawn into a points-sized target and blitted (see Draw).
    public static Func<float> HighDpiHook;
    // Optional: the window's size in points, for a host whose ClientBounds is already in
    // pixels (the browser, where it is the canvas's backing size). Null = ClientBounds.
    public static Func<Point> HighDpiPointsHook;
    private float _dpiScale = 1f;
    private Point _dpiClient;
    private RenderTarget2D _backdropTarget;
    // Active canonical versus viewport layout (section 3B); null outside live versus play.
    private Camera.VersusViewLayout? _versusView;

    private bool UseVersusCanonicalZoom()
        => !_creative.Active
        && _fight == null
        && _duelReplay == null
        && _inputReplay == null
        && !_recorder.IsPlayback
        && _sim != null
        && _sim.SecondaryPlayers.Count == 1
        && !string.IsNullOrEmpty(_activeStage)
        && Stages.Get(_activeStage).Versus;

    private float EffectiveCameraZoom()
        => !string.IsNullOrEmpty(_activeStage) && Stages.Get(_activeStage).CameraZoom is float z
            ? z
            : _config.CameraZoom;

    private void SyncCameraZoom()
    {
        if (_creative.Active) { _versusView = null; _camera.ClearDuelFrame(); return; }
        if (GraphicsDevice == null) return;
        var vp = GraphicsDevice.Viewport;
        if (vp.Width <= 0 || vp.Height <= 0) return;
        if (UseVersusCanonicalZoom())
        {
            var view = Camera.ComputeVersusView(vp.Width, vp.Height, _dpiScale);
            _versusView  = view;
            _camera.Zoom = view.PixelZoom;
        }
        else
        {
            _versusView  = null;
            _camera.Zoom = EffectiveCameraZoom() * _dpiScale;
        }
    }

    // A stage with a Scene is a picture, not a game: fixed camera, no HUD.
    private StageScene Scene => _sim == null || string.IsNullOrEmpty(_activeStage) ? null : Stages.Get(_activeStage).Scene;

    // Last word on the camera each Draw, over whatever tracking did.
    private void ApplySceneCamera()
    {
        if (Scene is not { } scene) return;
        var vp = GraphicsDevice.Viewport;
        float ts = Chunk.TileSize;
        if (_sceneGroundY is null)
        {
            int y = -64;   // above every hill; the first solid that is not the tree is the ground
            while (y < 64 && !IsGround(scene.TileX, y)) y++;
            if (y == 64) return;   // not streamed in yet
            _sceneGroundY = y * ts;
        }
        _camera.Zoom = vp.Height / scene.ViewHeight;
        _camera.Position = new Vector2(
            scene.TileX * ts - (scene.ScreenX - 0.5f) * vp.Width / _camera.Zoom,
            _sceneGroundY.Value - scene.AboveGround);

        bool IsGround(int x, int gy)
            => _sim.Chunks.GetCellState(x, gy) == TileState.Solid
            && _sim.Chunks.GetCellType(x, gy) is not (TileType.Wood or TileType.Leaves);
    }
    private float? _sceneGroundY;

    private void ResetCamerasForStage()
    {
        if (_sim == null) return;
        var localPos = LocalPlayer.Body.Position;
        _gestureCamera.Position = localPos;
        _gestureCamera.Zoom     = Camera.CanonicalZoom * _dpiScale;

        if (_fight != null)
        {
            _camera.ClearDuelFrame();
            _camera.Position = FightCameraTarget();
        }
        else if (_duelReplay != null)
        {
            _camera.ClearDuelFrame();
            _camera.Position = DuelCameraTarget();
        }
        else if (UseVersusCanonicalZoom() && OpponentPlayer is { } opp)
        {
            var playArea = _versusView?.PlayAreaPx
                ?? (GraphicsDevice != null
                    ? GraphicsDevice.Viewport.Bounds
                    : new Rectangle(0, 0, Math.Max(1, _config.WindowWidth), Math.Max(1, _config.WindowHeight)));
            _camera.ResetDuelCamera(localPos, opp.Body.Position, playArea);
        }
        else
        {
            _camera.ClearDuelFrame();
            _camera.Position = localPos;
        }
    }

    private void PrepareCameraForFrame(bool gestureHoldActive)
    {
        if (UseVersusCanonicalZoom() && OpponentPlayer is { } opp)
        {
            var playArea = _versusView?.PlayAreaPx ?? GraphicsDevice.Viewport.Bounds;
            _camera.ArmDuelFrame(LocalPlayer.Body.Position, opp.Body.Position, playArea, gestureHoldActive);
        }
        else
        {
            _camera.ClearDuelFrame();
        }
    }

    private void SyncHighDpi()
    {
        if (HighDpiHook == null || !_config.HighDpi) return;
        var client = HighDpiPointsHook?.Invoke() ?? Window.ClientBounds.Size;
        if (client.X <= 0 || client.Y <= 0) return;
        float scale = MathF.Max(1f, HighDpiHook());
        if (client != _dpiClient || scale != _dpiScale)
        {
            _dpiClient = client;
            if (scale != _dpiScale)
            {
                if (!_creative.Active) _camera.Zoom = _camera.Zoom / _dpiScale * scale;
                _dpiScale = scale;
            }
            if (_dpiScale != 1f)
                Console.WriteLine($"[retina] backing scale {_dpiScale}: rendering "
                    + $"{(int)MathF.Round(client.X * _dpiScale)}x{(int)MathF.Round(client.Y * _dpiScale)} "
                    + $"for a {client.X}x{client.Y} window");
        }
        // Re-asserted every frame: the framework resets the backbuffer to the points
        // size whenever the window reports a resize (and we also resize cleanly when
        // moving from 2x back to 1x or resizing a 1x browser viewport).
        int w = (int)MathF.Round(client.X * _dpiScale), h = (int)MathF.Round(client.Y * _dpiScale);
        var pp = GraphicsDevice.PresentationParameters;
        if (pp.BackBufferWidth == w && pp.BackBufferHeight == h) return;
        pp.BackBufferWidth = w;
        pp.BackBufferHeight = h;
        GraphicsDevice.Viewport = new Viewport(0, 0, w, h);
    }

    // Screenshot capture (desktop dev tool) — F12 PNG grab + MTILE_SCREENSHOT headless
    // auto-capture, threaded through Initialize/Update/Draw. See ScreenshotSystem.
    private readonly ScreenshotSystem _screenshots = new();

    // In-game animation recorder (offline dev tool). Ctrl+R record, Ctrl+P scrub. Captures
    // the sim + the exact drawn pose per frame so a take can be reviewed frame-by-frame.
    private readonly GameRecorder _recorder = new();

    // Per-frame animator trace logging during manual play (offline dev tool). Ctrl+L
    // toggles; stop writes .probe/traces/manual_*.csv (TraceExportTests schema — the
    // anim_traces notebook plots it directly).
    private readonly AnimTraceLogger _animTrace = new();

    // Live pause + frame-step (offline dev tool). F6/Pause freezes the sim; F7/'.' advances
    // exactly one Simulation.Step (Shift for a 10-frame burst, hold to repeat). Unlike the
    // recorder's Ctrl+P scrubbing this keeps the sim LIVE, so input is polled on each
    // stepped frame and you can walk a movement/animation transition forward one frame at
    // a time. Skipped in netplay — see FrameStepper.
    private readonly FrameStepper _stepper = new();
    private readonly CreativeMode _creative = new();   // Tab: level editing, sim frozen

    // Stage save/reload dev tool (desktop, offline only). Ctrl+M captures the player
    // position + nearby chunks into Levels/saved/ as a new stage (StageSaver); F5
    // rebuilds the sim from _activeStage for a pristine re-entry of the scenario.
    // _activeStage starts as the config stage and switches to each new save.
    private string _activeStage;
    // Stage.NextStage queued by Simulation.OnStageExit, or a StagePortal's destination queued
    // by Simulation.OnStageTravel; loaded at the start of the next Update.
    private string _pendingStageExit;
    // Once the player has travelled out of the home hub (Stages/HomeStage.cs), every stage
    // they reach by travel gets a return door to it (StagePortal.PlaceReturn). Null = none.
    private string _returnPortalTo;
    // Door travel arrives in a door (StagePortals.ArrivalDoor): _pendingViaDoor marks the
    // queued exit as a StagePortal trip (not a NextStage chain), _arriveFrom hands the stage
    // just left to the next LoadStage (consumed there), and _homeDoorLeftBy is the home door
    // the player last went out through (arriving home from a stage home has no door to).
    private bool   _pendingViaDoor;
    private string _arriveFrom;
    private string _homeDoorLeftBy;
    // Stage markers plus a label per StagePortal that opts in (ShowLabel), rebuilt each frame (render-only).
    private readonly List<TutorialMarker> _markerScratch = new();

    // Fight viewer (`MTile.Desktop -- --fight Fights/<name>.fight.json`): the saved
    // bout being re-simulated on screen, and the fighters its stage spawned (entry
    // order) for the HUD and the camera. Null in ordinary play.
    private readonly FightRecord _fight;
    private readonly EnemyEntity[] _fightBots;
    // Duel replay viewer (`MTile.Desktop -- --duel Fights/<name>.duel`): plays back
    // an 8 Hz duel log frame-for-frame on both P1 and P2.
    private readonly DuelReplay _duelReplay;
    // Match replay (Recording/InputTake.cs). _inputLog collects every stepped input pair
    // since the stage loaded, so Ctrl+S can save the match so far; _inputReplay is a saved
    // one being re-simulated (`--replay <file>`).
    private readonly InputTake _inputLog = new();
    private readonly InputTake _inputReplay;
    private bool _inputReplayDone;
    private bool _duelReplayDone;
    private PlayerInput _lastP1Input;
    private string _configPath;
    private KeyboardState _prevKeys;
    private string _toast;
    private float  _toastTtl;
    // Sticky netcode banner (desync / unreachable peer). See the Draw block that renders
    // it for why this is not a Toast.
    private string _netAlert;
    private Color  _netAlertColor = Color.OrangeRed;
    // Frame the sim was on last Update, to notice a stall ending.
    private int    _netLastFrame = -1;
    // First frame the guard flagged. Later reports are downstream of it, so this is the
    // one worth naming — and its presence marks the banner as un-clearable.
    private int    _netFirstDesyncFrame = -1;

    // Frame-time probe (GameConfig.DebugFrameTimings): per-pass mean+worst over a
    // 60-frame window. This is the primary perf instrument for the WEB build, where no
    // external profiler exists — F11 dumps the last window to the console (devtools on
    // WASM). Slots are resolved once in Initialize; the per-frame path indexes ints.
    private readonly FrameProfiler _prof = new();
    private int _sSim, _sAnim, _sCosmetic, _sBackdrop, _sChunks, _sEntities, _sSkins,
                _sSkeleton, _sParticles, _sOverlays, _sGlow, _sHud, _sPresent;
    private bool _probeSlow, _shownSlow;
    private int  _probeFrames;

    public Game1(string configPath = null, string fightPath = null, string duelReplayPath = null,
                 string inputReplayPath = null)
    {
        // Load game config before the GraphicsDeviceManager finalizes so window
        // prefs take effect on the first frame. The path may be a CLI-selected
        // scenario config (e.g. Testing/freeze.json) — a repo-root CWD copy under
        // configs/ is
        // preferred so edit → F5 iterates; otherwise resolved title-relative via
        // TitleContent → TitleContainer (works on DesktopGL and the Blazor/WASM build).
        _configPath = configPath ?? "configs/game_config.json";
        _config = GameConfig.Load(File.Exists(_configPath)
            ? Path.GetFullPath(_configPath) : _configPath);
        if ((OperatingSystem.IsBrowser() || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MTILE_VFX_STYLE"))) &&
            VfxVariants.TryParseStyle(_config.VfxStyle, out var configuredVfxStyle))
            VfxVariants.Style = configuredVfxStyle;

        // Fight viewer: the saved bout becomes a stage (same terrain, spawn and populate
        // the arena scored it with), registered so F5 reloads it like any other.
        if (fightPath != null)
        {
            _fight     = FightRecord.Load(fightPath);
            _fightBots = new EnemyEntity[_fight.Entries.Count];
            Stages.Register(_fight.ToStage(_fightBots));
            _config.Stage = "fight";
            Console.WriteLine("[fight] " + _fight.Summary());
        }
        else if (duelReplayPath != null)
        {
            _duelReplay = DuelReplay.Load(duelReplayPath);
            var replayStage = _duelReplay.ResolveStage();
            _config.Stage = replayStage.Name;
            _config.SpawnSecondPlayer = true;
            Console.WriteLine($"[duel] loaded {duelReplayPath}: arena={_duelReplay.Arena} turns={_duelReplay.TurnCount} frames={_duelReplay.TotalFrames}");
        }
        else if (inputReplayPath != null)
        {
            _inputReplay = InputTake.Load(inputReplayPath);
            _config.Stage = _inputReplay.Stage;
            _config.SpawnSecondPlayer = _inputReplay.HasSecond;
            Console.WriteLine($"[replay] loaded {inputReplayPath}: stage={_inputReplay.Stage} frames={_inputReplay.Steps.Count}"
                              + (_inputReplay.Tainted ? " (recorded with creative-mode edits: may not reproduce)" : ""));
        }
        _camera.Zoom = _config.CameraZoom;
        _hitFeel = new HitFeelSystem(_particles, _camera);

        bool desktopFullscreen = _config.Fullscreen && !OperatingSystem.IsBrowser();
        _graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth  = _config.WindowWidth,
            PreferredBackBufferHeight = _config.WindowHeight,
            IsFullScreen              = desktopFullscreen,
        };
        if (desktopFullscreen)
        {
            // Borderless fullscreen at the desktop resolution. The default (hardware
            // mode switch) tries to change the MONITOR to the backbuffer size; arbitrary
            // window sizes aren't real display modes, so the driver falls back to the
            // nearest legacy one (1024x768) — stretched, blurry, and it rearranges the
            // desktop on exit. Borderless keeps native pixels and alt-tabs instantly.
            var dm = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
            _graphics.PreferredBackBufferWidth  = dm.Width;
            _graphics.PreferredBackBufferHeight = dm.Height;
            _graphics.HardwareModeSwitch        = false;
        }
        // The glow/metaball passes bind an offscreen RenderTarget mid-frame and then
        // rebind the backbuffer. RenderTargets default to DiscardContents, which would
        // wipe the already-drawn scene on rebind — preserve it so the scene survives.
        _graphics.PreparingDeviceSettings += (s, e) =>
            e.GraphicsDeviceInformation.PresentationParameters.RenderTargetUsage =
                RenderTargetUsage.PreserveContents;
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        // Render frames and sim steps are DECOUPLED: vsync paces presentation, and the sim
        // advances in whole Simulation.FixedDt steps off a wall-clock accumulator (see
        // Update). Sim rate is a property of the game, not of the monitor — under
        // IsFixedTimeStep the two were the same knob, so display refresh and frame overruns
        // both leaked into how fast the world actually ran.
        //
        // This matters most for netplay: peers must agree on sim rate, and with the
        // accumulator they run 60 steps per wall second whatever their refresh rates are,
        // rather than agreeing only because both happened to be pinned to MonoGame's clock.
        // Rollback itself is untouched — RollbackSession is already sim-frame-native
        // (snapshot ring, input rings and checksums are all keyed by sim frame, and TryStep
        // advances exactly one). The only frame-coupled thing was calling it once per
        // Update, which is what the accumulator replaces.
        IsFixedTimeStep = false;
    }

    protected override void Initialize()
    {
        BootMark("Initialize start");
        SyncHighDpi();
        _screenshots.Initialize();

        // Profiler slots, resolved once. Order here is the order they print in.
        _sSim       = _prof.Slot("sim");        // Simulation.Step (all fixed steps this frame)
        _sAnim      = _prof.Slot("anim");       // animation solver (inside cosmetics)
        _sCosmetic  = _prof.Slot("cosmetic");   // rest of the cosmetic pass
        _sBackdrop  = _prof.Slot("backdrop");
        _sChunks    = _prof.Slot("chunks");     // terrain + platforms + sprouts
        _sEntities  = _prof.Slot("entities");
        _sSkins     = _prof.Slot("skins");      // MLS sprite-skin deform + upload
        _sSkeleton  = _prof.Slot("skeleton");   // debug stick figure
        _sParticles = _prof.Slot("fx");         // particles + trails + action overlays
        _sOverlays  = _prof.Slot("debugdraw");  // the DebugDraw* world overlays
        _sGlow      = _prof.Slot("glow");       // GlowTrailField / GlowRenderer passes
        _sHud       = _prof.Slot("hud");
        _sPresent   = _prof.Slot("present");    // SpriteBatch.End flush of the world pass

        // Stages captured in-game (Ctrl+M → Levels/saved/) register before the config
        // lookup so "Stage": "saved_NNN" works across restarts. Desktop only: the
        // registration walks the real filesystem.
        if (!OperatingSystem.IsBrowser())
            StageSaver.RegisterSavedStages(Path.GetFullPath(Path.Combine("Levels", "saved")));

        var stage = Stages.Get(string.IsNullOrEmpty(StageOverride) ? _config.Stage : StageOverride);

        // Movement tuning. On desktop, point at the absolute repo-source path so
        // FileSystemWatcher can hot-reload tuning edits. On web (Blazor WASM), the
        // filesystem APIs throw PlatformNotSupported — load from a title-relative
        // path and skip the watcher.
        // NOTE (rollback): the hot-reload watcher mutates a sim-affecting static at
        // an arbitrary wall-clock moment. It's fine for solo tuning but must be
        // disabled for multiplayer (roadmap §3) so both peers share fixed config.
        if (OperatingSystem.IsBrowser())
        {
            MovementConfig.Load("configs/movement_config.json");
            AnimSolverConfig.Load("configs/anim_solver_config.json");
            ReferenceClipRegistry.LoadOverrides();
        }
        else
        {
            string movementCfgPath = Path.GetFullPath("configs/movement_config.json");
            MovementConfig.Load(movementCfgPath);

            // Hot-reload is a desktop dev convenience only. It mutates a sim-affecting static at an
            // arbitrary moment, so it is off in a networked match (_net != null) whatever the config says.
            if (_config.HotReloadMovementConfig && _net == null)
            {
                _movementConfigWatcher = new FileSystemWatcher(Path.GetDirectoryName(movementCfgPath))
                {
                    Filter = Path.GetFileName(movementCfgPath),
                    NotifyFilter = NotifyFilters.LastWrite,
                    EnableRaisingEvents = true
                };
                _movementConfigWatcher.Changed += (s, e) =>
                {
                    System.Threading.Thread.Sleep(50);
                    MovementConfig.Load(movementCfgPath);
                };
            }

            // Reference clips (LedgePull/Dropdown): baked defaults overridden by
            // ReferenceClips/*.json. Prefer the repo-source copies (same CWD
            // convention as configs/movement_config.json above) so editor saves are what
            // the game loads; fall back to the title-relative bin copies.
            string refClipDir = Path.GetFullPath("ReferenceClips");
            ReferenceClipRegistry.LoadOverrides(Directory.Exists(refClipDir) ? refClipDir : "ReferenceClips");
            if (_config.HotReloadMovementConfig && _net == null && Directory.Exists(refClipDir))
            {
                _refClipWatcher = new FileSystemWatcher(refClipDir)
                {
                    Filter = "*.json",
                    NotifyFilter = NotifyFilters.LastWrite,
                    EnableRaisingEvents = true
                };
                _refClipWatcher.Changed += (s, e) =>
                {
                    System.Threading.Thread.Sleep(50);
                    ReferenceClipRegistry.LoadOverrides(refClipDir);
                };
            }

            // The animation solver weights (configs/anim_solver_config.json). The solver is RENDER-ONLY
            // (never feeds the sim), so hot-reloading it is always safe — no multiplayer gate.
            string animCfgPath = Path.GetFullPath("configs/anim_solver_config.json");
            AnimSolverConfig.Load(animCfgPath);
            _animConfigWatcher = new FileSystemWatcher(Path.GetDirectoryName(animCfgPath))
            {
                Filter = Path.GetFileName(animCfgPath),
                NotifyFilter = NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            _animConfigWatcher.Changed += (s, e) =>
            {
                System.Threading.Thread.Sleep(50);
                AnimSolverConfig.Load(animCfgPath);
            };
        }

        // One-shot config loads for impact tuning. No hot-reload (unlike
        // configs/movement_config.json) — these are sim-affecting per-body parameters
        // and the rollback peers would desync if one side picked up an edit
        // mid-match. Title-relative paths work on both DesktopGL (resolved
        // via TitleContainer) and Blazor WASM (HTTP fetch from wwwroot).
        BootMark("configs loaded");
        ImpactProfiles.Load("configs/impact_profiles.json");
        MaterialStrengths.Load("configs/material_strengths.json");
        FighterCosts.Load("configs/fighter_costs.json");
        BootMark("impact/material configs loaded");

        // A networked match always has two real players (local + remote), so force the
        // second player on regardless of config.
        if (SecondPlayerOverride is bool second) _config.SpawnSecondPlayer = second;
        if (!string.IsNullOrEmpty(BotOpponentOverride)) _config.BotOpponent = BotOpponentOverride;
        if (_net != null) _config.SpawnSecondPlayer = true;

        _matchRules = MatchRulesOverride;
        LoadStage(stage);
        BootMark("stage/sim built");

        if (_net != null) CreateSession();
        _match = new MatchTracker(_sim, _session);

        base.Initialize();
    }

    // Build the RollbackSession for _net over the current _sim (Initialize and BeginMatch).
    private void CreateSession()
    {
        // Drive a RollbackSession over the transport. pollLocal returns the input
        // sampled at the top of Update; send encodes packets onto the wire.
        var net = _net;   // bound to this session's own transport, not whatever _net becomes
        _session = new MTile.Net.RollbackSession(
            _sim, net.LocalPlayerIndex,
            _ => _localInput,
            pkt => net.Send(MTile.Net.InputCodec.Encode(in pkt)));
        // The desync guard had no subscriber anywhere in the codebase, so a
        // divergence incremented a counter nobody read: the peers drifted apart on
        // screen with nothing said in the log. Reporting it is the minimum; recovery
        // is still open (Plans/INTERNET_READY_PLAN.md).
        // The stall gate refuses to advance past a frame it could no longer correct,
        // which is right, but an unreachable peer then looks like a freeze. Say which.
        _session.OnStallTimeout = confirmed =>
        {
            Console.WriteLine($"[net] STALLED {MTile.Net.RollbackSession.StallTimeoutSteps} " +
                              $"steps waiting on the peer past frame {confirmed} — " +
                              "connection is likely gone.");
            // Amber, and clearable: unlike a desync this can resolve on its own if
            // the peer comes back, so Update drops it once the sim advances again.
            if (_netFirstDesyncFrame < 0)
            {
                _netAlert = "WAITING FOR PEER - no input past frame " + confirmed;
                _netAlertColor = Color.Orange;
            }
            OnNetStallTimeout?.Invoke(confirmed);
        };
        _session.OnDesync = (frame, ours, theirs) =>
        {
            Console.WriteLine($"[net] DESYNC frame={frame} ours={ours:x16} " +
                              $"theirs={theirs:x16} count={_session.DesyncCount} " +
                              $"rollbacks={_session.RollbackCount}");
            // Only the FIRST frame is diagnostic — every later one is downstream of
            // it — so name that frame and then just count. Outranks a stall banner
            // and is never cleared: there is no recovery path to clear it for.
            if (_netFirstDesyncFrame < 0) _netFirstDesyncFrame = frame;
            _netAlert = $"DESYNC since frame {_netFirstDesyncFrame} - players are in " +
                        $"different worlds ({_session.DesyncCount} reports)";
            _netAlertColor = Color.OrangeRed;
            OnNetDesync?.Invoke(_netFirstDesyncFrame, ours, theirs, _session.DesyncCount);
        };
    }

    // Transient HUD line for the stage save/reload hotkeys (drawn in Draw, gold).
    // Fight viewer camera: the centroid of the live fighters (so a chase keeps both in
    // frame), the survivor once it is over, or the record's spawn box before anyone
    // exists.
    private Vector2 FightCameraTarget()
    {
        var sum = Vector2.Zero; int n = 0;
        foreach (var b in _fightBots)
        {
            if (b == null || b.IsDead) continue;
            sum += b.Body.Position; n++;
        }
        if (n > 0) return sum / n;
        foreach (var e in _fight.Entries) { sum += new Vector2(e.X, e.Y); n++; }
        return n > 0 ? sum / n : _sim.Player.Body.Position;
    }

    private Vector2 DuelCameraTarget()
    {
        var p1 = _sim.Player.Body.Position;
        if (_sim.SecondaryPlayers.Count == 0) return p1;
        var p2 = _sim.SecondaryPlayers[0].Player.Body.Position;
        return (p1 + p2) * 0.5f;
    }

    // Creative Ctrl+S: write the edited terrain back into the active stage's level file
    // (LevelWriter), in the SOURCE Levels/ (CWD-relative, so launch from the repo root)
    // and mirrored into the build's copy that TitleContainer actually loads, so F5
    // re-enters the edit without a rebuild.
    private void SaveLevel()
    {
        if (OperatingSystem.IsBrowser()) { Toast("level save needs the desktop build"); return; }
        var stage = Stages.Get(_activeStage);
        if (stage.Terrain != null || string.IsNullOrEmpty(stage.TerrainConfig))
        {
            Toast($"stage '{_activeStage}' is built in code, not a level file - Ctrl+M snapshots it to Levels/saved/");
            return;
        }
        bool rooted = Path.IsPathRooted(stage.TerrainConfig);
        string src = rooted ? stage.TerrainConfig : Path.GetFullPath(Path.Combine("Levels", stage.TerrainConfig));
        if (!File.Exists(src))
        {
            Toast($"level save FAILED: no {src} - launch from the repo root");
            return;
        }
        try
        {
            var r = LevelWriter.Overwrite(_sim.Chunks, src);
            if (!rooted)
            {
                string srcRoot = Path.GetFullPath("Levels");
                string binRoot = Path.Combine(AppContext.BaseDirectory, "Levels");
                if (Directory.Exists(binRoot) && !string.Equals(Path.GetFullPath(binRoot).TrimEnd('/', '\\'),
                                                                srcRoot.TrimEnd('/', '\\'), StringComparison.Ordinal))
                    foreach (string f in r.WrittenFiles)
                    {
                        string dst = Path.Combine(binRoot, Path.GetRelativePath(srcRoot, f));
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Copy(f, dst, overwrite: true);
                    }
            }
            _creative.MarkSaved();
            Toast($"saved {Path.GetFileName(src)}: {r.ChunksWritten} chunk file(s) written"
                  + (r.NewExtents > r.OldExtents ? $", Extents {r.OldExtents} -> {r.NewExtents}" : ""));
        }
        catch (Exception ex) { Toast($"level save FAILED: {ex.Message}"); }
    }

    private void Toast(string msg)
    {
        _toast = msg;
        _toastTtl = 4f;
        Console.WriteLine("[stage] " + msg);
    }

    // Ctrl+S (GameRecorder): write the match so far as an input replay. Returns the HUD line.
    private string SaveMatchReplay()
    {
        if (_inputLog.Steps.Count == 0) return null;
        string path = InputTake.DefaultPath();
        try
        {
            _inputLog.Save(path, _sim.Frame, _sim.Checksum());
            return $"saved match replay ({_inputLog.Steps.Count} frames{(_inputLog.Tainted ? ", creative edits: may not reproduce" : "")}) -> {path}";
        }
        catch (Exception ex) { return $"match replay save FAILED: {ex.Message}"; }
    }

    // A queued stage exit / portal trip. Leaving home arms the return door for every stage
    // reached from there on (tutorial -> tutorial_surface keeps it); arriving home clears it.
    // A door trip (viaDoor) also arrives standing in the new stage's door back (LoadStage).
    private void TravelTo(string next, bool viaDoor = false)
    {
        if (!Stages.Exists(next)) { Toast($"no stage '{next}'"); return; }
        bool fromHome = string.Equals(_activeStage, Stages.HomeStageName, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(next, Stages.HomeStageName, StringComparison.OrdinalIgnoreCase))
            _returnPortalTo = null;
        else if (fromHome)
            _returnPortalTo = Stages.HomeStageName;
        if (viaDoor && fromHome) _homeDoorLeftBy = next;
        _arriveFrom = viaDoor ? _activeStage : null;
        LoadStage(Stages.Get(next));
    }

    // The active stage's markers plus a floating label over every StagePortal (render-only).
    private IReadOnlyList<TutorialMarker> StageAndPortalMarkers()
    {
        var stageMarkers = Stages.Get(_activeStage).Markers;
        _markerScratch.Clear();
        foreach (var e in _sim.Entities)
            if (e is StagePortal { ShowLabel: true } p) _markerScratch.Add(StagePortals.Marker(p));
        if (_markerScratch.Count == 0) return stageMarkers;
        if (stageMarkers != null) _markerScratch.InsertRange(0, stageMarkers);
        return _markerScratch;
    }

    // (Re)build the deterministic sim from a stage. Called at startup and by the F5
    // stage-reload hotkey (offline only — a RollbackSession holds a sim reference,
    // so reload/save hotkeys are gated off when _session exists).
    private void LoadStage(Stage stage)
    {
        _sim = new Simulation(_config, stage);
        if (_net == null && _returnPortalTo != null
            && !string.Equals(stage.Name, _returnPortalTo, StringComparison.OrdinalIgnoreCase))
            StagePortal.PlaceReturn(_sim, _returnPortalTo);
        // Arriving through a door: stand in this stage's door back to where we came from.
        string arriveFrom = _arriveFrom;
        _arriveFrom = null;
        if (_net == null && arriveFrom != null)
        {
            bool home = string.Equals(stage.Name, Stages.HomeStageName, StringComparison.OrdinalIgnoreCase);
            var door = StagePortals.ArrivalDoor(_sim.Entities, arriveFrom, home ? _homeDoorLeftBy : null);
            if (door != null) StagePortal.PutPlayerIn(_sim.Player, door);
        }
        _sim.Rules = _matchRules;   // before any Step (ApplyFreezeFrame below steps)
        _match = new MatchTracker(_sim);   // replaced by a session-backed one when networked
        _activeStage = stage.Name;
        _sceneGroundY = null;
        _creative.ResetHistory();
        _simAccum.Reset();
        // Fight / duel replay viewer: record from frame 0 so the bout is scrubbable (Ctrl+P).
        if (_fight != null || _duelReplay != null || _inputReplay != null) _recorder.StartRecording();
        if (_inputReplay != null)
        {
            _inputReplay.Rewind();
            _inputReplayDone = false;
            _botInput = null;
        }
        else if (_duelReplay != null)
        {
            _duelReplay.Bind(_sim);
            _duelReplayDone = false;
            _botInput = null;
        }
        else
        {
            // Offline only: if the stage spawned a second player, spoof its input with a bot.
            // The stage may pick the bot (Stage.BotOpponent, else GameConfig.BotOpponent) and
            // slow its attacks (Stage.BotAttackCooldownScale; Net/Bot/AttackPacing.cs).
            // On a stage with a void (Stage.VoidY) "Apex" means its island version, which
            // knows the drop kills it; stock Apex walks off the rim.
            string botName = _botChoice ?? stage.BotOpponent ?? _config.BotOpponent;
            if (botName == "Apex" && stage.VoidY != null) botName = "ApexIsland";
            _botInput = _net == null && _sim.SecondaryPlayers.Count > 0 && !stage.IdleSecondary
                        && botName != ""
                ? MTile.Net.BotRoster.Create(botName, 0, 1234)
                : null;
            if (_botInput is MTile.Net.IAttackPacedBot paced) paced.AttackCooldownScale = stage.BotAttackCooldownScale;
        }
        if (_inputReplay == null)
            _inputLog.Reset(stage.Name, _sim.SecondaryPlayers.Count > 0, _botInput != null);

        // Cosmetic feedback hooks. The sim raises these during Step; they land in the
        // presentation log rather than spawning particles on the spot, because Step runs
        // again for every rolled-back frame and used to spray a duplicate burst each
        // time. The log drains once per rendered frame, below.
        _events.Reset();   // fresh sim ⇒ frame counter restarts ⇒ old keys are stale
        _sparkedHitIds.Clear(); _sparkedOrder.Clear();   // HitIds restart with the sim
        _motionFx?.Clear();
        _absorb.Clear();
        _vfx?.Clear();
        _bossBars.Clear();
        _hud?.Clear();
        _koSlowMo.Reset();
        _elements?.Clear();
        _audio.StopAll();  // and no voice should survive into a different world
        _sim.OnPlayerKo += (playerIndex, pos) =>
        {
            var victim = playerIndex == 0
                ? _sim.Player
                : (playerIndex - 1 < _sim.SecondaryPlayers.Count ? _sim.SecondaryPlayers[playerIndex - 1].Player : null);
            var dir = victim?.Combat?.LastHitDir ?? Vector2.Zero;
            int payload = dir.LengthSquared() > 1e-4f
                ? (int)MathF.Round(MathF.Atan2(dir.Y, dir.X) * 1000f)
                : 0;
            _events.Emit(_sim.Frame, new PresentationId(PresentationKind.PlayerKo, playerIndex), pos, payload);
        };
        _sim.OnPlayerRespawn += (playerIndex, pos) =>
            _events.Emit(_sim.Frame, new PresentationId(PresentationKind.PlayerRespawn, playerIndex), pos);
        _sim.Chunks.OnTileBrokenImpact += (pos, type, dir, intensity, layer) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.TileBreak,
                                            (int)MathF.Floor(pos.X / Chunk.TileSize),
                                            (int)MathF.Floor(pos.Y / Chunk.TileSize),
                                            (int)layer),
                         pos, (int)type, dir, intensity);
        _sim.Chunks.OnTilePlacedLayer += (pos, type, layer) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.TilePlace,
                                            (int)MathF.Floor(pos.X / Chunk.TileSize),
                                            (int)MathF.Floor(pos.Y / Chunk.TileSize),
                                            (int)layer),
                         pos, (int)type);
        _sim.Chunks.OnThornGrow += (pos, kind) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.ThornGrow,
                                            (int)MathF.Floor(pos.X / Chunk.TileSize),
                                            (int)MathF.Floor(pos.Y / Chunk.TileSize)),
                         pos, kind);
        _sim.Chunks.OnThornCrumble += (pos, type, stage) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.ThornCrumble,
                                            (int)MathF.Floor(pos.X / Chunk.TileSize),
                                            (int)MathF.Floor(pos.Y / Chunk.TileSize)),
                         pos, (int)type | (stage << 8));
        // Entity ids are World-minted and restored with it, so (frame, id) is the same
        // key on a rollback replay — the dedupe holds.
        _sim.OnMassLanded += (id, pos, type, blocks, bodyHit) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.MassLand, id.Index, id.Generation),
                         pos, (int)type | (Math.Min(blocks, 255) << 8)
                              | (bodyHit ? PresentationEvent.MassLandBodyHitBit : 0));
        _sim.OnTerrainStrike += (hitId, pos, dir) =>
            _events.Emit(_sim.Frame, new PresentationId(PresentationKind.TerrainStrike, hitId),
                         pos, (int)MathF.Round(MathF.Atan2(dir.Y, dir.X) * 1000f));
        _sim.OnClank += (a, b, pos, metallic) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.Clank, Math.Min(a, b), Math.Max(a, b)),
                         pos, metallic ? 1 : 0);
        _sim.OnShotBurst += (id, pos, team) =>
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.ShotBurst, id.Index, id.Generation),
                         pos, team);
        _sim.OnChargedBlast += (id, pos, radius) =>
        {
            bool isPineconeTnt = false;
            var entities = _sim.Entities;
            for (int i = 0; i < entities.Count; i++)
            {
                if (entities[i].Id == id)
                {
                    isPineconeTnt = entities[i] is TntExplosive;
                    break;
                }
            }
            _events.Emit(_sim.Frame,
                         new PresentationId(PresentationKind.ChargedBlast, id.Index, id.Generation),
                         pos, (int)radius, Vector2.Zero, isPineconeTnt ? 1f : 0f);
        };
        // Stage exit (TutorialExit): offline only, deferred to the next Update's start.
        _pendingStageExit = null;
        _pendingViaDoor   = false;
        if (_net == null && stage.NextStage != null)
            _sim.OnStageExit += () => { _pendingStageExit = stage.NextStage; _pendingViaDoor = false; };
        // Stage travel (StagePortal): offline only, same deferral. In netplay the doors are inert.
        if (_net == null)
            _sim.OnStageTravel += dest => { _pendingStageExit = dest; _pendingViaDoor = true; };

        if (_config.FreezeFrame) ApplyFreezeFrame();
        SyncCameraZoom();
        ResetCamerasForStage();
    }

    // Turn this frame's fresh presentation events into cosmetics. The only consumer today
    // is the particle system; audio joins here (Plans/AUDIO_PLAN.md §8).
    private void PresentThisFrame(float dt)
    {
        _audio.BeginFrame();
        if (OfflinePaused)
        {
            // Nothing sustains a loop while paused, so EndFrame fades them out (§7F); hit
            // feel, flash and HUD are skipped so they hold. No Step ran, so no events wait.
            _audio.EndFrame(_camera.Position, dt);
            return;
        }

        // Peek fresh body hits before presenting terrain events so simultaneous overlapping
        // terrain flashes/plumes attenuate cleanly while body contact shards layer on top (§5B.4).
        _hitFeel.CollectPendingBodyHits(_sim);
        bool reducedFlashes = _hitFeel.ReducedFlashes;

        // Edge-triggered: each event is already unique per (sim frame, id).
        int tileBreakCount = 0;
        foreach (var e in _events.Pending)
        {
            switch (e.Id.Kind)
            {
                case PresentationKind.TileBreak:
                    tileBreakCount++;
                    break;
                case PresentationKind.PlayerRespawn:
                    Effects.Puff(_particles, e.Position, Color.LimeGreen);
                    break;
                case PresentationKind.PlayerKo:
                {
                    float ang = e.Payload / 1000f;
                    var koDir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                    Effects.HeavyHit(_particles, e.Position, koDir, strength: 1.0f, reducedFlashes: reducedFlashes);
                    Effects.Blast(_particles, e.Position, radius: 44f);
                    Effects.Shockwave(_particles, e.Position, radius: 26f,
                                      new Color(255, 215, 130) * (reducedFlashes ? 0.65f : 1f), life: 0.32f, thickness: 3.5f);
                    _vfx?.Spawn("body_hit_sweet", e.Position, koDir);
                    Effects.Embers(_particles, e.Position, -Vector2.UnitY, new Color(255, 165, 70), count: 16);
                    _hitFeel.ShakeCamera(0.95f, koDir);
                    _hitFeel.ZoomPunchCamera(0.06f);
                    if (_net == null) _koSlowMo.Trigger();
                    break;
                }
                case PresentationKind.MassLand:
                    Effects.MassSplash(_particles, e.Position,
                        TilePalette.BaseColor((TileType)(e.Payload & 0xFF)), (e.Payload >> 8) & 0xFF);
                    break;
                case PresentationKind.TerrainStrike:
                    if (_sparkedHitIds.Add(e.Id.A))
                    {
                        _sparkedOrder.Enqueue(e.Id.A);
                        if (_sparkedOrder.Count > 64) _sparkedHitIds.Remove(_sparkedOrder.Dequeue());
                        float ang = e.Payload / 1000f;
                        var into = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                        _vfx?.Spawn("terrain_strike", e.Position, into);
                        // Sparks kick back off the surface, out against the strike.
                        if (_config.MotionParticles)
                        {
                            Effects.HitSpark(_particles, e.Position, -into, count: 5);
                            if (!_hitFeel.HasBodyHitNear(e.Position))
                                Effects.Flash(_particles, e.Position, reducedFlashes ? 9f : 14f,
                                              new Color(255, 220, 160), 0.06f,
                                              intensity: reducedFlashes ? 0.45f : 1f);
                        }
                    }
                    break;
                case PresentationKind.ShotBurst:
                    Effects.ShotBurst(_particles, e.Position, PlantPalette.Spit, PlantPalette.Team(e.Payload));
                    break;
                case PresentationKind.ChargedBlast:
                    Effects.Blast(_particles, e.Position, e.Payload);
                    if (e.Payload >= 50)
                    {
                        float blastScale = MathHelper.Clamp((e.Payload - 40f) / 52f, 0.25f, 1f);
                        Effects.Flash(_particles, e.Position,
                                      (42f + 36f * blastScale) * (reducedFlashes ? 0.62f : 1f),
                                      new Color(255, 230, 160), 0.14f,
                                      intensity: reducedFlashes ? 0.45f : 1f);
                        Effects.Shockwave(_particles, e.Position, e.Payload * 0.65f,
                                          new Color(255, 200, 120) * (reducedFlashes ? 0.65f : 1f),
                                          life: 0.28f + 0.08f * blastScale, thickness: 2.8f + 1.4f * blastScale);
                        Effects.Shockwave(_particles, e.Position, e.Payload * 0.45f,
                                          Color.White * (reducedFlashes ? 0.65f : 1f), life: 0.18f, thickness: 2.0f);
                        if (e.Intensity > 0.5f)
                            Effects.PineconeSporeBurst(_particles, e.Position, e.Payload, blastScale, reducedFlashes);
                        else
                            Effects.Embers(_particles, e.Position, -Vector2.UnitY, new Color(255, 165, 65), count: 14 + (int)(12 * blastScale));
                        _hitFeel.ShakeCamera(0.45f + 0.45f * blastScale, -Vector2.UnitY);
                    }
                    break;
                case PresentationKind.Clank:
                    _vfx?.Spawn(e.Payload != 0 ? "clank_blade" : "clank_blunt", e.Position, Vector2.UnitX);
                    // Sparks out both ways along the contact, white for blades, hot for blunt.
                    Effects.HitSpark(_particles, e.Position, Vector2.UnitY * -1f, count: 6);
                    Effects.HitSpark(_particles, e.Position, Vector2.UnitX, count: 4);
                    Effects.HitSpark(_particles, e.Position, -Vector2.UnitX, count: 4);
                    Effects.Flash(_particles, e.Position,
                                  (e.Payload != 0 ? 18f : 26f) * (reducedFlashes ? 0.65f : 1f),
                                  e.Payload != 0 ? new Color(235, 245, 255) : new Color(255, 190, 110),
                                  0.08f, intensity: reducedFlashes ? 0.45f : 1f);
                    break;
            }
            _audio.Present(in e);
        }
        if (tileBreakCount > 0)
            Effects.PresentTileBreaks(_particles, _events.Pending, _hitFeel.FrameBodyHits, reducedFlashes, _absorb.Ate);
        _events.Clear();

        // Level-triggered: re-derived from final sim state, so a rollback needs nothing.
        _audio.CollectLevel(_sim, _animator, _secondaryAnimators);
        _audio.EndFrame(_camera.Position, dt);
        // Screen shake + hit cosmetics + victim freeze-shake (Plans/HIT_FEEL_PLAN.md phases 4-6)
        // — own frame-stamp edge-detect, same reasoning as _audio.CollectLevel above.
        _hitFeel.Collect(_sim, dt);
        // White flash on everything hit this frame — same stamp-edge reasoning, but it
        // persists and decays over the next few rendered frames, so it needs real dt.
        _hitFlash.Collect(_sim, dt);
        _hud?.Update(dt);
    }

    // TEMP EXPERIMENT: single-frame corrector inspector (GameConfig.FreezeFrame,
    // set by scenario configs under Testing/).
    // PROTOTYPE: lattice-search oracle (LatticePlanner), drawn orange —
    // freeze mode only.
    private readonly CoastSample[] _latticeTrajectory = new CoastSample[BallisticPredictor.MaxHorizon];
    private int _latticeCount;
    // PHASE 0/1 (Plans/LATTICE_PATH_PLANNER.md): the lattice PATH planner
    // oracle — drawn yellow (path) with red blocked-cell ticks, freeze only.
    private readonly LatticePathPlanner _latticePath = new();
    private readonly CoastSample[] _latticePathBuf = new CoastSample[256];
    private int _latticePathCount;

    private void ApplyFreezeFrame()
    {
        var body = _sim.Player.Body;
        body.Position = new Vector2(
            _config.FreezeFramePosX ?? body.Position.X,
            _config.FreezeFramePosY ?? body.Position.Y);
        body.Velocity = new Vector2(_config.FreezeFrameVelX, _config.FreezeFrameVelY);

        var mc = MovementConfig.Current;

        // PROTOTYPE: lattice-search oracle from the same pre-step state. A
        // longer horizon than the ambient reflex (24 ticks) so the discrete
        // route choices are visible in the overlay.
        _latticeCount = LatticePlanner.Solve(
            _sim.Chunks, body.Polygon, body.Position, body.Velocity,
            _config.FreezeFrameInputX, mc.MaxWalkSpeed, mc.FoldHoverOffset,
            new Vector2(0f, Simulation.WorldGravityY), Simulation.FixedDt,
            24, _latticeTrajectory, out float latticeCost);

        // PHASE 0/1 lattice path planner oracle (Plans/LATTICE_PATH_PLANNER.md):
        // spatial DP from the same pre-step state. u = held direction; hover on
        // at the standing offset (the fold-state configuration).
        _latticePathCount = _config.FreezeFrameInputX == 0 ? 0 : _latticePath.Solve(
            _sim.Chunks, body.Polygon, body.Position, body.Velocity,
            new Vector2(Math.Sign(_config.FreezeFrameInputX), 0f),
            hover: true, mc.FoldHoverOffset, mc.FoldRiseCost, mc.FoldRecoverCost,
            _latticePathBuf, out _, out _);

        _sim.Player.CorrectorDebug.CaptureTrajectories = true;
        _sim.Step(new PlayerInput
        {
            Left  = _config.FreezeFrameInputX < 0,
            Right = _config.FreezeFrameInputX > 0,
            Down  = _config.FreezeFrameDown,
        });
        _config.TimeScale = 0f;
        var cd = _sim.Player.CorrectorDebug;
        Toast($"frozen: pos ({body.Position.X:F1},{body.Position.Y:F1}) " +
              $"vel ({body.Velocity.X:F1},{body.Velocity.Y:F1}) " +
              $"ref={cd.ReferenceCount} bal={cd.BallisticCount} sol={cd.SolvedCount} " +
              "- F5 reloads config");
    }

    protected override void LoadContent()
    {
        BootMark("LoadContent start");
        _spriteBatch = new SpriteBatch(GraphicsDevice);
        _pixel = new Texture2D(GraphicsDevice, 1, 1);
        _pixel.SetData(new[] { Color.White });
        _debugFont = Content.Load<SpriteFont>("DebugFont");
        BootMark("DebugFont loaded");
        // Never let a HUD string crash the game: glyphs missing from the font atlas
        // render as '?' instead of throwing from DrawString mid-Draw.
        _debugFont.DefaultCharacter ??= '?';
        _draw = new DrawContext(_spriteBatch, _pixel);
        _debugOverlay = new DebugOverlayRenderer(_draw);
        _hud = new HudRenderer(_draw, _debugFont);
        _prims = new PrimitiveBatch(GraphicsDevice);
        // Half-res field (downscale 2) — cheaper and softer; 8-bit Color until banding
        // proves we need HalfVector4 (RENDERING_UPGRADE_PLAN spike #0).
        _density = new DensityField(GraphicsDevice, kernelSize: 128, downscale: 2);
        // Optional, like the rock atlas below: the macOS content build ships without the
        // .fx shaders (mgfxc needs Wine — see Content.Mac.mgcb), and their only consumer
        // is the DebugDrawMetaballDemo preview. Skip loading them when the preview is off
        // so browser boots don't issue a pointless 404 fetch for CapsuleSplat.xnb.
        if (_config.DebugDrawMetaballDemo)
        {
            try
            {
                var splatFx     = Content.Load<Effect>("CapsuleSplat");
                var compositeFx = Content.Load<Effect>("MetaballComposite");
                _metaballs = new SkeletonMetaballRenderer(GraphicsDevice, splatFx, compositeFx, downscale: 2);
            }
            catch (ContentLoadException) { _metaballs = null; }
        }
        BootMark("effects loaded");
        _glow = new GlowRenderer(GraphicsDevice);
        _devDemos = new DevDemoRenderer(_prims, _density, _metaballs, _glow);
        _chunkRenderer = new ChunkRenderer(_spriteBatch, _pixel, _camera, GraphicsDevice);
        _blobShadows = new BlobShadowRenderer(_spriteBatch, _camera, GraphicsDevice);
        // Rock grain for tile fills — same raw-PNG loading rules as the backdrop below.
        try
        {
            using var fs1 = OpenAsset("rock1.png");
            using var fs2 = OpenAsset("rock2.png");
            if (fs1 != null && fs2 != null)
            {
                _chunkRenderer.Atlas = TileTextureAtlas.Build(GraphicsDevice,
                    Texture2D.FromStream(GraphicsDevice, fs1),
                    Texture2D.FromStream(GraphicsDevice, fs2));
                // The thrown clod's disc, cut from the same grain per material.
                MassOrbTextures.Build(GraphicsDevice, _chunkRenderer.Atlas);
            }
        }
        catch (Exception) { /* cosmetic only — flat fills without it */ }
        // Ink-and-wash terrain: generated strokes + wash, and the drawn grass tufts.
        if (_config.InkTerrain)
        {
            try
            {
                _chunkRenderer.Ink = TerrainInk.Build(GraphicsDevice);
                using var grass = OpenAsset("grass_tufts.png");
                if (grass != null)
                    _chunkRenderer.GrassTufts = GrassTuftSheet.Build(Texture2D.FromStream(GraphicsDevice, grass));
            }
            catch (Exception) { /* cosmetic only — falls back to whatever was built */ }
        }
        // Block-eater heart and interior vine-crack masks.
        try { _chunkRenderer.ThornArt = ThornArt.Load(GraphicsDevice, OpenAsset); }
        catch (Exception) { /* cosmetic only — falls back to DrawContext shapes */ }
        BootMark("rock atlas built");
        _glowField = new GlowTrailField(GraphicsDevice, downscale: 2)
        {
            Lambda           = 6f,    // ~0.8s visible streak
            HaloWorld        = 6f,    // soft halo ≈ 6 world px
            SourceFill       = 0.95f,
            StampRadiusWorld = 5f,    // blade half-thickness
            StampSpacingWorld = 3f,
        };
        // Load authored skeleton animations (copied next to the binary). Clips live in
        // one dir per base rig — SkeletonStates/<rigName>/ — so the pool matches the
        // animator's skeleton (GameConfig.AnimationRig). There is no procedural
        // fallback: content is authored-only, so an empty pool is fatal. On WASM the
        // directory can't be enumerated, so the clip list comes from a build-generated
        // index.json manifest fetched over HTTP instead.
        BootMark("glow field ready");
        var animRig = SkeletonExamples.Load(
            string.IsNullOrEmpty(_config.AnimationRig) ? SkeletonExamples.BipedName : _config.AnimationRig);
        if (OperatingSystem.IsBrowser())
        {
            string manifestDir = "SkeletonStates/" + animRig.Name;
            _skeletonAnims = AnimationStore.LoadAllFromManifest(manifestDir);
            if (_skeletonAnims.Count == 0)
                throw new InvalidOperationException(
                    $"No animation clips loaded for rig '{animRig.Name}' from wwwroot/{manifestDir}/index.json. " +
                    "That manifest is written by MTile.Web's GenerateClipManifests target from the repo-root " +
                    "SkeletonStates/ tree — rebuild MTile.Web to regenerate it.");
        }
        else
        {
            _skeletonAnims = AnimationStore.LoadAll(
                Path.Combine(AppContext.BaseDirectory, "SkeletonStates", animRig.Name));
        }
        BootMark($"clips loaded ({_skeletonAnims.Count})");
        _animator = new CharacterAnimator(animRig, SkeletonScale, _skeletonAnims);
        BootMark("animator built");
        // Sprite skins load lazily per player in SkinForPlayer (secondary players may
        // not exist yet here).
        _spriteSkins.Clear();
        // Parallax backdrop — loaded straight from PNG (not the content pipeline) so it
        // works without an .mgcb rebuild; silently absent on hosts without the file.
        //
        // Browser gets the quarter-scale *_web variants: Texture2D.FromStream decodes
        // PNGs in managed code, ~5.6 s per megapixel on the interpreted WASM runtime —
        // the full 9-Mpx art was 51 s of frozen main thread (and then failed). The tree
        // layers are baked once into strips and drawn minified 10-40x, so the smaller
        // source doesn't read any different on screen.
        if (_config.DrawBackground)
        {
            bool web = OperatingSystem.IsBrowser();
            try
            {
                if (_config.BackgroundStyle == "trees")
                {
                    // Tree art variants, order matching Layer.Tree indices in
                    // TreeParallaxBackground (0 pine, 1 broadleaf, 2 snag, 3 conifer).
                    // The downsampled set (1024px tall) is preferred on every host;
                    // the pine falls back to the legacy full-res/web copies.
                    var treeNames = new[] { "tree.png", "redwood_tree.png", "deadwood_tree.png", "trees_all_layers.png" };
                    var treeTexs = new List<Texture2D>();
                    foreach (var name in treeNames)
                    {
                        var stream = OpenAsset("trees_small/" + name);
                        if (stream == null && name == "tree.png")
                            stream = OpenAsset(web ? "tree_web.png" : "tree.png");
                        if (stream == null) continue;
                        using (stream) treeTexs.Add(Texture2D.FromStream(GraphicsDevice, stream));
                    }
                    if (treeTexs.Count > 0)
                        _background = new TreeParallaxBackground(GraphicsDevice, treeTexs.ToArray(), _pixel);
                    BootMark("tree backdrop built");
                }
                if (_background == null)
                {
                    using var fs = OpenAsset(web ? "mountain_background_web.png" : "mountain_background.png");
                    if (fs != null)
                        _background = new ParallaxBackground(Texture2D.FromStream(GraphicsDevice, fs), _pixel);
                    BootMark("mountain backdrop built");
                }
            }
            catch (Exception) { _background = null; }
        }
        _attackGlow = new AttackGlowSystem(_animator, _glow, _glowField, SkeletonScale);
        _sheets = new SpriteSheetLibrary(GraphicsDevice);
        _attachments = new SpriteAttachmentRenderer(GraphicsDevice, sheets: _sheets);
        _vfx = new VfxPlayer(GraphicsDevice, _sheets);
        int vfxSheets = _vfx.PreloadSheets();
        BootMark($"vfx sheets preloaded ({vfxSheets})");
        _attachments.SparkSink = _vfx;
        _elements = new CharacterElements(GraphicsDevice);
        _elementSolid = p => TileQuery.IsSolidAt(_sim.Chunks, p.X, p.Y);
        _hitFeel.Vfx = _vfx;
        _attackGlow.ReplacesSlash = p =>
        {
            if (ReferenceEquals(p, _sim.Player)) return _attachments.ReplacesEffect(_animator, "knife");
            for (int i = 0; i < _sim.SecondaryPlayers.Count && i < _secondaryAnimators.Count; i++)
                if (ReferenceEquals(p, _sim.SecondaryPlayers[i].Player))
                    return _attachments.ReplacesEffect(_secondaryAnimators[i], "knife");
            return false;
        };
        _attackGlow.ReplacedBySwingFx = a => _vfx.CanDraw(a.SwingEffect);
        _attackGlow.AnimatorFor = p =>
        {
            for (int i = 0; i < _sim.SecondaryPlayers.Count && i < _secondaryAnimators.Count; i++)
                if (ReferenceEquals(p, _sim.SecondaryPlayers[i].Player)) return _secondaryAnimators[i];
            return null;
        };
        _cosmetics = new CosmeticUpdateSystem(_animator, _secondaryAnimators, _skeletonAnims, SkeletonScale,
                                              _camera, _particles, _cursorTrail, _attackGlow)
        {
            CameraTarget = _fight != null ? FightCameraTarget : _duelReplay != null ? DuelCameraTarget : null,
            Profiler = _prof, AnimSlot = _sAnim,
        };
        _cosmetics.Art = new EntityArtSystem(GraphicsDevice);
        _particles.SoftDot = ParticleSystem.CreateSoftDot(GraphicsDevice);
        _motionFx = new MotionFxSystem(_particles, _animator, _secondaryAnimators, SkeletonScale)
        {
            ReducedFlashes = _hitFeel.ReducedFlashes,
            HasRenderedSwingArc = (p, anim) =>
            {
                var act = p?.CurrentAction;
                if (act == null || VfxVariants.Style == VfxRenderStyle.Sparks) return false;
                if (!string.IsNullOrEmpty(act.SwingEffect))
                {
                    if (_vfx != null && _vfx.CanDraw(act.SwingEffect)) return true;
                    if (anim != null && _attachments != null && _attachments.ReplacesEffect(anim, act.SwingEffect)) return true;
                }
                return act is SlashLikeAction && _attackGlow?.ReplacesSlash?.Invoke(p) == true;
            },
        };
        _cosmetics.MotionFx = _motionFx;
        _cosmetics.Absorb = _absorb;

        // Audio. The bank is optional: with no clips built every kind resolves to null
        // and the mixer no-ops, so the game runs exactly as it does today.
        _audio.Load(Content);
        Console.WriteLine("[boot] " + _audio.Summary);
        BootMark("LoadContent done");
    }

    // A raw PNG under Assets/ — beside the binary on desktop, fetched from wwwroot over
    // HTTP in the browser (relative + forward-slashed for TitleContainer). Null when the
    // file is absent; every caller treats missing art as cosmetic.
    private static Stream OpenAsset(string file)
        => TitleContent.TryOpenRead(OperatingSystem.IsBrowser()
            ? "Assets/" + file
            : Path.Combine(AppContext.BaseDirectory, "Assets", file));

    // Terrain biome skin (Drawing/TerrainBiome.cs): painted block textures for the
    // active stage. Resolved on the first Draw after the stage changes — skins are
    // cached per biome, so this is a string compare on every other frame. Ink look only.
    private string _biomeStage;
    private void ApplyBiome()
    {
        if (_biomeStage == _activeStage) return;
        _biomeStage = _activeStage;
        var skin = _config.InkTerrain && _chunkRenderer.Ink != null
            ? BiomeSkin.Load(GraphicsDevice, OpenAsset, TerrainBiome.Resolve(_config.TerrainBiome, _activeStage))
            : null;
        _chunkRenderer.Skin = skin;
        TilePalette.Skin = skin;
    }

    // The player this client controls + the camera follows. Host (index 0) = primary;
    // joiner (index 1) = the secondary player. Offline = primary.
    // This machine's cursor in screen pixels, sampled in Update for the HUD marker.
    private Point _mouseScreen;

    private PlayerCharacter LocalPlayer =>
        _net != null && _net.LocalPlayerIndex == 1 && _sim.SecondaryPlayers.Count > 0
            ? _sim.SecondaryPlayers[0].Player
            : _sim.Player;

    private PlayerCharacter OpponentPlayer =>
        _sim == null || _sim.SecondaryPlayers.Count == 0
            ? null
            : ReferenceEquals(LocalPlayer, _sim.Player)
                ? _sim.SecondaryPlayers[0].Player
                : _sim.Player;

    // Everyone but LocalPlayer, labelled by slot (primary = P1, secondaries P2, P3, …),
    // for the HUD's top-left health bars. Reused list: called once per frame.
    private readonly List<(string, PlayerCharacter)> _otherPlayers = new();
    private List<(string, PlayerCharacter)> OtherPlayers()
    {
        _otherPlayers.Clear();
        var local = LocalPlayer;
        if (_sim.Player != null && !ReferenceEquals(_sim.Player, local)) _otherPlayers.Add(("P1", _sim.Player));
        for (int i = 0; i < _sim.SecondaryPlayers.Count; i++)
        {
            var p = _sim.SecondaryPlayers[i].Player;
            if (!ReferenceEquals(p, local)) _otherPlayers.Add(($"P{i + 2}", p));
        }
        return _otherPlayers;
    }

    // Two players on a versus stage get the duel strip instead of the health rows.
    private DuelHudInfo? DuelHud()
    {
        if (_sim.SecondaryPlayers.Count != 1 || _fight != null || !Stages.Get(_activeStage).Versus) return null;
        return new DuelHudInfo(_sim.Player, _sim.SecondaryPlayers[0].Player, PlayerNames.P1, PlayerNames.P2,
                               !ReferenceEquals(LocalPlayer, _sim.Player), Match, SkinMark(0), SkinMark(1));
    }

    private Color SkinMark(int index)
    {
        string name = _config.PlayerSpriteBindings != null && index < _config.PlayerSpriteBindings.Count
            ? _config.PlayerSpriteBindings[index] : _config.PlayerSpriteBinding;
        return name switch { "rabbit" => UiPalette.Madder, "badger" => UiPalette.Slate, _ => UiPalette.LineStrong };
    }

    // The local player's rig + held input, paired with LocalPlayer. The HUD and the
    // "about me" debug overlays read these; reading _sim.Player / _sim.CurrentInput
    // instead showed the joiner the host's health, blocks and meters.
    private CharacterAnimator LocalAnimator =>
        ReferenceEquals(LocalPlayer, _sim.Player) || _secondaryAnimators.Count == 0
            ? _animator : _secondaryAnimators[0];
    private PlayerInput LocalHeldInput =>
        ReferenceEquals(LocalPlayer, _sim.Player) ? _sim.CurrentInput : _sim.SecondaryPlayers[0].Ctrl.Current;

    protected override void Update(GameTime gameTime)
    {
        _prof.BeginFrame();
        // A TutorialExit fired during last update's Step: load the next stage now, outside it.
        // A BeginMatch requested from inside the last Update (an event handler) lands here.
        if (_pendingBegin is { } pb) ApplyBeginMatch(pb.Net, pb.Stage, pb.Rules, pb.Bot);
        _inUpdate = true;
        if (_pendingStageExit != null) { var next = _pendingStageExit; _pendingStageExit = null; TravelTo(next, _pendingViaDoor); _pendingViaDoor = false; }
        var keyboardState = Keyboard.GetState();

        // Back is tracked every frame (even under SuppressInput) so the menu hook sees a press
        // edge; with no menu subscriber it stays level-triggered as before.
        bool padBack = GamePad.GetState(PlayerIndex.One).Buttons.Back == ButtonState.Pressed;
        bool padBackEdge = padBack && !_prevPadBack;
        _prevPadBack = padBack;
        bool menuHook = OperatingSystem.IsBrowser() && OnMenuRequested != null;
        if (!SuppressInput && ((menuHook ? padBackEdge : padBack) ||
            (OperatingSystem.IsBrowser()
                ? keyboardState.IsKeyDown(Keys.Escape) && !_prevKeys.IsKeyDown(Keys.Escape)
                : keyboardState.IsKeyDown(Keys.Escape))))
        {
            // A browser page can't Exit() (it throws under KNI/Blazor); the web host either
            // opens its pause menu (OnMenuRequested) or polls ExitRequested and returns to the lobby.
            if (menuHook) OnMenuRequested.Invoke();
            else if (OperatingSystem.IsBrowser()) ExitRequested = true;
            else Exit();
        }

        // One pointer at a time: the HUD's diamond in play, the system arrow when the window
        // is not focused or the creative editor is up. The web page sets its own (index.html).
        if (!OperatingSystem.IsBrowser()) IsMouseVisible = !IsActive || _creative.Active;

        _screenshots.Update(keyboardState);

        // Stage save/reload (desktop dev tool, offline only — see LoadStage).
        // Ctrl+M: capture player pos + nearby chunks to Levels/saved/ as a new stage
        // and make it F5's target. F5: rebuild the sim from the active stage.
        if (_session == null && !OperatingSystem.IsBrowser())
        {
            bool ctrl = keyboardState.IsKeyDown(Keys.LeftControl) || keyboardState.IsKeyDown(Keys.RightControl);
            if (ctrl && keyboardState.IsKeyDown(Keys.M) && !_prevKeys.IsKeyDown(Keys.M))
            {
                try
                {
                    string dir = Path.GetFullPath(Path.Combine("Levels", "saved"));
                    string name = StageSaver.Save(_sim, _config.StageSaveChunkRadius, dir);
                    _activeStage = name;
                    Toast($"saved stage '{name}' - F5 re-enters it; persist via game_config \"Stage\": \"{name}\"");
                }
                catch (Exception ex) { Toast($"stage save FAILED: {ex.Message}"); }
            }
            if (keyboardState.IsKeyDown(Keys.F5) && !_prevKeys.IsKeyDown(Keys.F5))
            {
                // TEMP EXPERIMENT: re-read the active config's freeze fields
                // (+ TimeScale, which a freeze forces to 0; + Stage while
                // frozen) so edit → F5 iterates on a scenario.
                var fresh = GameConfig.Load(File.Exists(_configPath)
                    ? Path.GetFullPath(_configPath) : _configPath);
                _config.FreezeFrame       = fresh.FreezeFrame;
                _config.FreezeFramePosX   = fresh.FreezeFramePosX;
                _config.FreezeFramePosY   = fresh.FreezeFramePosY;
                _config.FreezeFrameVelX   = fresh.FreezeFrameVelX;
                _config.FreezeFrameVelY   = fresh.FreezeFrameVelY;
                _config.FreezeFrameInputX = fresh.FreezeFrameInputX;
                _config.FreezeFrameDown   = fresh.FreezeFrameDown;
                _config.TimeScale         = fresh.TimeScale;
                if (_config.FreezeFrame) _activeStage = fresh.Stage;
                LoadStage(Stages.Get(_activeStage));
                if (!_config.FreezeFrame) Toast($"reloaded stage '{_activeStage}'");
            }
        }

        // Swing-sheet picker: Shift+] steps the slash crescent through its catalog variants,
        // Shift+[ the stab streak (Assets/AnimationEffects/vfx.json), Shift+\ cycles between
        // triangle-spark macros, cel spritesheets, and hand-drawn clipsheet animations. Render-only.
        if (keyboardState.IsKeyDown(Keys.LeftShift) || keyboardState.IsKeyDown(Keys.RightShift))
        {
            if (keyboardState.IsKeyDown(Keys.OemPipe) && !_prevKeys.IsKeyDown(Keys.OemPipe))
            {
                var style = VfxVariants.ToggleStyle();
                _vfx?.Clear();
                Toast(style switch
                {
                    VfxRenderStyle.Sparks    => "VFX style: Triangle Sparks (default)",
                    VfxRenderStyle.Sprites   => "VFX style: Cel Spritesheets",
                    VfxRenderStyle.Clipsheet => "VFX style: Clipsheet Swings + Spark Impacts",
                    _                        => $"VFX style: {style}",
                });
            }
            string effect = keyboardState.IsKeyDown(Keys.OemCloseBrackets) && !_prevKeys.IsKeyDown(Keys.OemCloseBrackets)
                    ? SlashLikeAction.CrescentEffect
                : keyboardState.IsKeyDown(Keys.OemOpenBrackets) && !_prevKeys.IsKeyDown(Keys.OemOpenBrackets)
                    ? StabAction.StreakEffect
                : null;
            if (effect != null && _vfx != null)
            {
                string now = VfxVariants.Cycle(effect, _vfx.Names, +1, out int i, out int n);
                Toast($"{effect}: {now} ({i + 1}/{n})");
            }
        }

        // Audio dev hotkeys: F9 plays the committed dev tone at the player (proves the
        // whole chain — pipeline, bank, mixer, backend — without needing real clips),
        // F10 mutes. Both offline-only, like the stage hotkeys above.
        if (keyboardState.IsKeyDown(Keys.F9) && !_prevKeys.IsKeyDown(Keys.F9))
        {
            // Unique id per press so the dedup table cannot swallow a repeat while paused.
            _audio.Mixer.Fire(new SoundId(SoundKind.DevTone, ++_devToneSeq), _sim.Frame,
                              gain: 1f, pitch: 0f, pos: _sim.Player.Body.Position);
            Toast(_audio.Summary);
        }
        // F11: dump the last complete profiler window, to BOTH the console and a file —
        // neither one alone is readable everywhere:
        //   web     — there is no filesystem, and Console.WriteLine lands in devtools.
        //   desktop — the console is swamped by PlayerCharacter's [move]/[action] tracing,
        //             which scrolls a dump away in well under a second, and the on-screen
        //             line runs off the edge of a small window.
        // APPENDS rather than overwrites: the workflow this exists for is an A/B (toggle a
        // setting, press F11 on each side, compare), which needs both blocks to survive.
        if (keyboardState.IsKeyDown(Keys.F11) && !_prevKeys.IsKeyDown(Keys.F11))
        {
            string dump = _prof.Dump();
            Console.WriteLine("[perf]\n" + dump);
            if (!OperatingSystem.IsBrowser())
            {
                try
                {
                    string path = Path.Combine(AppContext.BaseDirectory, "perf_log.txt");
                    // Stamp each block with what produced it. A dump with no record of the
                    // settings behind it can't be compared against anything measured later,
                    // which defeats the point of appending.
                    File.AppendAllText(path,
                        $"--- {DateTime.Now:HH:mm:ss}"
                        + $"  bg={(_config.DrawBackground ? _config.BackgroundStyle : "off")}"
                        + $"  {GraphicsDevice.Viewport.Width}x{GraphicsDevice.Viewport.Height}"
                        + $"  zoom={EffectiveCameraZoom()}"
                        + $"  stage={_activeStage} ---\n{dump}\n");
                    Toast($"perf -> {path}");
                }
                catch (Exception ex) { Toast($"perf log FAILED: {ex.Message}"); }
            }
        }

        // F8: run the corrector-QP microbenchmark and print to the console. Same code, same
        // captured subproblem, on desktop and in the browser — so the wasm penalty on the
        // sim's hot solver is measured rather than extrapolated. It blocks for ~1.5 s by
        // design (batched under one clock pair; wasm clock resolution is too coarse to time
        // a single ~100 µs solve).
        if (keyboardState.IsKeyDown(Keys.F8) && !_prevKeys.IsKeyDown(Keys.F8))
        {
            Toast("running qp bench...");
            Console.WriteLine("[perf] " + QpBench.Run());
        }
        // ...and the same bench armed by ?qpbench=1 on the web host, which is how the
        // headless driver triggers it (Chrome keeps the function keys for itself).
        if (QpBench.PollStartup(out string qpReport)) Console.WriteLine("[perf] " + qpReport);
        // Backquote: show/hide the on-screen debug text (state readout + frame timings).
        // Not a function key, so it also reaches the canvas in the browser.
        if (keyboardState.IsKeyDown(Keys.OemTilde) && !_prevKeys.IsKeyDown(Keys.OemTilde))
            _config.ShowDebugText = !_config.ShowDebugText;
        // Mute toggle: F10 on desktop, or plain M (no Ctrl, so Ctrl+M stage snapshot stays
        // separate) so browser players aren't blocked by Chrome intercepting function keys.
        bool ctrlHeld = keyboardState.IsKeyDown(Keys.LeftControl) || keyboardState.IsKeyDown(Keys.RightControl);
        if ((keyboardState.IsKeyDown(Keys.F10) && !_prevKeys.IsKeyDown(Keys.F10))
            || (!ctrlHeld && keyboardState.IsKeyDown(Keys.M) && !_prevKeys.IsKeyDown(Keys.M)))
        {
            _audio.Mixer.Muted = !_audio.Mixer.Muted;
            if (_audio.Mixer.Muted) _audio.StopAll();
            Toast(_audio.Mixer.Muted ? "audio muted" : "audio on");
        }
        // Tab: creative (level-editing) mode. Offline only, and not over a recorder
        // playback, which owns the sim and camera itself.
        bool creativeToggled = false;
        if (_session == null && !_recorder.IsPlayback
            && keyboardState.IsKeyDown(Keys.Tab) && !_prevKeys.IsKeyDown(Keys.Tab))
        {
            _creative.Toggle(_camera, EffectiveCameraZoom() * _dpiScale);
            creativeToggled = true;
            _inputLog.Tainted = true;   // edits change the sim outside Step: a saved replay may not reproduce
            Toast(_creative.Active ? "creative mode: sim frozen - Tab to play" : "play");
        }
        bool saveLevel = _creative.Active && !creativeToggled
            && (keyboardState.IsKeyDown(Keys.LeftControl) || keyboardState.IsKeyDown(Keys.RightControl))
            && keyboardState.IsKeyDown(Keys.S) && !_prevKeys.IsKeyDown(Keys.S);
        _prevKeys = keyboardState;

        SyncHighDpi();
        SyncCameraZoom();
        var mouseState = Mouse.GetState();
        _mouseScreen = mouseState.Position;   // points: the HUD is laid out in points
        if (_dpiScale != 1f)
            // The OS reports the cursor in points; everything camera-side is in pixels.
            mouseState = new MouseState(
                (int)MathF.Round(mouseState.X * _dpiScale), (int)MathF.Round(mouseState.Y * _dpiScale),
                mouseState.ScrollWheelValue, mouseState.LeftButton, mouseState.MiddleButton,
                mouseState.RightButton, mouseState.XButton1, mouseState.XButton2);
        var viewport = GraphicsDevice.Viewport;
        if (_screenshots.MouseOverride is var (mfx, mfy))
        {
            _mouseScreen = new Point((int)(mfx * viewport.Width / _dpiScale), (int)(mfy * viewport.Height / _dpiScale));
            mouseState = new MouseState((int)(mfx * viewport.Width), (int)(mfy * viewport.Height),
                mouseState.ScrollWheelValue, mouseState.LeftButton, mouseState.MiddleButton,
                mouseState.RightButton, mouseState.XButton1, mouseState.XButton2);
        }
        _screenCenter = new Vector2(viewport.Width / 2f, viewport.Height / 2f);
        var mouseWorldPos = _camera.ScreenToWorld(mouseState.Position.ToVector2(), _screenCenter);
        _gestureCamera.Position = LocalPlayer.Body.Position;
        var mouseGesturePos = _gestureCamera.ScreenToGesture(mouseState.Position.ToVector2(), _screenCenter, _dpiScale);

        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;

        if (_session != null)
        {
            // Networked: feed the local sample to the session, drain remote arrivals,
            // then advance one rollback step (which may predict, roll back, or stall).
            // The recorder is an offline-only dev tool and stays out of the netcode path.
            var input = SuppressInput
                ? new PlayerInput { MouseWorldPosition = mouseWorldPos, MouseGesturePosition = mouseGesturePos }
                : Controller.Poll(mouseWorldPos, mouseGesturePos);
            _localInput = input;
            while (_net.TryReceive(out var bytes))
                if (MTile.Net.InputCodec.TryDecode(bytes, out var pkt))
                    _session.Receive(in pkt);
            // Advance by real time rather than one step per rendered frame, so both peers
            // run 60 sim steps per wall second whatever their refresh rates are. TimeScale
            // is deliberately NOT applied here: slow-mo is an offline dev knob, and scaling
            // it on one side would desync the pair outright.
            _simAccum.Add(MathF.Min(dt / Simulation.FixedDt, MaxCatchUpSteps));
            int netSteps = 0;
            long tNetSim = _prof.Begin();
            while (_simAccum.TryTake())
            {
                // A false return is the stall cap: we are further ahead of the peer than
                // InputFrameDelay + StallSlack, so no frame ran. Running slower than real
                // time is the CORRECT response there — it is how the peers resynchronise —
                // so drop the banked time instead of queueing it. Queued, the stall would
                // end in a burst of catch-up steps: a visible speed spike, and a way to
                // make the next rollback deeper than it needed to be.
                if (!_session.TryStep()) { _match.Update(); _simAccum.Reset(); break; }
                _match.Update();
                netSteps++;
                // Net trace: a periodic per-frame fingerprint both peers emit. The
                // desync guard only compares checksums for frames that confirm on BOTH
                // ends while still inside the snapshot ring, so a divergence can slip
                // past it; lining these up by frame number across two logs shows the
                // exact frame the sims parted. Off unless explicitly enabled.
                if (_config.NetTrace && _sim.Frame % 30 == 0)
                {
                    var p0 = _sim.Player.Body.Position;
                    var p1 = _sim.SecondaryPlayers.Count > 0
                           ? _sim.SecondaryPlayers[0].Player.Body.Position : Vector2.Zero;
                    Console.WriteLine($"[nettrace] f={_sim.Frame} sum={_sim.Checksum():x16} " +
                                      $"p0={p0.X:F4},{p0.Y:F4} p1={p1.X:F4},{p1.Y:F4} " +
                                      $"rb={_session.RollbackCount} ds={_session.DesyncCount}");
                }
            }
            _simAccum.EndFrame();
            _prof.End(_sSim, tNetSim);   // includes any rollback resim this frame
            // A stall banner is provisional — the peer may simply have been slow. Drop it
            // once the sim actually advances again. A desync banner is not provisional and
            // is deliberately not cleared here.
            if (_netFirstDesyncFrame < 0 && _netAlert != null && _sim.Frame != _netLastFrame)
            {
                _netAlert = null;
                OnNetStallRecovered?.Invoke();
            }
            _netLastFrame = _sim.Frame;
            long tNetCos = _prof.Begin();
            PrepareCameraForFrame(input.LeftClick || input.RightClick);
            _cosmetics.Update(_sim, _config, dt, netSteps * Simulation.FixedDt,
                              mouseWorldPos, _screenCenter, LocalPlayer);
            _gestureCamera.TrackTarget(LocalPlayer.Body.Position, _screenCenter, dt);
            _prof.End(_sCosmetic, tNetCos);
        }
        else if (OfflinePaused)
        {
            // Pause menu (offline only — the branch above owns every networked frame).
            // No Step, no cosmetics, no KO slow-mo clock. Paused wall time is discarded by
            // zeroing the accumulator every frame, so resume adds only that frame's dt.
            _simAccum.Reset();
        }
        else if (_creative.Active)
        {
            // Creative: no Step, no cosmetics (its camera tracking would fight the free
            // camera). Everything still draws from the frozen state.
            _camera.ClearDuelFrame();
            _creative.Update(keyboardState, mouseState, _camera, _screenCenter, _sim, dt);
            if (saveLevel) SaveLevel();
        }
        else
        {
            // Dev recorder: handle Ctrl+R / Ctrl+P and any playback scrubbing. Returns
            // false while in playback (sim frozen) — we skip the normal step + cosmetics.
            _recorder.SaveMatch = _session == null && _inputReplay == null && _duelReplay == null && _fight == null
                ? SaveMatchReplay : null;
            bool live = _recorder.HandleInput(keyboardState, _sim, _camera, _animator,
                                              _secondaryAnimators, SkeletonScale);
            // Pause/step keys. Fed the REAL delta so hold-to-repeat keeps ticking while the
            // sim is frozen, and only while `live` — during playback the sim is already
            // frozen and the recorder owns the same arrow/space scrubbing keys.
            if (live)
            {
                _stepper.HandleInput(keyboardState, dt);

                // Corrector trajectory capture follows the draw flags (write-only
                // diagnostics inside the sim; the buffers are read in Draw below).
                _sim.Player.CorrectorDebug.CaptureTrajectories =
                    _config.DebugDrawCorrectorReference
                    || _config.DebugDrawCorrectorBallistic
                    || _config.DebugDrawCorrectorSolved
                    || _config.DebugDrawCorrectorContacts;

                // Gather this frame's input and advance the simulation by fixed steps.
                var input = SuppressInput
                    ? new PlayerInput { MouseWorldPosition = mouseWorldPos, MouseGesturePosition = mouseGesturePos }
                    : Controller.Poll(mouseWorldPos, mouseGesturePos);
                int stepsRun = 0;
                long tSim = _prof.Begin();
                bool StepOnce()
                {
                    if (_duelReplay != null)
                    {
                        if (_duelReplay.Next(out var p1In, out var p2In))
                        {
                            input = _lastP1Input = p1In;
                            _lastP2Input = p2In;
                            _sim.Step(p1In, p2In);
                            return true;
                        }
                        if (!_duelReplayDone)
                        {
                            _duelReplayDone = true;
                            Toast($"duel replay end (frame {_sim.Frame}, hash {_sim.Checksum():x16}) - F5 replay, Ctrl+P scrub");
                        }
                        return false;
                    }
                    if (_inputReplay != null)
                    {
                        if (_inputReplay.Next(out var r1, out var r2))
                        {
                            input = _lastP1Input = r1;
                            _lastP2Input = r2;
                            if (_inputReplay.SecondDriven) _sim.Step(r1, r2); else _sim.Step(r1);
                            return true;
                        }
                        if (!_inputReplayDone)
                        {
                            _inputReplayDone = true;
                            bool same = _sim.Frame == _inputReplay.SavedFrame && _sim.Checksum() == _inputReplay.SavedChecksum;
                            Toast(same ? $"replay end (frame {_sim.Frame}, matches the recording) - F5 replay, Ctrl+P scrub"
                                       : $"replay end (frame {_sim.Frame}) - DIVERGED from the recording (different build or configs)");
                        }
                        return false;
                    }
                    if (_botInput != null) { _lastP2Input = _botInput.Poll(_sim, _sim.Player.Frame); _sim.Step(input, _lastP2Input); }
                    else                   { _lastP2Input = default; _sim.Step(input); }
                    _inputLog.Add(input, _lastP2Input);
                    return true;
                }
                if (_stepper.Paused)
                {
                    // Paused: the wall clock no longer drives the sim, only the step key
                    // does. Zero the accumulator rather than letting it bank — banked time
                    // would fast-forward the moment you resume, which is exactly the frame
                    // you stopped to look at. Input is still polled above, so holding a
                    // direction and tapping step advances one frame of that input.
                    _simAccum.Reset();
                    while (_stepper.TryConsumeStep())
                    {
                        if (!StepOnce()) break;
                        _match.Update();
                        stepsRun++;
                    }
                }
                else
                {
                    // Slow-/fast-motion: accumulate TimeScale and run that many fixed steps
                    // this frame — <1 skips frames (slow-mo), >1 runs extra, 0 pauses.
                    // Accumulate REAL TIME (in units of fixed steps) rather than one step per
                    // frame, so the sim advances at 60 Hz whatever the display refresh is.
                    // TimeScale still multiplies it, so slow-/fast-motion is unchanged.
                    // Offline-only KO slow-mo multiplies cleanly without mutating _config.TimeScale.
                    if (_net == null) _koSlowMo.Update(dt);
                    float effectiveScale = MathF.Max(0f, _config.TimeScale)
                                         * (_net == null ? _koSlowMo.TimeScale : 1f);
                    _simAccum.Add(MathF.Min(dt / Simulation.FixedDt, MaxCatchUpSteps) * effectiveScale);
                    while (_simAccum.TryTake())
                    {
                        if (!StepOnce()) { _simAccum.Reset(); break; }
                        _match.Update();
                        stepsRun++;
                    }
                    _simAccum.EndFrame();
                }
                if (_config.ShowAvalancheForecast && stepsRun > 0)
                    _avalancheForecast.Update(_sim, _events);
                _chunkRenderer.Forecast = _config.ShowAvalancheForecast ? _avalancheForecast : null;
                _prof.End(_sSim, tSim);
                float simDt = stepsRun * Simulation.FixedDt;

                // Cosmetic-only pass: sprite sync, skeleton animators, knife trail,
                // particles, landing puff, camera tracking — reads sim state, never writes.
                // Animators tick on simDt (lockstep with physics, incl. slow-mo).
                long tCos = _prof.Begin();
                PrepareCameraForFrame(input.LeftClick || input.RightClick);
                _cosmetics.Update(_sim, _config, dt, simDt,
                                  _duelReplay != null || _inputReplay != null ? _lastP1Input.MouseWorldPosition : mouseWorldPos,
                                  _screenCenter, LocalPlayer);
                _gestureCamera.TrackTarget(LocalPlayer.Body.Position, _screenCenter, dt);
                _prof.End(_sCosmetic, tCos);

                // Record AFTER cosmetics so the captured pose + RigRoot reflect this frame.
                if ((_duelReplay == null && _inputReplay == null)
                    || (stepsRun > 0 && !_duelReplayDone && !_inputReplayDone))
                    _recorder.CaptureFrame(_sim, _camera, _animator, _secondaryAnimators, SkeletonScale, dt);

                // Trace log AFTER cosmetics for the same reason (this frame's solved pose);
                // rows only on frames the animator ticked, timestamped in sim time.
                _animTrace.Capture(_animator, _sim.Player, simDt);
            }
            else
            {
                _camera.ClearDuelFrame();
            }
            _animTrace.HandleInput(keyboardState);
        }

        // Drain the presentation log once per RENDERED frame — not once per Step, since a
        // rollback runs many Steps inside one frame. Everything here is already deduped.
        PresentThisFrame(dt);

        _probeSlow |= gameTime.IsRunningSlowly;
        _toastTtl -= dt;

        _inUpdate = false;
        base.Update(gameTime);
    }

    // Player index → binding name (PlayerSpriteBindings[i], else the fallback) → skin.
    // Secondary players fall back to P1's binding last: a binding authored on another rig
    // than AnimationRig fails to load (SpriteSkin rejects the mismatch), and an unskinned
    // P2 reads as a bug rather than as a missing cosmetic.
    private SpriteSkin SkinForPlayer(int index)
    {
        string name = _config.PlayerSpriteBindings != null && index < _config.PlayerSpriteBindings.Count
            ? _config.PlayerSpriteBindings[index] : null;
        return SkinByName(name)
            ?? SkinByName(_config.PlayerSpriteBinding)
            ?? (index > 0 ? SkinForPlayer(0) : null);
    }

    // Cached by name; a failed load caches null (TryLoad logs once) → stick figure.
    // On WASM the binding (and the PNGs it names, resolved relative to it) is fetched from
    // wwwroot over HTTP, so the path has to stay relative and forward-slashed.
    private SpriteSkin SkinByName(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (!_spriteSkins.TryGetValue(name, out var skin))
        {
            string path = OperatingSystem.IsBrowser()
                ? "SpriteBindings/" + name + ".json"
                : Path.Combine(AppContext.BaseDirectory, "SpriteBindings", name + ".json");
            _spriteSkins[name] = skin = SpriteSkin.TryLoad(GraphicsDevice, path, _animator.Skeleton);
        }
        return skin;
    }

    protected override void Draw(GameTime gameTime)
    {
        // Capture this frame to an offscreen target (if a screenshot is pending), so the
        // save is immune to window focus/occlusion. Null when nothing is being captured.
        SyncHighDpi();
        SyncCameraZoom();
        ApplySceneCamera();
        RenderTarget2D shotTarget = _screenshots.BeginCapture(GraphicsDevice);

        GraphicsDevice.Clear(Color.Black);

        var activeStage = Stages.Get(_activeStage);
        if (_chunkRenderer?.Light != null) _chunkRenderer.Light.Ambient = activeStage.AmbientLight;
        if (_background is TreeParallaxBackground treeBg) treeBg.Backdrop = activeStage.Backdrop;
        using (_prof.Measure(_sBackdrop))
        {
            if (_background != null && _dpiScale != 1f)
            {
                // The backdrops lay out in raw screen units (tree heights, strip sizes,
                // scroll rates), so under high-DPI they draw into a points-sized layer
                // with a points-space camera and are stretched over the frame — the same
                // softness they had when the OS did the stretching.
                if (_backdropTarget == null || _backdropTarget.Width != _dpiClient.X
                                            || _backdropTarget.Height != _dpiClient.Y)
                {
                    _backdropTarget?.Dispose();
                    _backdropTarget = new RenderTarget2D(GraphicsDevice, _dpiClient.X, _dpiClient.Y);
                }
                GraphicsDevice.SetRenderTarget(_backdropTarget);
                GraphicsDevice.Clear(Color.Black);
                float pixelZoom = _camera.Zoom;
                _camera.Zoom = pixelZoom / _dpiScale;
                _background.Draw(_spriteBatch, _camera, _screenCenter / _dpiScale);
                _camera.Zoom = pixelZoom;
                GraphicsDevice.SetRenderTarget(shotTarget);   // null = the backbuffer
                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp);
                _spriteBatch.Draw(_backdropTarget, GraphicsDevice.Viewport.Bounds, Color.White);
                _spriteBatch.End();
            }
            else _background?.Draw(_spriteBatch, _camera, _screenCenter);
        }

        _spriteBatch.Begin(transformMatrix: _camera.GetDrawTransform(_screenCenter));

        var player = _sim.Player;

        // NOTE: these Draw-side scopes measure the CPU cost of BUILDING the batch, not the
        // GPU work — SpriteBatch is deferred, so the actual submission lands in the
        // `present` scope at the closing End(). Read them as "managed cost per pass".
        using (_prof.Measure(_sChunks))
        {
            ApplyBiome();
            float terrainTime = (float)gameTime.TotalGameTime.TotalSeconds;
            _chunkRenderer.Absorb = _recorder.IsPlayback ? null : _absorb;   // keeps live clocks: not for scrubbing
            _chunkRenderer.Draw(_sim, terrainTime);
            _chunkRenderer.DrawOverlays(_sim.Chunks, _prims, _camera.GetDrawTransform(_screenCenter), terrainTime);
            _blobShadows.Draw(_sim);
            _doors.Draw(_draw, _sim);
        }

        long tEnt = _prof.Begin();
        // Entities before the player so the player overlays them when they overlap.
        foreach (var e in _sim.Entities)
        {
            float flash = _hitFlash.Intensity(e.Id);
            var   shake = _hitFeel.FreezeShakeOffset(e.Id);
            if (e.Sprite != null)
            {
                e.Sprite.Flash = flash;
                var saved = e.Sprite.Position;
                e.Sprite.Position = saved + shake;
                e.Sprite.Draw(_draw);
                e.Sprite.Position = saved;
            }
            else _debugOverlay.DrawPolygon(e.Body.Polygon, e.Body.Position + shake,
                                           HitFlashTracker.Whiten(e.Color, flash));
        }
        _prof.End(_sEntities, tEnt);

        if (_config.DrawPlayerSprites)
        {
            if (player.Sprite != null)
            {
                player.Sprite.Flash = _hitFlash.Intensity(player.Id);
                var saved = player.Sprite.Position;
                player.Sprite.Position = saved + _hitFeel.FreezeShakeOffset(player.Id);
                player.Sprite.Draw(_draw);
                player.Sprite.Position = saved;
            }
            foreach (var (p, _) in _sim.SecondaryPlayers)
                if (p.Sprite != null)
                {
                    p.Sprite.Flash = _hitFlash.Intensity(p.Id);
                    var saved = p.Sprite.Position;
                    p.Sprite.Position = saved + _hitFeel.FreezeShakeOffset(p.Id);
                    p.Sprite.Draw(_draw);
                    p.Sprite.Position = saved;
                }
        }
        // Sprite skins: each player's bound artwork deformed over its rig's live pose,
        // resolved per player (P1/P2 can wear different bindings). Drawn between the
        // placeholder sprites and the debug skeleton, outside the SpriteBatch pass
        // (each skin issues its own device draw) — split the batch around them.
        long tSkins = _prof.Begin();
        if (_config.DrawPlayerSpriteSkin)
        {
            var cam = _camera.GetDrawTransform(_screenCenter);
            float frameDt = OfflinePaused ? 0f : (float)gameTime.ElapsedGameTime.TotalSeconds;   // paused: hold
            bool split = false;
            var skinLight = _config.LightCharacters ? _chunkRenderer.Light : null;
            var skin0 = SkinForPlayer(0);
            if (skin0 != null)
            {
                _spriteBatch.End(); split = true;
                Vector2 root; int facing;
                if (_recorder.TryPlaybackPrimary(out var pc)) { root = pc.RootWorldPos; facing = pc.Facing; }
                else { root = AttackGlowSystem.RigRoot(player, _animator, SkeletonScale) + _hitFeel.FreezeShakeOffset(player.Id); facing = _animator.DisplayFacing; }
                int dir = facing == 0 ? 1 : facing;
                var rootXf = Affine2.FromTRS(root, 0f, new Vector2(dir * SkeletonScale, SkeletonScale));
                _elements.Update(player, skin0, _animator.Pose, rootXf, frameDt, _elementSolid);
                _elements.Draw(cam, player, skin0.Elements, front: false);
                // The skin alone squashes through a turning clip's mirror (TurnScale).
                var skinXf0 = Affine2.FromTRS(root, 0f, new Vector2(dir * SkeletonScale * _animator.TurnScale, SkeletonScale));
                skin0.Draw(cam, _animator.Pose, skinXf0, flash: _hitFlash.Intensity(player.Id), front: _animator.FrontBones, light: skinLight,
                           shade: 1f - EnterDoorAction.DarkenFor(player.CurrentAction, player.CurrentActionVars));
                _elements.Draw(cam, player, skin0.Elements, front: true);
            }
            for (int i = 0; i < _sim.SecondaryPlayers.Count && i < _secondaryAnimators.Count; i++)
            {
                var skin = SkinForPlayer(i + 1);
                if (skin == null) continue;
                if (!split) { _spriteBatch.End(); split = true; }
                var p = _sim.SecondaryPlayers[i].Player;
                var anim = _secondaryAnimators[i];
                Vector2 root; int facing;
                if (_recorder.TryPlaybackSecondary(i, out var sc)) { root = sc.RootWorldPos; facing = sc.Facing; }
                else { root = AttackGlowSystem.RigRoot(p, anim, SkeletonScale) + _hitFeel.FreezeShakeOffset(p.Id); facing = anim.DisplayFacing; }
                int dir = facing == 0 ? 1 : facing;
                var rootXf = Affine2.FromTRS(root, 0f, new Vector2(dir * SkeletonScale, SkeletonScale));
                _elements.Update(p, skin, anim.Pose, rootXf, frameDt, _elementSolid);
                _elements.Draw(cam, p, skin.Elements, front: false);
                var skinXf = Affine2.FromTRS(root, 0f, new Vector2(dir * SkeletonScale * anim.TurnScale, SkeletonScale));
                skin.Draw(cam, anim.Pose, skinXf, flash: _hitFlash.Intensity(p.Id), front: anim.FrontBones, light: skinLight,
                          shade: 1f - EnterDoorAction.DarkenFor(p.CurrentAction, p.CurrentActionVars));
                _elements.Draw(cam, p, skin.Elements, front: true);
            }
            if (split) _spriteBatch.Begin(transformMatrix: cam);
        }
        // Short grass over the characters' feet (ink terrain only; no-op otherwise).
        _chunkRenderer.DrawGrassFront(_sim.Chunks);
        // +1 blocks (leaves) over the characters, see-through; under fluids and telegraphs.
        _chunkRenderer.DrawForeground(_sim, (float)gameTime.TotalGameTime.TotalSeconds);
        _prof.End(_sSkins, tSkins);

        long tSkel = _prof.Begin();
        if (_config.DebugDrawSkeleton)
        {
            // In playback the rig is drawn from the recorder's captured pose (already
            // loaded into the animator) at the captured root — RigRoot reads animator
            // clip/δ state the snapshot doesn't restore, so the live recompute would drift.
            Vector2 primRoot; int primFacing;
            if (_recorder.TryPlaybackPrimary(out var pc)) { primRoot = pc.RootWorldPos; primFacing = pc.Facing; }
            else { primRoot = AttackGlowSystem.RigRoot(player, _animator, SkeletonScale) + _hitFeel.FreezeShakeOffset(player.Id); primFacing = _animator.DisplayFacing; }
            _animator.Draw(_draw, primRoot, primFacing,
                           _config.DebugDrawSkeletonJoints, _config.DebugHighlightPlantFoot);

            // Secondary players' rigs — same anchoring, each from its own animator.
            for (int i = 0; i < _sim.SecondaryPlayers.Count && i < _secondaryAnimators.Count; i++)
            {
                var p = _sim.SecondaryPlayers[i].Player;
                var anim = _secondaryAnimators[i];
                Vector2 root; int facing;
                if (_recorder.TryPlaybackSecondary(i, out var sc)) { root = sc.RootWorldPos; facing = sc.Facing; }
                else { root = AttackGlowSystem.RigRoot(p, anim, SkeletonScale) + _hitFeel.FreezeShakeOffset(p.Id); facing = anim.DisplayFacing; }
                anim.Draw(_draw, root, facing,
                          _config.DebugDrawSkeletonJoints, _config.DebugHighlightPlantFoot);
            }
        }
        if (_config.DebugDrawBodies)
        {
            _debugOverlay.DrawPolygon(player.Body.Polygon, player.Body.Position,
                (player.IsGrounded ? Color.LimeGreen : Color.Orange) * 0.5f);
            foreach (var (p, _) in _sim.SecondaryPlayers)
                _debugOverlay.DrawPolygon(p.Body.Polygon, p.Body.Position,
                    (p.IsGrounded ? Color.LimeGreen : Color.Orange) * 0.5f);
            foreach (var e in _sim.Entities)
                _debugOverlay.DrawPolygon(e.Body.Polygon, e.Body.Position, Color.White * 0.3f);
        }
        _prof.End(_sSkeleton, tSkel);

        long tFx = _prof.Begin();
        // Particles over gameplay but under debug overlays.
        // Water over the characters, so a submerged body reads as under the surface.
        _chunkRenderer.DrawFluids(_sim.Chunks, (float)gameTime.TotalGameTime.TotalSeconds);
        _particles.Draw(_draw);
        _cursorTrail.Draw(_draw,
            new Color(255, 240, 180, 220), new Color(255, 100, 40, 0),
            3f);

        HighWindRenderer.Draw(_draw, _sim, _camera, GraphicsDevice.Viewport, (float)gameTime.TotalGameTime.TotalSeconds);

        // Telegraph pass, in world space on top of the bodies. Sim objects DECLARE
        // shapes into one list — players' current actions (charge dots, pulse rings;
        // secondary players too, since the training dummy's tells are its attack
        // telegraphs), then ITelegraphSource entities (enemy wind-ups, the block-grab
        // tether tint) — and TelegraphRenderer draws them. Nothing sim-side touches
        // the SpriteBatch. Emission order is draw order: actions under entities.
        _telegraphs.Clear();
        EmitPlayerTelegraph(player, _animator);
        for (int i = 0; i < _sim.SecondaryPlayers.Count; i++)
        {
            var p = _sim.SecondaryPlayers[i].Player;
            var anim = i < _secondaryAnimators.Count ? _secondaryAnimators[i] : null;
            EmitPlayerTelegraph(p, anim);
        }
        foreach (var e in _sim.Entities)
            if (e is ITelegraphSource ts) ts.Telegraph(_telegraphs);
        // Seed-bar cursor ghost for the player at this keyboard (render-only).
        PlantGhost.Emit(_telegraphs, LocalPlayer, _sim.Chunks, _sim.Entities, LocalHeldInput.MouseWorldPosition);
        TelegraphRenderer.Draw(_draw, _telegraphs, _vfx);
        // TNT bombs (live + held in TntSummonAction), over their own ring/arc telegraphs.
        _bombs.Draw(_draw, _sim);
        _prof.End(_sParticles, tFx);

        long tDbg = _prof.Begin();
        if (_config.DebugDrawHitboxes)
        {
            foreach (var hb in _sim.Hitboxes.All)
                _debugOverlay.DrawHitbox(hb);
            // Query regions that aren't Hitboxes (the grab's latch box, block-grab reach):
            // actions declare them, gated here so the sim never knows the flag exists.
            _debugQueries.Clear();
            player.CurrentAction.DebugQueryShapes(_debugQueries, player.Body, player.CurrentActionVars);
            foreach (var (p, _) in _sim.SecondaryPlayers)
                p.CurrentAction.DebugQueryShapes(_debugQueries, p.Body, p.CurrentActionVars);
            TelegraphRenderer.Draw(_draw, _debugQueries, _vfx);
        }

        if (_config.DebugDrawForceFields)
            foreach (var f in _sim.ForceFields.All)
                _debugOverlay.DrawForceField(f);

        if (_config.DebugDrawHurtboxes)
            foreach (var hb in _sim.Hurtboxes.All)
                _debugOverlay.DrawHurtbox(hb);

        // The debug overlays below are about "me": the player this client controls.
        var local = LocalPlayer;
        if (_config.DebugDrawPlayerOrientation)
        {
            var bodyPos = local.Body.Position;
            _debugOverlay.DrawConstraintArrow(bodyPos, new Vector2(local.Facing, 0f), Color.Magenta);
            _debugOverlay.DrawLine(bodyPos, LocalHeldInput.MouseWorldPosition, Color.Yellow * 0.6f, 1);
        }

        if (_config.DebugDrawConstraints)
            foreach (var body in _sim.Bodies)
                foreach (var c in body.Constraints)
                    if (c is SurfaceContact sc)
                        _debugOverlay.DrawConstraintArrow(sc.Position, sc.Normal,
                            c is FloatingSurfaceDistance ? Color.Cyan : Color.Yellow);

        // Corridor probe ahead of the local player, in their facing direction. The scan is
        // pure and render-local — this call never feeds back into the sim.
        if (_config.DebugDrawCorridor)
            _debugOverlay.DrawCorridor(CorridorProbe.Scan(local.Body, _sim.Chunks, local.Facing));

        // C-space obstacle boundary near the player — what the row builder plans against.
        if (_config.DebugDrawCObstacles)
            _debugOverlay.DrawCObstacles(_sim.Chunks, local.Body.Polygon, local.Body.Position, 160f);

        // Step-planner plans: treads, foot targets, landing wishes, rejections.
        // Draws nothing unless a locomotion clip with contact spans is running over terrain.
        if (_config.DebugDrawStepPlanner && LocalAnimator != null)
            _debugOverlay.DrawStepPlan(LocalAnimator.Planner);

        // Predicted coast (BallisticPredictor) from the player's current state under the
        // currently-held input. Pure render-local rollout — identity modifiers (action
        // modifiers aren't reproduced here; the overlay approximates the baseline coast).
        if (_config.DebugDrawCoast)
        {
            var inp = LocalHeldInput;
            int dirX = (inp.Right ? 1 : 0) - (inp.Left ? 1 : 0);
            int n = BallisticPredictor.Predict(
                local.Body, _sim.Chunks, dirX, inp.Down, local.IsGrounded,
                MovementModifiers.Identity, local.Gravity,
                Simulation.FixedDt, 20, _coastScratch);
            _debugOverlay.DrawCoast(local.Body.Position, _coastScratch, n);

            // Clearance rows the coast implies (constraint builder, step 2) —
            // the violations the corrector will exist to resolve.
            int nRows = ClearanceConstraintBuilder.Build(
                _sim.Chunks, local.Body.Polygon, _coastScratch, n,
                margin: 2f, ClearanceConstraintBuilder.DefaultDeepViolation,
                _rowScratch, out _);
            _debugOverlay.DrawClearanceRows(_coastScratch, _rowScratch, nRows);
        }

        // Corrector maneuver trajectories, exactly as the active state computed
        // them this timestep (captured in CorrectorScratch): reference (gold,
        // frozen at entry), ballistic coast (aqua), solved/corrected (magenta).
        {
            var cd = player.CorrectorDebug;
            if (_config.DebugDrawCorrectorReference && cd.ReferenceCount > 0)
                _debugOverlay.DrawTrajectory(cd.ReferenceTrajectory, cd.ReferenceCount, Color.Gold);
            if (_config.DebugDrawCorrectorBallistic && cd.BallisticCount > 0)
                _debugOverlay.DrawTrajectory(cd.BallisticTrajectory, cd.BallisticCount, Color.Aqua);
            if (_config.DebugDrawCorrectorSolved && cd.SolvedCount > 0)
                _debugOverlay.DrawTrajectory(cd.SolvedTrajectory, cd.SolvedCount, Color.Magenta);
            if (_config.DebugDrawCorrectorContacts && cd.ContactCount > 0)
                _debugOverlay.DrawContactForces(cd.ContactPos, cd.ContactDv, cd.ContactCount);
            // PROTOTYPE: lattice-search oracle path (LatticePlanner).
            if (_latticeCount > 0)
                _debugOverlay.DrawTrajectory(_latticeTrajectory, _latticeCount, Color.Orange);
            // PHASE 0/1: lattice PATH planner (Plans/LATTICE_PATH_PLANNER.md) —
            // yellow path, red ticks on blocked lattice cells (the C-obstacle
            // bitmap: the phase-0 visual gate).
            if (_latticePathCount > 0)
            {
                _debugOverlay.DrawTrajectory(_latticePathBuf, _latticePathCount, Color.Yellow);
                float half = _latticePath.DebugCell * 0.5f;
                for (int cy = 0; cy < _latticePath.DebugHeight; cy++)
                for (int cx = 0; cx < _latticePath.DebugWidth; cx++)
                {
                    if (!_latticePath.DebugBlocked(cx, cy)) continue;
                    var c = _latticePath.DebugCellCenter(cx, cy);
                    _debugOverlay.DrawLine(c - new Vector2(half, half),
                                           c + new Vector2(half, half), Color.Red, 1);
                }
            }
        }

        // Enemy health bars in world space, drawn just above each wounded body.
        foreach (var e in _sim.Entities)
            if (_config.DebugDrawHealthBars && e.Health < e.MaxHealth) _debugOverlay.DrawEntityHealthBar(e);
        _prof.End(_sOverlays, tDbg);

        // The deferred world pass actually submits here — everything batched above pays
        // its GPU-upload/draw-call cost inside this End(), not at the Draw call sites.
        using (_prof.Measure(_sPresent))
            _spriteBatch.End();

        // PrimitiveBatch layer (gradients / curves / surfaces) draws in world space on
        // top of the SpriteBatch pass. Demo card for now; real users (metaballs) land later.
        if (_config.DebugDrawPrimitiveDemo)
            _devDemos.DrawPrimitiveDemo(_camera.GetDrawTransform(_screenCenter),
                              new Vector2(player.Body.Position.X, player.Body.Position.Y - 80f));

        if (_config.DebugDrawDensityDemo)
            _devDemos.DrawDensityDemo(_camera.GetDrawTransform(_screenCenter),
                            new Vector2(player.Body.Position.X, player.Body.Position.Y - 80f));

        if (_config.DebugDrawMetaballDemo && _metaballs != null)
            _devDemos.DrawMetaballDemo(_camera.GetDrawTransform(_screenCenter),
                             new Vector2(player.Body.Position.X, player.Body.Position.Y - 70f));

        // Glowing-shape pass (world space): the slash apex renders as a glowing triangle +
        // trail here, since the glow renderers need their own pass outside the SpriteBatch.
        var camTransform = _camera.GetDrawTransform(_screenCenter);
        long tGlow = _prof.Begin();
        // Frozen during playback: the glow advances its own trail state from dt and reads
        // a live RigRoot, neither of which is valid while scrubbing a recorded take.
        if (!_recorder.IsPlayback)
        {
            float dt = OfflinePaused ? 0f : (float)gameTime.ElapsedGameTime.TotalSeconds;   // paused: hold
            _attackGlow.Draw(camTransform, _sim, _config, dt);
            var root = AttackGlowSystem.RigRoot(player, _animator, SkeletonScale);
            _attachments.DrawAnimator(camTransform, _animator,
                Affine2.FromTRS(root, 0, new Vector2(_animator.DisplayFacing * SkeletonScale, SkeletonScale)), dt);
            for (int i = 0; i < _sim.SecondaryPlayers.Count && i < _secondaryAnimators.Count; i++)
            {
                var p = _sim.SecondaryPlayers[i].Player;
                var anim = _secondaryAnimators[i];
                root = AttackGlowSystem.RigRoot(p, anim, SkeletonScale);
                _attachments.DrawAnimator(camTransform, anim,
                    Affine2.FromTRS(root, 0, new Vector2(anim.DisplayFacing * SkeletonScale, SkeletonScale)), dt);
            }
        }
        else _attachments.ClearHistory();
        _vfx.Update(OfflinePaused ? 0f : (float)gameTime.ElapsedGameTime.TotalSeconds);
        _vfx.Draw(camTransform);
        if (!_recorder.IsPlayback) _absorb.DrawGlow(_prims, camTransform);

        if (_config.DebugDrawGlowDemo)
            _devDemos.DrawGlowDemo(camTransform,
                         new Vector2(player.Body.Position.X, player.Body.Position.Y - 70f));

        _prof.End(_sGlow, tGlow);

        long tHud = _prof.Begin();
        // World-space overlays that belong to fight/creative modes draw first in world space.
        if (_fight != null)
            FightHud.DrawWorld(_spriteBatch, _pixel, camTransform, _fightBots);
        if (_creative.Active)
            _creative.DrawWorld(_spriteBatch, _pixel, _camera, _screenCenter);

        // Ultrawide (>16:9) ink bars in versus play so wider monitors see the same 420-unit
        // play field without cropping vertical jump height (section 3B).
        if (_versusView is { HasPillarbox: true } versusView)
        {
            var fullVp = GraphicsDevice.Viewport;
            int leftW  = versusView.PlayAreaPx.Left;
            int rightX = versusView.PlayAreaPx.Right;
            int rightW = fullVp.Width - rightX;
            int edgeW  = Math.Max(1, (int)MathF.Round(2f * _dpiScale));
            var barFill = new Color(27, 21, 18);   // --ink-900 (#1B1512)
            var barEdge = new Color(56, 44, 36);   // warm ink (#382C24)
            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp);
            if (leftW > 0)
            {
                _spriteBatch.Draw(_pixel, new Rectangle(0, 0, leftW, fullVp.Height), barFill);
                _spriteBatch.Draw(_pixel, new Rectangle(Math.Max(0, leftW - edgeW), 0, Math.Min(edgeW, leftW), fullVp.Height), barEdge);
            }
            if (rightW > 0)
            {
                _spriteBatch.Draw(_pixel, new Rectangle(rightX, 0, rightW, fullVp.Height), barFill);
                _spriteBatch.Draw(_pixel, new Rectangle(rightX, 0, Math.Min(edgeW, rightW), fullVp.Height), barEdge);
            }
            _spriteBatch.End();
        }

        // Single screen-space HUD pass: under high-DPI, lay out in logical points and scale
        // straight to the backbuffer via Matrix.CreateScale(_dpiScale), avoiding a RenderTarget
        // allocation, RT switch, full-screen clear, and full-screen blit every frame.
        bool hudScaled = _dpiScale != 1f;
        var hudVp = hudScaled ? new Viewport(0, 0, _dpiClient.X, _dpiClient.Y) : GraphicsDevice.Viewport;
        var hudCam = hudScaled ? camTransform * Matrix.CreateScale(1f / _dpiScale, 1f / _dpiScale, 1f) : camTransform;
        var hudTransform = hudScaled ? Matrix.CreateScale(_dpiScale, _dpiScale, 1f) : Matrix.Identity;

        _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
                           null, null, null, hudTransform);

        var entities = _sim.Entities;
        if (Scene == null) _hud.Draw(hudVp, LocalPlayer, LocalAnimator, _mouseScreen, OtherPlayers(), _config.ShowDebugText,
                  duel: DuelHud(), drawCursor: !IsMouseVisible && !OperatingSystem.IsBrowser());
        _bossBars.Draw(_spriteBatch, _debugFont, _pixel, hudVp, entities,
                       (float)gameTime.ElapsedGameTime.TotalSeconds);
        if (string.Equals(_activeStage, "depths", StringComparison.OrdinalIgnoreCase))
            _depthsHud.Draw(_spriteBatch, _debugFont, hudVp, _sim);
        if (string.Equals(_activeStage, "bird_cliff", StringComparison.OrdinalIgnoreCase))
            _birdCliffHud.Draw(_spriteBatch, _debugFont, hudVp, _sim);
        if (_config.DrawFighterNames)
            FightHud.DrawNameLabels(_spriteBatch, _debugFont, hudCam, entities);
        _markers.Draw(_draw, _debugFont, hudCam, hudVp,
                      StageAndPortalMarkers(), _activeStage, LocalPlayer.Body.Position,
                      (float)gameTime.ElapsedGameTime.TotalSeconds);
        if (_fight != null)
            FightHud.Draw(_spriteBatch, _debugFont, _pixel, hudVp, _fight, _fightBots, _sim,
                          _recorder.IsRecording);
        _recorder.DrawHud(_spriteBatch, _debugFont);
        string stepLine = _stepper.HudLine(_sim.Frame);
        if (stepLine != null)
        {
            var stepPos = new Vector2(8, 70);
            _spriteBatch.DrawString(_debugFont, stepLine, stepPos + new Vector2(1, 1), Color.Black);
            _spriteBatch.DrawString(_debugFont, stepLine, stepPos, Color.Cyan);
        }
        if (_animTrace.Active)
        {
            var tracePos = new Vector2(8, 88);
            _spriteBatch.DrawString(_debugFont, "[TRACE]  Ctrl+L stop+save", tracePos + new Vector2(1, 1), Color.Black);
            _spriteBatch.DrawString(_debugFont, "[TRACE]  Ctrl+L stop+save", tracePos, new Color(255, 90, 70));
        }
        if (_creative.Active)
            _creative.DrawHud(_spriteBatch, _debugFont, _pixel, hudVp.Width);

        if (_config.DebugFrameTimings && _config.ShowDebugText)
        {
            string probe = _prof.Report + (_shownSlow ? "  CATCH-UP" : "");
            string counts = $"particles {_particles.Count}  entities {entities.Count}  F11 dumps to console";
            var probePos = new Vector2(8, 96);
            _spriteBatch.DrawString(_debugFont, probe, probePos + new Vector2(1, 1), Color.Black);
            _spriteBatch.DrawString(_debugFont, probe, probePos, _shownSlow ? new Color(255, 90, 70) : Color.LimeGreen);
            _spriteBatch.DrawString(_debugFont, counts, probePos + new Vector2(1, 17), Color.Black);
            _spriteBatch.DrawString(_debugFont, counts, probePos + new Vector2(0, 16), Color.Gray);
        }

        if (_toastTtl > 0f && _toast != null && Scene == null)
        {
            var toastPos = new Vector2(8, 136);
            _spriteBatch.DrawString(_debugFont, _toast, toastPos + new Vector2(1, 1), Color.Black);
            _spriteBatch.DrawString(_debugFont, _toast, toastPos, Color.Gold);
        }

        if (_netAlert != null)
        {
            var pos = new Vector2(8, 156);
            _spriteBatch.DrawString(_debugFont, _netAlert, pos + new Vector2(1, 1), Color.Black);
            _spriteBatch.DrawString(_debugFont, _netAlert, pos, _netAlertColor);
        }

        _spriteBatch.End();
        _prof.End(_sHud, tHud);

        if (shotTarget != null && _screenshots.EndCapture(shotTarget, _spriteBatch, GraphicsDevice))
            Exit();

        // Close the profiling frame. IsRunningSlowly is latched across the window on the
        // same schedule as the profiler's, so the CATCH-UP flag and the numbers beside it
        // describe the same span.
        _prof.EndFrame();
        if (++_probeFrames >= _prof.WindowFrames)
        {
            _shownSlow = _probeSlow;
            _probeSlow = false;
            _probeFrames = 0;
        }

        base.Draw(gameTime);
    }

    // Emits a player's current action telegraph into `_telegraphs`, suppressing any swing
    // sprite whose effect is already authored as a clip attachment on that player's animator
    // (so migrated clips don't double-render while charge dots, guard rings, enemy telegraphs,
    // and unmigrated moves stay untouched).
    private void EmitPlayerTelegraph(PlayerCharacter p, CharacterAnimator anim)
    {
        string swing = p.CurrentAction?.SwingEffect;
        if (anim == null || string.IsNullOrEmpty(swing) || _attachments == null
            || !_attachments.ReplacesEffect(anim, swing))
        {
            p.CurrentAction.Telegraph(_telegraphs, p.Body, p.CurrentActionVars);
            return;
        }
        _playerTelegraphScratch.Clear();
        p.CurrentAction.Telegraph(_playerTelegraphScratch, p.Body, p.CurrentActionVars);
        SpriteAttachmentRenderer.CopyFilteringEffect(_playerTelegraphScratch, _telegraphs, swing);
    }

    protected override void UnloadContent()
    {
        _attachments?.Dispose();
        _animTrace.Stop();   // flush a trace left running at exit
        foreach (var skin in _spriteSkins.Values) skin?.Dispose();
        _spriteSkins.Clear();
        _pixel?.Dispose();
        _backdropTarget?.Dispose();
        _density?.Dispose();
        _metaballs?.Dispose();
        _glowField?.Dispose();
        _movementConfigWatcher?.Dispose();
        _animConfigWatcher?.Dispose();
        _refClipWatcher?.Dispose();
        base.UnloadContent();
    }
}
