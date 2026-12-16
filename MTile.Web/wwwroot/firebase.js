// Shared lazy Firebase loader for the lobby scripts (signaling.js, account.js,
// matchmaking.js, records.js). Plans/QUICK_MATCH_PLAN.md §5.
//
//   mtileFirebase.ensure()      -> { db, auth, app, emulated, ...the SDK functions below }
//   mtileFirebase.ensureUser()  -> uid; signs in anonymously if nobody is signed in
//   mtileFirebase.isConfigured() / friendlyError(err, fallback) / emulated()
//
// The SDK is loaded by dynamic import from the gstatic CDN on first use, so the page keeps
// working (solo / manual blob exchange) when the CDN, the config or the auth providers are
// unavailable: callers get a friendly Error instead.
//
// Local testing: on localhost only, `?emu=1` points Auth + Firestore at the emulators
// (127.0.0.1:9099 / 127.0.0.1:8080, project demo-mtile) — see MTile.Web/firebase-tests/README.md.
// Node tests set window.__mtileFirebaseTestHooks = { sdk: {app, auth, firestore}, config,
// appName, emulator: {auth, firestoreHost, firestorePort} } before loading this file.
(function () {
    'use strict';

    var FIREBASE = 'https://www.gstatic.com/firebasejs/11.0.1/';
    var EMU_PROJECT = 'demo-mtile';

    var fbPromise = null;   // resolves to the bundle; reset on failure so a retry can succeed
    var userPromise = null; // in-flight anonymous sign-in

    function hooks() { return window.__mtileFirebaseTestHooks || null; }

    function isLocalHost() {
        var h = (window.location && window.location.hostname) || '';
        return h === 'localhost' || h === '127.0.0.1' || h === '[::1]';
    }

    // Emulator settings, or null for production.
    function emuSettings() {
        var hk = hooks();
        if (hk && hk.emulator) return hk.emulator;
        try {
            if (isLocalHost() && /[?&]emu=1\b/.test(window.location.search || '')) {
                return { auth: 'http://127.0.0.1:9099', firestoreHost: '127.0.0.1', firestorePort: 8080 };
            }
        } catch (e) { }
        return null;
    }

    async function loadConfig() {
        var hk = hooks();
        if (hk && hk.config) return hk.config;
        var mod = await import('./firebase-config.js');
        return mod.firebaseConfig;
    }

    function configured(cfg) {
        return !!(cfg && cfg.apiKey && cfg.apiKey.indexOf('PASTE') !== 0);
    }

    function friendlyError(err, fallback) {
        if (err && err.message === 'cancelled') return err;
        if (err && err.mtileFriendly) return err;
        if (typeof navigator !== 'undefined' && navigator.onLine === false) {
            return mark(new Error('You\'re offline.'));
        }
        var code = err && err.code ? String(err.code) : '';
        var msg = err && err.message ? String(err.message) : '';
        if (code === 'auth/admin-restricted-operation' || code === 'auth/operation-not-allowed') {
            return mark(new Error('Accounts aren\'t available yet.'));
        }
        if (code === 'auth/unauthorized-domain') {
            return mark(new Error('Sign-in isn\'t available on this site yet.'));
        }
        if (code === 'auth/popup-blocked') {
            return mark(new Error('Your browser blocked the sign-in popup. Allow popups and try again.'));
        }
        if (code === 'auth/popup-closed-by-user' || code === 'auth/cancelled-popup-request' || code === 'auth/user-cancelled') {
            return mark(new Error('Sign-in was cancelled.'));
        }
        if (code === 'auth/network-request-failed' || code === 'unavailable'
            || /network|failed to fetch|load failed|offline|dynamically imported module/i.test(msg)) {
            return mark(new Error('Couldn\'t reach the server. Check your connection.'));
        }
        if (code === 'permission-denied') {
            return mark(new Error(fallback || 'The server refused that request.'));
        }
        if (code === 'deadline-exceeded') {
            return mark(new Error('The server timed out. Try again.'));
        }
        return mark(err instanceof Error ? err : new Error(msg || fallback || 'Online service error.'));
    }

    function mark(e) { try { e.mtileFriendly = true; } catch (x) { } return e; }

    async function build() {
        var cfg = await loadConfig();
        var emu = emuSettings();
        if (emu) {
            // Never touch the live project from an emulated page.
            cfg = Object.assign({}, cfg || {}, { apiKey: 'demo-key', projectId: EMU_PROJECT,
                authDomain: EMU_PROJECT + '.firebaseapp.com' });
        }
        if (!configured(cfg)) throw mark(new Error('Online play isn\'t set up.'));

        var appMod, authMod, fsMod;
        var hk = hooks();
        try {
            if (hk && hk.sdk) {
                appMod = hk.sdk.app; authMod = hk.sdk.auth; fsMod = hk.sdk.firestore;
            } else {
                var mods = await Promise.all([
                    import(FIREBASE + 'firebase-app.js'),
                    import(FIREBASE + 'firebase-auth.js'),
                    import(FIREBASE + 'firebase-firestore.js'),
                ]);
                appMod = mods[0]; authMod = mods[1]; fsMod = mods[2];
            }
        } catch (e) {
            throw friendlyError(e, 'Could not load the online service.');
        }

        var app = hk && hk.appName ? appMod.initializeApp(cfg, hk.appName) : appMod.initializeApp(cfg);
        var auth = authMod.getAuth(app);
        var db = fsMod.getFirestore(app);
        if (emu) {
            authMod.connectAuthEmulator(auth, emu.auth, { disableWarnings: true });
            fsMod.connectFirestoreEmulator(db, emu.firestoreHost, emu.firestorePort);
        }

        var out = { app: app, db: db, auth: auth, emulated: !!emu };
        // Flatten the SDK functions we use onto the bundle (signaling.js's old shape).
        ['doc', 'collection', 'query', 'where', 'orderBy', 'limit', 'getDoc', 'getDocs', 'setDoc',
         'updateDoc', 'deleteDoc', 'onSnapshot', 'runTransaction', 'serverTimestamp', 'Timestamp',
         'deleteField'].forEach(function (k) { out[k] = fsMod[k]; });
        ['onAuthStateChanged', 'signInAnonymously', 'signInWithPopup', 'signInWithCredential',
         'reauthenticateWithPopup', 'GoogleAuthProvider', 'deleteUser']
            .forEach(function (k) { out[k] = authMod[k]; });
        out.signOut = authMod.signOut;
        return out;
    }

    function ensure() {
        if (!fbPromise) {
            fbPromise = build().catch(function (e) { fbPromise = null; throw e; });
        }
        return fbPromise;
    }

    async function ensureUser() {
        var f = await ensure();
        if (typeof f.auth.authStateReady === 'function') await f.auth.authStateReady();
        if (f.auth.currentUser) return f.auth.currentUser.uid;
        if (!userPromise) {
            userPromise = f.signInAnonymously(f.auth)
                .then(function (cred) { return cred.user.uid; })
                .catch(function (e) { throw friendlyError(e, 'Could not start an online session.'); })
                .finally(function () { userPromise = null; });
        }
        return userPromise;
    }

    window.mtileFirebase = {
        ensure: ensure,
        ensureUser: ensureUser,
        friendlyError: friendlyError,
        emulated: function () { return !!emuSettings(); },
        isConfigured: async function () {
            if (emuSettings()) return true;
            try { return configured(await loadConfig()); }
            catch (e) { console.warn('mtileFirebase: config check failed', e); return false; }
        },
    };
})();
