using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Tests.Sweep;

// Awkward hand-built terrain pieces and composite input scripts for the movement sweep.
// Pieces are authored with the player facing RIGHT toward the feature. TileSize is 11 px;
// a standing body is ~3 tiles tall (StandingHeight ~33 px), so a 2-tile gap overhead is a
// crouch corridor and a 3-tile-high wall is a head-height ledge.
internal static class SweepMovePieces
{
    public static readonly Dictionary<string, string> All = new()
    {
        ["flat"] = @"
            .....P..............
            XXXXXXXXXXXXXXXXXXXX",
        ["step1"] = @"
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["step2"] = @"
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["step3"] = @"
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["step4"] = @"
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["step5"] = @"
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["stairs_up"] = @"
            ...............XXXXX
            .............XXXXXXX
            ...........XXXXXXXXX
            .........XXXXXXXXXXX
            ...P...XXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["stairs_1x1"] = @"
            ..............XXXXXX
            .............XXXXXXX
            ............XXXXXXXX
            ...........XXXXXXXXX
            ...P......XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["stairs_down"] = @"
            ...P................
            XXXXX...............
            XXXXXXX.............
            XXXXXXXXX...........
            XXXXXXXXXXX.........
            XXXXXXXXXXXXX.......
            XXXXXXXXXXXXXXXXXXXX",
        ["drop2"] = @"
            ......P.............
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXXXXXXXXXXXX",
        ["drop4"] = @"
            ......P.............
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXXXXXXXXXXXX",
        ["pit1"] = @"
            ....P.....X.........
            XXXXXXXXXX.XXXXXXXXX
            XXXXXXXXXX.XXXXXXXXX
            XXXXXXXXXX.XXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["pit1b"] = @"
            ....P...............
            XXXXXXXXXX.XXXXXXXXX
            XXXXXXXXXX.XXXXXXXXX
            XXXXXXXXXX.XXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["pit2"] = @"
            ....P...............
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["pit3"] = @"
            ....P...............
            XXXXXXXXXX...XXXXXXX
            XXXXXXXXXX...XXXXXXX
            XXXXXXXXXX...XXXXXXX
            XXXXXXXXXX...XXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["tunnel2"] = @"
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P...............
            ....................
            XXXXXXXXXXXXXXXXXXXX",
        ["tunnel3"] = @"
            ..........XXXXXXXXXX
            ....P...............
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX",
        ["tunnel1"] = @"
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P...............
            XXXXXXXXXXXXXXXXXXXX",
        ["overhang"] = @"
            ........XXXXXXXX....
            ....................
            ....................
            ....P...............
            XXXXXXXXXXXXXXXXXXXX",
        ["ledge_lowceil"] = @"
            XXXXXXXXXXXXXXXXXXXX
            ....................
            ....................
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["ledge_ceil2"] = @"
            XXXXXXXXXXXXXXXXXXXX
            ....................
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["pillar1"] = @"
            ..........X.........
            ..........X.........
            ..........X.........
            ....P.....X.........
            XXXXXXXXXXXXXXXXXXXX",
        ["pillar1_tall"] = @"
            ..........X.........
            ..........X.........
            ..........X.........
            ..........X.........
            ..........X.........
            ....P.....X.........
            XXXXXXXXXXXXXXXXXXXX",
        ["wall_hole"] = @"
            ..........X.........
            ..........X.........
            ..........X.........
            ..........X.........
            ....................
            ..........X.........
            ....P.....X.........
            XXXXXXXXXXXXXXXXXXXX",
        ["ledge_stack"] = @"
            ..............XXXXXX
            ..............XXXXXX
            ..............XXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ..........XXXXXXXXXX
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["thin_floor"] = @"
            ....................
            ....................
            ........XXXXXXX.....
            ....................
            ....................
            ....P...............
            XXXXXXXXXXXXXXXXXXXX",
        ["thin_floor_on"] = @"
            ...........P........
            ........XXXXXXX.....
            ....................
            ....................
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX",
        ["shaft2"] = @"
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXX..XXXXXXXX
            XXXXXXXXXX..XXXXXXXX
            ..........P.........
            XXXXXXXXXXXXXXXXXXXX",
        ["corner_in"] = @"
            ............XXXXXXXX
            ............XXXXXXXX
            ............XXXXXXXX
            ............XXXXXXXX
            ............XXXXXXXX
            ....P.......XXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["corner_out"] = @"
            ......P.............
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXX..........
            XXXXXXXXXXXXXXXXXXXX",
        ["bumps"] = @"
            .....P..............
            ..........X...X..X..
            XXXXXXXXXXXXXXXXXXXX",
        ["step1_lowceil"] = @"
            XXXXXXXXXXXXXXXXXXXX
            ....................
            ....................
            ....P.....XXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["water"] = @"
            ....P...............
            XXXXXXXX~~~~~~XXXXXX
            XXXXXXXX~~~~~~XXXXXX
            XXXXXXXX~~~~~~XXXXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["trunk"] = @"
            ..........T.........
            ..........T.........
            ..........T.........
            ..........T.........
            ..........T.........
            ..........T.........
            ....P.....T.........
            XXXXXXXXXXXXXXXXXXXX",
    };
}

internal static class SweepMoveScripts
{
    private static PlayerInput N => new();
    private static PlayerInput R => new() { Right = true };

    public static readonly Dictionary<string, SweepMoveRig.Script> All = new()
    {
        ["idle"] = (f, _) => N,
        ["right"] = (f, _) => R,
        ["right_up"] = (f, _) => new() { Right = true, Up = true },
        ["up"] = (f, _) => new() { Up = true },
        ["down"] = (f, _) => new() { Down = true },
        ["down_right"] = (f, _) => new() { Down = true, Right = true },
        ["right_jumphold"] = (f, _) => new() { Right = true, Space = f >= 10 },
        ["right_jumptap"] = (f, _) => new() { Right = true, Space = f is >= 14 and < 17 },
        ["right_jumpspam"] = (f, _) => new() { Right = true, Space = (f / 4) % 2 == 0 },
        ["right_upjump"] = (f, _) => new() { Right = true, Up = true, Space = f % 30 < 4 },
        ["right_then_left"] = (f, _) => f < 30 ? R : new() { Left = true },
        ["right_tap"] = (f, _) => new() { Right = f % 10 < 3 },
        ["right_dash"] = (f, _) => new() { Right = true, Space = f is >= 10 and < 14 || f is >= 22 and < 25, Shift = f is >= 22 and < 25 },
        ["right_double"] = (f, _) => new() { Right = true, Space = f is >= 6 and < 10 || f is >= 24 and < 28 },
        ["right_down_jump"] = (f, _) => new() { Right = true, Down = f < 40, Space = f is >= 20 and < 24 },
        ["right_click"] = (f, _) => new() { Right = true, LeftClick = f % 20 < 3, MouseWorldPosition = new Vector2(30, 0) },
        ["right_upjump_click"] = (f, _) => new() { Right = true, Up = true, Space = f % 30 < 4, LeftClick = f % 13 < 2, MouseWorldPosition = new Vector2(30, -10) },
        ["mash"] = (f, _) => new() { Right = (f / 7) % 3 != 2, Left = (f / 7) % 3 == 2, Up = (f / 11) % 2 == 0, Down = (f / 17) % 4 == 3, Space = (f / 5) % 3 == 0 },
    };
}
