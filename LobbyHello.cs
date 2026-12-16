using System;
using System.Text;

namespace MTile;

// Pre-match settings handshake for the browser lobby (MTile.Web/Pages/Index.razor.cs).
//
// It rides the same unreliable data channel as the rollback InputPackets, so it needs a
// leading byte no InputPacket can start with: InputCodec writes the player index (0 or 1)
// first, so Tag = 0xFE is unambiguous. The lobby peels these off in OnRtcMessage before
// NetSetup.Deliver, so RollbackSession / Game1 never see one. Not a sim concern — nothing
// here touches Simulation; it only decides which stage Game1 is built with.
//
//   hello   : [Tag, 'H', utf8("<stage>\n<buildId>")]   resent until acked
//   ack     : [Tag, 'A']                               reply to every hello received
//   rematch : [Tag, 'R', round]                        "I want / have started round N";
//             resent until the peer answers with the same packet or starts round N
//
// Quick-match rematches reuse the open channel (Plans/QUICK_MATCH_PLAN.md §6). InputPackets
// of round 0 go out bare; rounds >= 1 are wrapped as [RoundTag, round, ...packet] so a stale
// ack or checksum from the previous round can be told apart and dropped. RoundTag 0xFD is,
// like Tag, a first byte no InputPacket can have.
public static class LobbyHello
{
    public const byte Tag      = 0xFE;
    public const byte KindHello = (byte)'H';
    public const byte KindAck   = (byte)'A';

    public static bool IsLobbyPacket(byte[] bytes) => bytes != null && bytes.Length >= 2 && bytes[0] == Tag;

    public static byte[] EncodeHello(string stage, string buildId)
    {
        var body = Encoding.UTF8.GetBytes((stage ?? "") + "\n" + (buildId ?? ""));
        var buf = new byte[2 + body.Length];
        buf[0] = Tag;
        buf[1] = KindHello;
        Buffer.BlockCopy(body, 0, buf, 2, body.Length);
        return buf;
    }

    public static byte[] EncodeAck() => new[] { Tag, KindAck };

    public static bool IsAck(byte[] bytes) => IsLobbyPacket(bytes) && bytes[1] == KindAck;

    public const byte KindRematch = (byte)'R';
    public const byte RoundTag = 0xFD;
    public const int MaxRound = 255;

    public static byte[] EncodeRematch(int round) => new[] { Tag, KindRematch, (byte)Math.Clamp(round, 0, MaxRound) };

    public static bool TryDecodeRematch(byte[] bytes, out int round)
    {
        round = 0;
        if (!IsLobbyPacket(bytes) || bytes[1] != KindRematch || bytes.Length < 3) return false;
        round = bytes[2];
        return true;
    }

    // Round 0 is sent unprefixed, so a round-0 session is byte-identical to the pre-rematch wire.
    public static byte[] WrapRound(int round, byte[] packet)
    {
        if (round <= 0 || packet == null) return packet;
        var buf = new byte[2 + packet.Length];
        buf[0] = RoundTag;
        buf[1] = (byte)Math.Min(round, MaxRound);
        Buffer.BlockCopy(packet, 0, buf, 2, packet.Length);
        return buf;
    }

    // Splits a non-lobby packet into (round, InputPacket bytes). False for a lobby packet or a
    // truncated prefix.
    public static bool TryUnwrapRound(byte[] bytes, out int round, out byte[] packet)
    {
        round = 0;
        packet = null;
        if (bytes == null || bytes.Length == 0 || IsLobbyPacket(bytes)) return false;
        if (bytes[0] != RoundTag) { packet = bytes; return true; }
        if (bytes.Length < 3) return false;
        round = bytes[1];
        packet = new byte[bytes.Length - 2];
        Buffer.BlockCopy(bytes, 2, packet, 0, packet.Length);
        return true;
    }

    public static bool TryDecodeHello(byte[] bytes, out string stage, out string buildId)
    {
        stage = buildId = null;
        if (!IsLobbyPacket(bytes) || bytes[1] != KindHello) return false;
        string text;
        try { text = Encoding.UTF8.GetString(bytes, 2, bytes.Length - 2); }
        catch (ArgumentException) { return false; }
        int nl = text.IndexOf('\n');
        if (nl < 0) return false;
        stage   = text.Substring(0, nl);
        buildId = text.Substring(nl + 1);
        return true;
    }

    // Both peers compute this from the build they're running: the module version id
    // (MVID) of the assembly the game code is compiled into. The SDK builds
    // deterministically by default, so the MVID is a content hash of that compilation —
    // the same deployed .dll gives the same id on every machine, and any source change
    // gives a new one. Under the web host that assembly is MTile.Web.dll (the root .cs
    // is recompiled into it), so any change to the web build counts as a new version,
    // which is the conservative side to err on for a float-determinism-sensitive netcode.
    public static string BuildId
    {
        get
        {
            try { return typeof(LobbyHello).Assembly.ManifestModule.ModuleVersionId.ToString("N").Substring(0, 12); }
            catch (Exception) { return "unknown"; }
        }
    }
}
