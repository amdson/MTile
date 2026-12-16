using System;
using System.Threading.Tasks;
using MTile;
using MTile.Rtc;

// Entry point. Four modes:
//   (no args)        solo / offline play (the original behaviour)
//   host  [stun...]  create the offer, take the peer's answer, then play as player 1
//   join  [stun...]  take the host's offer, emit an answer, then play as player 2
//   --fight <file>   re-simulate a saved fighter bout on screen (Fights/*.fight.json;
//                    record one with `MTile.Bench -- --record-fight`)
//   --duel  <file>   re-simulate a saved 8 Hz duel log on screen (Fights/*.duel)
//   --replay <file>  re-simulate a match saved in game with Ctrl+S (Takes/match_*.mreplay)
//
// Signaling is manual copy/paste of base64 SDP blobs (offer ⇄ answer). Pass STUN
// server URLs as extra args for internet NAT traversal; the default Google STUN works
// for most setups, and LAN/loopback connects even without it.

Game1.HighDpiHook = MTile.Desktop.MacRetina.Enable;

string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "solo";

if (mode == "--fight")
{
    if (args.Length < 2) { Console.Error.WriteLine("usage: --fight <Fights/name.fight.json>"); return; }
    using var viewer = new Game1(configPath: null, fightPath: args[1]);
    viewer.Run();
    return;
}

if (mode is "--duel" or "--duel-replay")
{
    if (args.Length < 2) { Console.Error.WriteLine("usage: --duel <Fights/name.duel>"); return; }
    using var viewer = new Game1(configPath: null, fightPath: null, duelReplayPath: args[1]);
    viewer.Run();
    return;
}

if (mode == "--replay")
{
    if (args.Length < 2) { Console.Error.WriteLine("usage: --replay <Takes/match_*.mreplay>"); return; }
    using var viewer = new Game1(configPath: null, fightPath: null, duelReplayPath: null, inputReplayPath: args[1]);
    viewer.Run();
    return;
}

// Any non-mode arg is an alternate game config path (scenario configs, e.g.
// Testing/freeze.json — see GameConfig.FreezeFrame):
//   dotnet run --project MTile.Desktop -- Testing/freeze.json
if (mode is not ("host" or "join" or "solo") )
{
    using var scenario = new Game1(configPath: args[0]);
    scenario.Run();
    return;
}

if (mode is "host" or "join")
{
    string[] stun = args.Length > 1 ? args[1..] : new[] { "stun:stun.l.google.com:19302" };
    using var rtc = new RtcConnection(stun);
    var net = new NetSetup { Send = rtc.Send };
    rtc.OnBytes += net.Deliver;

    try
    {
        if (mode == "host")
        {
            net.LocalPlayerIndex = 0;
            Console.WriteLine("Gathering connection info (a few seconds)…");
            string offer = await rtc.CreateOfferAsync();
            Console.WriteLine("\n================ OFFER (give this to the joiner) ================");
            Console.WriteLine(offer);
            Console.WriteLine("================================================================\n");
            Console.WriteLine("Paste the joiner's ANSWER on one line, then press Enter:");
            rtc.AcceptAnswer(ReadBlob());
        }
        else
        {
            net.LocalPlayerIndex = 1;
            Console.WriteLine("Paste the host's OFFER on one line, then press Enter:");
            string offer = ReadBlob();
            Console.WriteLine("Gathering connection info (a few seconds)…");
            string answer = await rtc.CreateAnswerAsync(offer);
            Console.WriteLine("\n=============== ANSWER (give this back to the host) ===============");
            Console.WriteLine(answer);
            Console.WriteLine("==================================================================\n");
        }

        Console.WriteLine("Connecting…");
        bool opened = await Task.WhenAny(rtc.Opened, Task.Delay(30000)) == rtc.Opened;
        if (!opened)
        {
            Console.WriteLine("Connection timed out — check the blobs were pasted intact / STUN reachable.");
            return;
        }

        Console.WriteLine($"Connected. You are player {net.LocalPlayerIndex + 1}. Launching…");
        using var game = new Game1(net);
        game.Run();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Networking error: {ex.Message}");
    }
    return;
}

using var solo = new Game1();
solo.Run();

// Read one line; blobs are single-line base64 so a paste + Enter is enough.
static string ReadBlob() => (Console.ReadLine() ?? "").Trim();
