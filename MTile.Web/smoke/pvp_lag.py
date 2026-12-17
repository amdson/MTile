"""Two browsers fight over a bad connection, on a served AOT build.

    python MTile.Web/smoke/pvp_lag.py <url> <out dir> [seconds]

Every packet the page sends is delayed (default 70 ms, +/- 40) and some are dropped (5%, plus
short bursts). Both sides mash random inputs. The first player arrives straight from a bot
match without reloading the page, then both leave and play a second match, so leftovers from
an earlier game would show up as a desync. PVP_LAG_B=firefox|webkit uses Playwright's own
build of that browser for the second player.
"""
import asyncio, os, random, sys, time
from playwright.async_api import async_playwright

URL, OUT = sys.argv[1], sys.argv[2]
SECONDS = int(sys.argv[3]) if len(sys.argv) > 3 else 120
KIND_B = os.environ.get("PVP_LAG_B", "chromium")
os.makedirs(OUT, exist_ok=True)

LAG = """(() => {
    let burst = 0; window.__lag = { sent: 0, dropped: 0, desync: 0 };
    const wrap = () => {
        const rtc = window.mtileRtc;
        if (!rtc || rtc.__lagged) return;
        rtc.__lagged = true; const send = rtc.send.bind(rtc);
        rtc.send = data => {
            __lag.sent++;
            if (burst > 0) { burst--; __lag.dropped++; return; }
            if (Math.random() < 0.01) { burst = 6; __lag.dropped++; return; }
            if (Math.random() < 0.05) { __lag.dropped++; return; }
            const copy = data && data.slice ? data.slice() : data;
            setTimeout(() => { try { send(copy); } catch (e) { } }, 70 + (Math.random() * 80 - 40));
        };
    };
    document.addEventListener('DOMContentLoaded', wrap); window.addEventListener('load', wrap);
})()"""


async def mash(pg, seconds, rng):
    keys, down, end = ["a", "d", "w", "s", " ", "Shift"], set(), time.time() + seconds
    await pg.locator("#theCanvas").focus()
    while time.time() < end:
        if await pg.locator("#qm-result, .mtile-bad").count(): break
        k = rng.choice(keys)
        if k in down: await pg.keyboard.up(k); down.discard(k)
        else: await pg.keyboard.down(k); down.add(k)
        if rng.random() < 0.15: await pg.keyboard.press(rng.choice("12345fr"), delay=40)
        await pg.mouse.move(rng.randint(150, 950), rng.randint(150, 600), steps=3)
        if rng.random() < 0.5:
            b = rng.choice(["left", "left", "right"])
            await pg.mouse.down(button=b); await asyncio.sleep(rng.uniform(0.03, 0.5))
            await pg.mouse.move(rng.randint(150, 950), rng.randint(150, 600), steps=4); await pg.mouse.up(button=b)
        await asyncio.sleep(rng.uniform(0.02, 0.12))
    for k in down: await pg.keyboard.up(k)


async def manual(pg):
    await pg.locator("#menu-friend").click(timeout=90000)
    if not await pg.get_by_role("button", name="Host (manual)").is_visible():
        await pg.get_by_text("Connect by copy and paste").click()


async def connect(a, b):
    await manual(a); await manual(b)
    await a.locator("#room-stage").select_option(label="Island")
    await a.get_by_role("button", name="Host (manual)").click()
    e = a.locator("textarea[readonly]"); await e.wait_for(timeout=30000); offer = await e.input_value()
    await b.get_by_role("button", name="Join (manual)").click()
    await b.locator("textarea:not([readonly])").fill(offer)
    await b.get_by_role("button", name="Create answer").click()
    e = b.locator("textarea[readonly]"); await e.wait_for(timeout=30000)
    await a.locator("textarea:not([readonly])").fill(await e.input_value())
    await a.get_by_role("button", name="Connect").click()
    for pg in (a, b): await pg.locator("#open-menu").wait_for(timeout=60000)


async def main():
    bad, logs, closing = [], [], [False]

    def note(text):
        # WebKit reports a packet that was on its way out when the other side hung up.
        if closing[0] and "RTCDataChannel" in text: print("while leaving:", text)
        else: bad.append(text)
    async with async_playwright() as p:
        ba = await p.chromium.launch(executable_path=os.environ.get("MTILE_SMOKE_BROWSER", "/usr/bin/chromium"),
                                     args=["--use-angle=metal", "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows"])
        bb = await (p.chromium.launch(executable_path=os.environ.get("MTILE_SMOKE_BROWSER", "/usr/bin/chromium"),
                                      args=["--use-angle=metal", "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows"])
                    if KIND_B == "chromium" else getattr(p, KIND_B).launch())
        a = await ba.new_page(viewport={"width": 1100, "height": 760}); b = await bb.new_page(viewport={"width": 1100, "height": 760})
        for n, pg in (("A", a), ("B", b)):
            pg.on("pageerror", lambda e, n=n: note(f"{n}: {e}"))
            pg.on("console", lambda m, n=n: logs.append(f"[{n}] {m.text[:200]}"))
            # Local only: this must never reach the live Firebase project.
            await pg.route(lambda u: "//localhost" not in u and "//127.0.0.1" not in u, lambda r: r.abort())
            await pg.add_init_script(LAG); await pg.goto(URL)
        # A plays a bot first, then leaves without a page reload; B comes in fresh.
        await a.locator("#qm-play-bot").click(timeout=90000); await a.locator("#qm-bot-levels button").last.click()
        await a.locator("#open-menu").wait_for(timeout=60000); await mash(a, 25, random.Random(1))
        for pg in (a,):
            if await pg.locator("#qm-result").count(): await pg.locator("#qm-lobby").click()
            else: await pg.locator("#open-menu").click(); await pg.locator("#menu-leave").click()
        print("A has played and left a bot match")
        for match in (1, 2):
            closing[0] = False; await connect(a, b); t = time.time()
            await asyncio.gather(mash(a, SECONDS, random.Random(match * 10)), mash(b, SECONDS, random.Random(match * 10 + 1)))
            await asyncio.sleep(2)
            await a.screenshot(path=f"{OUT}/match{match}_a.png"); await b.screenshot(path=f"{OUT}/match{match}_b.png")
            score = [" ".join((await pg.locator("#qm-result, #qm-score").first.inner_text()).split()) for pg in (a, b)]
            lag = [await pg.evaluate("__lag") for pg in (a, b)]
            print(f"match {match}: {time.time() - t:.0f}s, A sees '{score[0][:90]}', B sees '{score[1][:90]}', packets {[(l['sent'], l['dropped']) for l in lag]}")
            for n, pg in (("A", a), ("B", b)):
                if await pg.get_by_text("out of sync").count() or await pg.get_by_text("Out of sync").count(): bad.append(f"{n}: desync in match {match}")
            closing[0] = True
            for pg in (a, b):
                if await pg.locator("#qm-result").count(): await pg.locator("#qm-lobby").click(); continue
                if await pg.get_by_role("button", name="Back to menu").count(): await pg.get_by_role("button", name="Back to menu").first.click(); continue
                await pg.locator("#open-menu").click(); await pg.locator("#menu-leave").click(); await pg.locator("#menu-leave").click()
            for pg in (a, b): await pg.locator("#menu-friend").wait_for(timeout=30000)
        await ba.close(); await bb.close()
    bad += [l for l in logs if "DESYNC" in l.upper()][:6]
    print("problems:", bad)
    print("RESULT:", "FAIL" if bad else "PASS"); sys.exit(1 if bad else 0)

asyncio.run(main())
