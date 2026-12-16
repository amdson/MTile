// Push ../firestore.rules into a RUNNING Firestore emulator (project demo-mtile), for manual
// browser testing with ?emu=1. The test files load the rules themselves.
import { readFileSync } from 'node:fs';
const host = process.env.FIRESTORE_EMULATOR_HOST || '127.0.0.1:8080';
const rules = readFileSync(new URL('../firestore.rules', import.meta.url), 'utf8');
const res = await fetch(`http://${host}/emulator/v1/projects/demo-mtile:securityRules`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ rules: { files: [{ name: 'firestore.rules', content: rules }] } }),
});
if (!res.ok) { console.error(await res.text()); process.exit(1); }
console.log(`Loaded firestore.rules into the emulator at ${host} (project demo-mtile).`);
