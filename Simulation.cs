using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The deterministic game world. Owns every piece of state the simulation reads or
// writes — players, entities, chunks, combat registries, dynamic platforms — and
// advances them by one fixed timestep via Step(input). Knows nothing about
// rendering, hardware input, or wall-clock time: those live in Game1, strictly
// downstream of (and feeding into) this object.
//
// This is the rollback-netcode core. SimRunner is the headless test analogue and
// mirrors the same phase ordering. Goal 4 will make Step's state snapshot/restorable;
// for now the job is just to isolate it from the render shell and run it on a fixed dt.
public sealed class Simulation : IEntitySpawner, IChunkProvider, ITargetSource
{
    // Fixed simulation timestep. Every Step advances the world by exactly this much,
    // regardless of wall-clock frame time — a hard requirement for deterministic
    // replay. Game1 still runs at this rate (IsFixedTimeStep), but the sim no longer
    // trusts the GameTime value; it uses this constant.
    public const float FixedDt = 1f / 60f;

    public static readonly Vector2 Gravity = new(0f, 600f);
    // Exposed so action FSMs can compute ballistic launch velocities against the
    // same gravity vector the physics world integrates with.
    public static float WorldGravityY => Gravity.Y;

    private readonly ChunkMap _chunks;
    private readonly HitboxWorld  _hitboxes  = new();
    private readonly HurtboxWorld _hurtboxes = new();
    // Frame-scoped holding/push fields (COMBAT_FEEL_PLAN Phase 2). Same lifecycle
    // as _hitboxes: cleared every Step, re-published by live action states, applied
    // as forces BEFORE the physics step. Never snapshotted — regenerates from FSM
    // state after a restore exactly like hitboxes do.
    private readonly ForceFieldWorld _fields = new();
    // The ECS world: owns EntityId allocation and the live-only registry components
    // (PhysicsBodyComponent / EntityRef / PlayerRef). Single source of truth for the
    // body + entity sets; the lists it replaced (_bodies/_entities/_hittables) are gone.
    private readonly World _world = new();
    // Per-step projections of the World into plain lists. Rebuilt each Step in World
    // (spawn) order; never the source of truth, just a view the physics API + the
    // collect-then-iterate phases consume. Reused to keep allocations off the hot path.
    private readonly List<PhysicsBody> _bodyScratch   = new();
    private readonly List<Entity>      _entityScratch = new();
    // Ids of the entities to rebuild during Restore, collected from the restored
    // EntityData store before re-registering the live-only ref stores (so the
    // re-registration doesn't structurally modify a store mid-query).
    private readonly List<EntityId>               _restoreIdScratch   = new();
    private readonly Dictionary<EntityId, Entity> _restoreLiveScratch = new();
    // Cached read-only projections for Entities / Bodies / Players so render/bot/sim
    // callers don't allocate fresh List<>s every access. Invalidated on Spawn/Destroy/Restore.
    private readonly List<Entity>          _entitiesCache = new();
    private readonly List<PhysicsBody>     _bodiesCache   = new();
    private readonly List<PlayerCharacter> _playersCache  = new();
    private bool _entitiesDirty = true;
    private bool _bodiesDirty   = true;
    // Cached per-step callbacks (avoid allocating 4–6 closures/delegates every Step).
    private Func<EntityId, IHittable>   _resolveHittable;
    private Func<EntityId, PhysicsBody> _resolveBody;
    private Action<EntityId>            _onGrabHeld;
    private Action<EntityId>            _onThrown;
    private Func<int, int, bool>        _isCellOccupiedByBody;
    private Func<int, int, bool>        _isCellOccupiedByPlant;
    private static readonly Polygon     _cellBox = Polygon.CreateRectangle(Chunk.TileSize, Chunk.TileSize);
    // Cached chunk coordinates for endless terrain streaming so stationary players
    // skip the (2*rx+1)*(2*ry+1) dictionary scan every step. Invalidated on Restore.
    private readonly List<Point> _lastStreamChunk = new();
    private bool _streamCacheValid;
    // Per-frame intersection pass; owns the cross-frame (HitId,Target) dedupe table.
    private readonly CombatSystem _combat = new();
    // Spike-tile contact damage (BLOCK_OWNERSHIP_SPIKES §2). Instance-owned like
    // _combat: its per-victim cooldown table is cross-frame sim state (snapshotted).
    public int SpikeLastHitFrame(EntityId id) => _spikes.LastHitFrameOf(id);

    private readonly SpikeContactSystem _spikes = new();
    // Crystal-wave contacts (todo.txt #7): push-out while forming, damage when grown.
    // Stateless across frames (the per-wave tally lives in ChunkMap.Crystals).
    private readonly CrystalContactSystem _crystals = new();
    // Single deterministic HitId source shared by all players + entities.
    private readonly HitIdAllocator _hitIds = new();

    private PlayerCharacter _player;
    private readonly Controller _controller = new();
    private Vector2 _playerSpawn;
    // Co-op (Stage.Coop): no player-vs-player hits, and secondary players respawn too.
    // Set at construction from the stage; never changes mid-match.
    public bool Coop { get; private set; }
    // Versus (Stage.Versus): marks a PvP duel stage. Dead secondaries respawn at the
    // stage's second start on every non-co-op stage, Versus or not.
    public bool Versus { get; private set; }
    private Vector2 _secondSpawn;
    // Kill plane (Stage.VoidY): a player whose body centre is below this world Y dies and
    // goes through the ordinary KO -> respawn path. +infinity = the stage has no void.
    // Set at construction from the stage; never changes mid-match, so not snapshotted.
    public float VoidY { get; private set; } = float.PositiveInfinity;
    // Where dead players come back. Starts at the stage's PlayerSpawn; a stage may move
    // it (a checkpoint). Snapshotted, so a stage ticker that moves it rolls back cleanly.
    private const float CoopRespawnOffsetX = 24f;

    // Where a dead co-op partner comes back: beside the checkpoint, at the first of a few
    // fixed offsets whose body box is free of solid tiles (a cave checkpoint can sit
    // against a wall), else on the checkpoint itself. Pure function of terrain + RespawnPoint.
    private Vector2 CoopRespawnSpot()
    {
        // A checkpoint that is itself not clear (a hand-placed test fixture) can't be judged: keep the plain offset.
        if (!BodyBoxClear(_playerSpawn, 16f)) return _playerSpawn + new Vector2(CoopRespawnOffsetX, 0f);
        ReadOnlySpan<float> offsets = stackalloc float[] { CoopRespawnOffsetX, 2 * CoopRespawnOffsetX, 3 * CoopRespawnOffsetX, -CoopRespawnOffsetX, 0f };
        foreach (float dx in offsets)
        {
            var p = _playerSpawn + new Vector2(dx, 0f);
            if (BodyBoxClear(p, 16f)) return p;
        }
        return _playerSpawn;
    }

    private bool BodyBoxClear(Vector2 c, float r)
    {
        int T = Chunk.TileSize;
        int a0 = (int)MathF.Floor((c.X - r) / T), a1 = (int)MathF.Ceiling((c.X + r) / T) - 1;
        int b0 = (int)MathF.Floor((c.Y - r) / T), b1 = (int)MathF.Ceiling((c.Y + r) / T) - 1;
        for (int a = a0; a <= a1; a++)
            for (int b = b0; b <= b1; b++)
                if (_chunks.GetCellState(a, b) == TileState.Solid) return false;
        return true;
    }

    // Line-search straight upward from `baseSpawn` until the player body's AABB overlaps
    // no solid tiles. Returns `baseSpawn` unchanged when already clear, and guarantees a
    // player can never respawn embedded inside blocks built or regenerated over spawn.
    public Vector2 FindSafeRespawn(Vector2 baseSpawn, PhysicsBody body)
    {
        var cur = body.Bounds;
        float offL = cur.Left   - body.Position.X - 0.5f;
        float offR = cur.Right  - body.Position.X + 0.5f;
        float offT = cur.Top    - body.Position.Y - 0.5f;
        float offB = cur.Bottom - body.Position.Y + 0.5f;

        var pos = baseSpawn;
        const int MaxSteps = 128;
        for (int step = 0; step < MaxSteps; step++)
        {
            int x0 = (int)MathF.Floor((pos.X + offL) / Chunk.TileSize);
            int x1 = (int)MathF.Floor((pos.X + offR) / Chunk.TileSize);
            int y0 = (int)MathF.Floor((pos.Y + offT) / Chunk.TileSize);
            int y1 = (int)MathF.Floor((pos.Y + offB) / Chunk.TileSize);

            int highestSolidRow = int.MaxValue;
            for (int gx = x0; gx <= x1; gx++)
                for (int gy = y0; gy <= y1; gy++)
                    if (_chunks.GetCellState(gx, gy) == TileState.Solid && gy < highestSolidRow)
                        highestSolidRow = gy;

            if (highestSolidRow == int.MaxValue)
                return pos;

            float nextY = highestSolidRow * Chunk.TileSize - offB - 1f;
            pos.Y = nextY < pos.Y - 1f ? nextY : pos.Y - Chunk.TileSize;
        }
        return pos;
    }
    public Vector2 RespawnPoint { get => _playerSpawn; set => _playerSpawn = value; }

    // Secondary PlayerCharacters: full hittables whose Controllers are never fed
    // hardware input (real input drives _player only). Each secondary keeps its own
    // respawn point in _secondarySpawns (lockstep with _secondaryPlayers).
    private readonly List<(PlayerCharacter Player, Controller Ctrl)> _secondaryPlayers = new();
    private readonly List<Vector2>                                   _secondarySpawns  = new();

    // Stage-owned scene props: per-frame tickers (moving platforms) and the platform
    // shapes themselves. Populate fills these; Step ticks every callback; the chunk
    // map already holds each platform as a solid-shape provider.
    private readonly List<Action<float>>                       _stageTickers = new();
    private readonly List<(MovingRectangle Rect, Color Color)> _platforms    = new();

    // Absolute elapsed sim time (seconds), advanced by one FixedDt per Step. Drives
    // moving-platform tickers as a pure function of time so platforms snapshot/restore
    // with no hidden accumulator state.
    private float _elapsed;
    // Step counter. Snapshotted, so it rewinds with a rollback and a replayed frame
    // carries the same number it did the first time — which is what makes
    // (Frame, id) usable as a presentation-event dedup key. See Plans/AUDIO_PLAN.md §4.
    private int _frame;

    // Configure the World's component stores once per construction, before any entity
    // is registered. Two flavors:
    //   • Live-only ref stores (PlayerRef/EntityRef/PhysicsBodyComponent) wrap class
    //     objects — skipped by the World snapshot, rebuilt from rehydrated entities on
    //     restore.
    //   • Snapshotted value stores (EntityData/PlayerData/BodyStateComp) hold the
    //     serializable entity + player state and ARE captured. BodyStateComp and
    //     PlayerData wrap reference state (a body's maintained-contact list; a player's
    //     history arrays / cloned abilities), so they register
    //     deep-clone hooks — a shallow array copy would alias that live state into the
    //     snapshot.
    private void MarkWorldStores()
    {
        _world.MarkLiveOnly<PlayerRef>();
        _world.MarkLiveOnly<EntityRef>();
        _world.MarkLiveOnly<PhysicsBodyComponent>();
        _world.SetCloner<BodyStateComp>(b => new BodyStateComp { State = b.State.DeepCopy() });
        _world.SetCloner<PlayerData>(d => d.DeepCopy());
        _resolveHittable = ResolveHittable;
        _resolveBody     = ResolveBody;
        _onGrabHeld      = id => { if (ResolveHittable(id) is PlayerCharacter pc) pc.Combat.MarkGrabbed(pc.Frame); };
        _onThrown        = id => { if (ResolveHittable(id) is PlayerCharacter pc) pc.Combat.RegisterThrown(pc.Frame, FixedDt); };
        _isCellOccupiedByBody  = IsCellOccupiedByBody;
        _isCellOccupiedByPlant = IsCellOccupiedByPlant;
    }

    private bool IsCellOccupiedByPlant(int gtx, int gty)
    {
        foreach (var r in _world.Query<EntityRef>())
            if (r.Component1.Obj is PlantEntity p && !p.IsDead && !p.Spent && p.CellX == gtx && p.CellY == gty)
                return true;
        return false;
    }

    // True when any solid-colliding physical body overlaps cell (gtx, gty). Used by
    // LivingRootOverlay.Tick so regrowing terrain waits while a player or enemy is inside
    // the pocket instead of committing Solid over them.
    private bool IsCellOccupiedByBody(int gtx, int gty)
    {
        float half = Chunk.TileSize * 0.5f;
        var center = new Vector2(gtx * Chunk.TileSize + half, gty * Chunk.TileSize + half);
        float left = center.X - half, right = center.X + half;
        float top  = center.Y - half, bottom = center.Y + half;
        foreach (var r in _world.Query<PhysicsBodyComponent>())
        {
            var b = r.Component1.Body;
            if (b.IgnoreTiles) continue;
            var bb = b.Polygon.GetBoundingBox(b.Position);
            if (bb.Right <= left || bb.Left >= right || bb.Bottom <= top || bb.Top >= bottom) continue;
            if (Collision.Check(b.Polygon, b.Position, 0f, _cellBox, center, 0f).Intersects) return true;
        }
        return false;
    }

    // Register a player/entity in the World: mint its id, stamp it on the object, and
    // add the registry components. Order of registration across the sim's lifetime is
    // canonical (primary, secondaries, entities in spawn order) and reproduced on
    // restore, so World iteration matches the old list order.
    private void RegisterPlayer(PlayerCharacter p)
    {
        var id = _world.Create();
        p.Id = id;
        _world.Add<PlayerRef>(id).Obj = p;
        _world.Add<PhysicsBodyComponent>(id).Body = p.Body;
        // Snapshotted state mirrors — empty now, populated from the live player at each
        // Snapshot() via CaptureState; the World captures them as the rollback substrate.
        _world.Add<PlayerData>(id);
        _world.Add<BodyStateComp>(id);
        _playersCache.Add(p);
        _bodiesDirty = true;
    }

    // Resolve an EntityId to its live IHittable for CombatSystem dispatch.
    private IHittable ResolveHittable(EntityId id)
    {
        if (_world.Has<PlayerRef>(id)) return _world.Get<PlayerRef>(id).Obj;
        if (_world.Has<EntityRef>(id)) return _world.Get<EntityRef>(id).Obj;
        return null;
    }

    // IChunkProvider — lets entities (LobbedAreaProjectile) mutate the chunk map.
    public ChunkMap Chunks => _chunks;
    // IEntitySpawner — shared HitId source for AI / projectile-spawned hitboxes.
    public HitIdAllocator HitIds => _hitIds;
    // Blueprints this sim spawned outside the process-wide EnemyFactory (the fighter arena's
    // slot kinds). Fixed for the match, so not snapshotted; Restore rehydrates from it first.
    // Per sim so concurrent matches (league --threads) never see each other's fighters.
    public Dictionary<EntityKind, EnemyBlueprint> Blueprints { get; } = new();
    // Stage scratch: ints a stage's tickers keep between frames (a gauntlet's progress, a
    // countdown). Snapshotted, so a ticker that reads and writes only these and sim state
    // replays identically under rollback — closure fields would not.
    public int[] StageVars { get; } = new int[8];
    // Times the primary player has died and respawned. Snapshotted. The respawn happens
    // late in Step, after the tickers, so a ticker never sees the player dead; it sees
    // this count change on the next frame instead.
    public int PlayerDeaths => _playerDeaths;
    private int _playerDeaths;

    // Match scoring (MatchRules.cs, Plans/QUICK_MATCH_PLAN.md §4). Rules are fixed for the
    // sim's life: set before the first Step. They score only a two-player, non-co-op sim
    // (MatchActive). A KO is credited to the OTHER player whenever P1 or P2 dies (combat
    // or void). Win = KosToWin reached AND strictly ahead; FrameLimit reached while still
    // Running = Draw regardless of score (a win on that same frame stays a win). Once over,
    // result and counts freeze while the sim keeps stepping. Counts/result/end frame are
    // snapshotted; Checksum mixes them only when Rules.Active, so MatchRules.None is
    // bit-identical to a sim without scoring.
    private MatchRules  _rules;
    private int         _kosP1, _kosP2;
    private MatchResult _result;
    private int         _matchEndFrame;
    public MatchRules Rules
    {
        get => _rules;
        set
        {
            if (_frame != 0) throw new InvalidOperationException("Simulation.Rules must be set before the first Step.");
            _rules = value;
        }
    }
    public bool        MatchActive   => _rules.Active && !Coop && _secondaryPlayers.Count > 0;
    public int         KosScored(int player) => player == 0 ? _kosP1 : player == 1 ? _kosP2 : 0;
    public MatchResult Result        => _result;
    // Simulation.Frame right after the deciding Step; -1 while Running.
    public int         MatchEndFrame => _result == MatchResult.Running ? -1 : _matchEndFrame;

    // After this frame's KOs: a strict lead at the target wins; otherwise the time limit
    // (reached while still Running) is a draw whatever the score.
    private void DecideMatch()
    {
        int k = _rules.KosToWin;
        if (k > 0 && _kosP1 >= k && _kosP1 > _kosP2)      _result = MatchResult.P1Win;
        else if (k > 0 && _kosP2 >= k && _kosP2 > _kosP1) _result = MatchResult.P2Win;
        else if (_rules.FrameLimit > 0 && _frame >= _rules.FrameLimit) _result = MatchResult.Draw;
        if (_result != MatchResult.Running) _matchEndFrame = _frame;
    }
    // IEntitySpawner — id → live entity. Generation-checked, so an id recycled after a
    // rollback never resolves to a stranger.
    public Entity Resolve(EntityId id)
        => _world.IsAlive(id) && _world.Has<EntityRef>(id) ? _world.Get<EntityRef>(id).Obj : null;
    // IEntitySpawner — enemy target selection (Plans/FIGHTER_DESIGN_PLAN.md §5.3).
    public ITargetSource Targets => this;

    // IEntitySpawner — nearest living player; fixed order (primary, then secondaries), so
    // a replay picks the same one. Stateless: nothing to snapshot.
    public PlayerCharacter NearestPlayer(Vector2 from, PlayerCharacter fallback)
    {
        PlayerCharacter best = null;
        float bestD2 = float.MaxValue;
        if (_player.IsAlive) { best = _player; bestD2 = Vector2.DistanceSquared(_player.Body.Position, from); }
        foreach (var (p, _) in _secondaryPlayers)
        {
            if (!p.IsAlive) continue;
            float d2 = Vector2.DistanceSquared(p.Body.Position, from);
            if (d2 < bestD2) { bestD2 = d2; best = p; }
        }
        return best ?? fallback;
    }

    // A sticky target is kept unless a challenger is closer than this fraction of its
    // distance (i.e. at least 25% closer). Compared squared: 0.75² = 0.5625.
    private const float StickyKeepDistSq = 0.75f * 0.75f;

    // ITargetSource. Candidates, in this fixed order: the primary player (always — it
    // respawns inside the Step, so it is never "gone"), each secondary player that is
    // alive (list order), then every live EnemyEntity other than `self` (ECS query
    // order, the order Step updates them in). Projectiles, balls, balloons and helper
    // entities are never candidates. Only candidates whose Team differs from
    // self.Team count.
    //
    // Rule: take the nearest opposing candidate; on an exact distance tie the earlier
    // one in the order above wins (strict <). Then, if `sticky` names a candidate that
    // is still alive and opposing, keep it instead UNLESS the nearest is closer than
    // 75% of the sticky one's distance. Pure function of positions, health, teams and
    // `sticky` — no hidden state — so a replay from a snapshot (which restores the
    // enemy's TargetId) makes the same choice.
    public bool TryFindTarget(EnemyEntity self, EntityId sticky, out EnemyTarget target, out PlayerCharacter player)
    {
        var   me       = self.Body.Position;
        int   team     = self.Team;
        bool  found    = false, stickyFound = false;
        float bestD2   = float.MaxValue, stickyD2 = 0f;
        EnemyTarget best = default, stuck = default;
        PlayerCharacter bestP = null, stuckP = null;

        void Consider(in EnemyTarget c, PlayerCharacter pc)
        {
            if (c.Team == team) return;
            float d2 = Vector2.DistanceSquared(c.Position, me);
            if (d2 < bestD2) { bestD2 = d2; best = c; bestP = pc; found = true; }
            if (!sticky.IsNone && c.Id == sticky) { stickyD2 = d2; stuck = c; stuckP = pc; stickyFound = true; }
        }

        Consider(EnemyTarget.Of(_player), _player);
        foreach (var (p, _) in _secondaryPlayers)
            if (p.IsAlive) Consider(EnemyTarget.Of(p), p);
        foreach (var r in _world.Query<EntityRef>())
        {
            if (r.Component1.Obj is not EnemyEntity e || e == self || e.IsDead) continue;
            Consider(EnemyTarget.Of(e), null);
        }

        if (stickyFound && !(bestD2 < stickyD2 * StickyKeepDistSq))
        {
            target = stuck; player = stuckP; return true;
        }
        target = best; player = bestP;
        return found;
    }

    // ITargetSource: live mines, then summons in progress (a fighter mid-windup on a Mine
    // action: Pending, at its locked destination), both in World (spawn) order — what
    // EnemyMineAction counts against MaxLive and FighterSenses.Mines serves.
    public int Mines(Span<MineView> into)
    {
        int n = 0;
        foreach (var r in _world.Query<EntityRef>())
        {
            if (n >= into.Length) break;
            if (r.Component1.Obj is not FighterMine m || m.IsDead) continue;
            into[n++] = new MineView { Position = m.Body.Position, Radius = m.Radius, Armed = m.Armed,
                                       FuseLeft = m.FuseLeft, Owner = m.Owner, Team = m.Team };
        }
        foreach (var r in _world.Query<EntityRef>())
        {
            if (n >= into.Length) break;
            if (r.Component1.Obj is not EnemyEntity e || e.IsDead || e.TellKind != ActionKind.Mine) continue;
            float p = e.TellProgress;
            if (p < 0f || p >= 1f) continue;
            var spec = e.CurrentActionSpec;
            float appears = (1f - p) * spec.Windup;
            into[n++] = new MineView { Position = e.TellAim, Radius = spec.BlastRadius, Pending = true,
                                       AppearsIn = appears, FuseLeft = appears + spec.Fuse,
                                       Owner = e.Id, Team = e.Team };
        }
        return n;
    }

    // ITargetSource: live ray emitters in World (spawn) order.
    public int Rays(Span<RayView> into)
    {
        int n = 0;
        foreach (var r in _world.Query<EntityRef>())
        {
            if (n >= into.Length) break;
            if (r.Component1.Obj is not RayEmitter e || e.IsDead) continue;
            into[n++] = new RayView { Position = e.Body.Position, Angle = e.Angle, HalfAngle = e.HalfAngle,
                                      Range = e.Range, Firing = e.Firing, LifeLeft = e.LifeLeft,
                                      Owner = e.Owner, Team = e.Team };
        }
        return n;
    }

    // IEntitySpawner — cosmetic: a thrown/lobbed mass ball landed and erupted. Fired from
    // inside Step; subscribers must key on (Frame, id) like the tile events do.
    public event Action<EntityId, Vector2, TileType, int, bool> OnMassLanded;
    public void NotifyMassLanded(EntityId id, Vector2 pos, TileType type, int blocks, bool bodyHit = false)
        => OnMassLanded?.Invoke(id, pos, type, blocks, bodyHit);
    // IEntitySpawner — cosmetic: a destroyed charged block went off. Same (Frame, id)
    // keying contract as OnMassLanded.
    public event Action<EntityId, Vector2, int> OnShotBurst;
    public void NotifyShotBurst(EntityId id, Vector2 pos, int team) => OnShotBurst?.Invoke(id, pos, team);
    public event Action<EntityId, Vector2, float> OnChargedBlast;
    public void NotifyChargedBlast(EntityId id, Vector2 pos, float radius)
        => OnChargedBlast?.Invoke(id, pos, radius);
    // IEntitySpawner — a tutorial checkpoint moved the respawn point (snapshotted).
    public void SetRespawnPoint(Vector2 point) => _playerSpawn = point;
    // IEntitySpawner — the primary player reached a TutorialExit. Raised from inside Step
    // (again on a rollback replay); the host must defer acting on it until Step returns.
    public event Action OnStageExit;
    public void NotifyStageExit() => OnStageExit?.Invoke();
    // IEntitySpawner — the primary player entered a StagePortal (Stages/HomeStage.cs).
    // Same contract as OnStageExit: raised from inside Step, so the host defers the load.
    public event Action<string> OnStageTravel;
    public void RequestStage(string stage) => OnStageTravel?.Invoke(stage);
    // Cosmetic: a player's attack struck terrain (HitId, contact, into-surface dir) —
    // see CombatSystem.OnTerrainStrike. Raised every overlapping frame; dedupe by HitId.
    public event Action<int, Vector2, Vector2> OnTerrainStrike
    {
        add => _combat.OnTerrainStrike += value;
        remove => _combat.OnTerrainStrike -= value;
    }

    // Cosmetic: two attacks clanked (HitId a, HitId b, contact point, metallic) — see
    // CombatSystem.OnClank. Raised once per clank.
    public event Action<int, int, Vector2, bool> OnClank
    {
        add => _combat.OnClank += value;
        remove => _combat.OnClank -= value;
    }

    // Fired right before a dead player respawns, carrying the pre-respawn KO death
    // position (playerIndex, koPos). Cosmetic-only — Game1 wires this into the
    // presentation log for KO burst/camera/audio/offline slow-mo punctuation.
    public event Action<int, Vector2> OnPlayerKo;

    // Fired when the player dies and respawns. Game1 hooks this for the cosmetic puff;
    // the respawn itself happens inside Step so it stays deterministic.
    public event Action<int, Vector2> OnPlayerRespawn;

    // ── Read-only views for the render shell ────────────────────────────────────
    // Steps taken. Rewinds on Restore, so it names a frame of the *timeline*, not of
    // wall-clock execution — a rolled-back frame is re-stepped under its old number.
    public int Frame => _frame;
    public PlayerCharacter Player => _player;
    public IReadOnlyList<(PlayerCharacter Player, Controller Ctrl)> SecondaryPlayers => _secondaryPlayers;
    // Render/test/sim read-only views, cached in spawn order and refreshed only when
    // entities/bodies change (SpawnEntity / dead sweep / Restore). Zero per-access allocs.
    public IReadOnlyList<Entity> Entities
    {
        get
        {
            if (_entitiesDirty)
            {
                _entitiesCache.Clear();
                foreach (var r in _world.Query<EntityRef>()) _entitiesCache.Add(r.Component1.Obj);
                _entitiesDirty = false;
            }
            return _entitiesCache;
        }
    }
    IEnumerable<Entity> IEntitySpawner.LiveEntities => Entities;
    IEnumerable<PlayerCharacter> IEntitySpawner.Players => _playersCache;
    IReadOnlyDictionary<EntityKind, EnemyBlueprint> IEntitySpawner.BlueprintTable => Blueprints;
    public IReadOnlyList<(MovingRectangle Rect, Color Color)> Platforms => _platforms;
    public IReadOnlyList<PhysicsBody> Bodies
    {
        get
        {
            if (_bodiesDirty)
            {
                _bodiesCache.Clear();
                foreach (var r in _world.Query<PhysicsBodyComponent>()) _bodiesCache.Add(r.Component1.Body);
                _bodiesDirty = false;
            }
            return _bodiesCache;
        }
    }
    public HitboxWorld  Hitboxes  => _hitboxes;
    public HurtboxWorld Hurtboxes => _hurtboxes;
    // IEntitySpawner — a body lookup that reaches players too (ForceFields, above,
    // doubles as the spawner's field registry).
    public PhysicsBody ResolveBody(EntityId id)
        => _world.Has<PhysicsBodyComponent>(id) ? _world.Get<PhysicsBodyComponent>(id).Body : null;
    public ForceFieldWorld ForceFields => _fields;
    // The PRIMARY player's input. Per-player HUD state (health, block selection,
    // meters) is read off the PlayerCharacter the client controls, never off the sim.
    public PlayerInput CurrentInput => _controller.Current;

    // Headless/test constructor: terrain is supplied directly (no file load) and the
    // scene is populated by an optional delegate (spawn entities / platforms via the
    // public stage-facing API). Lets determinism tests build a self-contained sim
    // without TitleContent file plumbing. No GameConfig — defaults stand.
    public Simulation(ChunkMap chunks, Vector2 playerSpawn, Action<Simulation> populate = null)
    {
        _chunks      = chunks;
        _playerSpawn = playerSpawn;
        MarkWorldStores();
        _player = new PlayerCharacter(_playerSpawn) { HitIds = _hitIds, CombatSystem = _combat };
        RegisterPlayer(_player);
        populate?.Invoke(this);
        // Same as the stage ctor: a generator-backed ChunkMap starts empty, so fill the
        // player's neighbourhood before frame 0. The spawn point is NOT surface-snapped
        // here — this ctor's caller passed an exact position and is entitled to it.
        StreamTerrain();
        // Terrain arrives written straight into the chunks, so fold the loaded grid in
        // once — otherwise the fingerprint covers only edits and two peers on different
        // levels would agree until one of them dug.
        _chunks.RecomputeTerrainHash();
    }

    public Simulation(GameConfig config, Stage stage)
    {
        if (stage.Terrain != null)
        {
            // Code-built terrain (a saved fight's arena) — no level file involved.
            _chunks = stage.Terrain();
        }
        else
        {
            _chunks = new ChunkMap();
            // Title-relative ("Levels/<file>"); chunk files referenced by the config resolve
            // next to it. Stages captured in-game (StageSaver) carry an ABSOLUTE path instead
            // — TitleContent reads those via direct file I/O, so a stage saved this session
            // loads without a rebuild.
            string cfgPath = System.IO.Path.IsPathRooted(stage.TerrainConfig)
                ? stage.TerrainConfig
                : $"Levels/{stage.TerrainConfig}";
            TerrainLoader.Load(cfgPath, _chunks);
        }

        Coop = stage.Coop;
        Versus = stage.Versus && !stage.Coop;
        _combat.Coop = Coop;
        VoidY = stage.VoidY ?? float.PositiveInfinity;
        _playerSpawn = ResolveEndlessSpawn(stage.PlayerSpawn);

        MarkWorldStores();
        _player = new PlayerCharacter(_playerSpawn) { HitIds = _hitIds, CombatSystem = _combat };
        RegisterPlayer(_player);

        // Optional second player for manual combat testing.
        if (config.SpawnSecondPlayer && !stage.Solo)
        {
            var offset = new Vector2(config.SecondPlayerOffsetX, config.SecondPlayerOffsetY);
            _secondSpawn = ResolveEndlessSpawn(stage.SecondSpawn ?? (_playerSpawn + offset));
            AddSecondaryPlayer(_secondSpawn);
        }

        // Seed every player's block picker from config (P2 used to keep the Dirt
        // default). Falls back to Dirt on any unknown string.
        if (Enum.TryParse<TileType>(config.StartingBlockType, ignoreCase: true, out var startType))
        {
            _player.ActiveBlockType = startType;
            foreach (var (p, _) in _secondaryPlayers) p.ActiveBlockType = startType;
        }

        // Hand control to the stage: it populates platforms, tickers, and entities.
        stage.Populate(this);
        // Endless levels start with nothing loaded at all, so fill the players' first
        // neighbourhood before frame 0 — otherwise the opening step runs against empty
        // air and everyone falls through the world.
        StreamTerrain();
        // Bounded TerrainConfig stages have empty unloaded space outside their Extents box.
        // Without an explicit VoidY, falling past the lowest loaded chunk would be an
        // endless soft-lock; install a default kill plane 16 tiles below the lowest chunk.
        if (stage.VoidY == null && stage.Terrain == null && _chunks.Generator == null)
        {
            int maxChunkY = int.MinValue;
            foreach (var c in _chunks)
                if (c.ChunkPos.Y > maxChunkY) maxChunkY = c.ChunkPos.Y;
            if (maxChunkY != int.MinValue)
                VoidY = (maxChunkY + 1) * Chunk.Size * Chunk.TileSize + 16 * Chunk.TileSize;
        }
        // Lift initial stage spawns if terrain/offset happens to intersect solid rock, so
        // frame-0 spawns obey the same safety guarantee as respawns.
        _playerSpawn = FindSafeRespawn(_playerSpawn, _player.Body);
        _player.Body.Position = _playerSpawn;
        for (int i = 0; i < _secondaryPlayers.Count; i++)
        {
            var p = _secondaryPlayers[i].Player;
            var safe = FindSafeRespawn(_secondarySpawns[i], p.Body);
            _secondarySpawns[i] = safe;
            if (i == 0) _secondSpawn = safe;
            p.Body.Position = safe;
        }
        // As above: fold the loaded (and stage-populated) grid into the fingerprint once.
        _chunks.RecomputeTerrainHash();
    }

    // Endless levels have no authored ground to aim a spawn at — the surface under
    // any given X is whatever the noise says. Drop any spawn onto that surface
    // (keeping its X) rather than leaving P1 or P2 buried in a hillside.
    private Vector2 ResolveEndlessSpawn(Vector2 raw)
    {
        if (_chunks.Generator is not WorldGenerator gen) return raw;
        return new Vector2(
            raw.X,
            (gen.SurfaceY((int)MathF.Floor(raw.X / Chunk.TileSize)) * Chunk.TileSize) - SpawnClearancePx);
    }

    // How far above the generated surface an endless level's spawn point sits, in px.
    private const float SpawnClearancePx = 4 * Chunk.TileSize;

    // Pull in the chunks around every player on an endless level. No-op without a
    // generator installed (every authored stage). Player positions are sim state and
    // nothing else feeds in, so peers — and a rollback replay — stream the same set.
    private void StreamTerrain()
    {
        if (_chunks.Generator is not WorldGenerator gen) return;
        const float chunkPx = Chunk.Size * Chunk.TileSize;
        int rx = gen.Config.StreamRadiusX;
        int ry = gen.Config.StreamRadiusY;
        int nPlayers = _playersCache.Count;
        if (!_streamCacheValid || _lastStreamChunk.Count != nPlayers)
        {
            _lastStreamChunk.Clear();
            for (int i = 0; i < nPlayers; i++)
            {
                var pos = _playersCache[i].Body.Position;
                var cp = new Point((int)MathF.Floor(pos.X / chunkPx),
                                   (int)MathF.Floor(pos.Y / chunkPx));
                _lastStreamChunk.Add(cp);
                _chunks.StreamAround(pos, rx, ry);
            }
            _streamCacheValid = true;
            return;
        }
        for (int i = 0; i < nPlayers; i++)
        {
            var pos = _playersCache[i].Body.Position;
            var cp = new Point((int)MathF.Floor(pos.X / chunkPx),
                               (int)MathF.Floor(pos.Y / chunkPx));
            if (cp != _lastStreamChunk[i])
            {
                _lastStreamChunk[i] = cp;
                _chunks.StreamAround(pos, rx, ry);
            }
        }
    }

    // ── Stage-facing API (called from Stage.Populate) ───────────────────────────
    public void SpawnEntity(Entity e)
    {
        var id = _world.Create();
        e.Id = id;
        _world.Add<EntityRef>(id).Obj = e;
        _world.Add<PhysicsBodyComponent>(id).Body = e.Body;
        // Snapshotted state mirrors — empty now, populated from the live object at each
        // Snapshot() via CaptureState; the World captures them as the rollback substrate.
        _world.Add<EntityData>(id);
        _world.Add<BodyStateComp>(id);
        _entitiesDirty = true;
        _bodiesDirty   = true;
    }

    public void AddPlatform(MovingRectangle rect, Color color)
    {
        _platforms.Add((rect, color));
        _chunks.Providers.Add(rect);
    }

    public void AddTicker(Action<float> tick) => _stageTickers.Add(tick);

    // Spawns an additional PlayerCharacter alongside _player. The returned Controller
    // is the input channel for this body (tests / scripted scenarios call InjectInput);
    // hardware input never touches it.
    public (PlayerCharacter Player, Controller Ctrl) AddSecondaryPlayer(Vector2 spawn)
    {
        var ctrl = new Controller();
        // Distinct faction per player so attacks resolve between players (and stay
        // self-immune). Primary is Player1; the Nth secondary is player index N.
        var player = new PlayerCharacter(spawn)
        {
            HitIds  = _hitIds,
            Faction = Factions.ForPlayerIndex(_secondaryPlayers.Count + 1),
            Team    = Teams.ForPlayerIndex(_secondaryPlayers.Count + 1),
            CombatSystem = _combat,
        };
        RegisterPlayer(player);
        _secondaryPlayers.Add((player, ctrl));
        _secondarySpawns.Add(spawn);
        if (_secondarySpawns.Count == 1) _secondSpawn = spawn;
        return (player, ctrl);
    }

    // Two-player step (rollback stage 1, GGPO_PLAN §I.1). `p0` drives the primary
    // player, `p1` the first secondary player — the analogue of the reference's
    // update(gamestate, [p0, p1]). Any further secondary players (rare) keep whatever
    // their own controller holds. The single-arg Step is solo play / the primary-only
    // path. Inject the secondary input BEFORE the shared update so the secondary's
    // Update reads p1 as its current frame.
    public void Step(PlayerInput p0, PlayerInput p1)
    {
        if (_secondaryPlayers.Count > 0)
            _secondaryPlayers[0].Ctrl.InjectInput(p1);
        Step(p0);
    }

    // Advance the world by one fixed timestep. `input` is the primary player's input
    // for this frame (gathered from hardware, or — eventually — from the netcode
    // input queue). Phase ordering mirrors the legacy Game1.Update exactly.
    public void Step(PlayerInput input)
    {
        _controller.InjectInput(input);
        const float dt = FixedDt;
        _elapsed += dt;
        _frame++;

        // Endless terrain streams in FIRST, so everything downstream this frame — the
        // sprout tick, collision, every tile query — sees the same world. Runs off the
        // players' positions as of the end of last frame, which is exactly the state a
        // rollback replay restores, so the streamed set replays identically.
        StreamTerrain();

        // Block-picker (1-4) and planner-mode toggle (P) are now interpreted per-player
        // inside PlayerCharacter.Update from its own input — no global planner statics.
        // Drag-to-build also lives per-player now, inside BlockReadyAction.

        // Tick dynamic surfaces BEFORE the body sweep (roadmap §2D update ordering).
        // Tickers receive absolute elapsed time so platform motion is a pure function
        // of the clock (snapshot-safe — see _elapsed).
        foreach (var tick in _stageTickers) tick(_elapsed);

        _chunks.TickSprouts(dt,
            _chunks.LivingRoots.BrokenCount > 0 ? _isCellOccupiedByBody : null,
            _chunks.Thorns.PatchCount > 0 ? _isCellOccupiedByPlant : null);

        // Combat frame phases: clear registries → publish hurtboxes → player update
        // (publishes hitboxes + force fields) → entity AI → CombatSystem.Apply →
        // force-field forces → physics.
        _hitboxes.Clear();
        _hurtboxes.Clear();
        _fields.Clear();
        // Hurtboxes in canonical order: primary, secondaries, then entities (spawn order).
        _player.PublishHurtboxes(_hurtboxes);
        foreach (var (p, _) in _secondaryPlayers) p.PublishHurtboxes(_hurtboxes);
        foreach (var r in _world.Query<EntityRef>()) r.Component1.Obj.PublishHurtboxes(_hurtboxes);

        _player.Update(_controller, _chunks, _hitboxes, _hurtboxes, dt, this, _fields);
        // Same spawner as the primary: every player's projectile/grab kit spawns
        // entities, and the actions that do (BlockGrab, Grab, EnergyBall, Grenade,
        // LobbedArea, BlockPaint) silently decline when handed a null one. Passing
        // null here is why P2's block grab did nothing in multiplayer. Spawn order
        // stays deterministic — primary first, then secondaries in list order — so
        // ids match across peers under rollback.
        foreach (var (p, c) in _secondaryPlayers)
            p.Update(c, _chunks, _hitboxes, _hurtboxes, dt, this, _fields);

        // Collect the current entity set before updating so entities spawned during a
        // sibling's Update skip their first frame (matches the old count-snapshot).
        _entityScratch.Clear();
        foreach (var r in _world.Query<EntityRef>()) _entityScratch.Add(r.Component1.Obj);
        foreach (var e in _entityScratch) e.Update(dt, _player, _hitboxes, this);

        _combat.Apply(_chunks, _hitboxes, _hurtboxes, _resolveHittable);

        // Explosive DiveBirds (bird_cliff variant) detonate immediately on the frame their
        // swoop connects (timed Blade slashes beat the swoop in ResolveClanks so PeekHits == 0).
        foreach (var r in _world.Query<EntityRef>())
        {
            if (r.Component1.Obj is DiveBirdEnemy db && !db.IsDead && db.ExplosiveDive
                && db.Mode == DiveBirdMode.Dive && _combat.PeekHits(db.DiveHitId) > 0)
            {
                db.DetonateOnImpact(this);
            }
        }

        // Force fields act this frame: applied after every publisher has updated
        // (so all of the frame's fields exist) and before the physics step (unlike
        // hitboxes, which resolve post-step). Targets are the hurtbox set.
        ForceFieldSystem.Apply(_fields, _hurtboxes,
            _resolveBody,
            dt,
            onGrabHeld: _onGrabHeld,
            onThrown:   _onThrown,
            coop: Coop, gravity: Gravity);

        // Combat / void KO & respawn before physics so a player killed in combat does not
        // coast through StepSwept as a corpse (and starts with spawn protection before
        // post-sweep hazards run). Match scoring decides once after ALL damage channels.
        bool scoring = MatchActive && _result == MatchResult.Running;
        ProcessPlayerKOs(scoring);

        // Entity gravity-scale opt-out, applied right before uniform gravity integrates.
        // Fresh query so entities spawned this frame are included (as before).
        foreach (var r in _world.Query<EntityRef>()) r.Component1.Obj.PreStep(Gravity);
        // Hitstop body hold for players (the entity half lives in Entity.PreStep above).
        _player.PreStep(Gravity);
        foreach (var (p, _) in _secondaryPlayers) p.PreStep(Gravity);

        // Project the World's bodies into the scratch list (spawn order) for the solver.
        _bodyScratch.Clear();
        foreach (var r in _world.Query<PhysicsBodyComponent>()) _bodyScratch.Add(r.Component1.Body);
        _spikes.CapturePreStep(_bodyScratch);
        // Water: buoyancy + drag on submerged bodies, before gravity integrates.
        FluidForces.Apply(_bodyScratch, _chunks, dt, Gravity);
        // Trunks and leaves: gentle drag on bodies overlapping the -1 / +1 layers.
        ZLayerForces.Apply(_bodyScratch, _chunks, dt);
        LaunchSystem.StepSwept(_bodyScratch, _chunks, dt, Gravity);

        // Spike contact damage: after the sweep, so contacts are where bodies came to
        // rest and the impact speed is the pre-sweep approach (CapturePreStep).
        _spikes.Apply(_chunks, _hurtboxes, _resolveHittable, _resolveBody, _hitIds, _frame, Coop);
        // Crystal waves: same slot and reasoning as the spikes above.
        _crystals.Apply(_chunks, _hurtboxes, _resolveHittable, _resolveBody, _hitIds, Coop);

        // Second KO/respawn pass after post-sweep hazards (spikes, crystals, post-sweep void)
        // so no player ever ends a Step dead and limit-frame hazard KOs are scored cleanly.
        ProcessPlayerKOs(scoring);
        if (scoring) DecideMatch();

        // Lava burn on non-rooted live physical entities (matches player lava burn cadence).
        foreach (var r in _world.Query<EntityRef>())
        {
            var e = r.Component1.Obj;
            if (e.IsDead || e.Rooted) continue;
            if (e.Body.FluidResponse == FluidResponse.None || e.Body.FluidResponse == FluidResponse.Projectile) continue;
            if (e.Body.IgnoreTiles && e.Body.FluidResponse == FluidResponse.Standard) continue;
            if (_frame - e.LastLavaFrame < PlayerCharacter.LavaDamageIntervalFrames) continue;
            if (FluidForces.Sample(e.Body, _chunks).LavaSubmersion < 0.15f) continue;

            e.Health = MathF.Max(0f, e.Health - PlayerCharacter.LavaDamagePerTick);
            e.LastLavaFrame      = _frame;
            e.LastHitDir         = -Vector2.UnitY;
            e.LastHitImpulse     = 40f;
            e.LastHitStopSeconds = 0f;
            e.HitGeneration++;
        }

        // Charged blocks destroyed anywhere in this Step arm their blast. Drained HERE,
        // at the very end, because the step breaks tiles in three different places —
        // build/burst during the player update, attacks in CombatSystem.Apply, crush
        // impact inside StepSwept — and this is the one point downstream of all of them.
        // Draining inside the same Step that fills it is what keeps the queue off the
        // snapshot: it is always empty at a frame boundary, so the only state that has
        // to survive a rollback is the blast entity itself, which the ordinary entity
        // snapshot already covers.
        //
        // A blast that breaks another charged cell queues that one on the NEXT step, so
        // a chain cascades a fuse at a time instead of resolving in one frame. It always
        // terminates: BreakCell clears the charge, so no cell can arm twice.
        if (_chunks.ChargedBreaks.Count > 0)
        {
            // Snapshot the count first — SpawnEntity must not see a list being appended
            // to, and nothing in a spawn can break a tile anyway.
            var pending = _chunks.ChargedBreaks;
            for (int i = 0; i < pending.Count; i++)
                SpawnEntity(new ChargedBlast(pending[i], _hitIds.Next()));
            _chunks.ClearChargedBreaks();
        }

        // Sweep up entities that died this frame: collect dead ids, then destroy them in
        // the World (drops their EntityRef + PhysicsBodyComponent).
        _entityScratch.Clear();
        foreach (var r in _world.Query<EntityRef>())
            if (r.Component1.Obj.IsDead) _entityScratch.Add(r.Component1.Obj);
        if (_entityScratch.Count > 0)
        {
            foreach (var e in _entityScratch) _world.Destroy(e.Id);
            _entitiesDirty = true;
            _bodiesDirty   = true;
        }
    }

    // Apply void kill plane and respawn any dead players immediately inside the Step.
    // PlayerDeaths tracks the primary player only (per its contract and stage reset tickers).
    private void ProcessPlayerKOs(bool scoring)
    {
        if (_player.Body.Position.Y > VoidY) _player.Health = 0f;
        foreach (var (p, _) in _secondaryPlayers)
            if (p.Body.Position.Y > VoidY) p.Health = 0f;

        if (!_player.IsAlive)
        {
            var koPos = _player.Body.Position;
            OnPlayerKo?.Invoke(0, koPos);
            _player.Respawn(FindSafeRespawn(_playerSpawn, _player.Body));
            _playerDeaths++;
            if (scoring) _kosP2++;
            OnPlayerRespawn?.Invoke(0, _player.Body.Position);
        }

        for (int i = 0; i < _secondaryPlayers.Count; i++)
        {
            var p = _secondaryPlayers[i].Player;
            if (!p.IsAlive)
            {
                var koPos = p.Body.Position;
                OnPlayerKo?.Invoke(i + 1, koPos);
                var baseSpawn = Coop ? CoopRespawnSpot() : _secondarySpawns[i];
                p.Respawn(FindSafeRespawn(baseSpawn, p.Body));
                if (scoring && i == 0) _kosP1++;
                OnPlayerRespawn?.Invoke(i + 1, p.Body.Position);
            }
        }
    }

    // Cheap, pure, order-stable hash of the gameplay-significant sim state (GGPO_PLAN
    // §F/§I.2). Two peers running the same confirmed inputs must produce the same
    // checksum at the same frame; a mismatch is a hard desync (the float-determinism
    // risk biting). FNV-1a over both players' pose/velocity, the entity set, and the
    // id/hit-id counters — exact float bits, no formatting tolerance. Not a snapshot:
    // it's a fingerprint for the desync guard, not enough to restore from.
    public ulong Checksum()
    {
        ulong h = 1469598103934665603UL;        // FNV offset basis
        void Mix(uint v)
        {
            h ^= v;
            h *= 1099511628211UL;                // FNV prime
        }
        void MixF(float f) => Mix((uint)BitConverter.SingleToInt32Bits(f));
        void MixBody(PhysicsBody b)
        {
            MixF(b.Position.X); MixF(b.Position.Y);
            MixF(b.Velocity.X); MixF(b.Velocity.Y);
        }

        MixBody(_player.Body);
        MixF(_player.Health);
        foreach (var (p, _) in _secondaryPlayers) { MixBody(p.Body); MixF(p.Health); }

        // Entities in World (spawn) order — same fingerprint shape as the old list.
        int entityCount = 0;
        foreach (var _ in _world.Query<EntityRef>()) entityCount++;
        Mix((uint)entityCount);
        foreach (var r in _world.Query<EntityRef>())
        {
            var e = r.Component1.Obj;
            Mix((uint)e.Id.Index);
            MixBody(e.Body);
            MixF(e.Health);
        }

        Mix((uint)_hitIds.Value);
        Mix((uint)_world.SlotCount);   // analogue of the old monotonic id counter

        // Terrain fingerprint (co-located on ChunkMap, zero boxed enumerators) +
        // sim-owned spike contact cooldowns.
        ulong t = _chunks.ChecksumTerrain();
        if (_spikes.Cooldowns.Count > 0)
        {
            foreach (var d in _spikes.Cooldowns)
            {
                ulong k = (ulong)(uint)d.Key.Index * 0x9E3779B97F4A7C15UL
                        ^ (ulong)(uint)d.Key.Generation * 0xC2B2AE3D27D4EB4FUL
                        ^ (ulong)(uint)BitConverter.SingleToInt32Bits(d.Value) * 0x165667B19E3779F9UL
                        ^ 0x07UL;
                k ^= k >> 33; k *= 0xFF51AFD7ED558CCDUL;
                t ^= k ^ (k >> 33);
            }
        }

        Mix((uint)t); Mix((uint)(t >> 32));
        // Match state only when rules are on, so rule-less checksums (and the golden
        // values tests pin) are unchanged.
        if (_rules.Active)
        {
            Mix((uint)_kosP1); Mix((uint)_kosP2);
            Mix((uint)_result); Mix((uint)_matchEndFrame);
        }
        return h;
    }

    // Drop confirmed dense-grid journal history strictly before `mark` (called by
    // RollbackSession once frames are confirmed so long matches stay bounded).
    public void TrimTerrainJournal(int mark) => _chunks.TrimJournalBefore(mark);

    // ── Snapshot / restore (roadmap goal 4 §H) ──────────────────────────────────
    // Capture everything the sim reads or writes EXCEPT terrain: players (+ their
    // controller rings), entities, the combat dedupe table, moving-platform poses,
    // and the sim-level scalars (hit-id counter, id counter, tile-place frame, the
    // platform clock). Terrain (chunks/tiles) is out of scope here — goal 6.
    public SimSnapshot Snapshot()
    {
        var secCtrls = new ControllerState[_secondaryPlayers.Count];
        for (int i = 0; i < _secondaryPlayers.Count; i++)
            secCtrls[i] = _secondaryPlayers[i].Ctrl.Capture();

        // Sync every live player + entity's serializable state into its World value
        // components (PlayerData/EntityData + BodyStateComp), THEN capture the World —
        // those component stores ARE the snapshot now; there's no separate per-player or
        // per-entity struct array. Player capture must precede _world.Capture() below.
        _player.CaptureState(_world);
        foreach (var (p, _) in _secondaryPlayers) p.CaptureState(_world);
        foreach (var r in _world.Query<EntityRef>()) r.Component1.Obj.CaptureState(_world);

        var platforms = new PlatformState[_platforms.Count];
        for (int i = 0; i < _platforms.Count; i++)
            platforms[i] = new PlatformState { Position = _platforms[i].Rect.Position, Velocity = _platforms[i].Rect.Velocity };

        return new SimSnapshot
        {
            HitIdValue           = _hitIds.Value,
            World                = _world.Capture(),
            Elapsed              = _elapsed,
            Frame                = _frame,
            PlayerDeaths         = _playerDeaths,
            KosP1                = _kosP1,
            KosP2                = _kosP2,
            MatchResult          = _result,
            MatchEndFrame        = _matchEndFrame,
            RespawnPoint         = _playerSpawn,
            StageVars            = (int[])StageVars.Clone(),
            PrimaryController    = _controller.Capture(),
            SecondaryControllers = secCtrls,
            Dedupe               = _combat.CaptureDedupe(),
            HitConfirm           = _combat.CaptureHitConfirm(),
            Recoil               = _combat.CaptureRecoil(),
            AttackerHitstop      = _combat.CaptureHitstop(),
            SpikeCooldowns       = _spikes.CaptureCooldowns(),
            Platforms            = platforms,
            Terrain              = _chunks.CaptureTerrain(),
        };
    }

    public void Restore(SimSnapshot snap)
    {
        _elapsed      = snap.Elapsed;
        _frame        = snap.Frame;
        _playerDeaths = snap.PlayerDeaths;
        _kosP1         = snap.KosP1;
        _kosP2         = snap.KosP2;
        _result        = snap.MatchResult;
        _matchEndFrame = snap.MatchEndFrame;
        _playerSpawn  = snap.RespawnPoint;
        if (snap.StageVars != null) Array.Copy(snap.StageVars, StageVars, StageVars.Length);

        // Snapshot the live entity set (by id) BEFORE the World restore clears the
        // registry stores — used to restore-in-place where an id still matches.
        var live = _restoreLiveScratch;
        live.Clear();
        foreach (var r in _world.Query<EntityRef>()) live[r.Component1.Obj.Id] = r.Component1.Obj;

        // Restore the World's id bookkeeping (slot generations + free list) and clear
        // the live-only ref stores. We re-register every player/entity below, in
        // canonical order, so World iteration order is reproduced exactly.
        _world.Restore(snap.World);

        // Terrain: rewind the dense-grid journal + restore the sparse structures.
        _chunks.RestoreTerrain(snap.Terrain);
        _streamCacheValid = false;
        _entitiesDirty    = true;
        _bodiesDirty      = true;

        // Players (count is fixed across the sim's life). Re-register the live-only refs
        // at each player's stable id, then restore state FROM the World components the
        // World.Restore above just rehydrated (PlayerData + BodyStateComp). Controllers
        // live outside the World, so they restore from the snapshot's own arrays.
        _world.Add<PlayerRef>(_player.Id).Obj = _player;
        _world.Add<PhysicsBodyComponent>(_player.Id).Body = _player.Body;
        _player.RestoreState(_world);
        _controller.Restore(snap.PrimaryController);
        for (int i = 0; i < _secondaryPlayers.Count; i++)
        {
            var p = _secondaryPlayers[i].Player;
            _world.Add<PlayerRef>(p.Id).Obj = p;
            _world.Add<PhysicsBodyComponent>(p.Id).Body = p.Body;
            p.RestoreState(_world);
            _secondaryPlayers[i].Ctrl.Restore(snap.SecondaryControllers[i]);
        }

        // Entities: the restored EntityData store (spawn order) is the authoritative set
        // to rebuild — its ids + Kinds came back with the World capture. Collect the ids
        // first (so re-registering the live-only ref stores doesn't modify a store mid-
        // query), then for each: restore into a still-live entity where the id matches,
        // else rehydrate a fresh one from its captured Kind. Live entities absent from
        // the snapshot (spawned after the snapshot frame) are never re-registered.
        _restoreIdScratch.Clear();
        foreach (var r in _world.Query<EntityData>()) _restoreIdScratch.Add(r.Entity);
        foreach (var id in _restoreIdScratch)
        {
            Entity e;
            if (live.TryGetValue(id, out var existing)) { e = existing; }
            else
            {
                var body = _world.Get<BodyStateComp>(id).State;
                e = EntityFactory.Rehydrate(in _world.Get<EntityData>(id), in body, _hitIds, Blueprints);
                e.Id = id;
            }
            _world.Add<EntityRef>(id).Obj = e;
            _world.Add<PhysicsBodyComponent>(id).Body = e.Body;
            e.RestoreState(_world);
        }

        // Restore the HitId counter AFTER entity rehydration: constructors like
        // BulletProjectile mint a throwaway HitId before RestoreState overwrites it,
        // which would otherwise leave _hitIds.Value permanently +1 ahead on whichever
        // rollback peer rehydrated a despawned bullet (causing an immediate checksum
        // and gameplay desync).
        _hitIds.Value = snap.HitIdValue;

        // Platforms — restore pose; tickers re-derive motion from _elapsed next Step.
        for (int i = 0; i < _platforms.Count && i < snap.Platforms.Length; i++)
        {
            _platforms[i].Rect.Position = snap.Platforms[i].Position;
            _platforms[i].Rect.Velocity = snap.Platforms[i].Velocity;
        }

        // Combat dedupe — keyed on EntityId now, so it's a direct value restore.
        _combat.RestoreDedupe(snap.Dedupe);
        // Hit-confirm + recoil inboxes — pending messages for the frame after the
        // snapshot (the attacker reads both in its next ApplyActionForces).
        _combat.RestoreHitConfirm(snap.HitConfirm);
        _combat.RestoreRecoil(snap.Recoil);
        _combat.RestoreHitstop(snap.AttackerHitstop);
        _spikes.RestoreCooldowns(snap.SpikeCooldowns);
    }
}
