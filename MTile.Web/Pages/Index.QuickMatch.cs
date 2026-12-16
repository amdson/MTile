using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace MTile.Web.Pages;

// Quick match, bot games, in-match scoreboard / result / rematch (Plans/QUICK_MATCH_PLAN.md §6).
//
// Quick match runs in `_qm`, BESIDE `_phase`, so a warm-up bot game can be Playing (offline,
// `_net == null`) while the queue and the WebRTC connection proceed underneath:
//
//   Off ──StartQuickMatch──> Searching ──OnQueueMatched──> Connecting ──OnRtcOpen──> Handshaking
//        <──Cancel / error──     ^                              │ fail/timeout          │ hello+ack
//                                └──── skip that uid, re-search ┘ <──────────────────── Found (3 s)
//                                                                                        │
//                                                         InMatch <──── QmBeginMatch ────┘
//
// While Connecting/Handshaking/Found the pending connection lives in `_qmNet`; `_net` stays null,
// so the running warm-up game, the HUD and the existing OnRtcOpen/Route/OnRtcState branches never
// see it — every transport callback is diverted to the Qm* handlers first (QmPending). At
// QmBeginMatch the pending NetSetup becomes `_net` and the match is an ordinary Playing+online
// match from then on, plus the scoreboard / result / rematch layer below. Invite and manual
// flows never set `_qm`, so their paths are unchanged.
//
// Rematch reuses the open channel: both press Rematch, round += 1, BeginMatch. Round-0 input
// packets are bare; later rounds are wrapped [0xFD, round] (LobbyHello.WrapRound) and Route drops
// any other round's packets. Requests are LobbyHello 'R' packets, resent until answered. A side
// that sees the peer's request after wanting one itself starts the new round at once and says so;
// the slower side starts on that answer OR on the first input packet of the new round, which can
// only exist once the peer saw both requests.
public partial class Index
{
    public sealed class QueueMatchDto
    {
        public bool IsHost { get; set; }
        public string OppUid { get; set; } = "";
        public ProfileDto Opp { get; set; }   // null = guest
    }

    public sealed class OpenMatchDto
    {
        public string MatchId { get; set; } = "";
        public bool Ranked { get; set; }
        public string Reason { get; set; } = "";
    }

    public sealed class SettleDto
    {
        public string Outcome { get; set; } = "";   // 'a' | 'b' | 'draw' | 'pending'
        public double EloBefore { get; set; }
        public double EloAfter { get; set; }
        public AccountDto Account { get; set; }
    }

    private enum Qm { Off, Searching, Connecting, Handshaking, Found, InMatch }

    private const string QmStage = "island";
    private const int QmConnectBudgetMs = 45_000;   // matched -> handshake done
    private const int QmAnswerWaitMs = 30_000;
    private const int QmRoomWaitMs = 30_000;
    private const int QmSuggestBotAfterS = 30;
    private const int QmCountdownS = 3;
    private const int RematchResendMs = 200;

    // Difficulty levels = the bot ladder (Net/Bot/Ladder/BotDifficulty.cs): every rung wraps a
    // void-aware champion, so none of them walks off the island.
    private static readonly (string Key, string Label, string Bot)[] BotLevels =
        MTile.Net.BotDifficultyProfile.All.Select(p => (p.Id, p.DisplayName, p.RosterName)).ToArray();
    // The warm-up is a pastime, not a test: the second rung.
    private static readonly string WarmupBot = MTile.Net.BotDifficultyProfile.Fighter.RosterName;

    private Qm _qm = Qm.Off;
    private int _qmEpoch;
    private DateTime _qmSearchStartUtc;
    private readonly List<string> _qmSkip = new();
    private string _qmNotice = "";
    private bool _qmWarmup;            // the running offline game is the search's warm-up bot
    private QueueMatchDto _qmOpp;
    private bool _qmHost;
    private string _qmCode = "";
    private MTile.NetSetup _qmNet;     // pending connection's NetSetup, promoted to _net at start
    private int _qmCountdown;
    private bool _qmLeaving;

    // Lobby "Play a bot" picker.
    private bool _showBotPicker;
    private bool _showAllBots;
    private string _morebot = "ApexIsland";
    private string _botLabel = "";     // shown in the scoreboard for bot games

    // ── per-match state (reset on every BeginMatch / rematch) ──
    private int _round;
    private int _matchSerial;
    private OpenMatchDto _qmOpen;
    private bool _haveMatchView;
    private MTile.MatchView _matchView;
    private bool _resultShown;
    private bool _reported;
    private bool _reportFailed;
    private string _reportNote = "";
    private SettleDto _settle;
    private bool _wantRematch;
    private bool _peerWantsRematch;

    private bool QmPending => _qm is Qm.Connecting or Qm.Handshaking or Qm.Found;
    private bool QmSearchingUi => _qm is Qm.Searching or Qm.Connecting or Qm.Handshaking or Qm.Found;
    private int QmElapsedS => (int)Math.Max(0, (DateTime.UtcNow - _qmSearchStartUtc).TotalSeconds);
    private static string Clock(int s) => $"{s / 60}:{s % 60:00}";

    private string QmOppName => _qmOpp?.Opp == null ? "Guest" : DisplayName(_qmOpp.Opp.Name, _qmOpp.Opp.Tag);
    private string QmOppRating => _qmOpp?.Opp == null || string.IsNullOrEmpty(_qmOpp.Opp.Name)
        ? "" : EloText(_qmOpp.Opp.Elo, _qmOpp.Opp.Games);

    private string QmStatusText => _qm switch
    {
        Qm.Searching   => "Looking for an opponent",
        Qm.Connecting  => "Opponent found. Connecting",
        Qm.Handshaking => "Connected. Getting ready",
        Qm.Found       => "Opponent found",
        _              => "",
    };

    // Which rules a freshly booted Game1 gets: every online match and every bot game on a
    // Duel stage, except the endless warm-up.
    private MTile.MatchRules BootRules =>
        !_qmWarmup && IsDuel && (_net != null || _bot.Length > 0) ? MTile.MatchRules.Duel : MTile.MatchRules.None;

    private DotNetObjectReference<Index> SelfRef() => _selfRef ??= DotNetObjectReference.Create(this);

    // ── search ──────────────────────────────────────────────────────────────────

    private async Task StartQuickMatch()
    {
        if (_phase != Phase.Menu || _qm != Qm.Off || !_signalReady) return;
        _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
        _qmSkip.Clear();
        _qmNotice = "";
        _error = "";
        _showBotPicker = false;
        _qmSearchStartUtc = DateTime.UtcNow;
        await QmSearchAsync(restart: false);
    }

    // From the warm-up pill after a cancelled / failed search.
    private async Task QmSearchAgain()
    {
        if (_qm != Qm.Off || !_qmWarmup) return;
        _qmNotice = "";
        _qmSearchStartUtc = DateTime.UtcNow;
        await QmSearchAsync(restart: false);
    }

    private async Task QmSearchAsync(bool restart)
    {
        int epoch = ++_qmEpoch;
        _qm = Qm.Searching;
        _qmOpp = null;
        _qmCode = "";
        _qmNet = null;
        _qmHost = false;
        _peerHelloSeen = _helloAcked = false;
        StateHasChanged();
        _ = QmClockAsync(epoch);
        try
        {
            await EnsureRtcAsync();
            if (epoch != _qmEpoch || _disposed) return;
            if (restart)
            {
                try { await JsRuntime.InvokeVoidAsync("mtileQueue.stop"); } catch { /* best effort */ }
                if (epoch != _qmEpoch || _disposed) return;
            }
            await JsRuntime.InvokeVoidAsync("mtileQueue.start", SelfRef(), LobbyHello.BuildId, _qmSkip.ToArray());
        }
        catch (Exception ex)
        {
            if (epoch != _qmEpoch || _disposed || IsCancelled(ex)) return;
            QmStop("Couldn't start searching: " + CleanJsMessage(ex));
        }
    }

    // Re-renders once a second for the elapsed clock and the 30 s bot suggestion.
    private async Task QmClockAsync(int epoch)
    {
        while (!_disposed && epoch == _qmEpoch && _qm == Qm.Searching)
        {
            await Task.Delay(1000);
            if (_disposed || epoch != _qmEpoch || _qm != Qm.Searching) return;
            StateHasChanged();
        }
    }

    private void CancelQuickMatch()
    {
        if (_qm is Qm.Off or Qm.InMatch) return;
        QmStop(_qmWarmup ? "Search cancelled." : "");
    }

    // Leaves the queue and drops any pending connection. The warm-up game (if any) keeps running.
    private void QmStop(string notice)
    {
        QmTearDownPending(leaveQueue: true);
        _qm = Qm.Off;
        _qmNotice = notice ?? "";
        SyncModalState();
        StateHasChanged();
    }

    private void QmTearDownPending(bool leaveQueue)
    {
        _qmEpoch++;
        if (_qmHost && _qmCode.Length > 0)
            _ = SafeVoid("mtileQueue.closeRoom", _qmCode);
        _qmCode = "";
        _qmNet = null;
        _qmOpp = null;
        _qmHost = false;
        _peerHelloSeen = _helloAcked = false;
        _ = SafeVoid("mtileSignal.cancel");
        _ = SafeVoid("mtileRtc.close");
        if (leaveQueue) _ = SafeVoid("mtileQueue.stop");
    }

    // A matched opponent we could not reach: never pair with them again this session.
    private void QmRetry(string oppUid, string notice)
    {
        if (!string.IsNullOrEmpty(oppUid) && !_qmSkip.Contains(oppUid)) _qmSkip.Add(oppUid);
        QmTearDownPending(leaveQueue: false);
        _qmNotice = notice;
        SyncModalState();
        _ = QmSearchAsync(restart: true);
    }

    [JSInvokable]
    public void OnQueueError(string message)
    {
        if (_disposed || _qm != Qm.Searching) return;
        QmStop(string.IsNullOrWhiteSpace(message) ? "Matchmaking stopped. Please try again." : message);
    }

    [JSInvokable]
    public void OnQueueMatched(QueueMatchDto match)
    {
        if (_disposed || match == null || _qm != Qm.Searching) return;
        int epoch = ++_qmEpoch;
        _qmOpp = match;
        _qmHost = match.IsHost;
        _qmCode = "";
        _qmNotice = "";
        _peerHelloSeen = _helloAcked = false;
        // Created now so a round-0 input packet that beats our countdown just queues.
        _qmNet = new MTile.NetSetup { LocalPlayerIndex = match.IsHost ? 0 : 1, Send = SendBytes };
        _qm = Qm.Connecting;
        StateHasChanged();
        _ = QmBudgetAsync(epoch);
        _ = QmConnectAsync(epoch, match);
    }

    private async Task QmConnectAsync(int epoch, QueueMatchDto m)
    {
        try
        {
            await EnsureRtcAsync();
            if (epoch != _qmEpoch || _disposed) return;
            if (m.IsHost)
            {
                var offer = await JsRuntime.InvokeAsync<string>(
                    "mtileRtc.createOffer", (object)null, QmStage, LobbyHello.BuildId);
                if (epoch != _qmEpoch || _disposed) return;
                _qmCode = await JsRuntime.InvokeAsync<string>("mtileQueue.hostRoom", offer);
                if (epoch != _qmEpoch || _disposed) return;
                var answer = await JsRuntime.InvokeAsync<string>("mtileSignal.waitForAnswer", _qmCode, QmAnswerWaitMs);
                if (epoch != _qmEpoch || _disposed) return;
                await JsRuntime.InvokeVoidAsync("mtileRtc.acceptAnswer", answer);
            }
            else
            {
                _qmCode = await JsRuntime.InvokeAsync<string>("mtileQueue.waitForRoom", QmRoomWaitMs);
                if (epoch != _qmEpoch || _disposed) return;
                var offer = await JsRuntime.InvokeAsync<string>("mtileSignal.fetchOffer", _qmCode);
                if (epoch != _qmEpoch || _disposed) return;
                var meta = await JsRuntime.InvokeAsync<string>("mtileRtc.readOfferMeta", offer) ?? "";
                if (epoch != _qmEpoch || _disposed) return;
                int nl = meta.IndexOf('\n');
                string stage = nl < 0 ? "" : meta.Substring(0, nl);
                string build = nl < 0 ? "" : meta.Substring(nl + 1);
                if (build != LobbyHello.BuildId)
                {
                    QmRetry(m.OppUid, "That player has a different version of the game. Still searching.");
                    return;
                }
                if (stage != QmStage)
                {
                    QmRetry(m.OppUid, "Couldn't connect to that player. Still searching.");
                    return;
                }
                var answer = await JsRuntime.InvokeAsync<string>(
                    "mtileRtc.acceptOfferCreateAnswer", offer, (object)null);
                if (epoch != _qmEpoch || _disposed) return;
                await JsRuntime.InvokeVoidAsync("mtileSignal.postAnswer", _qmCode, answer);
            }
            // From here the data channel opens (OnRtcOpen -> QmOnOpen) or QmBudgetAsync gives up.
        }
        catch (Exception ex)
        {
            if (epoch != _qmEpoch || _disposed) return;
            Console.WriteLine("quick match connect failed: " + CleanJsMessage(ex));
            QmRetry(m.OppUid, "Couldn't connect to that player. Still searching.");
        }
    }

    private async Task QmBudgetAsync(int epoch)
    {
        await Task.Delay(QmConnectBudgetMs);
        if (_disposed || epoch != _qmEpoch || _qm is not (Qm.Connecting or Qm.Handshaking)) return;
        QmRetry(_qmOpp?.OppUid, "Couldn't connect to that player in time. Still searching.");
    }

    // ── pending-connection transport callbacks (diverted from OnRtcOpen / Route / OnRtcState) ──

    private void QmOnOpen()
    {
        if (_qm != Qm.Connecting) return;
        _qm = Qm.Handshaking;
        _ = QmHelloLoopAsync(_qmEpoch);
        QmTryFinishHandshake();
        StateHasChanged();
    }

    private async Task QmHelloLoopAsync(int epoch)
    {
        while (!_disposed && !_helloAcked && epoch == _qmEpoch && _qm == Qm.Handshaking)
        {
            SendBytes(LobbyHello.EncodeHello(QmStage, LobbyHello.BuildId));
            await Task.Delay(HelloResendMs);
        }
    }

    private void QmRoute(byte[] bytes)
    {
        if (!LobbyHello.IsLobbyPacket(bytes))
        {
            // The peer may finish its countdown a moment before ours.
            if (_qmNet != null && LobbyHello.TryUnwrapRound(bytes, out int round, out var pkt) && round == 0)
                _qmNet.Deliver(pkt);
            return;
        }
        if (LobbyHello.IsAck(bytes))
        {
            _helloAcked = true;
            QmTryFinishHandshake();
            return;
        }
        if (!LobbyHello.TryDecodeHello(bytes, out var stage, out var build)) return;
        SendBytes(LobbyHello.EncodeAck());
        if (_peerHelloSeen) return;
        if (build != LobbyHello.BuildId)
        {
            for (int i = 0; i < 3; i++) SendBytes(LobbyHello.EncodeHello(QmStage, LobbyHello.BuildId));
            QmRetry(_qmOpp?.OppUid, "That player has a different version of the game. Still searching.");
            return;
        }
        if (stage != QmStage)
        {
            QmRetry(_qmOpp?.OppUid, "Couldn't connect to that player. Still searching.");
            return;
        }
        _peerHelloSeen = true;
        QmTryFinishHandshake();
    }

    private void QmOnRtcState(string state)
    {
        if (state is "failed" or "closed")
            QmRetry(_qmOpp?.OppUid, "The connection to that player dropped. Still searching.");
    }

    private void QmTryFinishHandshake()
    {
        if (_qm != Qm.Handshaking || !_peerHelloSeen || !_helloAcked) return;
        _qm = Qm.Found;
        _qmCountdown = QmCountdownS;
        if (_qmHost && _qmCode.Length > 0) _ = SafeVoid("mtileQueue.closeRoom", _qmCode);
        _ = SafeVoid("mtileQueue.stop");   // our ticket is spent either way; stop() is idempotent
        _ = SafeVoid("mtileQmUi.notifyFound", "Opponent found");

        SyncModalState();
        StateHasChanged();
        _ = QmCountdownAsync(_qmEpoch);
    }

    private async Task QmCountdownAsync(int epoch)
    {
        while (_qmCountdown > 0)
        {
            await Task.Delay(1000);
            if (_disposed || epoch != _qmEpoch || _qm != Qm.Found) return;
            _qmCountdown--;
            StateHasChanged();
        }
        QmBeginMatch();
    }

    private void QmBeginMatch()
    {
        if (_qm != Qm.Found || _qmNet == null) return;
        _connectEpoch++;
        _net = _qmNet;
        _qmNet = null;
        _isHost = _qmHost;
        _stage = QmStage;
        _stageKnown = true;
        _qm = Qm.InMatch;
        _qmWarmup = false;
        _bot = "";
        _botLabel = "";
        ResetPerMatchState();
        // The ranked check runs beside the match and never blocks its start. Opened here rather
        // than at "found", so a connection lost during the countdown leaves no match doc behind.
        _round = 0;
        _matchSerial++;
        _qmOpen = null;
        _ = QmOpenMatchAsync(_matchSerial, 0);

        if (_game != null)
        {
            _game.BeginMatch(_net, QmStage, MTile.MatchRules.Duel, null);
            SyncModalState();
            _ = PollNetStatsAsync(_connectEpoch);
            _ = SafeVoid("mtileFocusCanvas");
        }
        else if (!_ticking)
        {
            StartTicking();   // normal boot; TickDotNet builds Game1 with _net + BootRules (Duel)
        }
        // else: the warm-up is mid-boot (_game not built yet) — TickDotNet will build it online.
        StateHasChanged();
    }

    // ── warm-up bot ─────────────────────────────────────────────────────────────

    private void StartWarmup()
    {
        if (_qm != Qm.Searching || _phase != Phase.Menu) return;
        _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
        _qmWarmup = true;
        _net = null;
        _isHost = false;
        _stage = QmStage;
        _bot = WarmupBot;
        _botLabel = "";
        StartTicking();
    }

    // ── Play a bot ──────────────────────────────────────────────────────────────

    private void ToggleBotPicker()
    {
        _showBotPicker = !_showBotPicker;
        if (!_showBotPicker) _showAllBots = false;
    }

    private void PlayBot(string bot, string label)
    {
        if (_phase != Phase.Menu || _qm != Qm.Off || string.IsNullOrEmpty(bot)) return;
        _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
        _net = null;
        _isHost = false;
        _qmWarmup = false;
        _stage = QmStage;
        _bot = bot;
        _botLabel = label;
        ResetPerMatchState();
        StartTicking();
    }

    private void PlayMoreBot()
    {
        foreach (var (name, label) in BotChoices)
            if (name == _morebot && name.Length > 0) { PlayBot(name, label); return; }
    }

    // ── per-match page state ────────────────────────────────────────────────────

    private void ResetPerMatchState()
    {
        _peerLost = _peerInterrupted = _peerStalled = false;
        _stallFrame = 0;
        _overlayDismissed = false;
        _desyncDetected = _desyncDismissed = false;
        _desyncFrame = -1;
        _desyncOurs = _desyncTheirs = 0;
        _desyncCount = 0;
        _rttMs = -1;
        _candidateType = "";
        _rollbackCount = _worstRollbackDepth = 0;
        _haveMatchView = false;
        _matchView = default;
        _resultShown = false;
        _reported = false;
        _reportFailed = false;
        _reportNote = "";
        _settle = null;
        _wantRematch = _peerWantsRematch = false;
    }

    // Once per frame after Game1.Tick: re-render only when the match view changed.
    private void AfterTickMatch()
    {
        if (_game == null) return;
        var v = _game.Match;
        if (_haveMatchView && v.Equals(_matchView)) return;
        bool firstFinal = v.Final && !_resultShown;
        _haveMatchView = true;
        _matchView = v;
        if (firstFinal)
        {
            _resultShown = true;
            SyncModalState();
        }
        MaybeReport();
        StateHasChanged();
    }

    private async Task QmOpenMatchAsync(int serial, int round)
    {
        OpenMatchDto open;
        try
        {
            open = await JsRuntime.InvokeAsync<OpenMatchDto>(
                "mtileRecords.openMatch", _qmHost, _qmOpp?.OppUid ?? "", _qmCode, round);
            open ??= new OpenMatchDto { Ranked = false, Reason = "This match won't count." };
        }
        catch (Exception ex)
        {
            Console.WriteLine("mtileRecords.openMatch failed: " + CleanJsMessage(ex));
            open = new OpenMatchDto { Ranked = false, Reason = "Couldn't reach the server. This match won't count." };
        }
        if (_disposed || serial != _matchSerial) return;
        if (open.Ranked && string.IsNullOrEmpty(open.MatchId))
            open = new OpenMatchDto { Ranked = false, Reason = "This match won't count." };
        _qmOpen = open;
        MaybeReport();
        StateHasChanged();
    }

    // Report only a Final, Verified, desync-free result of a ranked quick match, once.
    private void MaybeReport()
    {
        if (_reported || _qm != Qm.InMatch || _net == null) return;
        var v = _matchView;
        if (!_haveMatchView || !v.Final || !v.Verified || _desyncDetected) return;
        if (_qmOpen == null || !_qmOpen.Ranked || string.IsNullOrEmpty(_qmOpen.MatchId)) return;
        string result = v.Result switch
        {
            MTile.MatchResult.P1Win => "a",   // P1 is the host is 'a'
            MTile.MatchResult.P2Win => "b",
            MTile.MatchResult.Draw  => "draw",
            _ => null,
        };
        if (result == null) return;
        _reported = true;
        _ = ReportAsync(_matchSerial, _qmOpen.MatchId, result, v.KosP1, v.KosP2, v.EndFrame, v.EndChecksum.ToString("x16"));
    }

    private async Task ReportAsync(int serial, string matchId, string result, int kosA, int kosB, int endFrame, string checksumHex)
    {
        try
        {
            var settle = await JsRuntime.InvokeAsync<SettleDto>(
                "mtileRecords.report", matchId, result, kosA, kosB, endFrame, checksumHex);
            if (_disposed || serial != _matchSerial) return;
            _settle = settle;
            if (settle?.Account != null) _account = settle.Account;
        }
        catch (Exception ex)
        {
            if (_disposed || serial != _matchSerial) return;
            _reportFailed = true;
            _reportNote = CleanJsMessage(ex);
        }
        StateHasChanged();
    }

    // ── result + rematch ────────────────────────────────────────────────────────

    private int LocalIndex => _net?.LocalPlayerIndex ?? 0;

    private string ResultHeadline => _matchView.Result switch
    {
        MTile.MatchResult.Draw => "Draw",
        MTile.MatchResult.P1Win => LocalIndex == 0 ? "You won" : "You lost",
        MTile.MatchResult.P2Win => LocalIndex == 1 ? "You won" : "You lost",
        _ => "Match over",
    };

    private string P1Name => IsOnline
        ? (LocalIndex == 0 ? MyDisplayName : OpponentName)
        : MyDisplayName;
    private string P2Name => IsOnline
        ? (LocalIndex == 1 ? MyDisplayName : OpponentName)
        : (_botLabel.Length > 0 ? "Bot: " + _botLabel : "Bot");
    private string OpponentName => _qm == Qm.InMatch ? QmOppName : "Opponent";

    private bool CanRematch => IsOnline && _resultShown && !_peerLost && !_desyncDetected
                               && _round < LobbyHello.MaxRound;

    // What the ranked line under the result says.
    private string RecordLine
    {
        get
        {
            if (_qm != Qm.InMatch) return IsOnline ? "Only Quick Match games count toward your record." : "Bot games don't count toward your record.";
            if (_qmOpen == null) return "Checking whether this match counts…";
            if (!_qmOpen.Ranked) return string.IsNullOrEmpty(_qmOpen.Reason) ? "This match didn't count." : _qmOpen.Reason;
            if (_desyncDetected) return "The games went out of sync. This match didn't count.";
            if (_reportFailed) return "The result couldn't be recorded: " + _reportNote;
            if (_settle != null)
            {
                if (_settle.Outcome == "pending") return "Waiting for your opponent to confirm the result.";
                double d = Math.Round(_settle.EloAfter) - Math.Round(_settle.EloBefore);
                int games = _settle.Account?.Games ?? _account?.Games ?? ProvisionalGames;
                return $"Rating {EloText(_settle.EloAfter, games)} ({(d >= 0 ? "+" : "")}{d:0})";
            }
            if (_reported) return "Recording the result…";
            if (!_matchView.Verified)
                return _peerLost ? "Your opponent left early. This match didn't count."
                                 : "Recording the result…";
            return "Recording the result…";
        }
    }

    private void RequestRematch()
    {
        if (!CanRematch || _wantRematch) return;
        _wantRematch = true;
        int next = _round + 1;
        if (_peerWantsRematch) { StartRound(next); return; }
        _ = RematchLoopAsync(next, _matchSerial);
        StateHasChanged();
    }

    private async Task RematchLoopAsync(int next, int serial)
    {
        while (!_disposed && _wantRematch && _round < next && serial == _matchSerial && !_peerLost && IsOnline)
        {
            SendBytes(LobbyHello.EncodeRematch(next));
            await Task.Delay(RematchResendMs);
        }
    }

    private void OnRematchPacket(int n)
    {
        if (!IsOnline) return;
        if (n == _round + 1)
        {
            if (!_peerWantsRematch) { _peerWantsRematch = true; StateHasChanged(); }
            if (_wantRematch) StartRound(n);
        }
        else if (n == _round && _round > 0)
        {
            // The peer is still asking for the round we already started: tell it again.
            SendBytes(LobbyHello.EncodeRematch(n));
        }
    }

    private void StartRound(int n)
    {
        if (_game == null || _net == null || n != _round + 1) return;
        int local = _net.LocalPlayerIndex;
        int round = n;
        _round = n;
        _connectEpoch++;   // retires the old round's stats poll
        _net = new MTile.NetSetup
        {
            LocalPlayerIndex = local,
            Send = b => SendBytes(LobbyHello.WrapRound(round, b)),
        };
        ResetPerMatchState();
        _matchSerial++;
        _qmOpen = null;
        SendBytes(LobbyHello.EncodeRematch(n));   // lets a peer still waiting start too
        _game.BeginMatch(_net, _stage, MTile.MatchRules.Duel, null);
        SyncModalState();
        _ = SafeVoid("mtileFocusCanvas");
        _ = PollNetStatsAsync(_connectEpoch);
        if (_qm == Qm.InMatch) _ = QmOpenMatchAsync(_matchSerial, n);
        StateHasChanged();
    }

    // Offline bot games: same stage and bot, fresh sim.
    private void PlayBotAgain()
    {
        if (_game == null || IsOnline) return;
        ResetPerMatchState();
        _game.BeginMatch(null, _stage, MTile.MatchRules.Duel, _bot);
        SyncModalState();
        _ = JsRuntime.InvokeVoidAsync("mtileFocusCanvas");
        StateHasChanged();
    }

    // ── leaving ─────────────────────────────────────────────────────────────────

    // Leave the queue (if searching) before the page reloads onto the lobby.
    private async Task LeaveAndReloadAsync()
    {
        if (_qmLeaving) return;
        _qmLeaving = true;
        if (_qm is not (Qm.Off or Qm.InMatch))
        {
            _qmEpoch++;
            if (_qmHost && _qmCode.Length > 0) _ = SafeVoid("mtileQueue.closeRoom", _qmCode);
            try { await Task.WhenAny(SafeVoid("mtileQueue.stop"), Task.Delay(1500)); } catch { }
        }
        _ = SafeVoid("mtileSignal.cancel");
        _ = SafeVoid("mtileRtc.close");
        Nav.NavigateTo(Nav.BaseUri, forceLoad: true);
    }

    private async Task SafeVoid(string fn, params object[] args)
    {
        try { await JsRuntime.InvokeVoidAsync(fn, args); }
        catch (Exception ex) { Console.WriteLine(fn + " failed: " + CleanJsMessage(ex)); }
    }
}
