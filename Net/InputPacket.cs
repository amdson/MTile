namespace MTile.Net;

// One datachannel message: a sender's recent inputs. Carries a small redundancy
// WINDOW of consecutive inputs ending at the newest scheduled frame (not just the
// newest), so over an unreliable channel a single dropped packet is covered by the
// next one (GGPO_PLAN §F). Inputs[i] is the input for frame FirstFrame + i.
//
// Stage 2 keeps this a plain struct passed in-process; Stage 4 adds the byte
// Encode/Decode (the packed form from §E) for the real WebRTC channel.
public struct InputPacket
{
    public int           Player;      // sender's player index (0 or 1) — informational
    public int           FirstFrame;  // absolute frame of Inputs[0]
    public PlayerInput[] Inputs;      // consecutive inputs, oldest → newest

    // Desync guard (GGPO_PLAN §F): the sender's Simulation.Checksum() for a frame it has
    // FULLY confirmed (every input for that frame is real, not predicted). The receiver
    // compares it against its own checksum for that frame once it too has confirmed it —
    // a mismatch with identical confirmed inputs means the two sims diverged. ChecksumFrame
    // = -1 when the sender has nothing confirmed yet.
    public int           ChecksumFrame;
    public ulong         Checksum;

    // Cumulative ack: the highest frame F for which the sender has the RECEIVER's inputs
    // for every frame 0..F (its own _confirmedThrough). The receiver uses it to decide how
    // far back to re-send: a fixed redundancy window loses a frame for good once the run
    // of drops exceeds it, whereas "everything since your ack" keeps re-sending until the
    // peer says it landed. -1 means nothing confirmed yet.
    public int           AckThrough;

    public int LastFrame => FirstFrame + Inputs.Length - 1;
}

public static class InputCompare
{
    // Field-wise equality. PlayerInput is a plain struct of bools + a Point + a world
    // Vector2; two inputs are "the same" when every field matches. Used by the
    // rollback loop to tell a correct prediction from a misprediction. MouseWorldPosition
    // compares by exact value — a peer sends the same bits it sampled, so an arriving
    // real input equals the imputed one only when they truly coincide.
    public static bool Equal(in PlayerInput a, in PlayerInput b) =>
        a.Left       == b.Left       &&
        a.Right      == b.Right      &&
        a.Up         == b.Up         &&
        a.Down       == b.Down       &&
        a.LeftClick  == b.LeftClick  &&
        a.RightClick == b.RightClick &&
        a.Space      == b.Space      &&
        a.Shift      == b.Shift      &&
        a.F          == b.F          &&
        a.P          == b.P          &&
        a.Num1       == b.Num1       &&
        a.Num2       == b.Num2       &&
        a.Num3       == b.Num3       &&
        a.Num4       == b.Num4       &&
        a.Num5       == b.Num5       &&
        a.R          == b.R          &&
        VecEqual(a.MouseWorldPosition, b.MouseWorldPosition) &&
        VecEqual(a.MouseGesturePosition, b.MouseGesturePosition);

    // Reflexive float/Vector2 equality so a NaN coordinate equals itself rather than
    // triggering endless misprediction rollbacks on redundant re-sends.
    private static bool FloatEqual(float a, float b) => a == b || (float.IsNaN(a) && float.IsNaN(b));
    private static bool VecEqual(in Microsoft.Xna.Framework.Vector2 a, in Microsoft.Xna.Framework.Vector2 b)
        => FloatEqual(a.X, b.X) && FloatEqual(a.Y, b.Y);
}
