# Play a duel at 8 Hz

Run from the repository root. The headless game waits for input, then advances
8 frames, 7 frames, 8 frames and so on. Each second of game time takes eight
decisions per external player and 60 simulation steps. Take as long as you
like to answer.

```sh
dotnet build MTile.Bench -c Release
dotnet MTile.Bench/bin/Release/net8.0/MTile.Bench.dll --duel --bot Pivot --seconds 5
```

You are P1. Enter `d` to move right, `dl d` to tap attack while moving right,
`g` to guard or `-` to release everything. Pivot polls every simulation frame.
Omit `--bot Pivot` for two external players. The game then prints both views
and reads a single line such as `d|a` with P1's plan first.

Defaults are `--seconds 60 --arena plain_close --seed 1`. Other arenas are
`hall_close`, `hall_far` and `island`. The seed controls the roster opponent.
On Island, Apex uses ApexIsland and Pivot has its own void protection.
External players are responsible for avoiding the drop.

## Two independent clients

Each client is a persistent local executable. Read one line of stdin, send
one plan on stdout and flush. Use stderr for diagnostics. The relay sends
each seat its own view before collecting either reply. Use `-` for a manual
seat. Supply your own client executables for model calls.

```sh
python3 scripts/duel.py ./player-one ./player-two --seconds 5 > /tmp/match.inputs
dotnet MTile.Bench/bin/Release/net8.0/MTile.Bench.dll --duel --seconds 5 < /tmp/match.inputs
```

The relay writes the paired plans to stdout and the result and character
counts to stderr. Replay with the same build, configs and options. Compare
the final `END` line, including the simulation checksum. The score lists P1
then P2. More KOs wins, including ring-outs. Equal KOs require a lead of at
least 0.5 HP dealt to win.

## One observation

```text
P1 8+7 K0/0 M5 2697,332 60,-1 Standing> heldd E5 254,0 0,0 Standing< T.
```

* `8+7` means frame 8 with 7 frames to plan. `K` gives your KOs/deaths.
* `M` gives your HP, world position, velocity and movement/facing/action.
  Units are pixels and pixels/second, right and down positive. `>` faces right.
  `held` shows the keys held last frame. Optional flags include `recN`
  (recovery frames), `cdN` (guard cooldown), `stun`, `grabbed`, `broken`,
  `counter`, `nodash` and `nojump` (double jump spent).
* `E` gives enemy HP, **offset from you**, estimated velocity and pose.
  Enemy observations lag six frames except HUD health. `E?` means no history.
  `shot5@63,-16` means a visible projectile may hit in five frames, with
  shield aim offset (63, −16). Only projectiles seen for six frames qualify.
* `T.` means level terrain. Otherwise 17 cells run from left to right, with
  you in the middle. Each tile is 11 px. `.` level, `^` raised, `v` lower,
  `#` wall, `!` hostile spikes, `~` no floor within four tiles below foot height.

## One reply

Use up to 96 characters per player. Space-separated segments each specify
the full set of keys held. Each lasts one frame unless given a duration
with `:N`. An untimed final segment fills the turn. Unused frames after a
timed ending release all keys.

| Plan | Effect |
|---|---|
| `d:3 dl d` | Walk right, tap LMB on frame four, keep walking |
| `gj@80,-20 -` | Dash toward the offset for one frame, then release |
| `g:4` | Guard for four frames, then release |
| `-:2 gl@30,0` | Wait two frames, then hold Shift and LMB toward the right |

`a d w s` move, `j` Space, `g` Shift, `l r` left/right mouse, `1–5` picker,
`f` bar swap, `p` planner, `-` no buttons. Aim defaults to the observed
enemy position or 60 px toward the other spawn on turn one. `@x,y` sets a
cursor offset from your position at the start of the turn. Aim stays fixed
in world space for that segment. Presses of the same button are spaced at
least five frames apart. Overlong or malformed plans produce `ERR` without
advancing time. The direct CLI accepts a replacement line. The relay stops
on an invalid response.

## Token budget

Send only the current view with a short fixed instruction. A five-second
trial takes 40 calls per seat. A minute takes 480. In a 60-second
`plain_close` run sending `dl d` against Pivot with seed 1, observations
averaged 115 ASCII characters (maximum 135). That is about 58,000 characters
for one player's states and replies including newlines. Token counts depend
on the model and also include any repeated instructions, history and reasoning.
The harness makes no API calls and stores no conversation.

Run `python3 scripts/test-duel.py` after the Release build to check the
protocol, input timing, delayed observations, ring-outs and replay.
