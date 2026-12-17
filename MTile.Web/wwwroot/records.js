// Ranked match records: W/L/D, unfinished count and Elo, settled by the two clients under
// Firestore rules that recompute everything (no server). Plans/QUICK_MATCH_PLAN.md §2-3, §5.
//
//   mtileRecords.openMatch(isHost, oppUid, code, round) -> OpenMatchDto { matchId, ranked, reason }
//   mtileRecords.report(matchId, result, kosA, kosB, endFrame, checksumHex) -> SettleDto
//   mtileRecords.settlePending()   on lobby load: finishes old matches remembered in localStorage
//
// SettleDto { outcome: 'a'|'b'|'draw'|'pending', eloBefore, eloAfter, account: AccountDto }
// a = host (P1), b = joiner (P2). result is 'a' | 'b' | 'draw' as seen by this client.
//
// Outcome rules (mirrored by firestore.rules, matches): a loss counts when the LOSER reports
// it; a draw needs both reports with equal endFrame + checksum; a winner-only or conflicting
// report is not a result, and 10 minutes after joining either player may settle it as
// 'unfinished'. Settling is one transaction over both users, the match and the pair counter.
(function () {
    'use strict';

    var START_ELO = 1000;
    var PAIR_CAP = 5;
    var DAY_MS = 24 * 3600 * 1000;
    // Generous: the other browser may be frozen starting the game, and nothing waits on this.
    var HOST_JOIN_WAIT_MS = 45000;   // host waits this long for the joiner's joinedAt
    var JOINER_DOC_WAIT_MS = 30000;  // joiner waits this long for the host's match doc
    var REPORT_WAIT_MS = 8000;       // report() resolves 'pending' after this
    var JOINER_STAGGER_MS = 1500;    // host settles first; the joiner only if the host has not
    var UNFINISHED_MS = 10 * 60 * 1000 + 15000;
    var FORGET_MS = 7 * DAY_MS;
    var CODE_RE = /^[A-Z0-9]{4,8}$/;
    var HEX_RE = /^[0-9a-f]{1,16}$/;

    function fb() { return window.mtileFirebase.ensure(); }
    function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
    function millis(ts) { return ts && typeof ts.toMillis === 'function' ? ts.toMillis() : 0; }
    function unranked(reason) { return { matchId: '', ranked: false, reason: reason }; }
    function pairId(x, y) { return x < y ? x + '_' + y : y + '_' + x; }
    function int(v, lo, hi) {
        var n = Math.floor(Number(v));
        if (!isFinite(n)) n = lo;
        return Math.max(lo, Math.min(hi, n));
    }
    function hex(h) {
        var s = String(h == null ? '' : h).trim().toLowerCase().replace(/^0x/, '').replace(/^0+(?=.)/, '');
        return HEX_RE.test(s) ? s : '0';
    }

    // ── confirmed outcome (same as the rules) ───────────────────────────────────
    function aWins(d) { return !!d.rb && d.rb.result === 'a' && !(d.ra && d.ra.result === 'b'); }
    function bWins(d) { return !!d.ra && d.ra.result === 'b' && !(d.rb && d.rb.result === 'a'); }
    function drawn(d) {
        return !!d.ra && !!d.rb && d.ra.result === 'draw' && d.rb.result === 'draw'
            && d.ra.endFrame === d.rb.endFrame && d.ra.checksum === d.rb.checksum;
    }
    function decide(d) {
        if (aWins(d)) return 'a';
        if (bWins(d)) return 'b';
        if (drawn(d)) return 'draw';
        return null;
    }

    // ── Elo (plan §1): K 40 for the first 10 counted games, then 24 ─────────────
    function expected(r, o) { return 1 / (1 + Math.pow(10, (o - r) / 400)); }
    function kOf(u) { return (u.wins + u.losses + u.draws) < 10 ? 40 : 24; }
    function newElo(u, opp, score) { return Math.round(u.elo + kOf(u) * (score - expected(u.elo, opp.elo))); }

    // ── localStorage: matches this client opened, per uid ───────────────────────
    function storeKey(uid) { return 'mtileMatches.' + uid; }
    function loadAll(uid) {
        try {
            var o = JSON.parse(localStorage.getItem(storeKey(uid)) || '{}');
            return o && typeof o === 'object' ? o : {};
        } catch (e) { return {}; }
    }
    function saveAll(uid, all) {
        try { localStorage.setItem(storeKey(uid), JSON.stringify(all)); } catch (e) { }
    }
    function remember(uid, entry) { var all = loadAll(uid); all[entry.id] = entry; saveAll(uid, all); }
    function forget(uid, id) { var all = loadAll(uid); delete all[id]; saveAll(uid, all); }

    async function googleUid(f) {
        if (typeof f.auth.authStateReady === 'function') await f.auth.authStateReady();
        var u = f.auth.currentUser;
        return u && !u.isAnonymous ? u.uid : null;
    }

    async function myAccount() {
        if (window.mtileAccount && window.mtileAccount._refresh) {
            try { return await window.mtileAccount._refresh(); } catch (e) { }
        }
        return window.mtileAccount ? window.mtileAccount.current() : null;
    }

    // Resolve with the first snapshot of ref satisfying pred, or null after ms.
    function waitFor(f, ref, pred, ms) {
        return new Promise(function (resolve) {
            var done = false, unsub = null;
            var timer = setTimeout(function () { finish(null); }, ms);
            function finish(v) {
                if (done) return;
                done = true;
                clearTimeout(timer);
                if (unsub) unsub();
                resolve(v);
            }
            unsub = f.onSnapshot(ref, function (snap) {
                if (pred(snap)) finish(snap);
            }, function () { finish(null); });
            if (done && unsub) unsub();
        });
    }

    // One transaction: both users, the match, and (for a counted result) the pair counter.
    // want = 'auto' settles a confirmed result only; 'unfinished' falls back to unfinished.
    // Returns the settled value, or null when nothing is settleable yet.
    async function settle(f, id, want, flipWindow) {
        return f.runTransaction(f.db, async function (tx) {
            var mRef = f.doc(f.db, 'matches', id);
            var m = await tx.get(mRef);
            if (!m.exists()) { var g = new Error('match gone'); g.mtileGone = true; throw g; }
            var d = m.data();
            if (d.settled) return d.settled;
            var outcome = decide(d) || (want === 'unfinished' ? 'unfinished' : null);
            if (!outcome) return null;
            var aRef = f.doc(f.db, 'users', d.a), bRef = f.doc(f.db, 'users', d.b);
            var ua = await tx.get(aRef), ub = await tx.get(bRef);
            if (!ua.exists() || !ub.exists()) { var x = new Error('player deleted'); x.mtileGone = true; throw x; }
            var A = ua.data(), B = ub.data();
            var counted = outcome !== 'unfinished';
            var pRef = f.doc(f.db, 'pairs', pairId(d.a, d.b));
            var p = counted ? await tx.get(pRef) : null;

            var a1 = { wins: A.wins, losses: A.losses, draws: A.draws, unfinished: A.unfinished, elo: A.elo, lastMatch: id };
            var b1 = { wins: B.wins, losses: B.losses, draws: B.draws, unfinished: B.unfinished, elo: B.elo, lastMatch: id };
            if (outcome === 'unfinished') { a1.unfinished++; b1.unfinished++; }
            else {
                var sa = outcome === 'a' ? 1 : outcome === 'b' ? 0 : 0.5;
                a1.elo = newElo(A, B, sa);
                b1.elo = newElo(B, A, 1 - sa);
                if (outcome === 'a') { a1.wins++; b1.losses++; }
                else if (outcome === 'b') { a1.losses++; b1.wins++; }
                else { a1.draws++; b1.draws++; }
            }
            tx.update(aRef, a1);
            tx.update(bRef, b1);
            tx.update(mRef, { settled: outcome });
            if (counted) {
                // Window choice by the local clock; the rules decide with server time, so a
                // denied attempt is retried once with the other choice (flipWindow).
                var pd = p.exists() ? p.data() : null;
                var expired = !pd || millis(pd.windowStart) <= Date.now() - DAY_MS;
                if (flipWindow && pd) expired = !expired;
                if (expired) tx.set(pRef, { windowStart: f.serverTimestamp(), count: 1 });
                else tx.update(pRef, { count: pd.count + 1 });
            }
            return outcome;
        });
    }

    async function settleWithRetry(f, id, want) {
        try { return await settle(f, id, want, false); }
        catch (e) {
            if (e && e.code === 'permission-denied') return settle(f, id, want, true);
            throw e;
        }
    }

    async function writeReport(f, id, isA, rep) {
        var field = isA ? 'ra' : 'rb';
        var upd = {};
        upd[field] = rep;
        try {
            await f.updateDoc(f.doc(f.db, 'matches', id), upd);
            return true;
        } catch (e) {
            // Write-once: fine if it is already there; otherwise (e.g. under 20 s after joining)
            // settlePending retries later.
            try {
                var snap = await f.getDoc(f.doc(f.db, 'matches', id));
                if (snap.exists() && snap.data()[field]) return true;
            } catch (e2) { }
            console.warn('mtileRecords: report not accepted', e);
            return false;
        }
    }

    window.mtileRecords = {
        openMatch: async function (isHost, oppUid, code, round) {
            var f;
            try { f = await fb(); } catch (e) { return unranked('Unranked: couldn\'t reach the server.'); }
            try {
                var me = await googleUid(f);
                if (!me) return unranked('Unranked: you\'re not signed in.');
                var opp = String(oppUid || '');
                var c = String(code || '').toUpperCase();
                var r = int(round, 0, 9999);
                if (!opp || opp === me || opp.indexOf('/') >= 0 || !CODE_RE.test(c)) {
                    return unranked('Unranked: this match could not be identified.');
                }
                var prof = window.mtileAccount ? window.mtileAccount._profileFrom : null;
                var mine = await f.getDoc(f.doc(f.db, 'users', me));
                if (!mine.exists() || (prof && !prof(me, mine.data()))) {
                    return unranked('Unranked: you need a username.');
                }
                var theirs = await f.getDoc(f.doc(f.db, 'users', opp));
                if (!theirs.exists() || (prof && !prof(opp, theirs.data()))) {
                    return unranked('Unranked: your opponent is a guest.');
                }
                var pair = await f.getDoc(f.doc(f.db, 'pairs', pairId(me, opp)));
                if (pair.exists()) {
                    var pd = pair.data();
                    if (pd.count >= PAIR_CAP && millis(pd.windowStart) > Date.now() - DAY_MS) {
                        return unranked('Unranked: you two already played ' + PAIR_CAP + ' ranked matches today.');
                    }
                }
                var a = isHost ? me : opp, b = isHost ? opp : me;
                var id = a + '_' + c + '_' + r;
                var ref = f.doc(f.db, 'matches', id);
                var entry = { id: id, a: a, b: b, isA: !!isHost, openedAt: Date.now(),
                              eloBefore: Math.round(Number(mine.data().elo)) || START_ELO, report: null };
                if (isHost) {
                    await f.setDoc(ref, { a: a, b: b, createdAt: f.serverTimestamp() });
                    remember(me, entry);
                    var joined = await waitFor(f, ref, function (s) {
                        return s.exists() && !!s.data().joinedAt && !s.metadata.hasPendingWrites;
                    }, HOST_JOIN_WAIT_MS);
                    if (!joined) return unranked('Unranked: your opponent could not confirm the match.');
                } else {
                    var opened = await waitFor(f, ref, function (s) { return s.exists(); }, JOINER_DOC_WAIT_MS);
                    if (!opened) return unranked('Unranked: the host could not open a ranked match.');
                    var od = opened.data();
                    if (od.a !== a || od.b !== b) return unranked('Unranked: this match could not be identified.');
                    await f.updateDoc(ref, { joinedAt: f.serverTimestamp() });
                    remember(me, entry);
                }
                return { matchId: id, ranked: true, reason: '' };
            } catch (e) {
                console.warn('mtileRecords: openMatch failed', e);
                return unranked(e && e.code === 'permission-denied'
                    ? 'Unranked: the server did not accept this match.'
                    : 'Unranked: couldn\'t reach the server.');
            }
        },

        report: async function (matchId, result, kosA, kosB, endFrame, checksumHex) {
            var f = await fb();
            var me = await googleUid(f);
            var acct = await myAccount();
            var elo = acct ? acct.elo : START_ELO;
            var pending = { outcome: 'pending', eloBefore: elo, eloAfter: elo, account: acct };
            if (!matchId || !me) return pending;
            var all = loadAll(me);
            var entry = all[matchId];
            if (!entry) return pending;   // not a match this client opened as ranked
            pending.eloBefore = entry.eloBefore;

            var rep = {
                result: (result === 'a' || result === 'b') ? result : 'draw',
                kosA: int(kosA, 0, 99), kosB: int(kosB, 0, 99),
                endFrame: int(endFrame, 0, 100000000), checksum: hex(checksumHex),
            };
            entry.report = rep;
            remember(me, entry);

            var startedAt = Date.now();
            await writeReport(f, matchId, entry.isA, rep);
            var ref = f.doc(f.db, 'matches', matchId);
            if (!entry.isA) await sleep(JOINER_STAGGER_MS);

            var outcome = null;
            while (Date.now() - startedAt < REPORT_WAIT_MS) {
                try {
                    var snap = await f.getDoc(ref);
                    if (!snap.exists()) break;
                    var d = snap.data();
                    if (d.settled) { outcome = d.settled; break; }
                    if (decide(d)) {
                        outcome = await settleWithRetry(f, matchId, 'auto');
                        if (outcome) break;
                    }
                } catch (e) {
                    if (e && e.mtileGone) { forget(me, matchId); break; }
                    console.warn('mtileRecords: settle attempt failed', e);
                }
                var left = REPORT_WAIT_MS - (Date.now() - startedAt);
                if (left <= 0) break;
                await waitFor(f, ref, function (s) {
                    if (!s.exists() || s.metadata.hasPendingWrites) return false;
                    var x = s.data();
                    return !!x.settled || !!decide(x);
                }, Math.min(left, 3000));
            }
            if (!outcome || outcome === 'unfinished') {
                if (outcome === 'unfinished') forget(me, matchId);
                return Object.assign(pending, { outcome: 'pending', account: await myAccount() });
            }
            forget(me, matchId);
            acct = await myAccount();
            return { outcome: outcome, eloBefore: entry.eloBefore, eloAfter: acct ? acct.elo : entry.eloBefore, account: acct };
        },

        settlePending: async function () {
            var f;
            try { f = await fb(); } catch (e) { return 0; }
            var me = await googleUid(f);
            if (!me) return 0;
            var all = loadAll(me);
            var done = 0;
            var ids = Object.keys(all);
            for (var i = 0; i < ids.length; i++) {
                var id = ids[i], entry = all[id];
                var age = Date.now() - (Number(entry && entry.openedAt) || 0);
                if (!entry || typeof entry.id !== 'string' || age > FORGET_MS) { forget(me, id); continue; }
                try {
                    var snap = await f.getDoc(f.doc(f.db, 'matches', id));
                    if (!snap.exists()) { if (age > 60000) forget(me, id); continue; }
                    var d = snap.data();
                    if (d.settled) { forget(me, id); continue; }
                    if (!d.joinedAt) { if (age > UNFINISHED_MS) forget(me, id); continue; }
                    var field = entry.isA ? 'ra' : 'rb';
                    if (entry.report && !d[field]) {
                        if (await writeReport(f, id, entry.isA, entry.report)) {
                            d = (await f.getDoc(f.doc(f.db, 'matches', id))).data();
                        }
                    }
                    var want = decide(d) ? 'auto'
                        : (Date.now() - millis(d.joinedAt) > UNFINISHED_MS ? 'unfinished' : null);
                    if (!want) continue;
                    var s = await settleWithRetry(f, id, want);
                    if (s) { forget(me, id); done++; }
                } catch (e) {
                    if (e && e.mtileGone) { forget(me, id); continue; }   // opponent deleted their account
                    console.warn('mtileRecords: could not settle ' + id, e);
                }
            }
            if (done && window.mtileAccount) await myAccount();
            return done;
        },

        // Exposed for tests.
        _newElo: newElo,
        _decide: decide,
    };
})();
