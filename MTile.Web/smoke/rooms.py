"""Two-browser room list against the local Firebase emulators: an open room (including a guest who
backs out), the in-match menu, then a room that needs a code. Needs the emulators + rules
(MTile.Web/firebase-tests/README.md).

    rooms.py http://localhost:5000/ <output-dir>      (MTILE_SMOKE_BROWSER = browser path)
"""
import asyncio, os, sys
from playwright.async_api import async_playwright

BROWSER = os.environ.get("MTILE_SMOKE_BROWSER", "/usr/bin/chromium")
URL = sys.argv[1].rstrip("/") + "/?emu=1"
OUT = sys.argv[2]
os.makedirs(OUT, exist_ok=True)
ARGS = ["--use-angle=metal", "--disable-background-timer-throttling",
        "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows"]
logs, errors = [], []


async def open_page(p, tag, size):
    browser = await p.chromium.launch(executable_path=BROWSER, args=ARGS)
    page = await browser.new_page(viewport=size)
    page.on("console", lambda m: logs.append(f"[{tag}] {m.text[:300]}"))
    page.on("pageerror", lambda e: errors.append(f"[{tag}] {e}"))
    await friend(page)
    return browser, page


async def friend(page):
    await page.goto(URL)
    await page.locator("#menu-friend").click(timeout=90000)


async def playing(*pages):
    for page in pages:
        await page.wait_for_selector(".mtile-lobby", state="detached", timeout=90000)
        await page.locator("#open-menu").wait_for(timeout=60000)


async def main():
    async with async_playwright() as p:
        ba, a = await open_page(p, "A", {"width": 1100, "height": 800})
        bb, b = await open_page(p, "B", {"width": 620, "height": 760})
        await b.get_by_text("No open rooms").wait_for(timeout=30000)

        # Open room: listed, claimed, dropped by the guest, then joined again.
        await a.locator("#room-stage").select_option("island")
        await a.locator("#room-create").click()
        row = b.locator(".mtile-room")
        await row.first.wait_for(timeout=20000)
        print("listed:", " ".join((await row.first.inner_text()).split()))
        await a.screenshot(path=f"{OUT}/hosting.png"); await b.screenshot(path=f"{OUT}/list.png")
        await row.get_by_role("button", name="Join").click()
        await b.get_by_role("button", name="Cancel").click(timeout=10000)
        await row.first.wait_for(timeout=15000)
        print("guest backed out; can join again")
        await row.get_by_role("button", name="Join").click()
        await playing(a, b)
        print("open room: both playing")

        # Online: Esc opens the menu but the match goes on; leaving asks once.
        await a.bring_to_front(); await a.locator("#theCanvas").focus()
        await a.keyboard.press("Escape", delay=120)
        await a.get_by_text("The match is still running.").wait_for(timeout=10000)
        score = a.locator("#qm-score")
        before = await score.inner_text(); await asyncio.sleep(4); after = await score.inner_text()
        print("clock with the menu open:", before.split(), "->", after.split())
        if before == after:
            errors.append("the online match stopped for the menu")
        await a.locator("#menu-leave").click()
        await a.get_by_text("Press again").wait_for(timeout=5000)
        await a.screenshot(path=f"{OUT}/online_menu.png")
        await a.locator("#menu-leave").click()
        await a.locator("#menu-friend").wait_for(timeout=90000)
        await b.get_by_text("The other player disconnected").first.wait_for(timeout=45000)
        print("left; the other player was told")

        # Locked room: listed with a tag, the code never in the list.
        await friend(a); await friend(b)
        await a.locator("#room-needs-code").check()
        await a.locator("#room-create").click()
        code = (await a.locator(".mtile-code").inner_text(timeout=20000)).strip()
        await row.first.wait_for(timeout=20000)
        text = " ".join((await row.first.inner_text()).split())
        print("listed:", text)
        if code in text or "code" not in text.lower():
            errors.append(f"bad locked listing: {text}")
        await row.get_by_role("button", name="Join").click()
        await b.locator("#room-locked-hint").wait_for(timeout=5000)
        await b.screenshot(path=f"{OUT}/locked.png"); await a.screenshot(path=f"{OUT}/code.png")
        await b.locator("#room-code").fill(code.lower())
        await b.locator("#room-code-join").click()
        await playing(a, b)
        print("locked room: both playing")
        await ba.close(); await bb.close()


ok = False
try:
    asyncio.run(main())
    ok = True
except Exception as e:
    print("FAILED", type(e).__name__, str(e)[:600])
desyncs = [l for l in logs if "DESYNC" in l]
print("desyncs", len(desyncs), "errors", errors[:5])
open(f"{OUT}/log.txt", "w").write("\n".join(logs + errors))
ok = ok and not desyncs and not errors
print("RESULT:", "PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
