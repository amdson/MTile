// Two-client quick-match flow test: loads the REAL wwwroot scripts (firebase.js, signaling.js,
// account.js, matchmaking.js, records.js) into separate vm contexts — one per simulated browser —
// with the Firebase 11.0.1 SDK (same version the page loads from the CDN) pointed at the local
// emulators. Rules are the real firestore.rules, loaded by @firebase/rules-unit-testing, which
// also gives the test a rules-off view for seeding and inspection.
import { test, before, after, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import { Worker } from 'node:worker_threads';
import { initializeTestEnvironment } from '@firebase/rules-unit-testing';
import { doc, getDoc, setDoc, getDocs, collection, Timestamp } from 'firebase/firestore';

const here = dirname(fileURLToPath(import.meta.url));
const wwwroot = join(here, '..', 'wwwroot');
const SCRIPTS = ['firebase.js', 'signaling.js', 'account.js', 'matchmaking.js', 'records.js', 'rooms.js'];
const PROJECT = 'demo-mtile';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

let env;
let clientSeq = 0;
const clients = [];

before(async () => {
    env = await initializeTestEnvironment({
        projectId: PROJECT,
        firestore: { rules: readFileSync(join(here, '..', 'firestore.rules'), 'utf8'), host: '127.0.0.1', port: 8080 },
    });
});
after(async () => {
    for (const c of clients) await c.close();
    await env?.cleanup();
});
beforeEach(async () => {
    for (const c of clients.splice(0)) await c.close();
    await env.clearFirestore();
    await fetch(`http://127.0.0.1:9099/emulator/v1/projects/${PROJECT}/accounts`, { method: 'DELETE' });
});

async function peek(path) {
    let out;
    await env.withSecurityRulesDisabled(async (ctx) => { const s = await getDoc(doc(ctx.firestore(), path)); out = s.exists() ? s.data() : null; });
    return out;
}
async function peekAll(coll) {
    let out = [];
    await env.withSecurityRulesDisabled(async (ctx) => { out = (await getDocs(collection(ctx.firestore(), coll))).docs.map((d) => ({ id: d.id, ...d.data() })); });
    return out;
}
async function seed(path, data) {
    await env.withSecurityRulesDisabled(async (ctx) => { await setDoc(doc(ctx.firestore(), path), data); });
}

// One simulated browser tab (a worker thread, see client-worker.mjs).
function makeClient(label) {
    const events = [];
    const pending = new Map();
    let seq = 0;
    const worker = new Worker(new URL('./client-worker.mjs', import.meta.url), {
        workerData: { wwwroot, scripts: SCRIPTS, appName: `client-${label}-${++clientSeq}`, project: PROJECT },
    });
    worker.on('message', (m) => {
        if (m.event) { events.push({ name: m.event, arg: m.arg }); return; }
        const p = pending.get(m.id);
        pending.delete(m.id);
        if (m.ok) p.resolve(m.value);
        else p.reject(Object.assign(new Error(m.error), { code: m.code }));
    });
    worker.on('error', (e) => console.error(`${label} worker error`, e));
    const call = (fn, ...args) => new Promise((resolve, reject) => {
        const id = ++seq;
        pending.set(id, { resolve, reject });
        worker.postMessage({ id, fn, args });
    });
    const ns = (prefix) => new Proxy({}, { get: (_, k) => (...args) => call(`${prefix}.${String(k)}`, ...args) });
    const c = {
        label, events, call,
        acct: ns('mtileAccount'), queue: ns('mtileQueue'), records: ns('mtileRecords'), rooms: ns('mtileRooms'),
        signal: ns('mtileSignal'), fb: ns('mtileFirebase'),
        store: { get: (k) => call('store.get', k), set: (k, v) => call('store.set', k, v) },
        async matches() { return JSON.parse((await c.store.get(`mtileMatches.${c.uid}`)) || '{}'); },
        async waitEvent(name, ms = 30000) {
            const t0 = Date.now();
            for (;;) {
                const e = events.find((x) => x.name === name);
                if (e) return e.arg;
                if (Date.now() - t0 > ms) throw new Error(`${label}: no ${name} within ${ms} ms`);
                await sleep(50);
            }
        },
        count(name) { return events.filter((x) => x.name === name).length; },
        async waitCount(name, n, ms = 30000) {
            const t0 = Date.now();
            for (;;) {
                const all = events.filter((x) => x.name === name);
                if (all.length >= n) return all[n - 1].arg;
                if (Date.now() - t0 > ms) throw new Error(`${label}: only ${all.length} ${name} within ${ms} ms`);
                await sleep(50);
            }
        },
        async close() {
            try { await Promise.race([call('mtileQueue.stop'), sleep(2000)]); } catch (e) { }
            try { await Promise.race([call('mtileRooms.stopBrowsing'), call('mtileRooms.cancelJoin'), call('mtileRooms.close'), sleep(2000)]); } catch (e) { }
            await worker.terminate();
        },
    };
    clients.push(c);
    return c;
}

async function googlePlayer(label, name) {
    const c = makeClient(label);
    await c.acct.init('$dotnet');
    c.uid = await c.acct.signInTest(label);
    if (name) await c.acct.setName(name);
    return c;
}

// Both clients search at once; returns [host, joiner].
async function pairUp(x, y, build = 'b1') {
    await Promise.all([x.queue.start('$dotnet', build, []), y.queue.start('$dotnet', build, [])]);
    const [mx, my] = await Promise.all([x.waitEvent('OnQueueMatched'), y.waitEvent('OnQueueMatched')]);
    assert.notEqual(mx.isHost, my.isHost, 'exactly one host');
    assert.equal(mx.oppUid, y.uid);
    assert.equal(my.oppUid, x.uid);
    return mx.isHost ? [x, y, mx, my] : [y, x, my, mx];
}

test('flow: two Google players match, connect through a private room, play, and settle', async () => {
    const a = await googlePlayer('alpha', 'Alpha_1');
    const b = await googlePlayer('bravo', 'Bravo_2');
    await sleep(300);
    const acctEvent = a.events.filter((e) => e.name === 'OnAccountChanged').pop().arg;
    assert.equal(acctEvent.google, true);
    assert.equal(acctEvent.name, 'Alpha_1');
    assert.equal(acctEvent.tag.length, 4);
    assert.equal(acctEvent.elo, 1000);

    const [host, joiner, mh, mj] = await pairUp(a, b);
    assert.equal(mh.opp.name, joiner === a ? 'Alpha_1' : 'Bravo_2');
    assert.equal(mj.opp.tag, await joiner.acct.tag(host.uid));

    // signaling over the private room
    const roomWait = joiner.queue.waitForRoom(15000);
    const code = await host.queue.hostRoom('OFFER-BLOB');
    assert.equal(await roomWait, code);
    assert.equal((await peek(`rooms/${code}`)).for, joiner.uid);
    const outsider = makeClient('outsider');
    await outsider.fb.ensureUser();
    await assert.rejects(outsider.signal.fetchOffer(code));                 // private: IPs inside
    assert.equal(await joiner.signal.fetchOffer(code), 'OFFER-BLOB');
    const answerWait = host.signal.waitForAnswer(code, 15000);
    await joiner.signal.postAnswer(code, 'ANSWER-BLOB');
    assert.equal(await answerWait, 'ANSWER-BLOB');
    await host.queue.closeRoom(code);
    assert.equal(await peek(`rooms/${code}`), null);
    await Promise.all([host.queue.stop(), joiner.queue.stop()]);
    assert.equal((await peekAll('queue')).length, 0, 'tickets removed');

    // ranked match
    const [oh, oj] = await Promise.all([
        host.records.openMatch(true, joiner.uid, code, 0),
        joiner.records.openMatch(false, host.uid, code, 0),
    ]);
    assert.deepEqual([oh.ranked, oj.ranked], [true, true], JSON.stringify([oh, oj]));
    assert.equal(oh.matchId, oj.matchId);

    await sleep(21000);   // reports are refused under 20 s after joinedAt (server time)
    const [sh, sj] = await Promise.all([
        host.records.report(oh.matchId, 'a', 3, 1, 9000, '00ABCDEF'),
        joiner.records.report(oj.matchId, 'a', 3, 1, 9000, 'abcdef'),
    ]);
    assert.equal(sh.outcome, 'a');
    assert.equal(sj.outcome, 'a');
    assert.deepEqual([sh.eloBefore, sh.eloAfter], [1000, 1020]);
    assert.deepEqual([sj.eloBefore, sj.eloAfter], [1000, 980]);
    assert.equal(sh.account.wins, 1);
    assert.equal(sj.account.losses, 1);
    assert.equal((await peek(`pairs/${[host.uid, joiner.uid].sort().join('_')}`)).count, 1);
    assert.equal(Object.keys(await host.matches()).length, 0);

    // rematch with conflicting reports: not a result, stays pending, remembered for later
    const [rh, rj] = await Promise.all([
        host.records.openMatch(true, joiner.uid, code, 1),
        joiner.records.openMatch(false, host.uid, code, 1),
    ]);
    assert.ok(rh.ranked && rj.ranked);
    await sleep(21000);
    const [ph, pj] = await Promise.all([
        host.records.report(rh.matchId, 'a', 3, 0, 5000, '1'),
        joiner.records.report(rj.matchId, 'b', 0, 3, 5000, '1'),
    ]);
    assert.equal(ph.outcome, 'pending');
    assert.equal(pj.outcome, 'pending');
    assert.equal(await host.records.settlePending(), 0);          // under 10 minutes: nothing to do
    assert.ok((await host.matches())[rh.matchId]);

    // the opponent deletes their account: the pending entry must not wedge
    await joiner.acct.deleteAccount();
    assert.equal(await peek(`users/${joiner.uid}`), null);
    await seed(`matches/${rh.matchId}`, { ...(await peek(`matches/${rh.matchId}`)), joinedAt: Timestamp.fromMillis(Date.now() - 11 * 60000) });
    await host.store.set(`mtileMatches.${host.uid}`, JSON.stringify(Object.fromEntries(Object.entries(
        await host.matches()).map(([k, v]) => [k, { ...v, openedAt: Date.now() - 11 * 60000 }]))));
    await host.records.settlePending();
    assert.equal(Object.keys(await host.matches()).length, 0);
});

test('flow: settlePending marks an old unconfirmed match unfinished for both', async () => {
    const a = await googlePlayer('carol', 'Carol_3');
    const b = await googlePlayer('delta', 'Delta_4');
    const id = `${a.uid}_QQQQQ_0`;
    await seed(`matches/${id}`, { a: a.uid, b: b.uid, createdAt: Timestamp.fromMillis(Date.now() - 20 * 60000),
                                  joinedAt: Timestamp.fromMillis(Date.now() - 11 * 60000) });
    await a.store.set(`mtileMatches.${a.uid}`, JSON.stringify({ [id]: { id, a: a.uid, b: b.uid, isA: true,
        openedAt: Date.now() - 11 * 60000, eloBefore: 1000, report: { result: 'a', kosA: 3, kosB: 2, endFrame: 7000, checksum: 'ff' } } }));
    assert.equal(await a.records.settlePending(), 1);
    assert.equal((await peek(`matches/${id}`)).settled, 'unfinished');
    assert.equal((await peek(`matches/${id}`)).ra.result, 'a');            // the stored report was written first
    assert.equal((await peek(`users/${a.uid}`)).unfinished, 1);
    assert.equal((await peek(`users/${b.uid}`)).unfinished, 1);
    assert.equal((await peek(`users/${b.uid}`)).elo, 1000);
});

test('flow: guests can quick match but it is unranked; a username is required too', async () => {
    const g1 = makeClient('guest1'), g2 = makeClient('guest2');
    g1.uid = await g1.fb.ensureUser(); g2.uid = await g2.fb.ensureUser();
    const [host, joiner, mh] = await pairUp(g1, g2);
    assert.equal(mh.opp, null);
    const o = await host.records.openMatch(true, joiner.uid, 'ABCDE', 0);
    assert.equal(o.ranked, false);
    assert.equal(o.matchId, '');
    assert.match(o.reason, /signed in/i);
    await assert.rejects(host.acct.setName('Guesty'), /Google/);

    const n = await googlePlayer('echo', null);   // Google, no username yet
    const p = await googlePlayer('foxtrot', 'Fox_5');
    const o2 = await n.records.openMatch(true, p.uid, 'ABCDE', 0);
    assert.equal(o2.ranked, false);
    assert.match(o2.reason, /username/i);
    const o3 = await p.records.openMatch(true, g1.uid, 'ABCDE', 0);
    assert.match(o3.reason, /guest/i);
});

test('flow: pair cap makes the 6th match unranked; renaming early is refused politely', async () => {
    const a = await googlePlayer('golf', 'Golf_6');
    const b = await googlePlayer('hotel', 'Hotel_7');
    await seed(`pairs/${[a.uid, b.uid].sort().join('_')}`, { windowStart: Timestamp.fromMillis(Date.now() - 3600000), count: 5 });
    const o = await a.records.openMatch(true, b.uid, 'ABCDE', 0);
    assert.equal(o.ranked, false);
    assert.match(o.reason, /5 ranked/);
    await assert.rejects(a.acct.setName('Golf_new'), /change your username again/);
    await assert.rejects(a.acct.setName('no way!'), /3-16/);
});

test('flow: stop() during start leaves no ticket and fires no callback; start may follow', async () => {
    const a = makeClient('india');
    a.uid = await a.fb.ensureUser();
    for (const delay of [0, 5, 30, 120]) {
        const p = a.queue.start('$dotnet', 'b1', []);
        await sleep(delay);
        await a.queue.stop();
        await p;
        await sleep(300);
        assert.equal(await peek(`queue/${a.uid}`), null, `ticket left after stop at ${delay} ms`);
    }
    await a.queue.start('$dotnet', 'b1', []);
    assert.ok(await peek(`queue/${a.uid}`));
    await a.queue.start('$dotnet', 'b1', []);          // restart replaces it
    assert.equal((await peekAll('queue')).length, 1);
    await a.queue.stop();
    assert.equal(await peek(`queue/${a.uid}`), null);
    assert.equal(a.events.filter((e) => e.name === 'OnQueueMatched' || e.name === 'OnQueueError').length, 0);
});

test('flow: skipUids and build mismatch keep players apart; a third player still matches', async () => {
    const a = makeClient('juliet'), b = makeClient('kilo'), c = makeClient('lima');
    a.uid = await a.fb.ensureUser(); b.uid = await b.fb.ensureUser(); c.uid = await c.fb.ensureUser();
    await a.queue.start('$dotnet', 'b1', [b.uid]);
    await b.queue.start('$dotnet', 'b1', [a.uid]);
    await c.queue.start('$dotnet', 'b2', []);            // other build
    await sleep(1500);
    assert.equal([a, b, c].flatMap((x) => x.events).filter((e) => e.name === 'OnQueueMatched').length, 0);
    const d = makeClient('mike');
    d.uid = await d.fb.ensureUser();
    await d.queue.start('$dotnet', 'b1', []);
    const md = await d.waitEvent('OnQueueMatched', 5000);
    assert.ok([a.uid, b.uid].includes(md.oppUid));
    assert.equal(md.isHost, true);
    assert.equal(c.events.length, 0);
});

test('flow: simultaneous arrivals always resolve to one pair', async () => {
    for (let i = 0; i < 3; i++) {
        await env.clearFirestore();
        const x = makeClient(`x${i}`), y = makeClient(`y${i}`);
        x.uid = await x.fb.ensureUser(); y.uid = await y.fb.ensureUser();
        await pairUp(x, y);
        const tx = await peek(`queue/${x.uid}`), ty = await peek(`queue/${y.uid}`);
        assert.equal(tx.claimedBy, y.uid);
        assert.equal(ty.claimedBy, x.uid);
        await x.close(); await y.close();
    }
});

test('flow: old invite rooms still work without signing in', async () => {
    const h = makeClient('november'), j = makeClient('oscar');
    const code = await h.signal.createRoom('OLD-OFFER');
    const room = await peek(`rooms/${code}`);
    assert.equal(room.by, undefined);
    assert.equal(await j.signal.fetchOffer(code.toLowerCase()), 'OLD-OFFER');
    const w = h.signal.waitForAnswer(code, 10000);
    await j.signal.postAnswer(code, 'OLD-ANSWER');
    assert.equal(await w, 'OLD-ANSWER');
    assert.equal(await h.call('authUid'), null, 'no sign-in needed');
});

// ── room list (rooms.js) ────────────────────────────────────────────────────
async function guestClient(label) {
    const c = makeClient(label);
    c.uid = await c.fb.ensureUser();
    return c;
}
const lastList = (c) => c.events.filter((e) => e.name === 'OnRoomsList').pop()?.arg;

test('flow: rooms: an open room is listed, claimed, connected privately, and closed', async () => {
    const h = await guestClient('rhost'), j = await guestClient('rjoin');
    const other = await guestClient('rother'), outsider = await guestClient('routsider');
    await h.rooms.open('$dotnet', { name: 'Host 1#AB12', stage: 'garden', build: 'b1', locked: false });
    const doc0 = await peek(`lobby/${h.uid}`);
    assert.deepEqual(Object.keys(doc0).sort(),
        ['beat', 'build', 'claimedBy', 'createdAt', 'expireAt', 'locked', 'name', 'room', 'stage']);

    await j.rooms.startBrowsing('$dotnet', 'b1');
    assert.deepEqual(lastList(j), [{ uid: h.uid, name: 'Host 1#AB12', stage: 'garden', locked: false }]);
    await other.rooms.startBrowsing('$dotnet', 'b2');                  // another build sees nothing
    assert.deepEqual(lastList(other), []);
    await h.rooms.startBrowsing('$dotnet', 'b1');                      // nor does the host see itself
    assert.deepEqual(lastList(h), []);
    await Promise.all([other.rooms.stopBrowsing(), h.rooms.stopBrowsing()]);

    const joined = j.rooms.join(h.uid, 'b1');
    assert.equal(await h.waitEvent('OnRoomGuest', 10000), j.uid);
    await sleep(4500);                                                  // still listed for the claimant, who may rejoin
    assert.deepEqual(lastList(j).map(r => r.uid), [h.uid]);
    await other.rooms.startBrowsing('$dotnet', 'b1');                  // hidden from everyone else
    assert.deepEqual(lastList(other), []);
    await Promise.all([j.rooms.stopBrowsing(), other.rooms.stopBrowsing()]);

    const code = await h.rooms.postOffer('OFFER-BLOB');
    const got = await joined;
    assert.deepEqual(got, { code, offer: 'OFFER-BLOB' });
    assert.equal((await peek(`lobby/${h.uid}`)).room, code);
    assert.equal((await peek(`rooms/${code}`)).for, j.uid);
    await assert.rejects(outsider.signal.fetchOffer(code));            // the code is listable, the offer is not
    const answer = h.signal.waitForAnswer(code, 10000);
    await j.signal.postAnswer(code, 'ANSWER-BLOB');
    assert.equal(await answer, 'ANSWER-BLOB');

    await h.rooms.close();
    assert.equal(await peek(`lobby/${h.uid}`), null);
    assert.equal(h.count('OnRoomGuest'), 1);
    assert.equal(j.count('OnRoomsError'), 0);
});

test('flow: rooms: a locked room is listed but cannot be claimed; refusals are plain', async () => {
    const h = await guestClient('lhost'), j = await guestClient('ljoin');
    await h.rooms.open('$dotnet', { name: 'Locked', stage: 'island', build: 'b1', locked: true });
    await j.rooms.startBrowsing('$dotnet', 'b1');
    assert.deepEqual(lastList(j), [{ uid: h.uid, name: 'Locked', stage: 'island', locked: true }]);
    await j.rooms.stopBrowsing();
    await assert.rejects(j.rooms.join(h.uid, 'b1'), /needs a code/);
    await assert.rejects(j.rooms.join(h.uid, 'b2'), /needs a code|different version/);
    await assert.rejects(h.rooms.join(h.uid, 'b1'), /your own/);
    await assert.rejects(j.rooms.join('nobodyhere', 'b1'), /gone/);
    assert.equal((await peek(`lobby/${h.uid}`)).claimedBy, null);
    assert.equal(h.count('OnRoomGuest'), 0);
    // open() replaces the listing; a bad stage is refused before writing
    await assert.rejects(h.rooms.open('$dotnet', { name: 'x', stage: 'Bad Stage', build: 'b1' }));
    assert.equal(await peek(`lobby/${h.uid}`), null);
    await h.rooms.open('$dotnet', { name: 'weird <name>!!', stage: 'garden', build: 'b1', locked: false });
    assert.equal((await peek(`lobby/${h.uid}`)).name, 'weird name');
    await assert.rejects(j.rooms.join(h.uid, 'b2'), /different version/);
});

test('flow: rooms: a claim that goes nowhere is reopened and the next player gets in', async () => {
    const h = await guestClient('ohost'), j1 = await guestClient('ojoin1'), j2 = await guestClient('ojoin2');
    await h.rooms.open('$dotnet', { name: 'Reopen', stage: 'garden', build: 'b1', locked: false });

    // first joiner gives up before the host posts anything
    const first = assert.rejects(j1.rooms.join(h.uid, 'b1'), /cancelled/);
    assert.equal(await h.waitEvent('OnRoomGuest', 10000), j1.uid);
    await j1.rooms.cancelJoin();
    await first;
    await assert.rejects(j2.rooms.join(h.uid, 'b1'), /first/);         // still claimed until the host reopens
    await h.rooms.reopen();
    assert.equal((await peek(`lobby/${h.uid}`)).claimedBy, null);

    // second joiner claims; the host posts a room, then that guest vanishes too
    const second = j2.rooms.join(h.uid, 'b1');
    assert.equal(await h.waitCount('OnRoomGuest', 2, 10000), j2.uid);
    const code = await h.rooms.postOffer('OFFER-2');
    assert.deepEqual(await second, { code, offer: 'OFFER-2' });
    await h.rooms.reopen();
    const after = await peek(`lobby/${h.uid}`);
    assert.equal(after.claimedBy, null);
    assert.equal(after.room, null);
    await sleep(500);
    assert.equal(await peek(`rooms/${code}`), null, 'the abandoned private room is deleted');

    // a joiner the host never answers times out on its own
    const t0 = Date.now();
    await assert.rejects(j1.rooms.join(h.uid, 'b1'), /didn't respond/);
    assert.ok(Date.now() - t0 >= 19000, 'waited about 20 s');
    assert.equal(h.count('OnRoomGuest'), 3);
});

test('flow: rooms: two players claiming at once, exactly one gets the room', async () => {
    for (let round = 0; round < 3; round++) {
        await env.clearFirestore();
        const h = await guestClient(`thost${round}`), x = await guestClient(`tx${round}`), y = await guestClient(`ty${round}`);
        await h.rooms.open('$dotnet', { name: 'Race', stage: 'garden', build: 'b1', locked: false });
        const px = x.rooms.join(h.uid, 'b1').then((v) => ({ ok: true, v }), (e) => ({ ok: false, e }));
        const py = y.rooms.join(h.uid, 'b1').then((v) => ({ ok: true, v }), (e) => ({ ok: false, e }));
        const guestUid = await h.waitEvent('OnRoomGuest', 10000);
        const code = await h.rooms.postOffer('RACE-OFFER');
        const [rx, ry] = await Promise.all([px, py]);
        assert.equal([rx, ry].filter((r) => r.ok).length, 1, `round ${round}`);
        const winner = rx.ok ? x : y, loser = rx.ok ? ry : rx;
        assert.equal(guestUid, winner.uid);
        assert.equal((rx.ok ? rx : ry).v.code, code);
        assert.match(loser.e.message, /first/);
        await sleep(300);
        assert.equal(h.count('OnRoomGuest'), 1);
        await h.close(); await x.close(); await y.close();
    }
});
