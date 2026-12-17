using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Microsoft.Xna.Framework;

namespace MTile.Web.Pages;

// Host page + lobby for browser two-player play (versus and co-op).
//
// The lobby is a state machine over wwwroot/mtileRtc.js (the browser twin of
// MTile.Rtc/RtcConnection.cs). It hands Game1 a NetSetup — the transport-agnostic seam the
// rollback session already speaks — so nothing in the sim knows a browser is involved.
//
// Two signaling paths move the same non-trickle SDP blobs:
//   Room code (wwwroot/signaling.js, Firestore; only offered when firebase-config.js is
//   filled in):
//     Host : createOffer -> createRoom -> show code -> waitForAnswer -> acceptAnswer -> open
//     Join : enter code  -> fetchOffer -> acceptOfferCreateAnswer -> postAnswer -> open
//   Manual copy/paste fallback (no server; also what the smoke harness drives):
//     Host : createOffer -> show blob -> paste peer's answer -> acceptAnswer -> channel open
//     Join : paste offer -> acceptOfferCreateAnswer -> show blob -> wait -> channel open
//   Solo : no NetSetup, Game1's parameterless ctor
//
// Stage choice: the host (or solo player) picks from LobbyStages; Game1.StageOverride
// carries it. The host's offer blob embeds {stage, build} (mtileRtc.createOffer), so a
// joiner sees the level — and a version mismatch — before answering. Once the data channel
// opens, both sides run a resend-until-acked LobbyHello {stage, buildId} handshake
// (Phase.Handshaking) and only then StartTicking; hello/ack packets are peeled off in
// Route by their 0xFE tag so RollbackSession never sees them.
//
// ICE servers (STUN + optional credentialed TURN) live in wwwroot/net-config.js and are
// read by mtileRtc.js when passed null.
//
// The render loop (initRenderJS -> rAF -> TickDotNet) only starts once we reach Playing, so
// the game is never constructed behind the lobby overlay.
public partial class Index : IDisposable
{
    private enum Phase
    {
        Menu,
        HostWaiting,      // open room listed, nobody connecting yet
        HostGathering,
        HostShowCode,
        HostShowOffer,
        JoinEnterCode,
        JoinPasteOffer,
        JoinShowAnswer,
        Connecting,
        Handshaking,
        Playing,
        Failed,
    }

    private sealed class RtcStatsDto
    {
        public int RttMs { get; set; } = -1;
        public string CandidateType { get; set; } = "";
        public string State { get; set; } = "";
        public string IceState { get; set; } = "";
        public string ChannelState { get; set; } = "";
        public long BytesSent { get; set; }
        public long BytesReceived { get; set; }
    }

    private const int ConnectTimeoutMs = 30_000;

    // How long a host sits on "waiting for opponent" before giving up. Generous — the
    // opponent is a human finding the code in chat, not a machine.
    private const int AnswerWaitTimeoutMs = 900_000;
    private const int HelloResendMs = 150;
    private const int NetStatsPollMs = 1500;

    private MTile.Game1 _game;
    private MTile.NetSetup _net;
    private DotNetObjectReference<Index> _selfRef;
    private bool _disposed;

    private Phase _phase = Phase.Menu;
    private string _offerBlob = "";
    private string _answerBlob = "";
    private string _pastedOffer = "";
    private string _pastedAnswer = "";
    private string _roomCode = "";
    private string _enteredCode = "";
    private bool _deepLinkedRoom;
    private bool _signalReady;   // firebase-config.js filled in -> room-code UI offered
    private string _error = "";

    private string JoinUrl => Nav.BaseUri + "?room=" + _roomCode;

    // ── stage selection + handshake state ──
    private string _stage = LobbyStages.All[0].Name;   // host/solo choice; joiner adopts the host's
    private LobbyStage StageInfo => LobbyStages.Find(_stage);
    // Solo only: which bot drives a second player ("" = none, the default). The names
    // are GameConfig.BotOpponent's — Game1 maps them to the bot brains.
    private string _bot = "";
    private static readonly (string Name, string Label)[] BotChoices =
        System.Array.ConvertAll(MTile.Net.BotRoster.Choices, c => (c.Name, c.Label.Split(" (")[0]));   // names only: the roster's "(…)" notes are for us
    // "Sharp rendering" (high-DPI): render at the display's physical pixels. On by
    // default, remembered in localStorage, overridable with ?sharp=0|1. tickJS sizes the
    // canvas and reports the CSS size + scale each frame; Game1 reads them through its
    // HighDpi hooks.
    private bool _sharp = true;
    private bool _sharpFromUrl;
    private static Microsoft.Xna.Framework.Point s_cssSize;
    private static float s_pixelScale = 1f;

    private void OnSharpChanged(ChangeEventArgs e)
    {
        _sharp = e.Value is true;
        _ = JsRuntime.InvokeVoidAsync("mtileSetSharp", _sharp);
    }

    private bool IsCoop => StageInfo?.Coop ?? false;
    private bool IsDuel => StageInfo?.Duel ?? false;
    private string StageLabel => StageInfo?.Label ?? _stage;
    private string StageSummary => StageInfo?.Summary ?? "";
    private string StageBadgeText => IsCoop ? "co-op" : IsDuel ? "1v1 duel" : "versus";
    private string PeerNoun => IsCoop ? "partner" : "opponent";

    private bool _isHost;
    private bool _stageKnown;        // joiner: the host's stage has been read from the offer/hello
    private bool _peerHelloSeen;     // got the peer's hello (and its build matched)
    private bool _helloAcked;        // the peer acked ours
    private string _failTitle = "Connection failed";
    private bool _versionMismatch;

    // ── Lobby & in-game UX state ──
    private bool _audioMuted;
    private bool _tabUnfocused;
    private string _copiedKey = "";
    private string _copyHint = "";
    private int _copyEpoch;

    // ── Mid-match netcode state (once Playing) ──
    // _peerLost = failed/closed (terminal); _peerInterrupted = ICE "disconnected" (recoverable);
    // _peerStalled = RollbackSession.OnStallTimeout fired; _desyncDetected = checksum mismatch.
    private bool _peerLost;
    private bool _peerInterrupted;
    private bool _peerStalled;
    private int _stallFrame;
    private bool _overlayDismissed;

    private bool _desyncDetected;
    private bool _desyncDismissed;
    private int _desyncFrame = -1;
    private ulong _desyncOurs;
    private ulong _desyncTheirs;
    private int _desyncCount;

    // Live connection HUD metrics (polled every 1.5s while playing online).
    private int _rttMs = -1;
    private string _candidateType = "";
    private int _rollbackCount;
    private int _worstRollbackDepth;

    private bool _ticking;
    private bool _sendBase64;   // latched if byte[] -> JS marshaling ever fails
    private int _connectEpoch;  // bumped to cancel in-flight awaits / timeouts / polls

    // Boot-freeze UX. Game construction runs synchronously inside one render tick and
    // blocks the main thread briefly on WASM, so we paint the "Loading…" overlay BEFORE
    // constructing Game1. _paintedOnce skips the first rAF tick so the overlay paints.
    private bool _paintedOnce;
    private bool _bootDone;
    private bool _shot;
    private bool _gameBroken;   // Game1 threw: it cannot be reused, only reloaded

    private bool IsModalOpen =>
        _gameMenu
        || _resultShown
        || (_qm == Qm.Found && _phase == Phase.Playing)
        || (_peerLost && !_overlayDismissed)
        || (_desyncDetected && !_desyncDismissed);

    private bool IsOnline => _net != null;

    private string ConnectionTone =>
        _peerLost || _desyncDetected ? "bad"
        : _peerInterrupted || _peerStalled || _rttMs >= 160 ? "warn"
        : _rttMs >= 80 ? "mid"
        : "good";

    private string ConnectionLabel
    {
        get
        {
            if (_peerLost) return "Disconnected";
            if (_desyncDetected) return "Desync";
            if (_peerInterrupted) return "Reconnecting…";
            if (_peerStalled) return "Waiting…";
            string kind = _candidateType switch
            {
                "host"  => "LAN",
                "srflx" => "P2P",
                "prflx" => "P2P",
                "relay" => "Relay",
                _       => "P2P",
            };
            return _rttMs >= 0 ? $"{_rttMs} ms · {kind}" : kind;
        }
    }

    // ── lifecycle ───────────────────────────────────────────────────────────────

    // ?room=CODE deep link (the host's "Copy invite link") pre-fills the join screen.
    protected override void OnInitialized()
    {
        var query = new Uri(Nav.Uri).Query;
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "room" && kv[1].Length > 0)
            {
                _enteredCode = NormalizeRoomCode(Uri.UnescapeDataString(kv[1]));
                if (_enteredCode.Length > 0)
                {
                    _deepLinkedRoom = true;
                    _phase = Phase.JoinEnterCode;
                }
            }
            // ?stage=NAME preselects a lobby stage (handy for links and the smoke harness).
            if (kv.Length == 2 && kv[0] == "stage" && LobbyStages.Find(Uri.UnescapeDataString(kv[1])) is { } pick)
            {
                _stage = pick.Name;
                _stageFromUrl = true;
                _page = MenuPage.Explore;
            }
            // ?shot=menu runs the menu picture's stage, for MTile.Web/smoke/menu_scene.py.
            if (kv.Length == 2 && kv[0] == "shot" && kv[1] == MTile.Stages.MenuStageName) { _stage = kv[1]; _shot = true; }
            if (kv.Length == 2 && kv[0] == "sharp") { _sharp = kv[1] != "0"; _sharpFromUrl = true; }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        UpdateBrowsing();
        if (!firstRender) return;
        await LoadSettingsAsync();
        try { _signalReady = await JsRuntime.InvokeAsync<bool>("mtileSignal.isConfigured"); }
        catch { _signalReady = false; }
        if (_shot) { StartTicking(); return; }
        if (_signalReady) _ = InitAccountAsync();
        if (!_sharpFromUrl)
        {
            try { _sharp = await JsRuntime.InvokeAsync<bool>("mtileGetSharp"); }
            catch { }
        }
        StateHasChanged();
    }

    // ── lobby actions ───────────────────────────────────────────────────────────

    private void StartSolo()
    {
        if (_phase != Phase.Menu) return;
        _net = null;
        _isHost = false;
        _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
        // ?qpbench=1 runs the corrector-QP microbenchmark once the game loop is up and
        // prints to the console. A URL flag rather than the in-game F8 hotkey because
        // Chrome owns the function keys as browser shortcuts, so a headless driver cannot
        // deliver them to the canvas — see MTile.Web/smoke/qp_bench.js.
        if (Nav.Uri.Contains("qpbench", StringComparison.OrdinalIgnoreCase))
            QpBench.RunOnStartup = true;
        StartTicking();
    }

    // Room-code host: publish the offer to Firestore, then sit on the code until the
    // joiner posts an answer (or the wait times out / the user cancels).
    private async Task StartHost()
    {
        if (_phase != Phase.Menu) return;
        int epoch = ++_connectEpoch;
        try
        {
            _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
            await EnsureRtcAsync();
            if (epoch != _connectEpoch || _disposed) return;

            _net = new MTile.NetSetup { LocalPlayerIndex = 0, Send = SendBytes };
            _isHost = true;
            _stageKnown = true;
            _peerHelloSeen = _helloAcked = false;
            _versionMismatch = false;
            _failTitle = "Connection failed";
            _error = "";
            _copyHint = "";
            _phase = Phase.HostGathering;
            StateHasChanged();

            _offerBlob = await JsRuntime.InvokeAsync<string>(
                "mtileRtc.createOffer", (object)null, _stage, LobbyHello.BuildId);
            if (epoch != _connectEpoch || _disposed) return;

            _roomCode = await JsRuntime.InvokeAsync<string>("mtileSignal.createRoom", _offerBlob);
            if (epoch != _connectEpoch || _disposed) return;

            _phase = Phase.HostShowCode;
            ListLockedRoom();
            StateHasChanged();

            var answer = await JsRuntime.InvokeAsync<string>(
                "mtileSignal.waitForAnswer", _roomCode, AnswerWaitTimeoutMs);
            if (epoch != _connectEpoch || _phase != Phase.HostShowCode || _disposed) return;

            UnlistRoom();
            _phase = Phase.Connecting;
            StateHasChanged();
            await JsRuntime.InvokeVoidAsync("mtileRtc.acceptAnswer", answer);
            if (epoch != _connectEpoch || _disposed) return;

            ArmConnectTimeout();
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _phase == Phase.Menu || _disposed || IsCancelled(ex)) return;
            Fail("Couldn't open a room. " + CleanJsMessage(ex));
        }
        StateHasChanged();
    }

    private void ChooseJoinCode()
    {
        _error = "";
        _copyHint = "";
        _deepLinkedRoom = false;
        _phase = Phase.JoinEnterCode;
    }

    private async Task OnJoinCodeKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter") await JoinWithCode();
    }

    // Room-code join: code -> offer from Firestore -> answer back to Firestore, then
    // both sides race to open the data channel. Lookup errors (bad code, full/expired room)
    // return to the code prompt instead of the terminal Failed screen.
    private async Task JoinWithCode()
    {
        if (_phase != Phase.JoinEnterCode) return;
        var code = NormalizeRoomCode(_enteredCode);
        _enteredCode = code;
        if (code.Length == 0)
        {
            _error = "Enter the room code from the host.";
            return;
        }
        if (!_signalReady)
        {
            _error = "Room codes are unavailable. Use copy and paste instead.";
            return;
        }

        int epoch = ++_connectEpoch;
        try
        {
            _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
            BeginJoining();
            await EnsureRtcAsync();
            if (epoch != _connectEpoch || _disposed) return;

            var offer = await JsRuntime.InvokeAsync<string>("mtileSignal.fetchOffer", code);
            if (epoch != _connectEpoch || _disposed) return;

            if (!await AnswerOfferAsync(epoch, code, offer) && epoch == _connectEpoch && !_disposed)
            {
                _net = null;
                if (_phase != Phase.Failed) _phase = Phase.JoinEnterCode;
            }
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _phase == Phase.Menu || _disposed || IsCancelled(ex)) return;
            _net = null;
            _ = JsRuntime.InvokeVoidAsync("mtileRtc.close");
            _error = CleanJsMessage(ex);
            _phase = Phase.JoinEnterCode;
        }
        StateHasChanged();
    }

    // Manual copy/paste fallback (no server) — also what the smoke harness drives.
    private async Task StartHostManual()
    {
        if (_phase != Phase.Menu) return;
        int epoch = ++_connectEpoch;
        try
        {
            _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
            await EnsureRtcAsync();
            if (epoch != _connectEpoch || _disposed) return;

            // Created before the channel can open so any packet that beats us just queues.
            _net = new MTile.NetSetup { LocalPlayerIndex = 0, Send = SendBytes };
            _isHost = true;
            _stageKnown = true;
            _peerHelloSeen = _helloAcked = false;
            _versionMismatch = false;
            _failTitle = "Connection failed";
            _error = "";
            _copyHint = "";
            _phase = Phase.HostGathering;
            StateHasChanged();

            _offerBlob = await JsRuntime.InvokeAsync<string>(
                "mtileRtc.createOffer", (object)null, _stage, LobbyHello.BuildId);
            if (epoch != _connectEpoch || _disposed) return;

            _phase = Phase.HostShowOffer;
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _phase == Phase.Menu || _disposed || IsCancelled(ex)) return;
            Fail("Couldn't open a room. " + CleanJsMessage(ex));
        }
        StateHasChanged();
    }

    private async Task HostConnect()
    {
        if (_phase != Phase.HostShowOffer) return;
        var blob = (_pastedAnswer ?? "").Trim();
        if (blob.Length == 0)
        {
            _error = $"Paste the reply from your {PeerNoun} first.";
            return;
        }

        int epoch = ++_connectEpoch;
        try
        {
            _error = "";
            _phase = Phase.Connecting;
            StateHasChanged();

            await JsRuntime.InvokeVoidAsync("mtileRtc.acceptAnswer", blob);
            if (epoch != _connectEpoch || _disposed) return;

            ArmConnectTimeout();
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _phase == Phase.Menu || _disposed || IsCancelled(ex)) return;
            _error = CleanJsMessage(ex);
            _phase = Phase.HostShowOffer;
            StateHasChanged();
        }
    }

    private void ChooseJoinManual()
    {
        _error = "";
        _copyHint = "";
        _phase = Phase.JoinPasteOffer;
    }

    private async Task JoinCreateAnswer()
    {
        if (_phase != Phase.JoinPasteOffer) return;
        var blob = (_pastedOffer ?? "").Trim();
        if (blob.Length == 0)
        {
            _error = "Paste the host's text first.";
            return;
        }

        int epoch = ++_connectEpoch;
        try
        {
            _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
            await EnsureRtcAsync();
            if (epoch != _connectEpoch || _disposed) return;

            _net = new MTile.NetSetup { LocalPlayerIndex = 1, Send = SendBytes };
            _isHost = false;
            _stageKnown = false;
            _peerHelloSeen = _helloAcked = false;
            _versionMismatch = false;
            _failTitle = "Connection failed";
            _error = "";
            _copyHint = "";

            if (!await ReadOfferMetaAsync(blob))
            {
                if (epoch != _connectEpoch || _disposed) return;
                _net = null;
                StateHasChanged();
                return;
            }
            if (epoch != _connectEpoch || _disposed) return;

            _phase = Phase.HostGathering; // brief gathering indicator while ICE completes
            StateHasChanged();

            _answerBlob = await JsRuntime.InvokeAsync<string>(
                "mtileRtc.acceptOfferCreateAnswer", blob, (object)null);
            if (epoch != _connectEpoch || _disposed) return;

            _phase = Phase.JoinShowAnswer;
            ArmConnectTimeout();
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _phase == Phase.Menu || _disposed || IsCancelled(ex)) return;
            _net = null;
            _ = JsRuntime.InvokeVoidAsync("mtileRtc.close");
            Fail("Couldn't join. " + CleanJsMessage(ex));
        }
        StateHasChanged();
    }

    private void BackToMenu()
    {
        _connectEpoch++;
        _net = null;
        _error = "";
        _copyHint = "";
        _copiedKey = "";
        _offerBlob = _answerBlob = _pastedOffer = _pastedAnswer = "";
        _roomCode = _enteredCode = "";
        _deepLinkedRoom = false;
        _isHost = _stageKnown = _peerHelloSeen = _helloAcked = false;
        _versionMismatch = false;
        _failTitle = "Connection failed";
        _phase = Phase.Menu;
        _guestArriving = false;
        UnlistRoom();
        _ = SafeVoid("mtileRooms.cancelJoin");
        _ = JsRuntime.InvokeVoidAsync("mtileSignal.cancel");   // rejects a pending waitForAnswer
        _ = JsRuntime.InvokeVoidAsync("mtileRtc.close");
    }

    // Leave a running game for the menu: drop the connection and queue, forget the match, and
    // park the booted Game1 for the next one. Reloads only if the game itself died.
    private void ReturnToLobby()
    {
        if (_phase != Phase.Playing || _game == null || _gameBroken) { ReloadPage(); return; }
        QmTearDownPending(leaveQueue: _qm is not (Qm.Off or Qm.InMatch));
        _qm = Qm.Off;
        _qmWarmup = false;
        _qmNotice = "";
        _qmOpen = null;
        _matchSerial++;        // a ranked check still in flight belongs to the old match
        _round = 0;
        _gameMenu = _confirmLeave = _tabUnfocused = false;
        _bot = _botLabel = "";
        _stage = QmStage;
        _stageFromUrl = false;
        _page = MenuPage.Root;
        _ticking = false;
        ResetPerMatchState();
        BackToMenu();          // connection state, phase = Menu
        _game.PlayerNames = default;
        // A small empty stage: drops the old connection and world, and stops every sound.
        _game.BeginMatch(null, MTile.Stages.MenuStageName, MTile.MatchRules.None, "");
        SyncModalState();
        _ = SafeVoid("mtileMenu.clearLink");
        _ = SafeVoid("mtileStopRenderJS");
        if (_signalReady) _ = SafeVoid("mtileRecords.settlePending");
        StateHasChanged();
    }

    private void ReloadPage()
    {
        _connectEpoch++;
        _ticking = false;
        _ = JsRuntime.InvokeVoidAsync("mtileStopRenderJS");
        // Leaves the quick-match queue first when searching (e.g. Esc during the warm-up bot).
        _ = LeaveAndReloadAsync();
    }

    private async Task CopyAsync(string key, string text)
    {
        int myCopy = ++_copyEpoch;
        _copyHint = "";
        bool ok = false;
        try { ok = await JsRuntime.InvokeAsync<bool>("mtileCopy", text ?? ""); }
        catch { ok = false; }

        if (ok)
        {
            _copiedKey = key;
            StateHasChanged();
            await Task.Delay(2000);
            if (!_disposed && myCopy == _copyEpoch && _copiedKey == key)
            {
                _copiedKey = "";
                StateHasChanged();
            }
        }
        else
        {
            _copyHint = "The browser blocked copying. Select the text and press Ctrl/Cmd+C.";
            StateHasChanged();
        }
    }

    private async Task CopyDiagnosticsAsync()
    {
        var stats = _game != null ? _game.NetStats : default;
        string report = $"MTile desync | build={LobbyHello.BuildId} stage={_stage} "
                      + $"role={(_isHost ? "host" : "joiner")} firstFrame={_desyncFrame} "
                      + $"ours={_desyncOurs:x16} theirs={_desyncTheirs:x16} reports={_desyncCount} "
                      + $"rollbacks={stats.Rollbacks} maxDepth={stats.WorstRollbackDepth} "
                      + $"stalls={stats.Stalls} rttMs={_rttMs} ice={_candidateType}";
        await CopyAsync("diag", report);
    }

    // ── in-game HUD controls ────────────────────────────────────────────────────

    private void DismissOverlay()
    {
        _overlayDismissed = true;
        SyncModalState();
        _ = JsRuntime.InvokeVoidAsync("mtileFocusCanvas");
    }

    private void DismissDesyncOverlay()
    {
        _desyncDismissed = true;
        SyncModalState();
        _ = JsRuntime.InvokeVoidAsync("mtileFocusCanvas");
    }

    private void SyncModalState()
    {
        // The game menu gives way to anything that needs an answer now.
        if (_gameMenu && (_resultShown || _qm == Qm.Found || _peerLost || (_desyncDetected && !_desyncDismissed)))
            _gameMenu = false;
        bool open = IsModalOpen;
        if (_game != null)
        {
            _game.SuppressInput = open || _phase != Phase.Playing;
            _game.Paused = _gameMenu && !IsOnline;   // an online match never stops for a menu
        }
        _ = JsRuntime.InvokeVoidAsync("mtileSetPlayState", _phase == Phase.Playing, open);
    }

    [JSInvokable]
    public void OnWindowFocusChanged(bool focused)
    {
        if (_disposed || _phase != Phase.Playing) return;
        bool unfocused = !focused;
        if (_tabUnfocused == unfocused) return;
        _tabUnfocused = unfocused;
        StateHasChanged();
    }

    // ── transport callbacks (from mtileRtc.js) ──────────────────────────────────

    // Channel open: don't start yet — first agree on stage + build (LobbyHello).
    [JSInvokable]
    public void OnRtcOpen()
    {
        if (_disposed) return;
        if (QmPending) { QmOnOpen(); return; }
        if (_net == null || _phase is Phase.Menu or Phase.Handshaking or Phase.Playing or Phase.Failed) return;
        _phase = Phase.Handshaking;
        ArmConnectTimeout("The other player didn't respond in time.");
        _ = HelloLoopAsync(_connectEpoch);
        TryFinishHandshake();
        StateHasChanged();
    }

    // Unreliable channel, so resend until the peer acks (or we leave the handshake).
    private async Task HelloLoopAsync(int epoch)
    {
        while (!_disposed && !_helloAcked && epoch == _connectEpoch && _phase == Phase.Handshaking)
        {
            SendBytes(LobbyHello.EncodeHello(_stage, LobbyHello.BuildId));
            await Task.Delay(HelloResendMs);
        }
    }

    // Normal path: .NET 6+ marshals a JS Uint8Array straight into byte[].
    [JSInvokable]
    public void OnRtcMessage(byte[] bytes) => Route(bytes);

    // Fallback the JS side latches onto if the byte[] marshaling above ever throws.
    [JSInvokable]
    public void OnRtcMessageB64(string base64)
    {
        if (string.IsNullOrEmpty(base64)) return;
        Route(Convert.FromBase64String(base64));
    }

    // Lobby packets (0xFE tag) stop here; everything else is an InputPacket for the session.
    private void Route(byte[] bytes)
    {
        if (_disposed || bytes == null) return;
        if (QmPending) { QmRoute(bytes); return; }
        if (_net == null) return;
        if (!LobbyHello.IsLobbyPacket(bytes))
        {
            // Round 0 is bare, later rounds are [0xFD, round, ...]; other rounds' packets are
            // stale (or, for round+1, proof the peer agreed to the rematch we asked for).
            if (!LobbyHello.TryUnwrapRound(bytes, out int round, out var packet)) return;
            if (round == _round) { _net.Deliver(packet); return; }
            if (round == _round + 1 && _wantRematch)
            {
                StartRound(round);
                if (_round == round) _net.Deliver(packet);
            }
            return;
        }
        if (LobbyHello.TryDecodeRematch(bytes, out int rematchRound))
        {
            OnRematchPacket(rematchRound);
            return;
        }

        if (LobbyHello.IsAck(bytes))
        {
            _helloAcked = true;
            TryFinishHandshake();
            return;
        }
        if (!LobbyHello.TryDecodeHello(bytes, out var stage, out var build)) return;

        // Ack every hello, even after we started: our earlier ack may have been dropped and
        // the peer is still waiting on it.
        SendBytes(LobbyHello.EncodeAck());
        if (_peerHelloSeen || _phase is Phase.Playing or Phase.Failed or Phase.Menu) return;

        if (build != LobbyHello.BuildId)
        {
            // Make sure the peer hears our build too so it shows the same message.
            for (int i = 0; i < 3; i++) SendBytes(LobbyHello.EncodeHello(_stage, LobbyHello.BuildId));
            FailVersions(build);
            StateHasChanged();
            return;
        }
        if (!_isHost)
        {
            // The host's choice is authoritative (it already matches the offer's normally).
            if (stage.Length > 0) _stage = stage;
            _stageKnown = true;
        }
        _peerHelloSeen = true;
        TryFinishHandshake();
    }

    private void TryFinishHandshake()
    {
        if (_phase != Phase.Handshaking || !_peerHelloSeen || !_helloAcked) return;
        _connectEpoch++;   // disarm the handshake timeout + stop the hello loop
        StartTicking();
    }

    [JSInvokable]
    public void OnRtcState(string state)
    {
        if (_disposed) return;
        if (QmPending) { QmOnRtcState(state); return; }
        // An open room outlives a guest who fell through; ServeGuestAsync times that out itself.
        if (_phase is Phase.Failed or Phase.Menu or Phase.HostWaiting) return;
        if (_phase == Phase.Playing)
        {
            // Mid-match: the rollback session would just stall silently, so say why.
            if (_net == null) return;
            if (state is "failed" or "closed")
            {
                _peerLost = true;
                _peerInterrupted = false;
                SyncModalState();
            }
            else if (state == "disconnected") _peerInterrupted = true;
            else if (state == "connected") _peerInterrupted = false;
            StateHasChanged();
            return;
        }
        // Pre-game: treat transient ICE "disconnected" as recoverable (30 s timeout guards it);
        // terminal "failed" or "closed" fails cleanly with actionable advice.
        if (state is "failed" or "closed")
        {
            _connectEpoch++;
            Console.WriteLine($"peer connection {state} before the match started (no TURN relay in net-config.js?)");
            Fail("Couldn't connect to the other player. Try again, or try another network.");
            StateHasChanged();
        }
    }

    // Joiner: learn the host's stage + build from the offer before answering it. Returns
    // false (with _error set, or the UI switched to Failed) when we must not continue.
    private async Task<bool> ReadOfferMetaAsync(string offerBlob)
    {
        string meta;
        try { meta = await JsRuntime.InvokeAsync<string>("mtileRtc.readOfferMeta", offerBlob); }
        catch (Exception ex)
        {
            Console.WriteLine("bad offer: " + CleanJsMessage(ex));
            _error = "That text isn't from a host. Copy all of it and try again.";
            return false;
        }
        meta ??= "";
        int nl = meta.IndexOf('\n');
        string stage = nl < 0 ? "" : meta.Substring(0, nl);
        string build = nl < 0 ? "" : meta.Substring(nl + 1);
        if (build != LobbyHello.BuildId)
        {
            FailVersions(build.Length == 0 ? "(older build)" : build);
            return false;
        }
        if (stage.Length > 0) _stage = stage;
        _stageKnown = true;
        return true;
    }

    private void FailVersions(string theirs)
    {
        _connectEpoch++;
        _versionMismatch = true;
        _failTitle = "Different versions";
        Console.WriteLine($"build mismatch: ours {LobbyHello.BuildId}, theirs {theirs}");
        Fail("You and the other player have different versions of the game. Both reload the page, then try again.");
    }

    // ── Game1 netcode event callbacks ───────────────────────────────────────────

    private void HandleNetDesync(int firstFrame, ulong ours, ulong theirs, int totalReports)
    {
        bool first = !_desyncDetected;
        _desyncDetected = true;
        _desyncFrame = firstFrame;
        if (first)
        {
            _desyncOurs = ours;
            _desyncTheirs = theirs;
            _desyncDismissed = false;
        }
        _desyncCount = totalReports;
        if (first || totalReports % 15 == 0)
        {
            SyncModalState();
            StateHasChanged();
        }
    }

    private void HandleNetStallTimeout(int confirmedFrame)
    {
        _peerStalled = true;
        _stallFrame = confirmedFrame;
        StateHasChanged();
    }

    private void HandleNetStallRecovered()
    {
        if (!_peerStalled) return;
        _peerStalled = false;
        StateHasChanged();
    }

    // ── game loop ───────────────────────────────────────────────────────────────

    // Called every animation frame from tickJS. Returning false stops the rAF loop.
    [JSInvokable]
    public bool TickDotNet(int cssWidth, int cssHeight, double pixelScale)
    {
        if (_disposed) return false;
        try
        {
            s_cssSize = new Microsoft.Xna.Framework.Point(cssWidth, cssHeight);
            s_pixelScale = (float)pixelScale;

            // Let the loading overlay reach the screen before the synchronous boot step.
            if (!_paintedOnce) { _paintedOnce = true; return true; }

            if (_game == null)
            {
                MTile.Game1.HighDpiHook = () => s_pixelScale;
                MTile.Game1.HighDpiPointsHook = () => s_cssSize;
                var g = _net != null ? new MTile.Game1(_net) : new MTile.Game1();
                g.StageOverride = _stage;
                // Solo in the browser is just the player unless the lobby's "P2 AI"
                // dropdown picked a bot, whatever the shared game_config.json says.
                // A networked match forces P2 on and never runs a bot.
                g.SecondPlayerOverride = _bot.Length > 0;
                g.BotOpponentOverride  = _bot;
                // Quick match / Duel-stage online and bot games play to 3 KOs; the warm-up is endless.
                g.MatchRulesOverride   = BootRules;
                g.OnNetDesync         += HandleNetDesync;
                g.OnNetStallTimeout   += HandleNetStallTimeout;
                g.OnNetStallRecovered += HandleNetStallRecovered;
                g.OnMenuRequested     += OpenGameMenu;
                _game = g;
                _game.Run();
                ApplySettings();
                _bootDone = true;
                SyncModalState();
                StateHasChanged();
                if (_net != null) _ = PollNetStatsAsync(_connectEpoch);
            }

            SyncPlayerNames();
            _game.Tick();
            AfterTickMatch();

            // Keep the HUD mute pill in sync when the player toggles mute with M / F10.
            if (_game.AudioMuted != _audioMuted)
            {
                SetMuted(_game.AudioMuted);
                StateHasChanged();
            }

            if (_game.ExitRequested)
            {
                // Escape: drop the connection (the partner gets the disconnect overlay) and
                // reload the page onto the clean lobby URL.
                ReturnToLobby();
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _gameBroken = true;
            _ticking = false;
            _ = JsRuntime.InvokeVoidAsync("mtileStopRenderJS");
            Fail(ex.ToString());
            StateHasChanged();
            return false;
        }
    }

    private void StartTicking()
    {
        if (_ticking) return;
        _ticking = true;

        _phase = Phase.Playing;
        if (_game != null)
        {
            // Back from an earlier game: swap the match in, no second boot.
            _game.BeginMatch(_net, _stage, BootRules, _bot);
            SyncModalState();
            if (_net != null) _ = PollNetStatsAsync(_connectEpoch);
        }
        else _paintedOnce = false;
        StateHasChanged();

        _ = JsRuntime.InvokeVoidAsync("initRenderJS", SelfRef(), _sharp);
    }

    private async Task PollNetStatsAsync(int epoch)
    {
        while (!_disposed && epoch == _connectEpoch && _phase == Phase.Playing && !_peerLost)
        {
            await Task.Delay(NetStatsPollMs);
            if (_disposed || epoch != _connectEpoch || _phase != Phase.Playing || _peerLost) break;
            try
            {
                var rtc = await JsRuntime.InvokeAsync<RtcStatsDto>("mtileRtc.getStats");
                if (rtc != null)
                {
                    _rttMs = rtc.RttMs;
                    _candidateType = rtc.CandidateType ?? "";
                }
                if (_game != null)
                {
                    var ns = _game.NetStats;
                    _rollbackCount = ns.Rollbacks;
                    _worstRollbackDepth = ns.WorstRollbackDepth;
                }
                StateHasChanged();
            }
            catch { /* telemetry is best-effort */ }
        }
    }

    // ── plumbing ────────────────────────────────────────────────────────────────

    // Per-frame hot path, so prefer synchronous in-process interop. byte[] normally arrives
    // in JS as a Uint8Array; if that marshaling is unavailable we latch to base64 (packets
    // are ~100 bytes at 60 Hz, so the encode cost is noise either way).
    private void SendBytes(byte[] bytes)
    {
        if (bytes == null || _disposed) return;

        if (JsRuntime is IJSInProcessRuntime sync)
        {
            if (!_sendBase64)
            {
                try { sync.InvokeVoid("mtileRtc.send", bytes); return; }
                catch (Exception ex)
                {
                    Console.WriteLine("mtileRtc.send(byte[]) failed, falling back to base64: " + ex.Message);
                    _sendBase64 = true;
                }
            }
            sync.InvokeVoid("mtileRtc.send", Convert.ToBase64String(bytes));
        }
        else
        {
            _ = JsRuntime.InvokeVoidAsync("mtileRtc.send", Convert.ToBase64String(bytes));
        }
    }

    // Keyed on its own flag, not on _selfRef: StartTicking (a bot game started first) and the
    // account strip create _selfRef too, which used to leave the transport with no callback target.
    private bool _rtcInit;
    private async Task EnsureRtcAsync()
    {
        if (_rtcInit) return;
        await JsRuntime.InvokeVoidAsync("mtileRtc.init", SelfRef());
        _rtcInit = true;
    }

    // Mirrors the desktop console flow's 30 s open timeout.
    private void ArmConnectTimeout(string message = "The connection timed out.")
    {
        int epoch = ++_connectEpoch;
        _ = TimeoutAsync(epoch, message);
    }

    private async Task TimeoutAsync(int epoch, string message)
    {
        await Task.Delay(ConnectTimeoutMs);
        if (_disposed || epoch != _connectEpoch || _phase is Phase.Playing or Phase.Failed or Phase.Menu) return;

        _ = JsRuntime.InvokeVoidAsync("mtileRtc.close");
        Fail(message + " Try again, or try another network.");
        StateHasChanged();
    }

    private void Fail(string message)
    {
        if (_qm is not (Qm.Off or Qm.InMatch)) QmTearDownPending(leaveQueue: true);
        if (_qm != Qm.InMatch) _qm = Qm.Off;
        UnlistRoom();
        _error = message;
        _phase = Phase.Failed;
        _ = JsRuntime.InvokeVoidAsync("mtileSetPlayState", false, false);
    }

    private static string NormalizeRoomCode(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        var m = Regex.Match(s, @"[?&]room=([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
        if (m.Success) s = m.Groups[1].Value;
        return Regex.Replace(s, @"[^A-Za-z0-9]", "").ToUpperInvariant();
    }

    private static bool IsCancelled(Exception ex)
        => ex.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase);

    private static string CleanJsMessage(Exception ex)
    {
        if (ex == null) return "Unexpected error.";
        var msg = ex.Message ?? "Unexpected error.";
        // Blazor JSException often appends a multiline JS stack trace after the first line.
        int nl = msg.IndexOf('\n');
        return nl > 0 ? msg.Substring(0, nl).Trim() : msg.Trim();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connectEpoch++;
        _ticking = false;
        if (_game != null)
        {
            _game.OnNetDesync         -= HandleNetDesync;
            _game.OnNetStallTimeout   -= HandleNetStallTimeout;
            _game.OnNetStallRecovered -= HandleNetStallRecovered;
            _game.OnMenuRequested     -= OpenGameMenu;
        }
        try
        {
            _ = JsRuntime.InvokeVoidAsync("mtileStopRenderJS");
            _ = JsRuntime.InvokeVoidAsync("mtileSignal.cancel");
            _ = JsRuntime.InvokeVoidAsync("mtileRtc.close");
            if (_qm is not (Qm.Off or Qm.InMatch)) _ = JsRuntime.InvokeVoidAsync("mtileQueue.stop");
        }
        catch { /* runtime may already be tearing down */ }
        _selfRef?.Dispose();
    }
}
