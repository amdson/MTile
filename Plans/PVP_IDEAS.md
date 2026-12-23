# PvP ideas

## Built 2026-12-21, needs playtesting

- Quick stab: base damage 0.9 → 1.3. Wall damage is the same.
- Stab impact: 12-frame freeze on hit (15 on a perfect charge), and the same push at every range.
- Perfect-charge stab: 3.4 of 4 HP on an unguarded hit; kills with the dive bonus.
- 4 max HP.
- Absorb heal (2026-12-22, replaced the all-or-nothing timer; no regen at all now): hurt, hold Down and stay still. A ring spreads through the ground block by block, lit blocks are the ones that will go, and after 2 s they all rip in at once for 1.5 HP. Broken off early (hit, moved, any button but shield) it pays nothing and the blocks stay. The shield can be up the whole time: a perfect parry keeps the heal going, a held block's chip starts it over. 15 dirt or 6 stone to a gulp; sand/foam and your own fresh blocks are quicker but take more. Too few blocks in reach: it still runs its course and pays in proportion (flat sand and snow come up a little short: about 1.3 and 1.4 HP). One per Down press. Watch: does it fire when you only meant to duck, is 2 s right, does Master (Paragon, the only bot that heals or goes after a healer on purpose) use it in a way that is fun to fight.
- While holding someone in a grab: no walking, jumping, dashing or turning, and they stay in front of you.
- Weak backward throws. Forward, straight up and straight down stay full power.
- A held shield survives the whole S1-S2-S3 string (chip only) and nobody is pushed out of reach on S3, so the defender gets a slash or grab. It also stops thrown clods of any size.

- High wind (`World/HighWind.cs`): from 25 rows over the ground, on the open duel stages (not `duel_hall`, which has a roof). Pushes toward the middle at once, hurts after 1 s, builds to full over 5 s, eats blocks on the windward side. Cover works until it's eaten.
- The island stage has no satellite islands any more.

## Not built

- Slower stacking directly under your own feet (goes with the wind; a tower still climbs 10 rows a second below the line).

- Consistent in-game signal for attacks that beat guard. Tried a red star over the attacker's head, looked ridiculous.
