# Firebase emulator tests

Tests for [../firestore.rules](../firestore.rules) and the browser lobby scripts
(`../wwwroot/firebase.js`, `signaling.js`, `account.js`, `matchmaking.js`, `records.js`, `rooms.js`).
They run **only against the local emulators** under the fake project id `demo-mtile`; nothing
here talks to the live Firebase project.

- `rules.test.mjs` — rules unit tests: happy paths plus attacks (self-awarded win/Elo,
  winner-only or conflicting reports, settling one side, double settle, early report, third-party
  settle, guest profiles, oversized fields, private-room reads, ticket stealing / re-claiming,
  mutual claims, the 6th match in a day, early rename, early `unfinished`) and the old
  unauthenticated invite-room client; and the room list (`lobby/`): listing shapes and sizes,
  claims on your own / locked / stale / claimed / other-build listings, the room pointer, reopening. Server-time windows are reached by seeding past
  timestamps, not by waiting.
- `flow.test.mjs` — two (or more) simulated browsers, each a worker thread
  (`client-worker.mjs`) running the REAL wwwroot scripts with the Firebase 11.0.1 SDK (the
  version the page loads from the CDN): queue → private room → signaling → ranked match →
  reports → settlement, plus guests, stop() races, skipUids, pair cap, deleted opponents; and the
  room list: open room end to end, locked room, claim then reopen, two players claiming at once.
  Takes ~2.5 min (it waits out the 20 s report window twice and a 20 s join timeout once).

## Requirements

Node 20+, Java 11+ (the Firestore emulator is a jar; firebase-tools 16 will want Java 25),
and `npm install` in this folder (installs firebase-tools, the SDKs and
@firebase/rules-unit-testing into `node_modules/`, which is gitignored).

## Run

```bash
cd MTile.Web/firebase-tests
npm install
npm test            # starts both emulators, runs rules + flow tests, stops them
```

Against already-running emulators: `npm run test:rules` / `npm run test:flow`.

## Browser testing against the emulators

```bash
npm run emulators   # Auth on 127.0.0.1:9099, Firestore on 127.0.0.1:8080; leave it running
npm run load-rules  # in a second terminal: loads ../firestore.rules into the emulator
```

Then serve the game on localhost (see `/web-publish` / `MTile.Web/smoke/README.md`) and open
it with `?emu=1`. Google sign-in shows the emulator's fake account picker, and
`mtileAccount.signInTest('alice')` in the console signs in a fake Google user directly. Use two
browser profiles (or one normal + one private window) for two players.
