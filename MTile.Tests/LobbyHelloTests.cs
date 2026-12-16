using MTile.Net;
using Xunit;

namespace MTile.Tests;

// The lobby hello shares the data channel with InputPackets; its tag byte must never be
// mistaken for one in either direction.
public class LobbyHelloTests
{
    [Fact]
    public void HelloRoundTrips()
    {
        var bytes = LobbyHello.EncodeHello("depths", "abc123");
        Assert.True(LobbyHello.IsLobbyPacket(bytes));
        Assert.False(LobbyHello.IsAck(bytes));
        Assert.True(LobbyHello.TryDecodeHello(bytes, out var stage, out var build));
        Assert.Equal("depths", stage);
        Assert.Equal("abc123", build);
    }

    [Fact]
    public void AckIsLobbyPacketButNotHello()
    {
        var ack = LobbyHello.EncodeAck();
        Assert.True(LobbyHello.IsAck(ack));
        Assert.False(LobbyHello.TryDecodeHello(ack, out _, out _));
    }

    [Fact]
    public void InputPacketsAreNeverLobbyPackets()
    {
        for (int player = 0; player < 2; player++)
        {
            var pkt = new InputPacket { Player = player, Inputs = new PlayerInput[3] };
            Assert.False(LobbyHello.IsLobbyPacket(InputCodec.Encode(in pkt)));
        }
        // And a hello never decodes as an InputPacket of the right length by accident.
        Assert.False(InputCodec.TryDecode(LobbyHello.EncodeHello("arena", "x"), out _));
    }

    [Fact]
    public void BuildIdIsStable()
    {
        Assert.Equal(LobbyHello.BuildId, LobbyHello.BuildId);
        Assert.NotEqual("unknown", LobbyHello.BuildId);
    }

    [Fact]
    public void RematchRoundTripsAndIsNotHelloOrAck()
    {
        var r = LobbyHello.EncodeRematch(7);
        Assert.True(LobbyHello.IsLobbyPacket(r));
        Assert.False(LobbyHello.IsAck(r));
        Assert.False(LobbyHello.TryDecodeHello(r, out _, out _));
        Assert.True(LobbyHello.TryDecodeRematch(r, out var round));
        Assert.Equal(7, round);
        Assert.False(LobbyHello.TryDecodeRematch(LobbyHello.EncodeAck(), out _));
    }

    [Fact]
    public void RoundZeroIsSentBare()
    {
        var pkt = new InputPacket { Player = 1, Inputs = new PlayerInput[2] };
        var bytes = InputCodec.Encode(in pkt);
        Assert.Same(bytes, LobbyHello.WrapRound(0, bytes));
        Assert.True(LobbyHello.TryUnwrapRound(bytes, out var round, out var inner));
        Assert.Equal(0, round);
        Assert.Equal(bytes, inner);
    }

    [Fact]
    public void LaterRoundsArePrefixedAndUnwrapToTheSamePacket()
    {
        for (int player = 0; player < 2; player++)
        {
            var pkt = new InputPacket { Player = player, Inputs = new PlayerInput[3] };
            var bytes = InputCodec.Encode(in pkt);
            var wrapped = LobbyHello.WrapRound(3, bytes);
            Assert.False(LobbyHello.IsLobbyPacket(wrapped));
            Assert.False(InputCodec.TryDecode(wrapped, out _));
            Assert.True(LobbyHello.TryUnwrapRound(wrapped, out var round, out var inner));
            Assert.Equal(3, round);
            Assert.Equal(bytes, inner);
            Assert.True(InputCodec.TryDecode(inner, out var back));
            Assert.Equal(player, back.Player);
        }
    }

    [Fact]
    public void LobbyPacketsAndTruncatedPrefixesDoNotUnwrap()
    {
        Assert.False(LobbyHello.TryUnwrapRound(LobbyHello.EncodeAck(), out _, out _));
        Assert.False(LobbyHello.TryUnwrapRound(LobbyHello.EncodeRematch(1), out _, out _));
        Assert.False(LobbyHello.TryUnwrapRound(new byte[] { LobbyHello.RoundTag, 1 }, out _, out _));
        Assert.False(LobbyHello.TryUnwrapRound(System.Array.Empty<byte>(), out _, out _));
    }
}
