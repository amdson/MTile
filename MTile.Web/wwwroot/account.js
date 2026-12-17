// Accounts for quick match: Google sign-in (Firebase Auth) + the public users/{uid} profile.
// Plans/QUICK_MATCH_PLAN.md §1-2, §5. Rules: MTile.Web/firestore.rules.
//
//   mtileAccount.init(dotnetRef)   then dotnetRef.OnAccountChanged(AccountDto | null) on every change
//   mtileAccount.signInGoogle() / signOut() / deleteAccount() / setName(name)   reject with a friendly Error
//   mtileAccount.getProfile(uid)   -> ProfileDto | null   (null = guest, unknown, or an invalid doc)
//   mtileAccount.tag(uid)          -> 4-char TAG shown as name#TAG
//   mtileAccount.signInTest(key)   emulator only (?emu=1 on localhost): a fake Google identity
//
// AccountDto { uid, google, name, tag, wins, losses, draws, unfinished, elo, games, canRenameAt }
//   name "" = not chosen yet (no users doc). canRenameAt = epoch ms when a rename is allowed, 0 = now.
// ProfileDto { uid, name, tag, wins, losses, draws, unfinished, elo, games }
//
// The Google name, email and photo are never stored or shown. Everything read from another
// user's doc is untrusted and re-validated here before it reaches the page.
(function () {
    'use strict';

    var TAG_ALPHABET = 'ABCDEFGHJKMNPQRSTUVWXYZ23456789';
    var NAME_RE = /^[A-Za-z0-9_]{3,16}$/;
    var RENAME_MS = 30 * 24 * 3600 * 1000;
    var START_ELO = 1000;

    // Basic client-side word filter (plan §1). Matched against the name lowercased, with
    // underscores removed and common digit substitutions undone.
    var BLOCKED = ['fuck', 'shit', 'cunt', 'nigg', 'fag', 'rape', 'whore', 'slut', 'bitch',
                   'cock', 'dick', 'pussy', 'penis', 'vagina', 'nazi', 'hitler', 'retard',
                   'kike', 'chink', 'tranny', 'porn', 'twat', 'wank'];

    var dotnet = null;
    var unsubAuth = null;
    var unsubDoc = null;
    var current = null;      // last AccountDto pushed
    var currentDoc = null;   // raw users doc of the signed-in Google user (validated)
    var lastJson = '';

    function fb() {
        if (!window.mtileFirebase) return Promise.reject(new Error('firebase.js is not loaded'));
        return window.mtileFirebase.ensure();
    }
    function friendly(e, fallback) {
        return window.mtileFirebase ? window.mtileFirebase.friendlyError(e, fallback) : e;
    }

    // Small stable hash of the uid (FNV-1a 32-bit) -> 4 chars. Viewers derive it themselves.
    function tag(uid) {
        var s = String(uid || '');
        var h = 0x811c9dc5;
        for (var i = 0; i < s.length; i++) {
            h ^= s.charCodeAt(i);
            h = Math.imul(h, 0x01000193) >>> 0;
        }
        var out = '';
        for (var k = 0; k < 4; k++) {
            out += TAG_ALPHABET[h % TAG_ALPHABET.length];
            h = Math.floor(h / TAG_ALPHABET.length);
        }
        return out;
    }

    function nameProblem(name) {
        var n = String(name == null ? '' : name);
        if (!NAME_RE.test(n)) return 'Usernames are 3-16 letters, digits or underscores.';
        var flat = n.toLowerCase().replace(/_/g, '')
            .replace(/0/g, 'o').replace(/1/g, 'i').replace(/3/g, 'e').replace(/4/g, 'a')
            .replace(/5/g, 's').replace(/7/g, 't').replace(/8/g, 'b').replace(/9/g, 'g');
        for (var i = 0; i < BLOCKED.length; i++) {
            if (flat.indexOf(BLOCKED[i]) >= 0) return 'That username isn\'t allowed.';
        }
        return '';
    }

    function count(v) {
        return (typeof v === 'number' && isFinite(v) && v >= 0 && v < 1e9) ? Math.floor(v) : 0;
    }
    function rating(v) {
        return (typeof v === 'number' && isFinite(v) && v > -10000 && v < 10000) ? Math.round(v) : START_ELO;
    }
    function millis(ts) {
        return ts && typeof ts.toMillis === 'function' ? ts.toMillis() : 0;
    }

    // users doc data -> ProfileDto, or null when the doc is missing or malformed.
    function profileFrom(uid, d) {
        if (!d || typeof d !== 'object' || typeof d.name !== 'string' || !NAME_RE.test(d.name)) return null;
        var p = {
            uid: String(uid), name: d.name, tag: tag(uid),
            wins: count(d.wins), losses: count(d.losses), draws: count(d.draws),
            unfinished: count(d.unfinished), elo: rating(d.elo), games: 0,
        };
        p.games = p.wins + p.losses + p.draws;
        return p;
    }

    function isGoogle(user) {
        return !!user && !user.isAnonymous;
    }

    function accountFrom(user, d) {
        var p = d ? profileFrom(user.uid, d) : null;
        var changed = d ? millis(d.nameChangedAt) : 0;
        return {
            uid: user.uid,
            google: isGoogle(user),
            name: p ? p.name : '',
            tag: tag(user.uid),
            wins: p ? p.wins : 0, losses: p ? p.losses : 0, draws: p ? p.draws : 0,
            unfinished: p ? p.unfinished : 0, elo: p ? p.elo : START_ELO, games: p ? p.games : 0,
            canRenameAt: p && changed ? changed + RENAME_MS : 0,
        };
    }

    function push(dto) {
        current = dto;
        var json = JSON.stringify(dto);
        if (json === lastJson) return;
        lastJson = json;
        if (dotnet) {
            dotnet.invokeMethodAsync('OnAccountChanged', dto).catch(function (e) {
                console.warn('mtileAccount: OnAccountChanged failed', e);
            });
        }
    }

    function watchUser(f, user) {
        if (unsubDoc) { unsubDoc(); unsubDoc = null; }
        currentDoc = null;
        if (!user) { push(null); return; }
        if (!isGoogle(user)) { push(accountFrom(user, null)); return; }   // guests have no profile doc
        // Nothing is pushed until the profile loads: a nameless account means "choose a
        // username", which must not flash up at someone who already has one.
        current = accountFrom(user, null);
        unsubDoc = f.onSnapshot(f.doc(f.db, 'users', user.uid), function (snap) {
            if (!f.auth.currentUser || f.auth.currentUser.uid !== user.uid) return;
            if (!snap.exists() && snap.metadata.fromCache) return;   // offline: unknown, not nameless
            currentDoc = snap.exists() ? snap.data() : null;
            push(accountFrom(user, currentDoc));
        }, function (err) {
            console.warn('mtileAccount: profile listener failed', err);
        });
    }

    async function signedInGoogleUser() {
        var f = await fb();
        if (typeof f.auth.authStateReady === 'function') await f.auth.authStateReady();
        var user = f.auth.currentUser;
        if (!isGoogle(user)) throw new Error('Sign in with Google first.');
        return { f: f, user: user };
    }

    function provider(f) {
        var p = new f.GoogleAuthProvider();
        p.setCustomParameters({ prompt: 'select_account' });
        return p;
    }

    async function readDoc(f, uid) {
        var snap = await f.getDoc(f.doc(f.db, 'users', uid));
        return snap.exists() ? snap.data() : null;
    }

    window.mtileAccount = {
        tag: tag,
        nameProblem: nameProblem,
        current: function () { return current; },

        init: async function (dotnetRef) {
            dotnet = dotnetRef || null;
            lastJson = '';
            var f;
            try { f = await fb(); }
            catch (e) { console.warn('mtileAccount: online service unavailable', e); push(null); return false; }
            if (unsubAuth) unsubAuth();
            unsubAuth = f.onAuthStateChanged(f.auth, function (user) { watchUser(f, user); });
            return true;
        },

        // Fresh popup sign-in even when a guest id exists: linking would keep the token's
        // sign_in_provider at 'anonymous', which the rules treat as a guest.
        signInGoogle: async function () {
            var f;
            try { f = await fb(); } catch (e) { throw friendly(e); }
            try {
                await f.signInWithPopup(f.auth, provider(f));
            } catch (e) {
                throw friendly(e, 'Google sign-in failed.');
            }
            return current;
        },

        // Emulator-only: sign in as a fake Google user whose identity is `key`.
        signInTest: async function (key) {
            var f = await fb();
            if (!f.emulated) throw new Error('signInTest only works against the emulators (?emu=1 on localhost).');
            var k = String(key || 'test').replace(/[^A-Za-z0-9]/g, '').slice(0, 24) || 'test';
            var cred = f.GoogleAuthProvider.credential(JSON.stringify({
                sub: 'test-' + k, email: k + '@example.com', email_verified: true,
            }));
            await f.signInWithCredential(f.auth, cred);
            return f.auth.currentUser.uid;
        },

        // Signed out = no user; mtileFirebase.ensureUser() makes a guest id lazily when needed.
        signOut: async function () {
            var f;
            try { f = await fb(); } catch (e) { throw friendly(e); }
            if (window.mtileQueue) { try { await window.mtileQueue.stop(); } catch (e) { } }
            try { await f.signOut(f.auth); }
            catch (e) { throw friendly(e, 'Could not sign out.'); }
        },

        setName: async function (name) {
            var problem = nameProblem(name);
            if (problem) throw new Error(problem);
            var s = await signedInGoogleUser().catch(function (e) {
                throw new Error('Sign in with Google to choose a username.');
            });
            var f = s.f, uid = s.user.uid;
            var ref = f.doc(f.db, 'users', uid);
            try {
                var d = await readDoc(f, uid);
                if (!d) {
                    await f.setDoc(ref, {
                        name: String(name), nameChangedAt: f.serverTimestamp(), createdAt: f.serverTimestamp(),
                        wins: 0, losses: 0, draws: 0, unfinished: 0, elo: START_ELO, lastMatch: '',
                    });
                } else {
                    if (d.name === name) return current;
                    var at = millis(d.nameChangedAt) + RENAME_MS;
                    if (at > Date.now()) {
                        throw Object.assign(new Error('You can change your username again on '
                            + new Date(at).toLocaleDateString() + '.'), { mtileFriendly: true });
                    }
                    await f.updateDoc(ref, { name: String(name), nameChangedAt: f.serverTimestamp() });
                }
            } catch (e) {
                throw friendly(e, 'Could not save that username (you can change it once every 30 days).');
            }
            currentDoc = await readDoc(f, uid).catch(function () { return currentDoc; });
            push(accountFrom(s.user, currentDoc));
            return current;
        },

        // Removes the profile, any queue ticket and the auth user. Firebase demands a recent
        // login for the last step, so re-authenticate first (popup) when the login is stale.
        deleteAccount: async function () {
            var f;
            try { f = await fb(); } catch (e) { throw friendly(e); }
            if (typeof f.auth.authStateReady === 'function') await f.auth.authStateReady();
            var user = f.auth.currentUser;
            if (!user) throw new Error('You are not signed in.');
            var uid = user.uid;
            try {
                var last = Date.parse(user.metadata && user.metadata.lastSignInTime) || 0;
                if (isGoogle(user) && !f.emulated && Date.now() - last > 4 * 60 * 1000) {
                    await f.reauthenticateWithPopup(user, provider(f));
                }
                if (window.mtileQueue) { try { await window.mtileQueue.stop(); } catch (e) { } }
                if (unsubDoc) { unsubDoc(); unsubDoc = null; }
                await f.deleteDoc(f.doc(f.db, 'users', uid));
                try { await f.deleteDoc(f.doc(f.db, 'queue', uid)); } catch (e) { }
                try {
                    await f.deleteUser(user);
                } catch (e) {
                    if (!e || e.code !== 'auth/requires-recent-login') throw e;
                    await f.reauthenticateWithPopup(user, provider(f));
                    await f.deleteUser(user);
                }
            } catch (e) {
                throw friendly(e, 'Could not delete the account.');
            }
            try { localStorage.removeItem('mtileMatches.' + uid); } catch (e) { }
        },

        getProfile: async function (uid) {
            if (typeof uid !== 'string' || !uid || uid.length > 128 || uid.indexOf('/') >= 0) return null;
            try {
                var f = await fb();
                return profileFrom(uid, await readDoc(f, uid));
            } catch (e) {
                console.warn('mtileAccount: getProfile failed', e);
                return null;
            }
        },

        // Shared with records.js.
        _profileFrom: profileFrom,
        _accountFrom: accountFrom,
        _refresh: async function () {
            var f = await fb();
            var user = f.auth.currentUser;
            if (!user) return null;
            if (isGoogle(user)) currentDoc = await readDoc(f, user.uid).catch(function () { return currentDoc; });
            push(accountFrom(user, isGoogle(user) ? currentDoc : null));
            return current;
        },
    };
})();
