// One simulated browser tab for flow.test.mjs: a worker thread (its own JS realm, so the
// Firebase SDK sees plain objects) that loads the real wwwroot scripts as classic scripts on
// a fake `window`, with the Firebase 11.0.1 SDK (the CDN version) pointed at the emulators.
// The test drives it by RPC: { id, fn: 'mtileQueue.start', args } with '$dotnet' standing for
// the Blazor object reference; dotnet callbacks come back as { event, arg } messages.
import { parentPort, workerData } from 'node:worker_threads';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import * as app from 'firebase11/app';
import * as auth from 'firebase11/auth';
import * as firestore from 'firebase11/firestore';

const { wwwroot, scripts, appName, project } = workerData;
const store = new Map();

globalThis.window = globalThis;
globalThis.location = { hostname: 'localhost', search: '' };
globalThis.localStorage = {
    getItem: (k) => (store.has(k) ? store.get(k) : null),
    setItem: (k, v) => { store.set(k, String(v)); },
    removeItem: (k) => { store.delete(k); },
};
if (typeof globalThis.addEventListener !== 'function') globalThis.addEventListener = () => { };
globalThis.__mtileFirebaseTestHooks = {
    sdk: { app, auth, firestore },
    config: { apiKey: 'demo-key', projectId: project, authDomain: `${project}.firebaseapp.com` },
    appName,
    emulator: { auth: 'http://127.0.0.1:9099', firestoreHost: '127.0.0.1', firestorePort: 8080 },
};
for (const f of scripts) (0, eval)(readFileSync(join(wwwroot, f), 'utf8') + `\n//# sourceURL=${f}`);

const dotnet = {
    invokeMethodAsync(name, arg) {
        parentPort.postMessage({ event: name, arg: JSON.parse(JSON.stringify(arg ?? null)) });
        return Promise.resolve();
    },
};

const local = {
    'store.get': (k) => store.get(k) ?? null,
    'store.set': (k, v) => { store.set(k, v); },
    'authUid': async () => ((await globalThis.mtileFirebase.ensure()).auth.currentUser || {}).uid ?? null,
};

parentPort.on('message', async ({ id, fn, args }) => {
    try {
        let value;
        if (local[fn]) value = await local[fn](...args);
        else {
            const parts = fn.split('.');
            const owner = parts.slice(0, -1).reduce((o, k) => o[k], globalThis);
            value = await owner[parts.at(-1)](...args.map((a) => (a === '$dotnet' ? dotnet : a)));
        }
        parentPort.postMessage({ id, ok: true, value: value === undefined ? null : JSON.parse(JSON.stringify(value)) });
    } catch (e) {
        parentPort.postMessage({ id, ok: false, error: String(e && e.message || e), code: e && e.code });
    }
});
