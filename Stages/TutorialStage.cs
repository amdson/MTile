using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// tutorial — the move-by-move tutorial level (Plans/TUTORIAL_PLAN.md §2). Single player,
// not in the lobby. Terrain is file-backed (Levels/tutorial.json + chunk files) so it can
// be hand-tuned in creative mode (Tab, Ctrl+S); everything else is placed here by tile:
// doors, crystals, plates, dummies, traps, blight zones, checkpoints and marker text.
// Reaching the exit at the top loads the surface duel (Stage.NextStage).
//
// One climb, three zones: dungeon (Hardened) rooms 1-5 along the bottom, left to right,
// then room 5's shaft up into the deep roots (Root): rooms 6-8 right to left, a ledge
// connector up to rooms 9-10 left to right, another connector up to the upper roots:
// rooms 11-12-13 left to right, a vestibule up to room 14 (right to left) and the exit
// vestibule. Side rooms are dead ends behind their own doors, each just after the room
// that unlocks it; each ends in a small alcove whose door its lesson opens.
//
// ── Coordinates ── Global tiles, y down. Each room has an origin constant; every prop of
// that room is written relative to it, so a room's props move with it. The level file
// does NOT move with it: shifting a room means re-cutting the terrain to match.
// A doorway is left EMPTY in the level file; its TutorialDoor fills it with Hardened and
// clears it when its channel fires.
//
// ── Gate sizing ── From configs/movement_config.json at TileSize 11, measured on a flat
// floor with a real Simulation (scripted input, 2026-11-23):
//   standing single jump, full hold      rise 3.15 tiles
//   double jump                          rise 6.96 tiles
//   wall a running single jump climbs    <= 4 tiles   (5+ fails)
//   wall a single + double jump climbs   <= 7 tiles   (8+ fails)
//   gap, running single jump             <= 4 tiles   (5 falls)
//   gap, running double jump             <= 6 tiles   (7 falls)
//   gap, running jump + air dash         <= 10 tiles  (11 falls)
//   tunnel the player walks through      >= 3 tiles tall; 2 tall only crouched
//   wall-jump shaft climbable            5 wide yes, 7 wide no
//   repeated wall jumps climb ONE wall of any height, so a single wall is never a gate.
// Pits therefore get an UNDERCUT far side (a shelf with the wall recessed beneath it) so
// a player in the pit cannot climb out onto the far rim, and a way back on the near side.
// All of this is a first draft for a hand pass.
public static partial class Stages
{
    private const string TutorialName = "tutorial";

    // Room origins (top-left tile of the room's main interior). See the level file.
    private static readonly Point TutR1  = new(-120, 106);  // walk, jump height
    private static readonly Point TutR2  = new(-86, 110);   // slash, dig
    private static readonly Point TutR3  = new(-52, 113);   // guard (low corridor; chamber at +28)
    private static readonly Point TutR4  = new(-6, 106);    // combo
    private static readonly Point TutR5  = new(26, 104);    // double jump, wall jump shaft
    private static readonly Point TutR6  = new(-12, 70);    // paint
    private static readonly Point TutR7  = new(-40, 60);    // ledge grab, crawl
    private static readonly Point TutR8  = new(-88, 60);    // place
    private static readonly Point TutR8S = new(-130, 58);   // place: the material span
    private static readonly Point TutS8  = new(-141, 84);   // side: eruption
    private static readonly Point TutR9  = new(-112, 34);   // parry, retaliate
    private static readonly Point TutR10 = new(-74, 30);    // air dash
    private static readonly Point TutS10 = new(-72, 8);     // side: dash slash
    private static readonly Point TutR11 = new(-12, -12);   // stab, charge
    private static readonly Point TutV11 = new(26, -32);    // vestibule after 11
    private static readonly Point TutS11A = new(42, -10);   // side: pulse
    private static readonly Point TutS11B = new(46, -24);   // side: burst
    private static readonly Point TutR12 = new(46, -31);    // barricade hall
    private static readonly Point TutR13 = new(82, -40);    // pogo
    private static readonly Point TutS13 = new(136, -38);   // side: air hammer, whip kick
    private static readonly Point TutR14 = new(76, -70);    // grab and throw
    private static readonly Point TutV14 = new(120, -92);   // exit vestibule
    private static readonly Point TutS14 = new(136, -80);   // side: peel and throw

    // Channels: one per door.
    private const int ChR2 = 1, ChR3 = 2, ChR4 = 3, ChR8 = 4, ChR9 = 5, ChR11 = 6, ChR12 = 7, ChR14 = 8;
    private const int ChS8In = 9,  ChS8  = 10;
    private const int ChS10In = 11, ChS10 = 12;
    private const int ChS11AIn = 13, ChS11A = 14;
    private const int ChS11BIn = 15, ChS11B = 16;
    private const int ChS13In = 17, ChS13 = 18;
    private const int ChS14In = 19, ChS14 = 20;

    private static void RegisterTutorial()
    {
        Register(new Stage {
            Name          = TutorialName,
            TerrainConfig = "tutorial.json",
            PlayerSpawn   = DuelSpawn(TutR1.X + 4, TutR1.Y + 14),
            Populate      = PopulateTutorial,
            Markers       = TutorialMarkers(),
            NextStage     = "tutorial_surface",
            Solo          = true,
            AmbientLight  = 0.6f,   // sealed underground: tune by eye
        });
    }

    // ── Placement helpers (all tile → world px) ──────────────────────────────────
    private static Vector2 TutCell(int gtx, int gty) => new((gtx + 0.5f) * Chunk.TileSize, (gty + 0.5f) * Chunk.TileSize);
    // A 32-px-tall rooted dummy standing on floor row `floor` at column `gtx`.
    private static Vector2 TutStanding(int gtx, int floor) => new((gtx + 0.5f) * Chunk.TileSize, floor * Chunk.TileSize - 17f);
    // A marker glyph at body height over floor row `floor`.
    private static Vector2 TutRune(int gtx, int floor) => new((gtx + 0.5f) * Chunk.TileSize, floor * Chunk.TileSize - 26f);
    private static TutorialMarker TutMark(int gtx, int floor, string text, TutorialGesture g = TutorialGesture.None)
        => new(TutRune(gtx, floor), text, g);

    private static void PopulateTutorial(Simulation g)
    {
        var blight = g.Chunks.Blight;
        void Blight(int x, int y, int w, int h) => blight.AddZone(new Rectangle(x, y, w, h));
        void Door(int x, int y, int w, int h, int ch) => g.SpawnEntity(TutorialDoor.Create(x, y, w, h, ch));
        void Checkpoint(int x, int y, int w = 4, int h = 4, Vector2? home = null)
            => g.SpawnEntity(TutorialCheckpoint.Create(x, y, w, h, home));
        var left = new Vector2(-1f, 0f);

        // ── 1  Walk, jump height: a cell, steps 1 / 2 / 3 high up to the corridor ──
        {
            var o = TutR1;                                   // floor o.Y + 14
            Checkpoint(o.X + 1, o.Y + 10, 5, 4);
        }

        // ── 2  Slash, dig: a soil plug filling the corridor, then a crystal ──
        {
            var o = TutR2;                                   // floor o.Y + 7; plug at +10..+13
            Checkpoint(o.X, o.Y + 3);
            g.SpawnEntity(TutorialCrystal.Create(o.X + 22, o.Y + 4, ChR2));
            Door(o.X + 30, o.Y + 3, 2, 4, ChR2);
        }

        // ── 3  Guard: darts down a 4-tall corridor into a chamber; crystal past the darts.
        //    The corridor is too low to jump the darts; roots eat any cover built.
        {
            var o = TutR3;                                   // floor o.Y + 4; chamber x +28..+40
            Checkpoint(o.X, o.Y);
            g.SpawnEntity(TutorialDartTrap.Create(TutCell(o.X + 35, o.Y + 2), left, period: 1.0f));
            g.SpawnEntity(TutorialCrystal.Create(o.X + 31, o.Y, ChR3));   // one row above the dart line
            Door(o.X + 40, o.Y - 3, 2, 4, ChR3);             // off the 3-high step, floor o.Y + 1
            Blight(o.X, o.Y - 9, 40, 13);
        }

        // ── 4  Three-hit combo ──
        {
            var o = TutR4;                                   // floor o.Y + 8
            Checkpoint(o.X, o.Y + 4);
            g.SpawnEntity(TutorialComboDummy.Create(TutStanding(o.X + 14, o.Y + 8), ChR4));
            // Free practice before the combo test: hit it as long as you like (it breaks
            // and regrows); it sources no signal.
            g.SpawnEntity(SpringDummy.OnTile(o.X + 8, o.Y + 8));
            Door(o.X + 28, o.Y + 4, 2, 4, ChR4);
        }

        // ── 5  Double jump onto a 6-high shelf (single <= 4, double <= 7), then a 5-wide
        //    wall-jump shaft 28 tiles up into the roots. No door.
        {
            var o = TutR5;                                   // floor o.Y + 10; shelf top o.Y + 4
            Checkpoint(o.X, o.Y + 6);
            Blight(o.X, o.Y - 24, 14, 34);
        }

        // ── 6  Paint: a 16-wide chasm (dash reach 10) with an undercut far rim. A fall lands
        //    in a pit whose floor tunnels back to room 5's shaft. No door, no blight.
        {
            var o = TutR6;                                   // floor o.Y + 10; shaft mouth x 34..38
            Checkpoint(o.X + 42, o.Y + 4, 12, 6, home: DuelSpawn(o.X + 54, o.Y + 10));
        }

        // ── 7  Ledge grab + pull: two 5-high root ledges (past a single jump's 4), then a
        //    2-tall crawl. No door.
        {
            var o = TutR7;                                   // floor o.Y + 20 / + 15 / + 10
            Checkpoint(o.X + 22, o.Y + 16);
            Blight(o.X - 16, o.Y, 44, 20);
        }

        // ── 8  Place: a block dropped through a 1-wide hole onto the plate below opens the
        //    door; past it, a 16-wide span (a nudge toward foam, see the marker).
        {
            var o = TutR8;                                   // floor o.Y + 10
            Checkpoint(o.X + 28, o.Y + 6);
            g.SpawnEntity(TutorialPlate.Create(o.X + 16, o.Y + 14, ChR8));
            Door(o.X - 4, o.Y + 6, 2, 4, ChR8);
            // Side door to the eruption room: a plate on the span's far landing.
            var s = TutR8S;                                  // landing floor s.Y + 12
            g.SpawnEntity(TutorialPlate.Create(s.X + 16, s.Y + 12, ChS8In, 3));
            Door(-134, 66, 2, 4, ChS8In);
        }

        // ── S8  Eruption: charge in the soil bed, throw the eruption into a 2-tall niche in
        //    the far block where the plate is. Roots eat paint over the gap between (only
        //    the gap), so the niche is out of paint reach; the bed and the niche stay live.
        {
            var o = TutS8;                                   // floor o.Y + 16; block x +25..+33
            g.SpawnEntity(TutorialPlate.Create(o.X + 27, o.Y + 6, ChS8, 4));
            Door(o.X + 25, o.Y + 12, 2, 4, ChS8);
            Blight(o.X + 13, o.Y, 11, 16);
        }

        // ── 9  Parry and retaliate: a dart trap behind a shielded dummy (darts pass through
        //    it, same faction). ──
        {
            var o = TutR9;                                   // floor o.Y + 10
            Checkpoint(o.X, o.Y + 6);
            g.SpawnEntity(TutorialShieldDummy.Create(TutStanding(o.X + 24, o.Y + 10), ChR9));
            g.SpawnEntity(TutorialDartTrap.Create(TutCell(o.X + 29, o.Y + 8), left));
            Door(o.X + 32, o.Y + 6, 2, 4, ChR9);
        }

        // ── 10  Air dash: an 8-wide gap (double jump 6, dash 10), then 7 | column | 7 where
        //    a short dash lands on the column or slides its wall (both give the dash back).
        //    No door. Plate on the last landing opens the dash-slash side door.
        {
            var o = TutR10;                                  // floor o.Y + 14
            Checkpoint(o.X, o.Y + 10);
            Blight(o.X, o.Y, 56, 26);
            g.SpawnEntity(TutorialPlate.Create(o.X + 45, o.Y + 14, ChS10In, 3));
            Door(-34, 16, 2, 4, ChS10In);                    // off the connector's ledge at row 20
        }

        // ── S10  Dash slash: two crystals over a 9-wide gap ──
        {
            var o = TutS10;                                  // floor o.Y + 12; gap x +13..+21
            g.SpawnEntity(TutorialCrystal.Create(o.X + 16, o.Y + 9, ChS10));
            g.SpawnEntity(TutorialCrystal.Create(o.X + 19, o.Y + 9, ChS10));
            Door(o.X - 2, o.Y + 8, 2, 4, ChS10);
            Blight(o.X, o.Y, 36, 20);
        }

        // ── 11  Stab and charge: a crystal at the end of a 1-tall slot that only a stab's
        //    body damage lights (0.9 vs a slash's <= 0.6), then one only a full charge does
        //    (stab 0.9 x 2 = 1.8; the overheld settle is 1.44).
        {
            var o = TutR11;                                  // floor o.Y + 12
            Checkpoint(o.X, o.Y + 8);
            g.SpawnEntity(TutorialCrystal.Create(o.X + 16, o.Y + 10, ChR11, minBodyDamage: 0.75f));
            g.SpawnEntity(TutorialCrystal.Create(o.X + 25, o.Y + 10, ChR11, minBodyDamage: 1.7f));
            Door(o.X + 32, o.Y + 8, 2, 4, ChR11);
        }

        // ── V11  Vestibule: pulse room straight ahead, burst room off the third ledge, the
        //    main path climbs on to the barricade hall.
        {
            var o = TutV11;                                  // floor o.Y + 32
            g.SpawnEntity(TutorialPlate.Create(o.X + 2, o.Y + 32, ChS11AIn, 3));
            Door(o.X + 14, o.Y + 28, 2, 4, ChS11AIn);
            g.SpawnEntity(TutorialPlate.Create(o.X + 9, o.Y + 18, ChS11BIn, 3));   // on the ledge at row -14
            Door(o.X + 16, o.Y + 14, 2, 4, ChS11BIn);
        }

        // ── S11a  Pulse: six pods in a ring round a post; all popped at once ──
        {
            var o = TutS11A;                                 // floor o.Y + 10; post x +12..+13
            var c = new Vector2((o.X + 13) * Chunk.TileSize, (o.Y + 10) * Chunk.TileSize - 20f);   // body centre on the post
            foreach (var d in new[] { new Vector2(42f, 0f), new Vector2(21f, 36f), new Vector2(-21f, 36f),
                                      new Vector2(-42f, 0f), new Vector2(-21f, -36f), new Vector2(21f, -36f) })
                g.SpawnEntity(TutorialRegrowPod.Create(c + d, ChS11A));
            Door(o.X + 28, o.Y + 6, 2, 4, ChS11A);
        }

        // ── S11b  Burst: a three-pod curtain ~52 px out, over a dip; all popped at once ──
        {
            var o = TutS11B;                                 // floor o.Y + 10
            var c = new Vector2((o.X + 9.5f) * Chunk.TileSize + 52f, (o.Y + 10) * Chunk.TileSize - 20f);
            foreach (float dy in new[] { -28f, 0f, 28f })
                g.SpawnEntity(TutorialRegrowPod.Create(c + new Vector2(0f, dy), ChS11B));
            Door(o.X + 24, o.Y + 6, 2, 4, ChS11B);
        }

        // ── 12  Barricade: a 3-tall, 34-long hall (so a 3-block wall covers the whole fan),
        //    grapeshot launcher at the far end, crystal behind it. No blight.
        {
            var o = TutR12;                                  // floor o.Y + 3
            Checkpoint(o.X - 6, o.Y - 1);
            g.SpawnEntity(TutorialGrapeshot.Create(TutCell(o.X + 31, o.Y + 1), left, range: 340f));
            g.SpawnEntity(TutorialCrystal.Create(o.X + 33, o.Y + 1, ChR12));
            Door(o.X + 34, o.Y, 2, 3, ChR12);
        }

        // ── 13  Pogo: an 18-wide thorn pit (dash 10), 10 deep with an undercut far rim,
        //    crossed on four bounce pods at rim height. No door. A plate on the far rim opens
        //    the hammer/kick side door.
        {
            var o = TutR13;                                  // floor o.Y + 12; pit x +6..+23
            Checkpoint(o.X, o.Y + 8);
            foreach (int dx in new[] { 9, 13, 16, 20 })
                g.SpawnEntity(TutorialBouncePod.Create(TutCell(o.X + dx, o.Y + 12)));
            for (int x = o.X + 6; x < o.X + 30; x++)
                g.Chunks.TryRequestSpike(x, o.Y + 21, Teams.Enemies);
            Blight(o.X, o.Y, 38, 22);
            g.SpawnEntity(TutorialPlate.Create(o.X + 26, o.Y + 12, ChS13In, 3));
            Door(134, -32, 2, 4, ChS13In);
        }

        // ── S13  Air hammer: a crystal in a 1-wide floor recess. Whip kick: a crystal in a
        //    niche behind you as you rise up the shaft. Both need a launching hit.
        {
            var o = TutS13;                                  // floor o.Y + 10; shaft x +16..+19
            g.SpawnEntity(TutorialCrystal.Create(o.X + 7, o.Y + 11, ChS13, requireLaunch: true));
            g.SpawnEntity(TutorialCrystal.Create(o.X + 15, o.Y + 2, ChS13, requireLaunch: true));
            Door(o.X + 20, o.Y + 6, 2, 4, ChS13);
            Blight(o.X, o.Y - 6, 20, 18);
        }

        // ── 14  Grab and throw: the throw dummy on the near side, a 12-wide pit (8 deep,
        //    undercut far side), the plate on the far ledge. The door is on the NEAR side,
        //    up a 3-high step.
        {
            var o = TutR14;                                  // floor o.Y + 14; pit x +12..+23
            Checkpoint(o.X + 38, o.Y + 10);
            g.SpawnEntity(TutorialThrowDummy.Create(new Vector2((o.X + 30.5f) * Chunk.TileSize, (o.Y + 14) * Chunk.TileSize - 13f)));
            g.SpawnEntity(TutorialPlate.Create(o.X + 2, o.Y + 14, ChR14, 8));
            Door(o.X + 38, o.Y + 4, 2, 4, ChR14);
            Blight(o.X, o.Y, 38, 22);
        }

        // ── V14  Exit vestibule: the peel room straight ahead, the exit at the top ──
        {
            var o = TutV14;                                  // floor o.Y + 30
            Checkpoint(o.X, o.Y + 26);
            g.SpawnEntity(TutorialPlate.Create(o.X + 2, o.Y + 30, ChS14In, 3));
            Door(o.X + 14, o.Y + 26, 2, 4, ChS14In);
            g.SpawnEntity(TutorialExit.Create(o.X, o.Y, 14, 3));
        }

        // ── S14  Peel and throw: a soil bed; the crystal sits in a chamber behind a 2-tall
        //    slit 9 tiles up the far wall, past any weapon's reach. No blight (soil lesson).
        {
            var o = TutS14;                                  // floor o.Y + 18; bed x +4..+13
            g.SpawnEntity(TutorialCrystal.Create(o.X + 34, o.Y + 8, ChS14));
            Door(o.X + 28, o.Y + 14, 2, 4, ChS14);
        }
    }

    // ── Marker text: one at each room's entrance naming the verb and its input, a second
    //    at the prop where the gate has a rule you cannot see.
    private static IReadOnlyList<TutorialMarker> TutorialMarkers()
    {
        const string RootsEat = "Roots eat anything you build here.";
        var r1 = TutR1; var r2 = TutR2; var r3 = TutR3; var r4 = TutR4; var r5 = TutR5;
        var r6 = TutR6; var r7 = TutR7; var r8 = TutR8; var r8s = TutR8S; var s8 = TutS8;
        var r9 = TutR9; var r10 = TutR10; var s10 = TutS10; var r11 = TutR11; var v11 = TutV11;
        var s11a = TutS11A; var s11b = TutS11B; var r12 = TutR12; var r13 = TutR13; var s13 = TutS13;
        var r14 = TutR14; var v14 = TutV14; var s14 = TutS14;
        const string Done = "That is the whole room. Head back the way you came.";

        return new List<TutorialMarker>
        {
            // 1
            TutMark(r1.X + 7, r1.Y + 14, "Move with {left} {right}.\nJump with {space}. Hold it to jump higher."),
            // 2
            TutMark(r2.X + 3, r2.Y + 7, "Click {lmb} to slash.\nSlashes cut through soil."),
            TutMark(r2.X + 19, r2.Y + 7, "Strike a crystal to open its door."),
            // 3
            TutMark(r3.X + 3, r3.Y + 4, "Hold {shift} to guard.\nIt blocks darts from the side you face."),
            TutMark(r3.X + 9, r3.Y + 4, RootsEat),
            // 4
            TutMark(r4.X + 4, r4.Y + 8, "Click {lmb} three times in a row\nfor the full combo."),
            TutMark(r4.X + 10, r4.Y + 8, "The dummy heals unless\nall three hits chain."),
            // 5
            TutMark(r5.X + 3, r5.Y + 10, "Press {space} again in the air\nto double jump."),
            TutMark(r5.X + 10, r5.Y + 4, "Jump at a wall, then press {space} to kick off it.\nKick from wall to wall to climb."),
            // 6
            TutMark(r6.X + 52, r6.Y + 10, "Hold {rmb_hold} and drag to paint blocks.\nPaint a bridge across the gap.", TutorialGesture.HoldDragRelease),
            // 7
            TutMark(r7.X + 20, r7.Y + 20, "Jump at a ledge and press {up} to catch it.\nPress {up} again to pull yourself up."),
            TutMark(r7.X + 16, r7.Y + 20, RootsEat),
            TutMark(r7.X + 3, r7.Y + 10, "Hold {down} to crouch\nand crawl through."),
            // 8
            TutMark(r8.X + 26, r8.Y + 10, "Hold {shift} and click {rmb} to place a block."),
            TutMark(r8.X + 19, r8.Y + 10, "Put a block on the plate\nbelow the hole."),
            TutMark(r8s.X + 37, r8s.Y + 12,"Stone {1} costs the most meter, foam {4} the least.\nBridge this gap in foam."),
            // S8
            TutMark(s8.X + 3, s8.Y + 16, "Hold {rmb_hold} inside soil to charge, drag out,\nand release fast to throw an eruption.", TutorialGesture.HoldDragRelease),
            TutMark(s8.X + 10, s8.Y + 16, "Roots eat paint over the gap.\nThrow the eruption into the niche."),
            TutMark(s8.X + 29, s8.Y + 16, Done),
            // 9
            TutMark(r9.X + 3, r9.Y + 10, "Guard {shift} just as a dart lands to parry,\nthen click {lmb} to strike back."),
            TutMark(r9.X + 20, r9.Y + 10, "The shield breaks only\nto that counter."),
            // 10
            TutMark(r10.X + 3, r10.Y + 14, "In the air, press {shift} + {space}\nto dash toward {mouse}."),
            TutMark(r10.X + 7, r10.Y + 14, RootsEat),
            TutMark(r10.X + 21, r10.Y + 14, "Landing or touching a wall\ngives the dash back."),
            // S10
            TutMark(s10.X + 33, s10.Y + 12, "Click {lmb} during a dash\nto dash slash."),
            TutMark(s10.X - 4, s10.Y + 12, Done),
            // 11
            TutMark(r11.X + 3, r11.Y + 12, "Hold {lmb_hold} and swipe toward a target to stab.\nA slash only bounces off these crystals.", TutorialGesture.SwipeForward),
            TutMark(r11.X + 22, r11.Y + 12, "This one needs a full charge:\nhold {lmb_hold} until it flashes, then swipe.", TutorialGesture.SwipeForward),
            // S11a
            TutMark(s11a.X + 3, s11a.Y + 10, "Hold {lmb_hold} and draw a circle\nto pulse.", TutorialGesture.Circle),
            TutMark(s11a.X + 7, s11a.Y + 10, "The pods regrow. Stand on the post\nand pop them all at once."),
            TutMark(s11a.X + 32, s11a.Y + 10, Done),
            // S11b
            TutMark(s11b.X + 2, s11b.Y + 10, "Hold {lmb_hold}, then click {rmb}\nto burst."),
            TutMark(s11b.X + 7, s11b.Y + 10, "Pop the whole curtain\nwith one burst."),
            TutMark(s11b.X + 28, s11b.Y + 10, Done),
            // 12
            TutMark(r12.X - 4, r12.Y + 3, "Pellets go through a guard.\nBuild a wall: {shift} + {rmb} places blocks."),
            TutMark(r12.X + 3, r12.Y + 3, "Take cover while it winds up,\nthen move up between volleys."),
            // 13
            TutMark(r13.X + 2, r13.Y + 12, "In the air, click {lmb} below you to strike down.\nHitting a pod bounces you up."),
            TutMark(r13.X + 5, r13.Y + 12, RootsEat),
            // S13
            TutMark(s13.X + 3, s13.Y + 10, "In the air, hold {lmb_hold} and swipe down\nto slam the crystal below.", TutorialGesture.SwipeDown),
            TutMark(s13.X + 17, s13.Y + 10, "Jump up the shaft, then hold {lmb_hold}\nand swipe behind you to kick.", TutorialGesture.SwipeBack),
            TutMark(s13.X + 24, s13.Y + 10, Done),
            // 14
            TutMark(r14.X + 32, r14.Y + 14,"Hold {shift} and {lmb_hold} on the dummy,\ndrag, then {lmb_release} to throw it.", TutorialGesture.GrabDragRelease),
            TutMark(r14.X + 27, r14.Y + 14, "Land it on the plate\nacross the gap."),
            // V14
            TutMark(v14.X + 4, v14.Y + 30, "The way out is at the top."),
            // S14
            TutMark(s14.X + 2, s14.Y + 18, "{shift} + {lmb_hold} on soil to peel a clod,\ndrag, and {lmb_release} to throw it.", TutorialGesture.GrabDragRelease),
            TutMark(s14.X + 20, s14.Y + 18, "Throw a clod through the slit\nto reach the crystal."),
            TutMark(s14.X + 32, s14.Y + 18, Done),
        };
    }
}
