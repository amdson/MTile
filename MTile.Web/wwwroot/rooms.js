// Browsable room list over Firestore (no server). Plans/GAMEPLAY_VISUAL_POLISH.md §7E.
//
//   mtileRooms.startBrowsing(ref, build) / stopBrowsing()
//       polls about every 4 s; calls ref.OnRoomsList([{ uid, name, stage, locked }]) (fresh, same
//       build, not mine, not claimed by someone else, newest first; also when empty) or ref.OnRoomsError(message)
//   mtileRooms.open(ref, { name, stage, build, locked })   host: publish / replace my listing + heartbeat;
//       calls ref.OnRoomGuest(guestUid) when someone claims an open room
//   mtileRooms.postOffer(offerBlob) -> code   host: private room for that guest, code put on the listing
//   mtileRooms.reopen()                       host: the guest did not work out; claimable again
//   mtileRooms.close()                        host: remove my listing; safe any time; also on pagehide
//   mtileRooms.join(hostUid, build) -> { code, offer }   joiner: claim an open room, wait for its code
//   mtileRooms.cancelJoin()                   rejects a pending join() with 'cancelled'
//
// lobby/{uid} is listable, so it holds only { name, stage, locked, build, createdAt, beat, expireAt,
// claimedBy, room }: never an offer (IP addresses) and never a locked room's code. An open room's
// code goes on the listing only after a joiner claimed it, and the room itself is private to the
// host and that joiner (rooms/{code} with by/for), exactly as quick match does. A locked room is
// never claimed: the joiner types the code and uses mtileSignal's invite flow.
// The rules (firestore.rules, lobby) enforce the same, so of two claims exactly one commits.
(function () {
    'use strict';

    var FRESH_MS = 25000;          // rules refuse claims after 30 s; the margin absorbs clock error
    var STALE_MS = 150000;         // rules let anyone delete a listing whose beat is > 2 min old
    var BEAT_MS = 10000;
    var BEAT_JITTER_MS = 2000;
    var POLL_MS = 4000;
    var LISTING_TTL_MS = 3600 * 1000;
    var JOIN_WAIT_MS = 20000;
    var CODE_RE = /^[A-Z0-9]{4,8}$/;
    var STAGE_RE = /^[a-z0-9_]{1,24}$/;

    var offset = 0;                // server time minus local time, best estimate so far
    var host = null;               // the live hosting session, or null
    var browse = null;             // the live browsing session, or null
    var joining = null;            // the live join, or null
    var lastClose = Promise.resolve();

    function millis(ts) { return ts && typeof ts.toMillis === 'function' ? ts.toMillis() : 0; }
    function serverNow() { return Date.now() + offset; }
    function friendly(e, fallback) {
        return window.mtileFirebase ? window.mtileFirebase.friendlyError(e, fallback) : e;
    }
    function message(e, fallback) {
        var f = friendly(e, fallback);
        return (f && f.message) || fallback;
    }
    function invoke(ref, method, arg) {
        if (!ref) return;
        try {
            ref.invokeMethodAsync(method, arg).catch(function (e) {
                console.warn('mtileRooms: ' + method + ' failed', e);
            });
        } catch (e) { console.warn('mtileRooms: ' + method + ' failed', e); }
    }
    function abort(why) { var e = new Error(why); e.mtileAbort = true; return e; }

    function cleanName(raw) {
        var n = String(raw || '').replace(/[^A-Za-z0-9_# ]/g, '').replace(/\s+/g, ' ').trim().slice(0, 24).trim();
        return n || 'Player';
    }

    // ── browsing ─────────────────────────────────────────────────────────────────
    function browsingLive(b) { return !!b && b === browse && !b.dead; }

    async function poll(b) {
        var f = b.f;
        var snap = await f.getDocs(f.query(f.collection(f.db, 'lobby'), f.orderBy('beat', 'desc'), f.limit(20)));
        if (!browsingLive(b)) return;
        var rows = [];
        var newest = 0;
        snap.forEach(function (doc) { newest = Math.max(newest, millis(doc.data().beat)); });
        // No beat can be in the server's future: a clock running behind is corrected here.
        if (newest > serverNow()) offset = newest - Date.now();
        var stale = [];
        snap.forEach(function (doc) {
            var d = doc.data();
            var beat = millis(d.beat);
            if (beat && beat < serverNow() - STALE_MS && doc.id !== b.uid) stale.push(doc.ref);
            if (doc.id === b.uid || d.build !== b.build) return;
            if (d.claimedBy != null && d.claimedBy !== b.uid) return;   // mine: I backed out, may rejoin
            if (!beat || beat <= serverNow() - FRESH_MS) return;
            rows.push({ uid: doc.id, name: String(d.name || ''), stage: String(d.stage || ''),
                        locked: d.locked === true, since: millis(d.createdAt) });
        });
        rows.sort(function (x, y) { return y.since - x.since; });
        b.failed = false;
        invoke(b.ref, 'OnRoomsList', rows.map(function (r) {
            return { uid: r.uid, name: r.name, stage: r.stage, locked: r.locked };
        }));
        // Opportunistic cleanup (the rules allow it after 2 minutes without a heartbeat).
        stale.slice(0, 3).forEach(function (r) { f.deleteDoc(r).catch(function () { }); });
    }

    function schedulePoll(b) {
        if (!browsingLive(b)) return;
        b.timer = setTimeout(async function () {
            b.timer = null;
            if (!browsingLive(b)) return;
            try { await poll(b); }
            catch (e) { browseFailed(b, e); }
            schedulePoll(b);
        }, POLL_MS);
    }

    function browseFailed(b, e) {
        if (!browsingLive(b)) return;
        console.warn('mtileRooms: list failed', e);
        if (b.failed) return;           // report once until a list succeeds again
        b.failed = true;
        var msg = e && e.code === 'permission-denied'
            ? 'The room list isn\'t available yet.'
            : message(e, 'Couldn\'t load the room list.');
        invoke(b.ref, 'OnRoomsError', msg);
    }

    async function startBrowsing(ref, build) {
        stopBrowsing();
        var b = { ref: ref || null, build: String(build || 'unknown').slice(0, 64), f: null, uid: null,
                  timer: null, dead: false, failed: false };
        browse = b;
        try {
            var f = await window.mtileFirebase.ensure();
            if (!browsingLive(b)) return;
            var uid = await window.mtileFirebase.ensureUser();
            if (!browsingLive(b)) return;
            b.f = f; b.uid = uid;
            await poll(b);
        } catch (e) {
            browseFailed(b, e);
            if (!b.f) { if (browsingLive(b)) { browse = null; b.dead = true; } return; }
        }
        schedulePoll(b);
    }

    function stopBrowsing() {
        var b = browse;
        browse = null;
        if (!b) return;
        b.dead = true;
        if (b.timer) { clearTimeout(b.timer); b.timer = null; }
    }

    // ── hosting ──────────────────────────────────────────────────────────────────
    function hostLive(s) { return !!s && s === host && !s.dead; }

    function listingData(s) {
        var f = s.f;
        return {
            name: s.name, stage: s.stage, locked: s.locked, build: s.build,
            createdAt: f.serverTimestamp(),
            beat: f.serverTimestamp(),
            expireAt: f.Timestamp.fromMillis(Date.now() + LISTING_TTL_MS),
            claimedBy: null,
            room: null,
        };
    }

    async function postListing(s) {
        var f = s.f;
        s.posting = true;
        try {
            var t0 = Date.now();
            await f.setDoc(s.ref, listingData(s));
            var t1 = Date.now();
            var snap = await f.getDoc(s.ref);
            var beat = snap.exists() ? millis(snap.data().beat) : 0;
            if (beat) offset = beat - (t0 + t1) / 2;
        } finally {
            s.posting = false;
        }
    }

    function onOwn(s, snap) {
        if (!hostLive(s)) return;
        if (!snap.exists()) {
            // Swept as stale (this tab slept): put it back, unless a guest is mid-connection.
            if (!s.guest && !s.posting && !snap.metadata.hasPendingWrites) {
                postListing(s).catch(function (e) { console.warn('mtileRooms: repost failed', e); });
            }
            return;
        }
        var d = snap.data();
        s.last = d;
        if (!snap.metadata.hasPendingWrites && millis(d.beat)) offset = millis(d.beat) - Date.now();
        checkGuest(s);
    }

    function checkGuest(s) {
        var d = s.last;
        if (!hostLive(s) || !d || !d.claimedBy || s.guest || s.locked) return;
        if (s.reopening && d.claimedBy === s.reopening) return;   // the old claim, about to clear
        s.guest = String(d.claimedBy);
        invoke(s.ref0, 'OnRoomGuest', s.guest);
    }

    function scheduleBeat(s) {
        if (!hostLive(s)) return;
        s.timer = setTimeout(async function () {
            s.timer = null;
            if (!hostLive(s)) return;
            try {
                await s.f.updateDoc(s.ref, { beat: s.f.serverTimestamp(),
                                             expireAt: s.f.Timestamp.fromMillis(Date.now() + LISTING_TTL_MS) });
            } catch (e) {
                if (hostLive(s) && !s.guest && !s.posting) {
                    try { await postListing(s); } catch (e2) { console.warn('mtileRooms: repost failed', e2); }
                }
            }
            scheduleBeat(s);
        }, BEAT_MS + Math.floor(Math.random() * BEAT_JITTER_MS));
    }

    async function open(ref, opts) {
        await close();
        opts = opts || {};
        var stage = String(opts.stage || '');
        if (!STAGE_RE.test(stage)) throw new Error('That stage can\'t be hosted.');
        var s = {
            ref0: ref || null, name: cleanName(opts.name), stage: stage, locked: opts.locked === true,
            build: String(opts.build || 'unknown').slice(0, 64),
            f: null, uid: null, ref: null, guest: null, room: null, last: null, reopening: null,
            timer: null, unsub: null, dead: false, posting: false,
        };
        host = s;
        try {
            var f = await window.mtileFirebase.ensure();
            if (!hostLive(s)) throw new Error('cancelled');
            var uid = await window.mtileFirebase.ensureUser();
            if (!hostLive(s)) throw new Error('cancelled');
            s.f = f; s.uid = uid; s.ref = f.doc(f.db, 'lobby', uid);
            // A listing left by a crashed tab may be claimed; always start from a fresh one.
            try { await f.deleteDoc(s.ref); } catch (e) { }
            if (!hostLive(s)) throw new Error('cancelled');
            await postListing(s);
            if (!hostLive(s)) { f.deleteDoc(s.ref).catch(function () { }); throw new Error('cancelled'); }
            s.unsub = f.onSnapshot(s.ref, function (snap) { onOwn(s, snap); },
                function (err) { console.warn('mtileRooms: listing listener failed', err); });
            scheduleBeat(s);
        } catch (e) {
            if (hostLive(s)) close();
            if (e && e.message === 'cancelled') throw e;
            throw friendly(e, 'Couldn\'t create the room.');
        }
    }

    async function postOffer(offerBlob) {
        var s = host;
        if (!hostLive(s) || !s.guest) throw new Error('Nobody is joining this room.');
        var guest = s.guest;
        var code = null;
        try {
            code = await window.mtileSignal.createRoom(offerBlob, { by: s.uid, 'for': guest });
            if (!hostLive(s) || s.guest !== guest) throw new Error('cancelled');
            await s.f.updateDoc(s.ref, { room: code });
        } catch (e) {
            if (code) deleteRoom(code);
            if (!hostLive(s) || s.guest !== guest || (e && e.message === 'cancelled')) throw new Error('cancelled');
            throw friendly(e, 'The other player left before the match could start.');
        }
        s.room = code;
        return code;
    }

    async function reopen() {
        var s = host;
        if (!hostLive(s)) return;
        var room = s.room;
        s.room = null;
        if (room) deleteRoom(room);
        s.reopening = s.guest;
        s.guest = null;
        try {
            await s.f.updateDoc(s.ref, { claimedBy: null, room: null, beat: s.f.serverTimestamp(),
                                         expireAt: s.f.Timestamp.fromMillis(Date.now() + LISTING_TTL_MS) });
        } catch (e) {
            if (!hostLive(s)) return;
            // The listing is gone (swept while we waited): post a fresh one.
            try { await postListing(s); }
            catch (e2) { throw friendly(e2, 'Couldn\'t reopen the room.'); }
            finally { s.reopening = null; }
            return;
        }
        s.reopening = null;
        checkGuest(s);   // someone may have claimed it while the write was in flight
    }

    function close() {
        var s = host;
        host = null;
        if (!s) return lastClose;
        s.dead = true;
        if (s.timer) { clearTimeout(s.timer); s.timer = null; }
        if (s.unsub) { s.unsub(); s.unsub = null; }
        if (s.f && s.ref) lastClose = s.f.deleteDoc(s.ref).catch(function () { });
        return lastClose;
    }

    async function deleteRoom(code) {
        try {
            var f = await window.mtileFirebase.ensure();
            await f.deleteDoc(f.doc(f.db, 'rooms', code));
        } catch (e) { /* best effort: the host may always delete its own */ }
    }

    // ── joining ──────────────────────────────────────────────────────────────────
    function join(hostUid, build) {
        cancelJoin();
        var j = { dead: false, unsub: null, timer: null, settle: null };
        joining = j;
        var p = new Promise(function (resolve, reject) {
            j.settle = function (err, value) {
                if (j.dead) return;
                j.dead = true;
                if (joining === j) joining = null;
                if (j.timer) { clearTimeout(j.timer); j.timer = null; }
                if (j.unsub) { j.unsub(); j.unsub = null; }
                if (err) reject(err); else resolve(value);
            };
        });
        run(j, String(hostUid || ''), String(build || 'unknown').slice(0, 64));
        return p;
    }

    async function run(j, hostUid, build) {
        try {
            var f = await window.mtileFirebase.ensure();
            if (j.dead) return;
            var me = await window.mtileFirebase.ensureUser();
            if (j.dead) return;
            if (!hostUid || hostUid.indexOf('/') >= 0) throw abort('That room is gone.');
            if (hostUid === me) throw abort('That\'s your own room.');
            var ref = f.doc(f.db, 'lobby', hostUid);
            try {
                await f.runTransaction(f.db, async function (tx) {
                    var snap = await tx.get(ref);
                    if (!snap.exists()) throw abort('That room is gone.');
                    var d = snap.data();
                    if (d.locked) throw abort('That room needs a code.');
                    if (d.build !== build) throw abort('That room is on a different version. Reload the page and try again.');
                    if (d.claimedBy === me) return;   // backed out and came back: the claim still stands
                    if (d.claimedBy != null) throw abort('Someone else joined that room first.');
                    // `build` is unchanged, so the rules see a claim only; another build would be refused.
                    tx.update(ref, { claimedBy: me, build: build });
                });
            } catch (e) {
                if (e && e.mtileAbort) throw e;
                if (e && e.code === 'permission-denied') {
                    // A lost race is refused by the rules rather than retried: say which it was.
                    var now = null;
                    try { now = await f.getDoc(ref); } catch (e2) { }
                    if (now && now.exists() && now.data().claimedBy != null && now.data().claimedBy !== me) {
                        throw abort('Someone else joined that room first.');
                    }
                    throw abort('That room is gone.');
                }
                throw e;
            }
            if (j.dead) return;
            j.timer = setTimeout(function () {
                j.settle(new Error('The host didn\'t respond. Try another room.'));
            }, JOIN_WAIT_MS);
            var fetching = false;
            j.unsub = f.onSnapshot(ref, function (snap) {
                if (j.dead || fetching || snap.metadata.fromCache) return;   // a cached copy predates the claim
                if (!snap.exists()) { j.settle(new Error('The host left.')); return; }
                var d = snap.data();
                if (d.claimedBy !== me) { j.settle(new Error('The host left.')); return; }
                if (typeof d.room !== 'string' || !CODE_RE.test(d.room)) return;
                fetching = true;
                var code = d.room;
                window.mtileSignal.fetchOffer(code).then(function (offer) {
                    j.settle(null, { code: code, offer: offer });
                }, function (e) {
                    j.settle(friendly(e, 'Couldn\'t join that room.'));
                });
            }, function (err) {
                j.settle(friendly(err, 'Couldn\'t join that room.'));
            });
        } catch (e) {
            if (j.dead) return;
            if (e && e.mtileAbort) { j.settle(new Error(e.message)); return; }
            j.settle(friendly(e, 'Couldn\'t join that room.'));
        }
    }

    function cancelJoin() {
        var j = joining;
        joining = null;
        if (j && j.settle) j.settle(new Error('cancelled'));
    }

    window.addEventListener('pagehide', function () {
        var s = host;
        if (s && s.f && s.ref) { try { s.f.deleteDoc(s.ref).catch(function () { }); } catch (e) { } }
    });

    window.mtileRooms = {
        startBrowsing: startBrowsing,
        stopBrowsing: stopBrowsing,
        open: open,
        postOffer: postOffer,
        reopen: reopen,
        close: close,
        join: join,
        cancelJoin: cancelJoin,
    };
})();
