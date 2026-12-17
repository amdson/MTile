# Headless browser smoke tests for the web build

Playwright scripts that boot the KNI/Blazor build in headless Chromium
(SwiftShader WebGL — no GPU needed, works on the dev box):

- `web_smoke.py <url> [--seconds N] [--click-solo] [--shot out.png]` — loads the page,
  collects console messages, HTTP >= 400 responses, and page errors, opens the menu pages
  and cancels a manual host. With `--click-solo` it also starts the Adventure stage, opens
  the pause menu with `Escape`, changes mute and volume, and resumes.
  PASS = Blazor booted past the loading screen with zero page/audio/HTTP errors.
- `pvp_move.py <url> <shot-prefix> [stage]` — full two-player round-trip (default stage
  `Arena`, pass e.g. `Island` to test any lobby stage): launches TWO separate Chromium
  processes (two tabs in one browser won't work — the backgrounded tab's rAF throttles,
  it stops feeding inputs, and the other peer stall-caps, which is correct rollback
  behavior), verifies Cancel returns cleanly to Menu, scripts the Host/Join copy-paste
  blob exchange, asserts stage sync, refuses a tampered build id ("Different versions"),
  waits for both to enter Playing, checks the live PvP HUD pill, holds `d` on the host,
  asserts the joiner's play-area pixels changed (remote player visibly moved) with ZERO
  HTTP errors and ZERO rollback `[net] DESYNC` logs, then closes the host connection and
  asserts the joiner shows the "The other player disconnected" overlay.
- `quick_match.py <url> <out-dir>` — quick match end to end on the local Firebase emulators
  (`MTile.Web/firebase-tests/README.md`): warm-up bot, ranked match, Elo, rematch, mid-match quit.

- `rooms.py <url> <out-dir>` — the room list in two browsers on the same emulators: an open room,
  a guest who backs out and rejoins, the Esc menu during an online match, and a locked room.

## Setup (once per machine)

```bash
sudo apt-get install -y chromium python3-venv   # or python3.X-venv
python3 -m venv ~/.mtile-smoke-venv
~/.mtile-smoke-venv/bin/pip install playwright pillow
```

The scripts drive a browser already on the machine rather than downloading one
(`playwright install` is never needed). They default to `/usr/bin/chromium`; set
`MTILE_SMOKE_BROWSER` to point elsewhere — required on macOS, which has no such path:

```bash
export MTILE_SMOKE_BROWSER="/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
```

On macOS the venv setup is just the last two lines above (Chrome stands in for chromium).

## Run

```bash
dotnet run --project MTile.Web        # dev server, default http://localhost:5000
~/.mtile-smoke-venv/bin/python MTile.Web/smoke/web_smoke.py http://localhost:5000/ --click-solo --shot /tmp/solo.png
~/.mtile-smoke-venv/bin/python MTile.Web/smoke/pvp_move.py http://localhost:5000/ /tmp/pvp
```

Also valid against a published build served statically:

```bash
dotnet publish MTile.Web/MTile.Web.csproj -c Release -o /tmp/mtile-publish
(cd /tmp/mtile-publish/wwwroot && python3 -m http.server 8080)
~/.mtile-smoke-venv/bin/python MTile.Web/smoke/pvp_move.py http://127.0.0.1:8080/ /tmp/pub
```

## Benchmarking the sim in the browser

`Diagnostics/QpBench.cs` compiles into both hosts, so the corrector QP — the sim's only hot
solver — can be timed on the same captured subproblem natively and in wasm. **F8** runs it
in-game and prints to the console (devtools on web) — but Chrome reserves the function keys,
so a headless driver cannot press F8 and `?qpbench=1` in the URL arms the same run instead.
Native reference comes from
`dotnet run -c Release --project MTile.Bench -- --corrector`.

Driving that headlessly on Windows uses node + Chrome rather than the Playwright/Python
scripts above (this box has no usable python):

```bash
npm i puppeteer-core                       # once, anywhere on PATH for node
pwsh scripts/publish-web.ps1 -NoPush       # or: dotnet publish MTile.Web -c Release -p:RunAOTCompilation=true -o <dir>
node MTile.Web/smoke/serve.js <publish-dir>/wwwroot 8080
node MTile.Web/smoke/qp_bench.js http://127.0.0.1:8080/
```

**It must be an AOT publish.** `dotnet run --project MTile.Web` is interpreted and roughly
15× slower, so benchmarking against the dev server measures the interpreter, not the browser.
