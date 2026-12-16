// Firestore signaling for browser-vs-browser PvP: turns the manual blob exchange
// into a short room code (the rtcpvp pattern — the room doc id IS the code).
//
// Room doc schema (collection "rooms", enforced by MTile.Web/firestore.rules):
//   rooms/{CODE} = { offer: <blob>, createdAt: serverTimestamp, expireAt: now+1h }
//   the joiner later adds { answer: <blob> }
// The blobs are mtileRtc.js's non-trickle base64 SDP blobs, unchanged — this file
// only moves them; mtileRtc.js still owns the RTCPeerConnection. The lobby's stage choice
// and build id ride INSIDE the offer blob (mtileRtc.createOffer), so this schema — and the
// deployed firestore.rules — did not change when the stage selector arrived.
//
// Firebase is loaded lazily by firebase.js (dynamic import from the gstatic CDN), so the
// page works fully offline (solo / manual mode) when the CDN or config is unavailable.
// Config lives in firebase-config.js; isConfigured() gates the lobby UI.
// Quick-match rooms (matchmaking.js) add { by, for } uids and are private to those two;
// waitForAnswer / fetchOffer / postAnswer serve both kinds unchanged.
(function () {
    'use strict';

    var ROOM_TTL_MS = 3600 * 1000;
    var DEFAULT_WAIT_MS = 300000;

    // Unambiguous alphabet: no 0/O, 1/I/L.
    var ALPHABET = 'ABCDEFGHJKMNPQRSTUVWXYZ23456789';
    var CODE_LEN = 5;

    var pendingCancel = null; // rejects an in-flight waitForAnswer
    var opSeq = 0;            // bumped on cancel() so in-flight calls know they were cancelled

    // Accepts a raw code ("k7q2m"), formatted code ("K7Q-2M"), or full invite URL
    // ("https://.../mtile/?room=K7Q2M") and returns the cleaned uppercase code.
    function normalizeCode(raw) {
        var s = String(raw || '').trim();
        if (!s) return '';
        var m = s.match(/[?&]room=([A-Za-z0-9]+)/i);
        if (m) s = m[1];
        return s.replace(/[^A-Za-z0-9]/g, '').toUpperCase();
    }

    function makeCode() {
        var out = '';
        var rand = new Uint32Array(CODE_LEN);
        crypto.getRandomValues(rand);
        for (var i = 0; i < CODE_LEN; i++) out += ALPHABET[rand[i] % ALPHABET.length];
        return out;
    }

    function friendlyError(err, fallback) {
        if (err && err.message === 'cancelled') return err;
        if (typeof navigator !== 'undefined' && navigator.onLine === false) {
            return new Error('You\'re offline.');
        }
        var code = err && err.code ? String(err.code) : '';
        var msg = err && err.message ? String(err.message) : '';
        if (code === 'unavailable' || /network|failed to fetch|load failed|offline/i.test(msg)) {
            return new Error('Couldn\'t reach the server. Check your connection.');
        }
        if (code === 'permission-denied') {
            return new Error('That room is taken or has expired.');
        }
        if (code === 'deadline-exceeded') {
            return new Error('The server timed out. Try again.');
        }
        return err instanceof Error ? err : new Error(msg || fallback || 'Signaling error.');
    }

    // The SDK, config and emulator switch live in firebase.js (shared with the quick-match
    // scripts). Invite rooms stay unauthenticated, so they work even before the Anonymous
    // provider is enabled.
    async function ensureFirebase() {
        if (!window.mtileFirebase) throw new Error('firebase.js is not loaded');
        try { return await window.mtileFirebase.ensure(); }
        catch (e) { throw friendlyError(e, 'Could not load room-code service.'); }
    }

    // Shared by createRoom and quick match (matchmaking.js passes extra = { by, for }).
    async function createRoomWith(f, offerBlob, extra, isCancelled) {
        for (var attempt = 0; attempt < 5; attempt++) {
            if (isCancelled()) throw new Error('cancelled');
            var code = makeCode();
            var ref = f.doc(f.db, 'rooms', code);
            var taken = false;
            try { taken = (await f.getDoc(ref)).exists(); }
            catch (e) { if (e && e.code === 'permission-denied') taken = true; else throw e; } // someone's private room
            if (isCancelled()) throw new Error('cancelled');
            if (taken) continue;   // collision — roll again
            var data = {
                offer: String(offerBlob),
                createdAt: f.serverTimestamp(),
                expireAt: f.Timestamp.fromMillis(Date.now() + ROOM_TTL_MS),
            };
            if (extra && extra.by) data.by = String(extra.by);
            if (extra && extra['for']) data['for'] = String(extra['for']);
            await f.setDoc(ref, data);
            if (isCancelled()) throw new Error('cancelled');
            return code;
        }
        throw new Error('Couldn\'t get a room code. Try again.');
    }

    window.mtileSignal = {
        normalizeCode: normalizeCode,

        isConfigured: async function () {
            return !!window.mtileFirebase && window.mtileFirebase.isConfigured();
        },

        // Host: allocate a fresh code and publish the offer. Returns the code.
        createRoom: async function (offerBlob, extra) {
            var myOp = opSeq;
            var f = await ensureFirebase();
            if (myOp !== opSeq) throw new Error('cancelled');
            try {
                return await createRoomWith(f, offerBlob, extra, function () { return myOp !== opSeq; });
            } catch (e) {
                throw friendlyError(e, 'Could not create room.');
            }
        },

        // Host: resolve with the answer blob once the joiner posts it.
        // cancel() (or the timeout) rejects; either way the snapshot listener detaches.
        waitForAnswer: async function (code, timeoutMs) {
            var myOp = opSeq;
            var f = await ensureFirebase();
            if (myOp !== opSeq) throw new Error('cancelled');
            var ref = f.doc(f.db, 'rooms', normalizeCode(code));
            return new Promise(function (resolve, reject) {
                if (myOp !== opSeq) { reject(new Error('cancelled')); return; }
                var done = false, timer = null, unsub = null;
                function finish(fn, arg) {
                    if (done) return;
                    done = true;
                    if (timer !== null) clearTimeout(timer);
                    if (unsub) unsub();
                    if (pendingCancel === cancelFn) pendingCancel = null;
                    fn(arg);
                }
                function cancelFn() { finish(reject, new Error('cancelled')); }
                pendingCancel = cancelFn;

                unsub = f.onSnapshot(ref, function (snap) {
                    var d = snap.data();
                    if (d && d.answer) finish(resolve, String(d.answer));
                }, function (err) { finish(reject, friendlyError(err, 'Lost connection to room server.')); });
                timer = setTimeout(function () {
                    finish(reject, new Error('Nobody joined in time.'));
                }, timeoutMs || DEFAULT_WAIT_MS);
            });
        },

        // Joiner: look up the host's offer blob by code.
        fetchOffer: async function (code) {
            var myOp = opSeq;
            var clean = normalizeCode(code);
            if (clean.length < 4 || clean.length > 8) {
                throw new Error('Room code "' + clean + '" is too short. Codes have 5 characters.');
            }
            var f = await ensureFirebase();
            if (myOp !== opSeq) throw new Error('cancelled');
            var snap;
            try {
                snap = await f.getDoc(f.doc(f.db, 'rooms', clean));
            } catch (e) {
                throw friendlyError(e, 'Could not look up room.');
            }
            if (myOp !== opSeq) throw new Error('cancelled');
            if (!snap.exists()) throw new Error('Room "' + clean + '" doesn\'t exist. Check the code.');
            var d = snap.data() || {};
            // Firestore TTL deletion is async and can lag hours behind expireAt — check client-side too.
            if (d.expireAt && typeof d.expireAt.toMillis === 'function' && d.expireAt.toMillis() < Date.now()) {
                throw new Error('Room "' + clean + '" has expired. Ask for a new one.');
            }
            if (d.answer) throw new Error('Room "' + clean + '" is full.');
            if (typeof d.offer !== 'string' || d.offer.length === 0) {
                throw new Error('Room "' + clean + '" is broken. Ask for a new one.');
            }
            return d.offer;
        },

        // Joiner: publish the answer blob back to the room.
        postAnswer: async function (code, answerBlob) {
            var myOp = opSeq;
            var f = await ensureFirebase();
            if (myOp !== opSeq) throw new Error('cancelled');
            try {
                await f.updateDoc(f.doc(f.db, 'rooms', normalizeCode(code)), { answer: String(answerBlob) });
            } catch (e) {
                throw friendlyError(e, 'Couldn\'t join the room.');
            }
        },

        cancel: function () {
            opSeq++;
            if (pendingCancel) pendingCancel();
        },
    };
})();
