// Firestore rules tests for MTile.Web/firestore.rules (emulator only, project demo-mtile).
// Run via README.md. Times the rules compare against request.time (20 s, 10 min, 24 h, 30 d)
// are reached by seeding docs with past timestamps, never by waiting.
import { test, before, after, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import {
    initializeTestEnvironment, assertSucceeds, assertFails,
} from '@firebase/rules-unit-testing';
import {
    doc, getDoc, setDoc, updateDoc, deleteDoc, serverTimestamp, Timestamp, runTransaction,
    writeBatch, collection, query, where, orderBy, limit, getDocs,
} from 'firebase/firestore';

const here = dirname(fileURLToPath(import.meta.url));
const [host, port] = (process.env.FIRESTORE_EMULATOR_HOST || '127.0.0.1:8080').split(':');

let env;
before(async () => {
    env = await initializeTestEnvironment({
        projectId: 'demo-mtile',
        firestore: { rules: readFileSync(process.env.MTILE_RULES || join(here, '..', 'firestore.rules'), 'utf8'), host, port: Number(port) },
    });
});
after(async () => { await env?.cleanup(); });
beforeEach(async () => { await env.clearFirestore(); });

const google = (uid) => env.authenticatedContext(uid, { firebase: { sign_in_provider: 'google.com', identities: {} } }).firestore();
const guest = (uid) => env.authenticatedContext(uid, { firebase: { sign_in_provider: 'anonymous', identities: {} } }).firestore();
const nobody = () => env.unauthenticatedContext().firestore();
async function seed(fn) { await env.withSecurityRulesDisabled(async (ctx) => { await fn(ctx.firestore()); }); }
async function peek(path) {
    let out;
    await env.withSecurityRulesDisabled(async (ctx) => { out = (await getDoc(doc(ctx.firestore(), path))).data(); });
    return out;
}
const ago = (ms) => Timestamp.fromMillis(Date.now() - ms);
const ahead = (ms) => Timestamp.fromMillis(Date.now() + ms);
const SEC = 1000, MIN = 60 * SEC, HOUR = 60 * MIN, DAY = 24 * HOUR;

// ── shared fixtures ─────────────────────────────────────────────────────────
function userDoc(over = {}) {
    return { name: 'Player_1', nameChangedAt: ago(DAY), createdAt: ago(DAY), wins: 0, losses: 0, draws: 0,
             unfinished: 0, elo: 1000, lastMatch: '', ...over };
}
const A = 'alice0uid', B = 'bobby0uid', C = 'carol0uid';
const pid = (x, y) => (x < y ? `${x}_${y}` : `${y}_${x}`);
const MID = `${A}_K7Q2M_0`;
const rep = (result, over = {}) => ({ result, kosA: 3, kosB: 1, endFrame: 4000, checksum: 'abc123', ...over });

async function seedPlayers(aOver = {}, bOver = {}) {
    await seed(async (db) => {
        await setDoc(doc(db, 'users', A), userDoc(aOver));
        await setDoc(doc(db, 'users', B), userDoc({ name: 'Bob_2', ...bOver }));
        await setDoc(doc(db, 'users', C), userDoc({ name: 'Carol' }));
    });
}
async function seedMatch(fields = {}) {
    await seed(async (db) => {
        await setDoc(doc(db, 'matches', MID), { a: A, b: B, createdAt: ago(2 * MIN), joinedAt: ago(90 * SEC), ...fields });
    });
}

// Same Elo as records.js.
const expected = (r, o) => 1 / (1 + Math.pow(10, (o - r) / 400));
const kOf = (u) => (u.wins + u.losses + u.draws) < 10 ? 40 : 24;
const newElo = (u, o, s) => Math.round(u.elo + kOf(u) * (s - expected(u.elo, o.elo)));

// The settlement write a client makes; `tweak` lets a test corrupt any part of it.
async function settleBatch(db, outcome, tweak = {}) {
    const m = await peek(`matches/${MID}`);
    const ua = await peek(`users/${m.a}`), ub = await peek(`users/${m.b}`);
    const p = await peek(`pairs/${pid(m.a, m.b)}`);
    const a1 = { wins: ua.wins, losses: ua.losses, draws: ua.draws, unfinished: ua.unfinished, elo: ua.elo, lastMatch: MID };
    const b1 = { wins: ub.wins, losses: ub.losses, draws: ub.draws, unfinished: ub.unfinished, elo: ub.elo, lastMatch: MID };
    if (outcome === 'unfinished') { a1.unfinished++; b1.unfinished++; }
    else {
        const sa = outcome === 'a' ? 1 : outcome === 'b' ? 0 : 0.5;
        a1.elo = newElo(ua, ub, sa); b1.elo = newElo(ub, ua, 1 - sa);
        if (outcome === 'a') { a1.wins++; b1.losses++; }
        else if (outcome === 'b') { a1.losses++; b1.wins++; }
        else { a1.draws++; b1.draws++; }
    }
    Object.assign(a1, tweak.a || {}); Object.assign(b1, tweak.b || {});
    const batch = writeBatch(db);
    if (!tweak.skipA) batch.update(doc(db, 'users', m.a), a1);
    if (!tweak.skipB) batch.update(doc(db, 'users', m.b), b1);
    if (!tweak.skipMatch) batch.update(doc(db, 'matches', MID), { settled: tweak.settled || outcome });
    if (outcome !== 'unfinished' && !tweak.skipPair) {
        const fresh = !p || p.windowStart.toMillis() <= Date.now() - DAY;
        if (fresh) batch.set(doc(db, 'pairs', pid(m.a, m.b)), { windowStart: serverTimestamp(), count: 1 });
        else batch.update(doc(db, 'pairs', pid(m.a, m.b)), { count: p.count + 1 });
    }
    return batch.commit();
}

// ════════════════════════════════════════════════════════════════════════════
// rooms
// ════════════════════════════════════════════════════════════════════════════
test('rooms: the deployed (old) client still works unauthenticated: probe, create, get, answer', async () => {
    const host = nobody(), joiner = nobody();
    await assertSucceeds(getDoc(doc(host, 'rooms', 'AB2CD')));           // collision probe on a free code
    await assertSucceeds(setDoc(doc(host, 'rooms', 'AB2CD'), {
        offer: 'blob', createdAt: serverTimestamp(), expireAt: Timestamp.fromMillis(Date.now() + HOUR),
    }));
    const snap = await assertSucceeds(getDoc(doc(joiner, 'rooms', 'AB2CD')));
    assert.equal(snap.data().offer, 'blob');
    await assertSucceeds(updateDoc(doc(joiner, 'rooms', 'AB2CD'), { answer: 'ans' }));
    await assertFails(updateDoc(doc(nobody(), 'rooms', 'AB2CD'), { answer: 'again' }));
    await assertSucceeds(deleteDoc(doc(nobody(), 'rooms', 'AB2CD')));    // answered: anyone may clear it
});

test('rooms: oversized or forged timestamps and fields are refused', async () => {
    const db = nobody();
    const base = () => ({ offer: 'blob', createdAt: serverTimestamp(), expireAt: ahead(HOUR) });
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA1'), { ...base(), createdAt: 'x'.repeat(100000) }));
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA2'), { ...base(), expireAt: 'x'.repeat(100000) }));
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA3'), { ...base(), createdAt: Timestamp.now() }));
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA4'), { ...base(), expireAt: ahead(2 * DAY) }));
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA5'), { ...base(), offer: 'x'.repeat(9000) }));
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA6'), { ...base(), extra: 1 }));
    await assertFails(setDoc(doc(db, 'rooms', 'aaaa7'), base()));                 // code pattern
    await assertFails(setDoc(doc(db, 'rooms', 'AAAA8'), { offer: 'blob', createdAt: serverTimestamp() }));
    await assertSucceeds(setDoc(doc(db, 'rooms', 'AAAA9'), base()));
    await assertFails(updateDoc(doc(db, 'rooms', 'AAAA9'), { answer: 'x'.repeat(9000) }));
    await assertFails(updateDoc(doc(db, 'rooms', 'AAAA9'), { answer: 'ok', offer: 'swapped' }));
    await assertFails(getDocs(query(collection(db, 'rooms'), limit(5))));          // no enumeration
});

test('rooms: a private (by/for) room is readable and answerable only by its two players', async () => {
    const data = (by, forUid) => ({ offer: 'ip-blob', createdAt: serverTimestamp(), expireAt: ahead(HOUR), by, for: forUid });
    await assertFails(setDoc(doc(nobody(), 'rooms', 'PRIV1'), data(A, B)));        // by needs auth
    await assertFails(setDoc(doc(guest(C), 'rooms', 'PRIV1'), data(A, B)));       // by must be me
    await assertFails(setDoc(doc(guest(A), 'rooms', 'PRIV1'), { offer: 'x', createdAt: serverTimestamp(), expireAt: ahead(HOUR), for: B }));
    await assertFails(setDoc(doc(guest(A), 'rooms', 'PRIV1'), data(A, A)));
    await assertSucceeds(setDoc(doc(guest(A), 'rooms', 'PRIV1'), data(A, B)));   // guests can host quick match

    await assertFails(getDoc(doc(nobody(), 'rooms', 'PRIV1')));
    await assertFails(getDoc(doc(guest(C), 'rooms', 'PRIV1')));
    await assertSucceeds(getDoc(doc(guest(A), 'rooms', 'PRIV1')));
    await assertSucceeds(getDoc(doc(guest(B), 'rooms', 'PRIV1')));

    await assertFails(updateDoc(doc(guest(C), 'rooms', 'PRIV1'), { answer: 'evil' }));
    await assertFails(updateDoc(doc(nobody(), 'rooms', 'PRIV1'), { answer: 'evil' }));
    await assertFails(updateDoc(doc(guest(A), 'rooms', 'PRIV1'), { answer: 'self' }));
    await assertSucceeds(updateDoc(doc(guest(B), 'rooms', 'PRIV1'), { answer: 'ans' }));
});

test('rooms: delete only when answered, expired, or by the host', async () => {
    await seed(async (db) => {
        await setDoc(doc(db, 'rooms', 'LIVE1'), { offer: 'o', createdAt: ago(MIN), expireAt: ahead(HOUR) });
        await setDoc(doc(db, 'rooms', 'DEAD1'), { offer: 'o', createdAt: ago(2 * HOUR), expireAt: ago(HOUR) });
        await setDoc(doc(db, 'rooms', 'MINE1'), { offer: 'o', createdAt: ago(MIN), expireAt: ahead(HOUR), by: A, for: B });
    });
    await assertFails(deleteDoc(doc(nobody(), 'rooms', 'LIVE1')));
    await assertSucceeds(deleteDoc(doc(nobody(), 'rooms', 'DEAD1')));
    await assertFails(deleteDoc(doc(guest(B), 'rooms', 'MINE1')));
    await assertSucceeds(deleteDoc(doc(guest(A), 'rooms', 'MINE1')));
});

// ════════════════════════════════════════════════════════════════════════════
// queue
// ════════════════════════════════════════════════════════════════════════════
const ticket = (over = {}) => ({ build: 'b1', createdAt: serverTimestamp(), beat: serverTimestamp(),
                                 expireAt: ahead(HOUR), claimedBy: null, room: null, ...over });
async function seedTicket(uid, over = {}) {
    await seed(async (db) => setDoc(doc(db, 'queue', uid), {
        build: 'b1', createdAt: ago(5 * SEC), beat: ago(2 * SEC), expireAt: ahead(HOUR), claimedBy: null, room: null, ...over,
    }));
}
// The claim transaction matchmaking.js runs.
function claim(db, me, opp) {
    return runTransaction(db, async (tx) => {
        const own = await tx.get(doc(db, 'queue', me));
        const other = await tx.get(doc(db, 'queue', opp));
        if (own.data().claimedBy != null || other.data().claimedBy != null) throw new Error('taken');
        tx.update(doc(db, 'queue', opp), { claimedBy: me });
        tx.update(doc(db, 'queue', me), { claimedBy: opp });
    });
}

test('queue: owner posts a valid ticket; bad shapes and other uids are refused', async () => {
    await assertFails(setDoc(doc(nobody(), 'queue', A), ticket()));
    await assertFails(setDoc(doc(guest(B), 'queue', A), ticket()));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ claimedBy: B })));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ room: 'ABCDE' })));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ build: 'x'.repeat(65) })));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ beat: Timestamp.now() })));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ createdAt: 'x'.repeat(5000) })));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ expireAt: ahead(3 * DAY) })));
    await assertFails(setDoc(doc(guest(A), 'queue', A), ticket({ ip: '1.2.3.4' })));
    await assertSucceeds(setDoc(doc(guest(A), 'queue', A), ticket()));
    // heartbeat: server time only, and the owner cannot invent a room
    await assertSucceeds(updateDoc(doc(guest(A), 'queue', A), { beat: serverTimestamp() }));
    await assertFails(updateDoc(doc(guest(A), 'queue', A), { beat: ahead(HOUR) }));
    await assertFails(updateDoc(doc(guest(A), 'queue', A), { room: 'ABCDE' }));
    await assertFails(updateDoc(doc(guest(A), 'queue', A), { build: 'b2' }));
});

test('queue: list needs auth and limit <= 20', async () => {
    await seedTicket(A);
    const q = (db, n) => getDocs(query(collection(db, 'queue'), where('beat', '>', ago(25 * SEC)), orderBy('beat'), limit(n)));
    await assertSucceeds(q(guest(B), 20));
    await assertFails(q(guest(B), 21));
    await assertFails(q(nobody(), 20));
    await assertFails(getDocs(collection(guest(B), 'queue')));
});

test('queue: claim transaction pairs two fresh unclaimed tickets; the claimant is recorded on both', async () => {
    await seedTicket(A); await seedTicket(B);
    await assertSucceeds(claim(guest(A), A, B));
    assert.equal((await peek(`queue/${B}`)).claimedBy, A);
    assert.equal((await peek(`queue/${A}`)).claimedBy, B);
});

test('queue: stealing or re-claiming a ticket is refused', async () => {
    await seedTicket(A); await seedTicket(B); await seedTicket(C);
    // claim for someone else
    await assertFails(updateDoc(doc(guest(C), 'queue', B), { claimedBy: A }));
    // claim without pointing my own ticket back
    await assertFails(updateDoc(doc(guest(C), 'queue', B), { claimedBy: C }));
    await assertSucceeds(claim(guest(A), A, B));
    // re-claim an already claimed ticket (C has a fresh unclaimed ticket of its own)
    const db = guest(C);
    const batch = writeBatch(db);
    batch.update(doc(db, 'queue', B), { claimedBy: C });
    batch.update(doc(db, 'queue', C), { claimedBy: B });
    await assertFails(batch.commit());
    // only the claimant may post the room, once, with a valid code
    await assertFails(updateDoc(doc(guest(C), 'queue', B), { room: 'ABCDE' }));
    await assertFails(updateDoc(doc(guest(A), 'queue', B), { room: 'not a code' }));
    await assertSucceeds(updateDoc(doc(guest(A), 'queue', B), { room: 'ABCDE' }));
    await assertFails(updateDoc(doc(guest(A), 'queue', B), { room: 'FGHJK' }));
});

test('queue: a stale ticket cannot be claimed but anyone may delete it; a fresh one only its owner', async () => {
    await seedTicket(A); await seedTicket(B, { beat: ago(40 * SEC) }); await seedTicket(C, { beat: ago(3 * MIN) });
    await assertFails(claim(guest(A), A, B));
    await assertFails(deleteDoc(doc(guest(A), 'queue', B)));       // 40 s: stale for claims, not for deletion
    await assertSucceeds(deleteDoc(doc(guest(A), 'queue', C)));    // > 2 min
    await assertFails(deleteDoc(doc(nobody(), 'queue', B)));
    await assertSucceeds(deleteDoc(doc(guest(B), 'queue', B)));
});

test('queue: a mutual claim resolves to exactly one pair', async () => {
    for (let round = 0; round < 5; round++) {
        await env.clearFirestore();
        await seedTicket(A); await seedTicket(B);
        const results = await Promise.allSettled([claim(guest(A), A, B), claim(guest(B), B, A)]);
        const ok = results.filter((r) => r.status === 'fulfilled').length;
        assert.equal(ok, 1, `round ${round}: ${ok} claims committed`);
        assert.equal((await peek(`queue/${A}`)).claimedBy, B);
        assert.equal((await peek(`queue/${B}`)).claimedBy, A);
    }
});

// ════════════════════════════════════════════════════════════════════════════
// lobby (browsable room listings, rooms.js)
// ════════════════════════════════════════════════════════════════════════════
const listing = (over = {}) => ({ name: 'Alice#K7Q2', stage: 'garden', locked: false, build: 'b1',
                                  createdAt: serverTimestamp(), beat: serverTimestamp(), expireAt: ahead(HOUR),
                                  claimedBy: null, room: null, ...over });
async function seedListing(uid, over = {}) {
    await seed(async (db) => setDoc(doc(db, 'lobby', uid), {
        name: 'Host 1', stage: 'garden', locked: false, build: 'b1', createdAt: ago(5 * SEC), beat: ago(2 * SEC),
        expireAt: ahead(HOUR), claimedBy: null, room: null, ...over,
    }));
}
// The claim rooms.js makes: the claimant's own build rides along, unchanged when it matches.
const claimListing = (db, hostUid, me, build = 'b1') => updateDoc(doc(db, 'lobby', hostUid), { claimedBy: me, build });
const privateRoom = (by, forUid) => ({ offer: 'ip-blob', createdAt: serverTimestamp(), expireAt: ahead(HOUR), by, for: forUid });

test('lobby: a guest posts a valid listing; bad shapes, sizes and other uids are refused', async () => {
    await assertFails(setDoc(doc(nobody(), 'lobby', A), listing()));
    await assertFails(setDoc(doc(guest(B), 'lobby', A), listing()));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ claimedBy: B })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ room: 'ABCDE' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ offer: 'ip-blob' })));          // extra field
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ code: 'ABCDE' })));             // extra field
    const { stage: _s, ...noStage } = listing();
    await assertFails(setDoc(doc(guest(A), 'lobby', A), noStage));                                 // missing field
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ name: '' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ name: 'x'.repeat(25) })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ name: 'bad<b>name' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ name: ' lead' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ stage: 'Garden' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ stage: 'x'.repeat(25) })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ locked: 'no' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ build: '' })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ build: 'x'.repeat(65) })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ beat: Timestamp.now() })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ createdAt: ago(HOUR) })));
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing({ expireAt: ahead(3 * DAY) })));
    await assertSucceeds(setDoc(doc(guest(A), 'lobby', A), listing({ name: 'x'.repeat(24), build: 'x'.repeat(64) })));
    await assertSucceeds(setDoc(doc(google(B), 'lobby', B), listing({ name: 'Bob_2#AB12', stage: 'island_2', locked: true })));
    // one listing per uid: the doc id is the owner, so a second create is an update and refused
    await assertFails(setDoc(doc(guest(A), 'lobby', A), listing()));
});

test('lobby: owner heartbeat only; name, stage, locked and build are fixed once posted', async () => {
    await seedListing(A);
    await assertSucceeds(updateDoc(doc(guest(A), 'lobby', A), { beat: serverTimestamp(), expireAt: ahead(HOUR) }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { beat: ahead(HOUR) }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { expireAt: ahead(3 * DAY) }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { name: 'Renamed' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { locked: true }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { stage: 'island' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { build: 'b2' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { claimedBy: B }));      // owner cannot invent a guest
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'ABCDE' }));     // nor a room while unclaimed
});

test("lobby: editing or deleting someone else's listing is refused", async () => {
    await seedListing(A);
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { beat: serverTimestamp() }));
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { name: 'Hijack' }));
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { claimedBy: B, name: 'Hijack' }));
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { claimedBy: B, room: 'ABCDE' }));
    await assertFails(setDoc(doc(guest(B), 'lobby', A), listing()));
    await assertFails(deleteDoc(doc(guest(B), 'lobby', A)));
    await assertFails(deleteDoc(doc(nobody(), 'lobby', A)));
    await assertSucceeds(deleteDoc(doc(guest(A), 'lobby', A)));
});

test('lobby: list needs sign-in and limit <= 20; get needs sign-in', async () => {
    await seedListing(A);
    const q = (db, n) => getDocs(query(collection(db, 'lobby'), orderBy('beat', 'desc'), limit(n)));
    const snap = await assertSucceeds(q(guest(B), 20));
    assert.equal(snap.size, 1);
    await assertFails(q(guest(B), 21));
    await assertFails(getDocs(collection(guest(B), 'lobby')));        // no limit at all
    await assertFails(q(nobody(), 20));
    await assertSucceeds(getDoc(doc(guest(B), 'lobby', A)));
    await assertFails(getDoc(doc(nobody(), 'lobby', A)));
});

test('lobby: open room flow: claim, private room, code on the listing, reopen', async () => {
    await seedListing(A);
    await assertSucceeds(claimListing(guest(B), A, B));
    assert.equal((await peek(`lobby/${A}`)).claimedBy, B);
    // host makes the private room for the claimant and points the listing at it
    await assertSucceeds(setDoc(doc(guest(A), 'rooms', 'LOBB1'), privateRoom(A, B)));
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { room: 'LOBB1' }));         // only the owner
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'not a code' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'NOPE1' }));         // no such room
    await assertSucceeds(updateDoc(doc(guest(A), 'lobby', A), { room: 'LOBB1' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'LOBB2' }));         // once
    // a third party sees the code on the listing but cannot read the offer
    assert.equal((await getDoc(doc(guest(C), 'lobby', A))).data().room, 'LOBB1');
    await assertFails(getDoc(doc(guest(C), 'rooms', 'LOBB1')));
    await assertFails(getDoc(doc(nobody(), 'rooms', 'LOBB1')));
    await assertSucceeds(getDoc(doc(guest(B), 'rooms', 'LOBB1')));
    // the joiner vanished: the owner clears claim and room together, never one alone
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { claimedBy: null }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: null }));
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { claimedBy: null, room: null }));   // not the claimant either
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { claimedBy: C, room: null }));
    await assertSucceeds(updateDoc(doc(guest(A), 'lobby', A), { claimedBy: null, room: null, beat: serverTimestamp() }));
    await assertSucceeds(claimListing(guest(C), A, C));
});

test('lobby: the room pointer must be a private room by the owner for the claimant', async () => {
    await seedListing(A);
    await assertSucceeds(claimListing(guest(B), A, B));
    await assertSucceeds(setDoc(doc(guest(A), 'rooms', 'WRNG1'), privateRoom(A, C)));          // for someone else
    await assertSucceeds(setDoc(doc(nobody(), 'rooms', 'OPEN1'), { offer: 'o', createdAt: serverTimestamp(), expireAt: ahead(HOUR) }));
    await assertSucceeds(setDoc(doc(guest(C), 'rooms', 'OTHR1'), privateRoom(C, B)));          // by someone else
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'WRNG1' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'OPEN1' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'OTHR1' }));
});

test('lobby: claims are refused on your own, locked, stale, claimed or other-build listings', async () => {
    await seedListing(A);
    await seedListing(B, { locked: true });
    await seedListing(C, { beat: ago(40 * SEC) });
    await assertFails(claimListing(guest(A), A, A));                     // own
    await assertFails(claimListing(guest(A), B, A));                     // locked
    await assertFails(claimListing(guest(A), C, A));                     // stale (> 30 s)
    await assertFails(claimListing(guest(B), A, B, 'b2'));               // different build
    await assertFails(updateDoc(doc(guest(B), 'lobby', A), { claimedBy: C }));   // for someone else
    await assertFails(updateDoc(doc(nobody(), 'lobby', A), { claimedBy: 'x' }));
    await assertSucceeds(claimListing(guest(B), A, B));
    await assertFails(claimListing(guest(C), A, C));                     // already claimed
    await assertFails(claimListing(guest(B), A, B));                     // re-claim
    assert.equal((await peek(`lobby/${A}`)).claimedBy, B);
});

test('lobby: a locked listing never carries a code', async () => {
    await seedListing(A, { locked: true });
    await assertSucceeds(setDoc(doc(nobody(), 'rooms', 'LOCK1'), { offer: 'o', createdAt: serverTimestamp(), expireAt: ahead(HOUR) }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { room: 'LOCK1' }));
    await assertFails(updateDoc(doc(guest(A), 'lobby', A), { locked: false }));
});

test('lobby: two simultaneous claims resolve to exactly one', async () => {
    for (let round = 0; round < 5; round++) {
        await env.clearFirestore();
        await seedListing(A);
        const tryClaim = (db, me) => runTransaction(db, async (tx) => {
            const s = await tx.get(doc(db, 'lobby', A));
            if (s.data().claimedBy != null) throw new Error('taken');
            tx.update(doc(db, 'lobby', A), { claimedBy: me, build: 'b1' });
        });
        const results = await Promise.allSettled([tryClaim(guest(B), B), tryClaim(guest(C), C)]);
        assert.equal(results.filter((r) => r.status === 'fulfilled').length, 1, `round ${round}`);
        const winner = results[0].status === 'fulfilled' ? B : C;
        assert.equal((await peek(`lobby/${A}`)).claimedBy, winner);
    }
});

test('lobby: anyone signed in may delete a listing silent for over 2 minutes', async () => {
    await seedListing(A, { beat: ago(40 * SEC) });
    await seedListing(B, { beat: ago(3 * MIN) });
    await assertFails(deleteDoc(doc(guest(C), 'lobby', A)));
    await assertFails(deleteDoc(doc(nobody(), 'lobby', B)));
    await assertSucceeds(deleteDoc(doc(guest(C), 'lobby', B)));
});

// ════════════════════════════════════════════════════════════════════════════
// users
// ════════════════════════════════════════════════════════════════════════════
const newUser = (over = {}) => ({ name: 'Player_1', nameChangedAt: serverTimestamp(), createdAt: serverTimestamp(),
                                   wins: 0, losses: 0, draws: 0, unfinished: 0, elo: 1000, lastMatch: '', ...over });

test('users: only a Google account creates its own fresh profile', async () => {
    await assertFails(setDoc(doc(guest(A), 'users', A), newUser()));               // guest
    await assertFails(setDoc(doc(nobody(), 'users', A), newUser()));
    await assertFails(setDoc(doc(google(B), 'users', A), newUser()));               // someone else's
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ elo: 1500 })));
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ wins: 3 })));
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ name: 'no spaces' })));
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ name: 'x'.repeat(17) })));
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ name: 'ab' })));
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ email: 'a@b.c' })));
    await assertFails(setDoc(doc(google(A), 'users', A), newUser({ nameChangedAt: ago(40 * DAY) })));
    await assertSucceeds(setDoc(doc(google(A), 'users', A), newUser()));
    await assertSucceeds(getDoc(doc(guest(C), 'users', A)));
    await assertFails(getDoc(doc(nobody(), 'users', A)));
    await assertFails(getDocs(query(collection(guest(C), 'users'), limit(5))));
});

test('users: rename once per 30 days', async () => {
    await assertSucceeds(setDoc(doc(google(A), 'users', A), newUser()));
    await assertFails(updateDoc(doc(google(A), 'users', A), { name: 'Renamed', nameChangedAt: serverTimestamp() }));
    await seed(async (db) => setDoc(doc(db, 'users', B), userDoc({ nameChangedAt: ago(31 * DAY) })));
    await assertFails(updateDoc(doc(google(B), 'users', B), { name: 'Renamed' }));            // must stamp the time
    await assertFails(updateDoc(doc(google(B), 'users', B), { name: 'bad name!', nameChangedAt: serverTimestamp() }));
    await assertFails(updateDoc(doc(google(A), 'users', B), { name: 'Hijack', nameChangedAt: serverTimestamp() }));
    await assertSucceeds(updateDoc(doc(google(B), 'users', B), { name: 'Renamed', nameChangedAt: serverTimestamp() }));
});

test('users: no self-awarded wins or Elo outside a settlement; delete own only', async () => {
    await seedPlayers();
    await seedMatch({ rb: rep('a') });
    await assertFails(updateDoc(doc(google(A), 'users', A), { wins: 1 }));
    await assertFails(updateDoc(doc(google(A), 'users', A), { elo: 1400 }));
    await assertFails(updateDoc(doc(google(A), 'users', A), { wins: 1, elo: 1020, lastMatch: MID }));   // match not settling
    await assertFails(deleteDoc(doc(google(B), 'users', A)));
    await assertSucceeds(deleteDoc(doc(google(A), 'users', A)));
});

// ════════════════════════════════════════════════════════════════════════════
// matches
// ════════════════════════════════════════════════════════════════════════════
test('matches: the host opens a match only between two profiles, under its own uid', async () => {
    await seedPlayers();
    const m = (over = {}) => ({ a: A, b: B, createdAt: serverTimestamp(), ...over });
    await assertFails(setDoc(doc(guest(A), 'matches', MID), m()));                         // guest
    await assertFails(setDoc(doc(google(C), 'matches', MID), m()));                         // not a
    await assertFails(setDoc(doc(google(A), 'matches', `${C}_K7Q2M_0`), m()));              // id prefix
    await assertFails(setDoc(doc(google(A), 'matches', `${A}_k7q2m_0`), m()));              // code
    await assertFails(setDoc(doc(google(A), 'matches', MID), m({ joinedAt: serverTimestamp() })));
    await assertFails(setDoc(doc(google(A), 'matches', MID), m({ settled: 'a' })));
    await assertFails(setDoc(doc(google(A), 'matches', `${A}_K7Q2M_1`), m({ b: 'nobodyuid' })));   // b has no profile
    await assertFails(setDoc(doc(google(A), 'matches', MID), m({ createdAt: Timestamp.now() })));
    await assertSucceeds(setDoc(doc(google(A), 'matches', MID), m()));
    await assertSucceeds(getDoc(doc(google(B), 'matches', MID)));
    await assertFails(getDoc(doc(google(C), 'matches', MID)));
    await assertSucceeds(getDoc(doc(google(B), 'matches', `${A}_ZZZZZ_0`)));               // waiting for the host
});

test('matches: b joins from its own account, once, within 10 minutes', async () => {
    await seedPlayers();
    await seed(async (db) => setDoc(doc(db, 'matches', MID), { a: A, b: B, createdAt: ago(MIN) }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { joinedAt: serverTimestamp() }));
    await assertFails(updateDoc(doc(google(C), 'matches', MID), { joinedAt: serverTimestamp() }));
    await assertFails(updateDoc(doc(guest(B), 'matches', MID), { joinedAt: serverTimestamp() }));
    await assertFails(updateDoc(doc(google(B), 'matches', MID), { joinedAt: Timestamp.now() }));
    await assertSucceeds(updateDoc(doc(google(B), 'matches', MID), { joinedAt: serverTimestamp() }));
    await assertFails(updateDoc(doc(google(B), 'matches', MID), { joinedAt: serverTimestamp() }));
    await seed(async (db) => setDoc(doc(db, 'matches', `${A}_OLD22_0`), { a: A, b: B, createdAt: ago(11 * MIN) }));
    await assertFails(updateDoc(doc(google(B), 'matches', `${A}_OLD22_0`), { joinedAt: serverTimestamp() }));
});

test('matches: reports are write-once, own side, well-formed, and not before 20 s', async () => {
    await seedPlayers();
    await seed(async (db) => setDoc(doc(db, 'matches', MID), { a: A, b: B, createdAt: ago(MIN), joinedAt: ago(5 * SEC) }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('a') }));          // early report
    await seedMatch();
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { rb: rep('a') }));          // other side
    await assertFails(updateDoc(doc(google(C), 'matches', MID), { ra: rep('a') }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('a', { kosA: '3' }) }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('a', { checksum: 'x'.repeat(5000) }) }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('a', { extra: 1 }) }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('win') }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('a'), settled: 'a' }));
    await assertSucceeds(updateDoc(doc(google(A), 'matches', MID), { ra: rep('a') }));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { ra: rep('b') }));          // write-once
    await assertSucceeds(updateDoc(doc(google(B), 'matches', MID), { rb: rep('a') }));
});

test('settle: the loser\'s report settles the match; both users, match and pair move together', async () => {
    await seedPlayers();
    await seedMatch({ rb: rep('a') });                       // loser (b) reported, winner did not
    await assertSucceeds(settleBatch(google(B), 'a'));
    const ua = await peek(`users/${A}`), ub = await peek(`users/${B}`);
    assert.deepEqual([ua.wins, ua.losses, ua.elo, ua.lastMatch], [1, 0, 1020, MID]);
    assert.deepEqual([ub.wins, ub.losses, ub.elo, ub.lastMatch], [0, 1, 980, MID]);
    assert.equal((await peek(`matches/${MID}`)).settled, 'a');
    assert.equal((await peek(`pairs/${pid(A, B)}`)).count, 1);
    // double settle
    await assertFails(settleBatch(google(A), 'a'));
    await assertFails(updateDoc(doc(google(A), 'matches', MID), { settled: 'draw' }));
});

test('settle: b wins from a\'s report, by either player; K = 24 after 10 games', async () => {
    await seedPlayers({ wins: 6, losses: 4, elo: 1100 }, { elo: 950 });
    await seedMatch({ ra: rep('b'), rb: rep('b') });
    await assertFails(settleBatch(google(A), 'b', { a: { elo: newElo({ wins: 0, losses: 0, draws: 0, elo: 1100 }, { elo: 950 }, 0) } })); // K 40 for a veteran
    await assertSucceeds(settleBatch(google(A), 'b'));
    const ua = await peek(`users/${A}`), ub = await peek(`users/${B}`);
    assert.equal(ua.elo, newElo({ wins: 6, losses: 4, draws: 0, elo: 1100 }, { elo: 950 }, 0));
    assert.equal(ub.elo, newElo({ wins: 0, losses: 0, draws: 0, elo: 950 }, { elo: 1100 }, 1));
});

test('settle: a winner-only report is not a result', async () => {
    await seedPlayers();
    await seedMatch({ ra: rep('a') });
    await assertFails(settleBatch(google(A), 'a'));
    await assertFails(settleBatch(google(B), 'a'));
});

test('settle: conflicting reports are not a result; unfinished only after 10 minutes', async () => {
    await seedPlayers();
    await seedMatch({ ra: rep('a'), rb: rep('b') });
    await assertFails(settleBatch(google(A), 'a'));
    await assertFails(settleBatch(google(B), 'b'));
    await assertFails(settleBatch(google(A), 'unfinished'));          // joined 90 s ago
    await seedMatch({ ra: rep('a'), rb: rep('b'), joinedAt: ago(11 * MIN) });
    await assertSucceeds(settleBatch(google(A), 'unfinished'));
    const ua = await peek(`users/${A}`), ub = await peek(`users/${B}`);
    assert.deepEqual([ua.unfinished, ua.elo, ua.wins], [1, 1000, 0]);
    assert.deepEqual([ub.unfinished, ub.elo, ub.losses], [1, 1000, 0]);
    assert.equal(await peek(`pairs/${pid(A, B)}`), undefined);
});

test('settle: when both sides concede, neither win counts (unfinished after 10 minutes)', async () => {
    await seedPlayers();
    await seedMatch({ ra: rep('b'), rb: rep('a') });
    await assertFails(settleBatch(google(A), 'a'));
    await assertFails(settleBatch(google(B), 'b'));
    await seedMatch({ ra: rep('b'), rb: rep('a'), joinedAt: ago(11 * MIN) });
    await assertSucceeds(settleBatch(google(B), 'unfinished'));
});

test('settle: unfinished is refused before 10 minutes, and when a result is confirmed', async () => {
    await seedPlayers();
    await seedMatch({ joinedAt: ago(5 * MIN) });
    await assertFails(settleBatch(google(A), 'unfinished'));
    await seedMatch({ joinedAt: ago(11 * MIN), rb: rep('a') });
    await assertFails(settleBatch(google(B), 'unfinished'));          // b lost: must count the loss
    await assertSucceeds(settleBatch(google(B), 'a'));
});

test('settle: a draw needs both reports agreeing on endFrame and checksum', async () => {
    await seedPlayers({ elo: 1200 });
    await seedMatch({ ra: rep('draw'), rb: rep('draw', { checksum: 'beef' }) });
    await assertFails(settleBatch(google(A), 'draw'));
    await seedMatch({ ra: rep('draw'), rb: rep('draw', { endFrame: 4001 }) });
    await assertFails(settleBatch(google(A), 'draw'));
    await seedMatch({ ra: rep('draw') });
    await assertFails(settleBatch(google(A), 'draw'));
    await seedMatch({ ra: rep('draw'), rb: rep('draw') });
    await assertSucceeds(settleBatch(google(B), 'draw'));
    const ua = await peek(`users/${A}`), ub = await peek(`users/${B}`);
    assert.deepEqual([ua.draws, ub.draws], [1, 1]);
    assert.ok(ua.elo < 1200 && ub.elo > 1000);
});

test('settle: self-awarded Elo or counters, or settling only one side, is refused', async () => {
    await seedPlayers();
    await seedMatch({ rb: rep('a') });
    const g = google(A);
    await assertFails(settleBatch(g, 'a', { a: { elo: 1100 } }));
    await assertFails(settleBatch(g, 'a', { a: { elo: 1022 } }));                // beyond 1 point slack
    await assertFails(settleBatch(g, 'a', { b: { elo: 1000 } }));                // loser keeps rating
    await assertFails(settleBatch(g, 'a', { a: { wins: 2 } }));
    await assertFails(settleBatch(g, 'a', { b: { losses: 0 } }));
    await assertFails(settleBatch(g, 'a', { a: { draws: 1 } }));
    await assertFails(settleBatch(g, 'a', { b: { lastMatch: 'other' } }));
    await assertFails(settleBatch(g, 'a', { skipB: true }));                      // only me moves
    await assertFails(settleBatch(g, 'a', { skipMatch: true }));                  // users without the match
    await assertFails(settleBatch(g, 'a', { skipA: true, skipB: true }));         // match without users
    await assertFails(settleBatch(g, 'a', { skipPair: true }));                   // pair counter must move
    await assertFails(settleBatch(g, 'a', { settled: 'b' }));                     // wrong outcome
    await assertSucceeds(settleBatch(g, 'a', { a: { elo: 1021 } }));              // 1 point rounding slack
});

test('settle: a third player cannot settle someone else\'s match, even with correct numbers', async () => {
    await seedPlayers();
    await seedMatch({ rb: rep('a') });
    await assertFails(settleBatch(google(C), 'a'));
    await assertFails(settleBatch(guest(C), 'a'));
});

test('settle: a user doc cannot be bumped via an unrelated match', async () => {
    await seedPlayers();
    await seedMatch({ rb: rep('a') });
    // A settles the real match but also tries to bump C with the same lastMatch.
    const db = google(A);
    const batch = writeBatch(db);
    batch.update(doc(db, 'users', C), { wins: 1, lastMatch: MID });
    batch.update(doc(db, 'matches', MID), { settled: 'a' });
    await assertFails(batch.commit());
});

test('pairs: the 6th counted match in 24 h is refused; the window resets after a day', async () => {
    await seedPlayers();
    await seed(async (db) => setDoc(doc(db, 'pairs', pid(A, B)), { windowStart: ago(HOUR), count: 5 }));
    await assertFails(setDoc(doc(google(A), 'matches', MID), { a: A, b: B, createdAt: serverTimestamp() }));
    // already-open 6th match: its settlement is refused too
    await seedMatch({ rb: rep('a') });
    await assertFails(settleBatch(google(A), 'a'));
    await assertFails(setDoc(doc(google(A), 'pairs', pid(A, B)), { windowStart: serverTimestamp(), count: 1 }));
    await assertFails(updateDoc(doc(google(A), 'pairs', pid(A, B)), { count: 0 }));
    // a day later
    await seed(async (db) => {
        await setDoc(doc(db, 'pairs', pid(A, B)), { windowStart: ago(25 * HOUR), count: 5 });
        await deleteDoc(doc(db, 'matches', MID));
    });
    await assertSucceeds(setDoc(doc(google(A), 'matches', MID), { a: A, b: B, createdAt: serverTimestamp() }));
    await seedMatch({ rb: rep('a') });
    await assertSucceeds(settleBatch(google(A), 'a'));
    assert.equal((await peek(`pairs/${pid(A, B)}`)).count, 1);
});

test('pairs: 4 -> 5 inside the window counts', async () => {
    await seedPlayers();
    await seed(async (db) => setDoc(doc(db, 'pairs', pid(A, B)), { windowStart: ago(HOUR), count: 4 }));
    await assertSucceeds(setDoc(doc(google(A), 'matches', MID), { a: A, b: B, createdAt: serverTimestamp() }));
    await seedMatch({ rb: rep('a') });
    await assertSucceeds(settleBatch(google(A), 'a'));
    assert.equal((await peek(`pairs/${pid(A, B)}`)).count, 5);
});
