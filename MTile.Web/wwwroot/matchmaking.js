// Quick-match queue over Firestore (no server). Plans/QUICK_MATCH_PLAN.md §2, §5.
//
//   mtileQueue.start(dotnetRef, build, skipUids)  posts our ticket, then searches; calls
//       dotnetRef.OnQueueMatched({ isHost, oppUid, opp: ProfileDto|null }) or OnQueueError(message)
//   mtileQueue.hostRoom(offerBlob) -> code     host: private room (by/for), code written to the opponent's ticket
//   mtileQueue.waitForRoom(timeoutMs) -> code  joiner: resolves when the host posts the code
//   mtileQueue.stop()                          deletes our ticket; safe any time; start() may follow
//   mtileQueue.closeRoom(code)                 deletes the room once connected
//
// Protocol: every searcher posts queue/{uid} FIRST, then scans for other fresh unclaimed tickets
// (single-field range query on `beat`, so no composite index), and rescans on every ~10 s
// heartbeat — two players arriving together both see each other on the next beat at worst.
// A claim is ONE transaction that requires the other ticket unclaimed + fresh and ours unclaimed,
// and points both tickets at each other; the claimant is the host. The rules (firestore.rules,
// queue) enforce the same, so of two mutual claims exactly one commits.
// Server times are never compared with the raw local clock: the offset comes from our own
// ticket's server timestamp.
(function () {
    'use strict';

    var FRESH_MS = 25000;          // rules allow 30 s; the margin absorbs the offset estimate
    var STALE_MS = 150000;         // rules let anyone delete a ticket whose beat is > 2 min old
    var BEAT_MS = 10000;
    var BEAT_JITTER_MS = 2000;
    var TICKET_TTL_MS = 3600 * 1000;
    var CODE_RE = /^[A-Z0-9]{4,8}$/;

    var gen = 0;
    var sess = null;               // the live session, or null
    var lastStop = Promise.resolve();

    function live(s) { return !!s && s === sess && !s.dead; }
    function millis(ts) { return ts && typeof ts.toMillis === 'function' ? ts.toMillis() : 0; }
    function serverNow(s) { return Date.now() + s.offset; }
    function friendly(e, fallback) {
        return window.mtileFirebase ? window.mtileFirebase.friendlyError(e, fallback) : e;
    }
    function abort(why) { var e = new Error(why); e.mtileAbort = true; return e; }

    function call(s, method, arg) {
        if (!live(s) || !s.dotnet) return;
        s.dotnet.invokeMethodAsync(method, arg).catch(function (e) {
            console.warn('mtileQueue: ' + method + ' failed', e);
        });
    }

    function fail(s, err, fallback) {
        if (!live(s)) return;
        var msg = friendly(err, fallback).message || fallback;
        call(s, 'OnQueueError', msg);
        stop();
    }

    function ticketData(s) {
        var f = s.f;
        return {
            build: s.build,
            createdAt: f.serverTimestamp(),
            beat: f.serverTimestamp(),
            expireAt: f.Timestamp.fromMillis(Date.now() + TICKET_TTL_MS),
            claimedBy: null,
            room: null,
        };
    }

    async function postTicket(s) {
        var f = s.f;
        s.posting = true;
        try {
            var t0 = Date.now();
            await f.setDoc(s.ref, ticketData(s));
            var t1 = Date.now();
            var snap = await f.getDoc(s.ref);
            var beat = snap.exists() ? millis(snap.data().beat) : 0;
            if (beat) s.offset = beat - (t0 + t1) / 2;
        } finally {
            s.posting = false;
        }
    }

    function onOwn(s, snap) {
        if (!live(s)) return;
        if (!snap.exists()) {
            s.lastOwn = null;
            if (s.matched) {
                if (!s.matched.isHost) rejectRoom(s, new Error('The match was cancelled. Searching again.'));
            } else if (!s.posting && !snap.metadata.hasPendingWrites) {
                // Someone cleared it as stale (e.g. this tab was asleep): put it back.
                postTicket(s).catch(function (e) { fail(s, e, 'Lost your place in the queue.'); });
            }
            return;
        }
        var d = snap.data();
        s.lastOwn = d;
        if (!snap.metadata.hasPendingWrites && millis(d.beat)) s.offset = millis(d.beat) - Date.now();
        if (d.claimedBy && !s.matched && d.claimedBy !== s.claiming) {
            matched(s, false, String(d.claimedBy));
        }
        if (s.matched && !s.matched.isHost && typeof d.room === 'string' && CODE_RE.test(d.room)) {
            s.room = d.room;
            if (s.roomWaiter) s.roomWaiter.resolve(d.room);
        }
    }

    async function matched(s, isHost, oppUid) {
        if (!live(s) || s.matched) return;
        s.matched = { isHost: isHost, oppUid: oppUid };
        var opp = null;
        if (window.mtileAccount) {
            try { opp = await window.mtileAccount.getProfile(oppUid); } catch (e) { opp = null; }
        }
        call(s, 'OnQueueMatched', { isHost: isHost, oppUid: oppUid, opp: opp });
    }

    async function tryClaim(s, oppUid) {
        var f = s.f;
        var oppRef = f.doc(f.db, 'queue', oppUid);
        s.claiming = oppUid;
        try {
            await f.runTransaction(f.db, async function (tx) {
                var own = await tx.get(s.ref);
                var other = await tx.get(oppRef);
                if (!own.exists() || own.data().claimedBy != null) throw abort('self-claimed');
                if (!other.exists()) throw abort('gone');
                var od = other.data();
                if (od.claimedBy != null || od.build !== s.build) throw abort('taken');
                if (millis(od.beat) <= serverNow(s) - FRESH_MS) throw abort('stale');
                tx.update(oppRef, { claimedBy: s.uid });
                tx.update(s.ref, { claimedBy: oppUid });
            });
        } catch (e) {
            s.claiming = null;
            // Losing a race is normal (the rules or the transaction refuse a taken ticket).
            if (e && !e.mtileAbort && ['permission-denied', 'aborted', 'failed-precondition'].indexOf(e.code) < 0) {
                console.warn('mtileQueue: claim failed', e);
            }
            // Lost a mutual claim: the winner's write already pointed our ticket at it.
            if (live(s) && !s.matched && s.lastOwn && s.lastOwn.claimedBy) {
                matched(s, false, String(s.lastOwn.claimedBy));
                return true;
            }
            return false;
        }
        s.claiming = null;
        if (live(s)) matched(s, true, oppUid);
        return true;   // claimed (even if stop() came meanwhile: the opponent's wait times out)
    }

    async function scan(s) {
        if (!live(s) || s.matched || s.scanning) return;
        s.scanning = true;
        try {
            var f = s.f;
            var q = f.query(f.collection(f.db, 'queue'),
                f.where('beat', '>', f.Timestamp.fromMillis(serverNow(s) - FRESH_MS)),
                f.orderBy('beat'), f.limit(20));
            var snap = await f.getDocs(q);
            if (!live(s) || s.matched) return;
            var cands = [];
            snap.forEach(function (doc) {
                var d = doc.data();
                if (doc.id === s.uid || s.skip[doc.id]) return;
                if (d.build !== s.build || d.claimedBy != null) return;
                cands.push({ uid: doc.id, since: millis(d.createdAt) });
            });
            cands.sort(function (x, y) { return x.since - y.since; });   // longest wait first
            for (var i = 0; i < cands.length; i++) {
                if (!live(s) || s.matched) return;
                if (await tryClaim(s, cands[i].uid)) return;
            }
        } catch (e) {
            console.warn('mtileQueue: scan failed', e);
        } finally {
            s.scanning = false;
        }
    }

    // Opportunistic cleanup of a few dead tickets (rules allow it once beat is > 2 min old).
    async function sweep(s) {
        try {
            var f = s.f;
            var q = f.query(f.collection(f.db, 'queue'),
                f.where('beat', '<', f.Timestamp.fromMillis(serverNow(s) - STALE_MS)), f.limit(5));
            var snap = await f.getDocs(q);
            snap.forEach(function (doc) {
                if (doc.id !== s.uid) f.deleteDoc(doc.ref).catch(function () { });
            });
        } catch (e) { /* best effort */ }
    }

    function scheduleBeat(s) {
        if (!live(s)) return;
        s.timer = setTimeout(async function () {
            s.timer = null;
            if (!live(s)) return;
            try {
                await s.f.updateDoc(s.ref, { beat: s.f.serverTimestamp() });
            } catch (e) {
                // The ticket was swept while we slept: post a fresh one unless already matched.
                if (live(s) && !s.matched && !s.posting) {
                    try { await postTicket(s); } catch (e2) { console.warn('mtileQueue: repost failed', e2); }
                }
            }
            if (!live(s)) return;
            await scan(s);
            scheduleBeat(s);
        }, BEAT_MS + Math.floor(Math.random() * BEAT_JITTER_MS));
    }

    function rejectRoom(s, err) {
        if (s.roomWaiter) { var w = s.roomWaiter; s.roomWaiter = null; w.reject(err); }
    }

    async function start(dotnetRef, build, skipUids) {
        await stop();
        var s = {
            gen: ++gen, dotnet: dotnetRef || null,
            build: String(build || 'unknown').slice(0, 64),
            skip: {}, offset: 0, f: null, uid: null, ref: null,
            matched: null, claiming: null, lastOwn: null, room: null,
            timer: null, unsub: null, roomWaiter: null, dead: false, posting: false, scanning: false,
        };
        (skipUids || []).forEach(function (u) { s.skip[String(u)] = true; });
        sess = s;
        try {
            var f = await window.mtileFirebase.ensure();
            if (!live(s)) return;
            var uid = await window.mtileFirebase.ensureUser();
            if (!live(s)) return;
            s.f = f; s.uid = uid; s.ref = f.doc(f.db, 'queue', uid);
            // A ticket left by a crashed tab may be claimed; always start from a fresh one.
            try { await f.deleteDoc(s.ref); } catch (e) { }
            if (!live(s)) return;
            await postTicket(s);
            if (!live(s)) { f.deleteDoc(s.ref).catch(function () { }); return; }
            s.unsub = f.onSnapshot(s.ref, function (snap) { onOwn(s, snap); },
                function (err) { console.warn('mtileQueue: ticket listener failed', err); });
            sweep(s);
            await scan(s);
            scheduleBeat(s);
        } catch (e) {
            fail(s, e, 'Couldn\'t start searching.');
        }
    }

    function stop() {
        var s = sess;
        sess = null;
        gen++;
        if (!s) return lastStop;
        s.dead = true;
        if (s.timer) { clearTimeout(s.timer); s.timer = null; }
        if (s.unsub) { s.unsub(); s.unsub = null; }
        rejectRoom(s, new Error('cancelled'));
        if (s.f && s.ref) {
            lastStop = s.f.deleteDoc(s.ref).catch(function () { });
        }
        return lastStop;
    }

    window.addEventListener('pagehide', function () {
        var s = sess;
        if (s && s.f && s.ref) { try { s.f.deleteDoc(s.ref).catch(function () { }); } catch (e) { } }
    });

    window.mtileQueue = {
        start: start,
        stop: stop,

        hostRoom: async function (offerBlob) {
            var s = sess;
            if (!live(s) || !s.matched || !s.matched.isHost) throw new Error('Not hosting a quick match.');
            var opp = s.matched.oppUid;
            var code;
            try {
                code = await window.mtileSignal.createRoom(offerBlob, { by: s.uid, 'for': opp });
                if (!live(s)) throw new Error('cancelled');
                await s.f.updateDoc(s.f.doc(s.f.db, 'queue', opp), { room: code });
            } catch (e) {
                if (code) window.mtileQueue.closeRoom(code);
                if (!live(s) || (e && e.message === 'cancelled')) throw new Error('cancelled');
                throw friendly(e, 'The opponent left before the match could start.');
            }
            if (!live(s)) { window.mtileQueue.closeRoom(code); throw new Error('cancelled'); }
            return code;
        },

        waitForRoom: function (timeoutMs) {
            var s = sess;
            if (!live(s) || !s.matched || s.matched.isHost) {
                return Promise.reject(new Error('Not joining a quick match.'));
            }
            if (s.room) return Promise.resolve(s.room);
            rejectRoom(s, new Error('cancelled'));
            return new Promise(function (resolve, reject) {
                var timer = setTimeout(function () {
                    if (s.roomWaiter === w) s.roomWaiter = null;
                    reject(new Error('Your opponent didn\'t connect in time.'));
                }, timeoutMs || 20000);
                var w = {
                    resolve: function (c) { clearTimeout(timer); if (s.roomWaiter === w) s.roomWaiter = null; resolve(c); },
                    reject: function (e) { clearTimeout(timer); reject(e); },
                };
                s.roomWaiter = w;
            });
        },

        closeRoom: async function (code) {
            var c = window.mtileSignal ? window.mtileSignal.normalizeCode(code) : String(code || '');
            if (!CODE_RE.test(c)) return;
            try {
                var f = await window.mtileFirebase.ensure();
                await f.deleteDoc(f.doc(f.db, 'rooms', c));
            } catch (e) { /* best effort: rules allow it once answered */ }
        },
    };
})();
