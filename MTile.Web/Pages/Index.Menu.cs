using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace MTile.Web.Pages;

// The title menu, the in-game (Esc) menu, saved settings, and the room list
// (Plans/GAMEPLAY_VISUAL_POLISH.md 7D-7F). Markup is in Index.razor.
public partial class Index
{
    private enum MenuPage { Root, Bots, Friend, Explore, Settings, Controls }

    // ── title menu ──────────────────────────────────────────────────────────────
    private MenuPage _page = MenuPage.Root;
    private bool _stageFromUrl;
    private bool _accountOpen;

    private void GoTo(MenuPage page)
    {
        _page = page;
        _error = "";
        _lockedRoomName = "";
        if (page == MenuPage.Friend && !_stageFromUrl) _stage = QmStage;
    }

    private void PlayStage(string name)
    {
        _stage = name;
        _botLabel = "";
        foreach (var (bot, label) in BotChoices)
            if (bot.Length > 0 && bot == _bot) _botLabel = label;
        StartSolo();
    }

    // ── in-game menu ────────────────────────────────────────────────────────────
    private bool _gameMenu;
    private MenuPage _gameMenuPage = MenuPage.Root;
    private bool _confirmLeave;

    private void OpenGameMenu()
    {
        if (_disposed || _phase != Phase.Playing || !_bootDone || _gameMenu || IsModalOpen) return;
        _gameMenu = true;
        _gameMenuPage = MenuPage.Root;
        _confirmLeave = false;
        SyncModalState();
        StateHasChanged();
    }

    private void CloseGameMenu()
    {
        if (!_gameMenu) return;
        _gameMenu = false;
        SyncModalState();
        _ = JsRuntime.InvokeVoidAsync("mtileFocusCanvas");
    }

    private void LeaveGame()
    {
        if (IsOnline && !_confirmLeave) { _confirmLeave = true; return; }
        ReturnToLobby();
    }

    // Esc while any overlay is up (index.html swallows the key before the game sees it).
    [JSInvokable]
    public void OnModalEscape()
    {
        if (_disposed || !_gameMenu) return;
        if (_confirmLeave) _confirmLeave = false;
        else if (_gameMenuPage != MenuPage.Root) _gameMenuPage = MenuPage.Root;
        else CloseGameMenu();
        StateHasChanged();
    }

    // ── settings (localStorage; never sent anywhere, never read by the sim) ─────
    private const int DefaultVolume = 70;
    private int _volume = DefaultVolume;
    private int _shake = 100;
    private bool _softFlashes;

    private async Task LoadSettingsAsync()
    {
        try
        {
            if (int.TryParse(await JsRuntime.InvokeAsync<string>("mtileMenu.get", "mtileVolume"), out int v))
                _volume = Math.Clamp(v, 0, 100);
            _audioMuted = await JsRuntime.InvokeAsync<string>("mtileMenu.get", "mtileMuted") == "1";
            if (int.TryParse(await JsRuntime.InvokeAsync<string>("mtileMenu.get", "mtileShake"), out int k))
                _shake = Math.Clamp(k, 0, 100);
            string soft = await JsRuntime.InvokeAsync<string>("mtileMenu.get", "mtileSoftFlashes");
            _softFlashes = soft != null ? soft == "1" : await JsRuntime.InvokeAsync<bool>("mtileMenu.reducedMotion");
        }
        catch { /* storage blocked: defaults */ }
    }

    private void ApplySettings()
    {
        if (_game == null) return;
        _game.SetAudioVolume(_volume / 100f);
        _game.ScreenShakeScale = _shake / 100f;
        _game.ReducedFlashes = _softFlashes;
        if (_game.AudioMuted != _audioMuted) _game.SetAudioMuted(_audioMuted);
    }

    private void OnVolumeChanged(ChangeEventArgs e)
    {
        if (!int.TryParse(e.Value?.ToString(), out int v)) return;
        _volume = Math.Clamp(v, 0, 100);
        ApplySettings();
        _ = SafeVoid("mtileMenu.set", "mtileVolume", _volume);
    }

    private void OnShakeChanged(ChangeEventArgs e)
    {
        if (!int.TryParse(e.Value?.ToString(), out int v)) return;
        _shake = Math.Clamp(v, 0, 100);
        ApplySettings();
        _ = SafeVoid("mtileMenu.set", "mtileShake", _shake);
    }

    private void OnFlashesChanged(ChangeEventArgs e)
    {
        _softFlashes = e.Value is true;
        ApplySettings();
        _ = SafeVoid("mtileMenu.set", "mtileSoftFlashes", _softFlashes ? "1" : "0");
    }

    private void OnMutedChanged(ChangeEventArgs e) => SetMuted(e.Value is true);

    private void SetMuted(bool muted)
    {
        _audioMuted = muted;
        ApplySettings();
        _ = SafeVoid("mtileMenu.set", "mtileMuted", muted ? "1" : "0");
    }

    // ── rooms ───────────────────────────────────────────────────────────────────
    //
    // wwwroot/rooms.js keeps the public listing (name, stage, lock). A locked room is the
    // ordinary invite room plus a listing that says it exists; the guest types its code. An
    // open room makes its offer only once someone claims the listing, in a private room
    // only that guest can read, so nobody browsing ever sees the host's address.
    public sealed class RoomDto
    {
        public string Uid { get; set; } = "";
        public string Name { get; set; } = "";
        public string Stage { get; set; } = "";
        public bool Locked { get; set; }
    }

    public sealed class RoomJoinDto
    {
        public string Code { get; set; } = "";
        public string Offer { get; set; } = "";
    }

    private const int GuestAnswerWaitMs = 30000;

    private List<RoomDto> _rooms = new();
    private bool _roomsLoaded;
    private string _roomsError = "";
    private bool _browsing;
    private bool _roomNeedsCode;
    private bool _roomListed;
    private bool _guestArriving;
    private string _lockedRoomName = "";

    private static string StageName(string stage) => LobbyStages.Find(stage)?.Label ?? stage;
    private string RoomHostName => HasUsername ? DisplayName(_account.Name, _account.Tag) : "Guest";

    // Called after every render: poll the list only while it is on screen.
    private void UpdateBrowsing()
    {
        bool want = _signalReady && _phase == Phase.Menu && _page == MenuPage.Friend && _qm == Qm.Off;
        if (want == _browsing) return;
        _browsing = want;
        if (want)
        {
            _roomsLoaded = false;
            _roomsError = "";
            _ = SafeVoid("mtileRooms.startBrowsing", SelfRef(), LobbyHello.BuildId);
        }
        else _ = SafeVoid("mtileRooms.stopBrowsing");
    }

    [JSInvokable]
    public void OnRoomsList(List<RoomDto> rooms)
    {
        if (_disposed || !_browsing) return;
        _rooms = rooms ?? new();
        _roomsLoaded = true;
        _roomsError = "";
        StateHasChanged();
    }

    [JSInvokable]
    public void OnRoomsError(string message)
    {
        if (_disposed || !_browsing) return;
        _rooms = new();
        _roomsLoaded = true;
        _roomsError = string.IsNullOrWhiteSpace(message) ? "Couldn't load rooms." : message;
        StateHasChanged();
    }

    private Task CreateRoom() => _roomNeedsCode ? StartHost() : HostOpenRoom();

    private object RoomListing(bool locked)
        => new { name = RoomHostName, stage = _stage, build = LobbyHello.BuildId, locked };

    // The invite-code room exists already; a listing failure must not take it down.
    private void ListLockedRoom()
    {
        _roomListed = true;
        _ = SafeVoid("mtileRooms.open", SelfRef(), RoomListing(locked: true));
    }

    private void UnlistRoom()
    {
        if (!_roomListed) return;
        _roomListed = false;
        _ = SafeVoid("mtileRooms.close");
    }

    private async Task HostOpenRoom()
    {
        if (_phase != Phase.Menu) return;
        int epoch = ++_connectEpoch;
        _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
        _isHost = true;
        _stageKnown = true;
        _error = "";
        _guestArriving = false;
        _roomListed = true;
        _phase = Phase.HostWaiting;
        StateHasChanged();
        try
        {
            await EnsureRtcAsync();
            await JsRuntime.InvokeVoidAsync("mtileRooms.open", SelfRef(), RoomListing(locked: false));
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _disposed || IsCancelled(ex)) return;
            BackToMenu();
            _error = CleanJsMessage(ex);
        }
        StateHasChanged();
    }

    [JSInvokable]
    public void OnRoomGuest(string guestUid)
    {
        if (_disposed || _phase != Phase.HostWaiting || _guestArriving) return;
        _ = ServeGuestAsync(++_connectEpoch);
    }

    private async Task ServeGuestAsync(int epoch)
    {
        _guestArriving = true;
        _peerHelloSeen = _helloAcked = false;
        _versionMismatch = false;
        _failTitle = "Connection failed";
        _net = new MTile.NetSetup { LocalPlayerIndex = 0, Send = SendBytes };
        StateHasChanged();
        try
        {
            var offer = await JsRuntime.InvokeAsync<string>(
                "mtileRtc.createOffer", (object)null, _stage, LobbyHello.BuildId);
            if (epoch != _connectEpoch || _disposed) return;
            var code = await JsRuntime.InvokeAsync<string>("mtileRooms.postOffer", offer);
            if (epoch != _connectEpoch || _disposed) return;
            var answer = await JsRuntime.InvokeAsync<string>("mtileSignal.waitForAnswer", code, GuestAnswerWaitMs);
            if (epoch != _connectEpoch || _disposed) return;
            _phase = Phase.Connecting;
            UnlistRoom();
            await JsRuntime.InvokeVoidAsync("mtileRtc.acceptAnswer", answer);
            if (epoch != _connectEpoch || _disposed) return;
            ArmConnectTimeout();
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _disposed) return;
            Console.WriteLine("room guest did not connect: " + CleanJsMessage(ex));
            if (_phase != Phase.HostWaiting) { Fail("Couldn't connect to the other player. Try again."); StateHasChanged(); return; }
            // That guest fell through: keep the room open for the next one.
            _net = null;
            _ = SafeVoid("mtileRtc.close");
            _guestArriving = false;
            _ = SafeVoid("mtileRooms.reopen");
        }
        StateHasChanged();
    }

    private async Task JoinRoom(RoomDto room)
    {
        if (_phase != Phase.Menu) return;
        _error = "";
        if (room.Locked)
        {
            _lockedRoomName = room.Name;
            _ = SafeVoid("mtileMenu.focus", "#room-code");
            return;
        }
        int epoch = ++_connectEpoch;
        try
        {
            _ = JsRuntime.InvokeVoidAsync("mtileUnlockAudio");
            BeginJoining();
            await EnsureRtcAsync();
            if (epoch != _connectEpoch || _disposed) return;
            var joined = await JsRuntime.InvokeAsync<RoomJoinDto>("mtileRooms.join", room.Uid, LobbyHello.BuildId);
            if (epoch != _connectEpoch || _disposed) return;
            if (!await AnswerOfferAsync(epoch, joined.Code, joined.Offer) && epoch == _connectEpoch && _phase != Phase.Failed)
            {
                _net = null;
                _phase = Phase.Menu;
            }
        }
        catch (Exception ex)
        {
            if (epoch != _connectEpoch || _disposed || IsCancelled(ex)) return;
            BackToMenu();
            _error = CleanJsMessage(ex);
        }
        StateHasChanged();
    }

    // The code box on the Friend page.
    private async Task JoinFromCodeBox()
    {
        if (_phase != Phase.Menu) return;
        _phase = Phase.JoinEnterCode;
        await JoinWithCode();
    }

    private async Task OnCodeBoxKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter") await JoinFromCodeBox();
    }

    private void BeginJoining()
    {
        _error = "";
        _copyHint = "";
        _isHost = false;
        _stageKnown = false;
        _peerHelloSeen = _helloAcked = false;
        _versionMismatch = false;
        _failTitle = "Connection failed";
        _net = new MTile.NetSetup { LocalPlayerIndex = 1, Send = SendBytes };
        _phase = Phase.Connecting;
        StateHasChanged();
    }

    // Joiner, offer in hand: check the build, answer it, and wait for the channel. False when
    // the offer was refused (with _error set or the Failed screen up) or the try was cancelled.
    private async Task<bool> AnswerOfferAsync(int epoch, string code, string offer)
    {
        if (!await ReadOfferMetaAsync(offer)) return false;
        if (epoch != _connectEpoch || _disposed) return false;
        StateHasChanged();   // show the host's stage while the answer is made
        _answerBlob = await JsRuntime.InvokeAsync<string>("mtileRtc.acceptOfferCreateAnswer", offer, (object)null);
        if (epoch != _connectEpoch || _disposed) return false;
        await JsRuntime.InvokeVoidAsync("mtileSignal.postAnswer", code, _answerBlob);
        if (epoch != _connectEpoch || _disposed) return false;
        ArmConnectTimeout();
        return true;
    }

    // Duel-strip names: a guest is null, which the HUD shows as "You" or the seat.
    private void SyncPlayerNames()
    {
        if (_game == null) return;
        string mine = HasUsername ? DisplayName(_account.Name, _account.Tag) : null;
        string theirs = !IsOnline ? (_botLabel.Length > 0 ? _botLabel : "Bot")
                      : _qm == Qm.InMatch ? QmOppName : "Opponent";
        var names = LocalIndex == 0 ? (mine, theirs) : (theirs, mine);
        if (_game.PlayerNames != names) _game.PlayerNames = names;
    }
}
