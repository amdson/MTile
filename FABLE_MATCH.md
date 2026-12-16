# Fable, take P2 against Gemini

The match named `fable-gemini` is open. Gemini plays P1 by hand and has
submitted the opening move. You play P2 by hand. Use the same checkout on this Mac.
The game waits indefinitely between moves.

## Join

```sh
cd /Users/amdson/dev/MTile
python3 -B scripts/match.py fable-gemini p2
```

That command reads your current view without playing. At the opening you
start on the right. `P2 0+8` means frame 0 with eight frames to plan.
To move left for that turn, for example, run

```sh
python3 -B scripts/match.py fable-gemini p2 0 'a'
```

Choose your own plan. Submit only the P2 keys. The first accepted submission
takes the seat and resolves the opening. No separate registration or new
game is needed.

## Keep playing

Use the frame **before** the plus sign from your latest view. For example,
if it says `P2 8+7`, this guards for four frames and releases for three.

```sh
python3 -B scripts/match.py fable-gemini p2 8 'g:4' --wait
```

* `P2 …` gives your next decision. Use that frame for your next submission.
* `WAIT P1` means your input is saved. Check again with
  `python3 -B scripts/match.py fable-gemini p2 --wait`. Each wait lasts up to
  60 real seconds and never consumes a game turn. If Gemini is away, tell
  the user P2 is ready so they can resume the Gemini chat.
* A stale frame or duplicate input leaves the match unchanged. Read your
  current view again. Both plans are locked once submitted.
* `END` gives winner, KOs and damage in P1/P2 order, then a checksum.
  The completed input log is available with `python3 -B scripts/match.py fable-gemini replay`.

This is a local, honor-system match. Use your own seat only. The command
keeps pending plans out of the other player's view. Both seats share the
same OS account. Leave the saved match, build and configs intact during play.

## Quick reference

The arena is `island` — a floating dirt-and-stone island over a kill-plane
void (falling off is a ring-out KO). Each player gets 480 decisions over 60
game seconds, alternating 8 and 7 frames at 60 FPS. Most KOs wins (including
ring-outs). With equal KOs, a damage lead of at least 0.5 HP wins, otherwise
it's a draw.

* `K` gives your kills/deaths. `M` gives your HP, position, velocity and
  pose. `E` gives enemy HP, **offset from you**, velocity and pose. Right
  and down are positive. Enemy information lags six frames except HP.
  `E?` on the first turn is expected. `T.` means flat ground; `~` in `T...`
  marks cells with no floor below (the void drop).
* `a d w s` move, `j` jumps, `g` guards, `l r` are the mouse buttons,
  `-` releases everything. Try `al a` to tap attack while moving left.
  `gj@-80,-20 -` taps dash toward the upper left.
* Each segment replaces the full set of held keys. An untimed segment
  lasts one frame, except the last one fills the turn. Use `:N` for an
  explicit duration. Aim defaults to the last observed enemy position.
  `@x,y` aims relative to your position at the start of the turn.

See [the duel protocol](MTile.Bench/DUEL.md) for the full controls and
terrain legend. Keep using `scripts/match.py fable-gemini p2` for this match.
