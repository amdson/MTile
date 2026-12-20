# Firebase setup for the online lobby

The game works without any of this (solo + manual blob exchange). Firebase adds room codes
(Host/Join), quick match, Google accounts, W/L records and Elo — all on the free **Spark**
plan: no Cloud Functions, no billing, no composite indexes. The security rules in
[firestore.rules](firestore.rules) are the whole server; design in
[Plans/QUICK_MATCH_PLAN.md](../Plans/QUICK_MATCH_PLAN.md).

## One-time project setup (~5 minutes)

1. **Create the project** — [console.firebase.google.com](https://console.firebase.google.com)
   → Add project (any name, Analytics off is fine).
2. **Register a web app** — Project overview → the `</>` (Web) icon → register (no
   hosting checkbox needed). Copy the `firebaseConfig = { ... }` object it shows.
3. **Paste the config** into [wwwroot/firebase-config.js](wwwroot/firebase-config.js).
   Commit it — it is a public identifier, not a secret; the security rules are the access control.
4. **Create the Firestore database** — Build → Firestore Database → Create database →
   **production mode** (any location).

## Every time firestore.rules changes

5. **Test first** — run the emulator tests in [firebase-tests/](firebase-tests/README.md).
   Rules bugs are silent: a wrong rule either lets cheaters write anything or quietly breaks
   ranked play for everyone.
6. **Publish the rules** — Firestore → Rules tab → replace the contents with
   [firestore.rules](firestore.rules) → **Publish**
   (or, from `MTile.Web/`, `firebase deploy --only firestore:rules` — [firebase.json](firebase.json) points at
   the rules file and [.firebaserc](.firebaserc) pins the project).

The rules stay compatible with already-deployed pages: an older client's unauthenticated
invite rooms (`offer` / `createdAt` / `expireAt`, answered by code) keep working.

## Accounts and quick match (needed once, before shipping the quick-match lobby)

7. **Enable the sign-in providers** — Build → Authentication → Get started →
   Sign-in method:
   - **Anonymous** → Enable. (Guests get a silent id so they can quick match; their games never count.)
   - **Google** → Enable, pick a support email → Save.
8. **Authorize the site's domain** — Authentication → Settings → **Authorized domains** →
   Add domain → your GitHub Pages host (e.g. `<user>.github.io`, no path, no `https://`).
   `localhost` is there by default. Without this the Google popup fails with
   "This site is not authorized for sign-in yet".

Until 7 and 8 are done, the page still loads: solo, Manual mode and room codes work, and the
quick-match / sign-in buttons show a friendly "not switched on yet" message instead.

## Cleanup (no TTL)

Firestore **TTL policies need a billing account** (Blaze plan) even though deletions within the
free quota cost nothing — they are not available on Spark. Nothing here depends on TTL:

- rooms carry `expireAt` (≤ 1 day ahead); the client refuses expired rooms, and the rules let
  anyone delete a room once it is answered or expired, and the host delete its own;
- quick-match tickets are deleted by their owner on stop / page hide, and any signed-in client
  may delete a ticket whose heartbeat is over 2 minutes old (searchers sweep a few each time);
- room-list listings (`lobby/`) work the same way: the host deletes its own on close / page hide,
  and anyone signed in may delete one whose heartbeat is over 2 minutes old (browsers sweep a few).

If the project is ever moved to Blaze, a TTL policy on `expireAt` for `rooms`, `queue` and `lobby`
(Firestore → TTL) is a harmless extra.

## Verify

Reload the game page — the menu shows **Host** and **Join** next to Solo. Host shows a
5-char code + "Copy invite link" (`?room=CODE` deep link that pre-fills the join screen).
With step 7-8 done, "Sign in with Google" opens the Google popup.

## Local testing against the emulators

On `localhost` only, add `?emu=1` to the page URL: Auth and Firestore then point at the local
emulators (project `demo-mtile`, never the live project), and `mtileAccount.signInTest(key)`
signs in as a fake Google user from the browser console. How to start the emulators:
[firebase-tests/README.md](firebase-tests/README.md).
