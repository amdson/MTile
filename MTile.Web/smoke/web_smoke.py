#!/usr/bin/env python3
"""Headless smoke test for the MTile web build.

Usage: web_smoke.py <url> [--seconds N] [--click-solo] [--shot PATH]
Loads the page in headless Chromium (SwiftShader WebGL), captures console
messages, HTTP >= 400 responses, and page errors, opens the menu pages, and with
--click-solo starts a stage and exercises the pause menu (Escape, mute, volume).
Exit 0 = Blazor booted past loading screen with zero page/audio/HTTP errors.
"""
import asyncio, sys, json
from playwright.async_api import async_playwright


def _browser_path():
    """The system browser to drive. Defaults to the dev box's chromium; macOS has
    no /usr/bin/chromium, so MTILE_SMOKE_BROWSER overrides — e.g.
    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"."""
    import os
    return os.environ.get("MTILE_SMOKE_BROWSER", "/usr/bin/chromium")


async def main():
    url = sys.argv[1]
    seconds = 20
    click_solo = "--click-solo" in sys.argv
    shot = None
    if "--seconds" in sys.argv:
        seconds = int(sys.argv[sys.argv.index("--seconds") + 1])
    if "--shot" in sys.argv:
        shot = sys.argv[sys.argv.index("--shot") + 1]

    console, errors, http_errors = [], [], []
    async with async_playwright() as p:
        browser = await p.chromium.launch(
            executable_path=_browser_path(),
            args=["--enable-unsafe-swiftshader", "--use-angle=swiftshader",
                  "--disable-dev-shm-usage"])
        page = await browser.new_page(viewport={"width": 1280, "height": 900})
        page.on("console", lambda m: console.append(f"[{m.type}] {m.text[:500]}"))
        page.on("pageerror", lambda e: errors.append(str(e)[:1000]))
        page.on("response", lambda r: http_errors.append(f"{r.status} {r.url}") if r.status >= 400 else None)

        await page.goto(url, wait_until="load", timeout=60000)
        await page.wait_for_function("!document.getElementById('loading')", timeout=max(seconds * 1000, 30000))
        await page.locator("#menu-explore").wait_for(timeout=30000)

        # Menu pages open and Esc goes back; cancelling a manual host returns to the menu.
        await page.locator("#menu-controls").click(timeout=5000)
        await page.get_by_text("Guard / Timed Parry").wait_for(timeout=5000)
        await page.keyboard.press("Escape")
        await page.locator("#menu-friend").click(timeout=5000)
        host = page.get_by_role("button", name="Host (manual)")
        if not await host.is_visible():
            await page.get_by_text("Connect by copy and paste").click()
        await host.click(timeout=5000)
        await page.get_by_role("button", name="Cancel").click(timeout=10000)
        await page.locator("#menu-back").click(timeout=5000)

        if click_solo:
            try:
                await page.locator("#menu-explore").click(timeout=5000)
                await page.locator("#stage-adventure").click(timeout=15000)
                await page.wait_for_selector(".mtile-lobby", state="detached", timeout=60000)
                await page.locator("#open-menu").wait_for(timeout=60000)
                await page.wait_for_timeout(3000)

                # Esc opens the menu, steps back out of a page, then resumes, never leaving.
                await page.locator("#theCanvas").focus()
                await page.keyboard.press("Escape", delay=120)
                await page.get_by_role("heading", name="Paused").wait_for(timeout=10000)
                await page.locator("#game-menu").get_by_role("button", name="Settings").click()
                await page.locator("#set-mute").check(timeout=5000)
                await page.locator("#set-mute").uncheck(timeout=5000)
                await page.locator("#set-volume").fill("40")
                stored = await page.evaluate("[localStorage.mtileVolume, localStorage.mtileMuted]")
                if stored != ["40", "0"]:
                    errors.append(f"settings not saved: {stored}")
                await page.keyboard.press("Escape")
                await page.locator("#menu-resume").wait_for(timeout=5000)
                await page.keyboard.press("Escape", delay=120)
                await page.locator("#game-menu").wait_for(state="detached", timeout=5000)
                await page.wait_for_timeout(1000)
                if await page.locator("#game-menu").count() or await page.locator(".mtile-lobby").count():
                    errors.append("Escape did not return to the game")
            except Exception as e:
                errors.append(f"solo check failed: {e}")

        state = await page.evaluate("""() => ({
            loadingGone: !document.getElementById('loading'),
            hasCanvas: !!document.getElementById('theCanvas'),
            canvasSize: (c => c ? [c.width, c.height] : null)(document.getElementById('theCanvas')),
            errorUiShown: (e => e && getComputedStyle(e).display !== 'none')(document.getElementById('blazor-error-ui')),
            audioState: window.mtileAudioState ? window.mtileAudioState() : 'unknown',
            bodyText: document.body.innerText.slice(0, 400),
        })""")
        if shot:
            await page.screenshot(path=shot)
        try:
            await asyncio.wait_for(browser.close(), timeout=8)
        except Exception:
            pass

    audio_errors = [
        c for c in console
        if c.startswith("[error]")
        and any(k in c.lower() for k in ("audio", "soundeffect", "audiocontext", "sound"))
    ]
    print("STATE:", json.dumps(state, indent=1))
    print(f"HTTP_ERRORS ({len(http_errors)}):")
    for h in sorted(set(http_errors)):
        print(" ", h)
    print(f"CONSOLE ({len(console)}):")
    for c in console[-40:]:
        if "ReadPixels" not in c:
            print(" ", c)
    print(f"PAGEERRORS ({len(errors)}):")
    for e in errors:
        print(" ", e)
    if audio_errors:
        print(f"AUDIO_ERRORS ({len(audio_errors)}):")
        for e in audio_errors:
            print(" ", e)
    ok = (
        state["loadingGone"]
        and not state["errorUiShown"]
        and not errors
        and not audio_errors
        and not http_errors
    )
    print("RESULT:", "PASS" if ok else "FAIL")
    sys.exit(0 if ok else 1)

asyncio.run(main())
