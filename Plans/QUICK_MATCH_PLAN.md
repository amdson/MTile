# Quick match, accounts, W/L + Elo (Firebase free plan, no server)

Agreed with the user 2026-12-16. Rules here are decisions, not suggestions. Sections 4-6 are the
contract between the three pieces (sim/netcode, Firebase JS, lobby page).

## 1. Decisions
- Quick match is always the `island` stage. First to 3 KOs; ring-outs are KOs. 5-minute limit, then a draw
  whatever the score. If both reach 3 on the same frame, play on until someone leads.
- Island damage carries over between KOs; a rematch rebuilds the stage.
- Google sign-in (Firebase Auth) is the account. No passwords. Guests get a silent anonymous id and can quick match,
  but a match counts only if BOTH players are signed in with Google and have chosen a username.
- The Google name, email and photo are never stored or shown. Only the chosen username is public.
- Username: 3-16 of [A-Za-z0-9_], not unique, shown as `name#TAG` (TAG = 4 chars derived from the uid by the VIEWER).
  Changeable once per 30 days. Basic word filter, client-side.
- Players can delete their account.
- Elo starts at 1000; K = 40 for a player's first 10 counted matches, then 24; draw = 0.5. Shown as `1000?` below 10 games.
- Quitting / disconnecting / desync is a no-op for W/L and Elo, but the `unfinished` count goes up for both.
- At most 5 counted matches per pair per 24 h. Rematches count. Invite-link and manual games never count.
- Bots: "Fight a bot while you wait" during search, and "Play a bot" as an alternative. Always labelled as bots; never counted.
- Pair whoever is waiting; no rating-based matching yet. Connecting shows opponents your IP: say so briefly by the button.
- Stay on the free Spark plan. No Cloud Functions, no TTL dependency, no composite indexes.
- Later, not now: leaderboard, App Check, TURN (Cloudflare Worker), penalties for repeat quitters.

## 2. Documents
- `queue/{uid}` = { build, createdAt, beat, expireAt, claimedBy: null|uid, room: null|code }. Holds no connection data.
- `rooms/{code}` = { offer, createdAt, expireAt, answer? } as today, plus optional `by`, `for` (uids). With `for` set, only those
  two may read it: offers contain IP addresses and quick-match codes are visible in the listable queue.
- `lobby/{uid}` = { name, stage, locked, build, createdAt, beat, expireAt, claimedBy: null|uid, room: null|code }. The browsable room
  list (`rooms.js`, GAMEPLAY_VISUAL_POLISH §7E). Listable, so it never holds an offer or a locked room's code. An open room is
  claimed like a ticket; the host then makes a private `rooms/` doc (by/for) and puts its code here. A locked room is never claimed.
- `users/{uid}` = { name, nameChangedAt, createdAt, wins, losses, draws, unfinished, elo, lastMatch }. Google accounts only.
- `matches/{id}` = { a, b, createdAt, joinedAt?, ra?, rb?, settled? }; a = host (P1), b = joiner (P2). Reports ra/rb are write-once
  { result: 'a'|'b'|'draw', kosA, kosB, endFrame, checksum }. settled = 'a'|'b'|'draw'|'unfinished'. id = `${a}_${code}_${round}`.
- `pairs/{lowUid_highUid}` = { windowStart, count }.

## 3. Integrity (Firestore rules enforce all of it)
- `b` must join the match doc from its own account, else it never counts (nobody can invent matches against you).
- A loss counts when the LOSER reports it, with or without the winner's report. A draw needs both, with equal endFrame and checksum.
  A winner-only or conflicting report is not a result.
- Reports are refused under 20 s after joinedAt (server time).
- Once confirmed, EITHER player settles: one transaction writes both users, the match and the pair counter. The rules recompute the
  Elo change from both current ratings (1 point of rounding slack) and check every counter moves by exactly the right amount.
- 10 minutes after joinedAt, an unsettled unconfirmed match may be settled `unfinished` by either player.

## 4. Contract: sim + netcode (Core)
```csharp
namespace MTile;
public readonly record struct MatchRules(int KosToWin, int FrameLimit)   // 0 = that limit is off
{ public static MatchRules None => default; public static MatchRules Duel => new(3, 5*60*60); public bool Active {get;} }
public enum MatchResult { Running, P1Win, P2Win, Draw }
// Simulation: MatchRules Rules (set once before the first Step), int KosScored(int player), MatchResult Result, int MatchEndFrame
// RollbackSession: int LastVerifiedFrame, bool TryGetChecksum(int frame, out ulong checksum)
public readonly record struct MatchView(bool Active, int KosP1, int KosP2, int SecondsLeft, MatchResult Result,
                                        int EndFrame, bool Final, bool Verified, ulong EndChecksum);
// Game1: public MatchRules MatchRulesOverride {get;set;}  (before Run, like StageOverride)
//        public MatchView Match {get;}
//        public void BeginMatch(NetSetup net, string stage, MatchRules rules, string bot)
//            - swap the running game onto a fresh sim IN PLACE. net null = offline; bot null/"" = no bot.
```
`Final` = the end frame is confirmed and can no longer roll back. `Verified` = the peer's checksum agreed at or after the end
frame and there was no desync. Offline, both are true as soon as the match ends.

## 5. Contract: browser JS (all DOM-free except the Google popup; plain scripts on `window`, loaded after net-config.js)
```
firebase.js     mtileFirebase.ensure() -> { db, auth, ...sdk fns }, lazily; mtileFirebase.ensureUser() -> uid (anonymous if signed out)
account.js      mtileAccount.init(dotnetRef)      then calls OnAccountChanged(AccountDto or null) on every change
                mtileAccount.signInGoogle() / signOut() / deleteAccount() / setName(name)      (reject with a friendly Error)
                mtileAccount.getProfile(uid) -> ProfileDto or null
matchmaking.js  mtileQueue.start(dotnetRef, build, skipUids)  posts a ticket and searches; calls OnQueueMatched(QueueMatchDto)
                or OnQueueError(message)
                mtileQueue.hostRoom(offerBlob) -> code        private room, code written to the opponent's ticket
                mtileQueue.waitForRoom(timeoutMs) -> code     joiner side
                mtileQueue.stop()                             deletes our ticket; safe to call any time, and start() may follow
                mtileQueue.closeRoom(code)                    deletes the room once connected
records.js      mtileRecords.openMatch(isHost, oppUid, code, round) -> OpenMatchDto
                mtileRecords.report(matchId, result, kosA, kosB, endFrame, checksumHex) -> SettleDto
                mtileRecords.settlePending()                  on lobby load: finishes old matches remembered in localStorage
AccountDto     { uid, google, name, tag, wins, losses, draws, unfinished, elo, games, canRenameAt }   name "" = not chosen yet
ProfileDto     { uid, name, tag, wins, losses, draws, unfinished, elo, games }
QueueMatchDto  { isHost, oppUid, opp: ProfileDto or null }      null = guest
OpenMatchDto   { matchId, ranked, reason }                       ranked false -> reason is a short user-facing sentence, matchId ""
SettleDto      { outcome: 'a'|'b'|'draw'|'pending', eloBefore, eloAfter, account: AccountDto }
```
`signaling.js` keeps its public functions (waitForAnswer / fetchOffer / postAnswer are reused by quick match).
Local testing: on localhost only, `?emu=1` points Auth + Firestore at the emulators and enables `mtileAccount.signInTest(key)`.

## 6. Contract: lobby page
- Quick match runs beside `_phase`, so a bot warm-up can be Playing while the search and connection go on.
- Match found: show "Opponent found" with a 3 s countdown, then `BeginMatch` if a game is already running, else the normal boot.
- Rematch reuses the open data channel: both press Rematch, round += 1, `BeginMatch`. Packets of rounds >= 1 are prefixed
  [0xFD, round] and any packet from another round is dropped, so a stale ack or checksum never reaches the new session.
- Match rules apply to every online match and every bot game on a `Duel` stage, except the warm-up bot (endless).
