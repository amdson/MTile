using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;

namespace MTile;

// A whole offline match as inputs: the stage name plus the exact PlayerInput pair the sim
// was stepped with on every frame since the stage loaded. The sim is deterministic, so
// feeding the same pairs into a fresh sim of the same stage reproduces the match frame
// for frame (`MTile.Desktop -- --replay <file>`).
//
// Game1 logs every step from LoadStage on, so Ctrl+S can save the match so far at any
// moment, with or without a Ctrl+R take. P2's inputs are stored as stepped (whatever the
// bot pressed), so the replay needs no bot and does not depend on bot determinism.
//
// A replay only holds for the build and configs it was recorded on: the frame count and
// sim checksum at save time are stored so the viewer can say whether it reproduced.
// `Tainted` marks a log whose sim was changed by something other than Step (creative-mode
// edits); it is saved anyway and the viewer warns.
public sealed class InputTake
{
    private const uint MagicV1 = 0x3152544D;   // "MTR1": no MouseGesturePosition (still loads)
    private const uint Magic   = 0x3252544D;   // "MTR2"

    public string Stage = "";
    public bool   HasSecond;
    public bool   SecondDriven;   // P2 was stepped with an input (a bot); else Step(p1) alone
    public bool   Tainted;
    public int    SavedFrame;
    public ulong  SavedChecksum;
    public readonly List<(PlayerInput P1, PlayerInput P2)> Steps = new();

    private int _cursor;
    public bool Finished => _cursor >= Steps.Count;

    public void Reset(string stage, bool hasSecond, bool secondDriven)
    {
        Stage = stage; HasSecond = hasSecond; SecondDriven = secondDriven; Tainted = false; Steps.Clear(); _cursor = 0;
    }

    public void Add(in PlayerInput p1, in PlayerInput p2) => Steps.Add((p1, p2));

    public void Rewind() => _cursor = 0;

    public bool Next(out PlayerInput p1, out PlayerInput p2)
    {
        if (_cursor >= Steps.Count) { p1 = default; p2 = default; return false; }
        (p1, p2) = Steps[_cursor++];
        return true;
    }

    public static string DefaultPath()
        => Path.Combine(AnimTake.DefaultDir(), $"match_{DateTime.Now:yyyyMMdd_HHmmss}.mreplay");

    public void Save(string path, int frame, ulong checksum)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Magic);
        w.Write(Stage);
        w.Write(HasSecond);
        w.Write(SecondDriven);
        w.Write(Tainted);
        w.Write(frame);
        w.Write(checksum);
        w.Write(Steps.Count);
        foreach (var (a, b) in Steps) { Write(w, a); Write(w, b); }
    }

    public static InputTake Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        uint magic = r.ReadUInt32();
        if (magic != Magic && magic != MagicV1) throw new InvalidDataException($"{path} is not an MTile match replay");
        var t = new InputTake
        {
            Stage = r.ReadString(), HasSecond = r.ReadBoolean(), SecondDriven = r.ReadBoolean(), Tainted = r.ReadBoolean(),
            SavedFrame = r.ReadInt32(), SavedChecksum = r.ReadUInt64(),
        };
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++) t.Steps.Add((Read(r, magic == Magic), Read(r, magic == Magic)));
        return t;
    }

    private static void Write(BinaryWriter w, in PlayerInput p)
    {
        int m = 0, i = 0;
        void Bit(bool b) { if (b) m |= 1 << i; i++; }
        Bit(p.Left); Bit(p.Right); Bit(p.Up); Bit(p.Down); Bit(p.LeftClick); Bit(p.RightClick);
        Bit(p.Space); Bit(p.Shift); Bit(p.F); Bit(p.R); Bit(p.P);
        Bit(p.Num1); Bit(p.Num2); Bit(p.Num3); Bit(p.Num4); Bit(p.Num5);
        w.Write((ushort)m);
        w.Write(p.MousePosition.X); w.Write(p.MousePosition.Y);
        w.Write(p.MouseWorldPosition.X); w.Write(p.MouseWorldPosition.Y);
        w.Write(p.MouseGesturePosition.X); w.Write(p.MouseGesturePosition.Y);
    }

    private static PlayerInput Read(BinaryReader r, bool hasGesture)
    {
        int m = r.ReadUInt16(), i = 0;
        bool Bit() => (m & (1 << i++)) != 0;
        var p = new PlayerInput
        {
            Left = Bit(), Right = Bit(), Up = Bit(), Down = Bit(), LeftClick = Bit(), RightClick = Bit(),
            Space = Bit(), Shift = Bit(), F = Bit(), R = Bit(), P = Bit(),
            Num1 = Bit(), Num2 = Bit(), Num3 = Bit(), Num4 = Bit(), Num5 = Bit(),
        };
        p.MousePosition      = new Point(r.ReadInt32(), r.ReadInt32());
        p.MouseWorldPosition = new Vector2(r.ReadSingle(), r.ReadSingle());
        if (hasGesture) p.MouseGesturePosition = new Vector2(r.ReadSingle(), r.ReadSingle());
        return p;
    }
}
