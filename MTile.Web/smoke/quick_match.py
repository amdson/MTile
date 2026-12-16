"""Two-browser quick match against the local Firebase emulators: warm-up bot -> ranked match ->
Elo -> rematch -> mid-match quit. Needs the emulators + rules (MTile.Web/firebase-tests/README.md)
and an AOT publish served on localhost. Use a fresh emulator: it signs up alice and bob.

    quick_match.py http://127.0.0.1:8099/ <output-dir>      (MTILE_SMOKE_BROWSER = browser path)
"""
import asyncio, os, sys, time
from playwright.async_api import async_playwright
CH=os.environ.get("MTILE_SMOKE_BROWSER","/usr/bin/chromium")
URL=sys.argv[1].rstrip("/")+"/?emu=1"; OUT=sys.argv[2]; os.makedirs(OUT,exist_ok=True); ok=False
ARGS=["--use-angle=metal","--disable-background-timer-throttling","--disable-renderer-backgrounding","--disable-backgrounding-occluded-windows"]
logs=[];errs=[]
async def open_(p,tag,name):
    b=await p.chromium.launch(executable_path=CH,args=ARGS)
    pg=await b.new_page(viewport={"width":1100,"height":800})
    pg.on("console",lambda m:logs.append(f"[{tag}] {m.text[:300]}"))
    pg.on("pageerror",lambda e:errs.append(f"[{tag}] {e}"))
    await pg.goto(URL); await pg.locator("#qm-start").wait_for(timeout=90000)
    if name:
        await pg.evaluate("k=>mtileAccount.signInTest(k)",name)
        i=pg.locator("#account-name-input"); await i.wait_for(timeout=15000)
        await i.fill(name); await pg.locator("#account-name-save").click()
        await pg.locator("#account-elo").wait_for(timeout=15000)
        print(tag,"signed in:",(await pg.locator("#account-strip").inner_text()).replace("\n"," | "))
    return b,pg
async def txt(pg,s,t=3000):
    try: return " ".join((await pg.locator(s).inner_text(timeout=t)).split())
    except Exception: return None
async def lose(win,los,key):
    await los.bring_to_front(); await los.locator("#theCanvas").focus()
    await los.keyboard.down(key); t=time.time(); last=None
    while time.time()-t<150:
        s=await txt(los,"#qm-score",500)
        if s!=last: print("  score:",s); last=s
        if await los.locator("#qm-result").count(): break
        await asyncio.sleep(.4)
    await los.keyboard.up(key)
    print("  ended after %.1fs"%(time.time()-t))
async def results(a,b,tag):
    for pg in (a,b): await pg.locator("#qm-result").wait_for(timeout=15000)
    for _ in range(40):
        r=[await txt(pg,"#qm-result-record") for pg in (a,b)]
        if all(x and "Rating" in x for x in r): break
        await asyncio.sleep(.5)
    print(tag,"A:",await txt(a,"#qm-result-headline"),"/",r[0]); print(tag,"B:",await txt(b,"#qm-result-headline"),"/",r[1])
    await a.screenshot(path=f"{OUT}/{tag}_a.png"); await b.screenshot(path=f"{OUT}/{tag}_b.png")
async def main():
    async with async_playwright() as p:
        ba,a=await open_(p,"A","alice"); bb,b=await open_(p,"B","bob")
        await a.screenshot(path=f"{OUT}/menu.png")
        await a.locator("#qm-start").click(); await a.locator("#qm-bot").click(timeout=10000)
        await a.wait_for_selector(".mtile-lobby",state="detached",timeout=90000); await asyncio.sleep(5)
        await a.screenshot(path=f"{OUT}/warmup.png"); print("A warm-up running:",await txt(a,"#qm-status"))
        await b.locator("#qm-start").click()
        await a.locator("#qm-countdown").wait_for(timeout=45000); await a.screenshot(path=f"{OUT}/found.png"); print("A found:",await txt(a,"#qm-opponent"))
        for pg in (a,b): await pg.locator("#qm-score").wait_for(timeout=60000)
        await asyncio.sleep(18)
        for t,pg in (("A",a),("B",b)): print(t,"score:",await txt(pg,"#qm-score"),"| hud:",await txt(pg,".mtile-hud-pill"))
        await a.screenshot(path=f"{OUT}/play_a.png"); await b.screenshot(path=f"{OUT}/play_b.png")
        bP2=(await txt(b,"#qm-score")).find("bob")>(await txt(b,"#qm-score")).find("alice")
        key="d" if bP2 else "a"; print("bob is", "P2" if bP2 else "P1")
        await lose(a,b,key); await results(a,b,"round0")
        await a.locator("#qm-rematch").click(); await b.locator("#qm-peer-rematch").wait_for(timeout=8000); print("rematch offer shown")
        await b.locator("#qm-rematch").click()
        for pg in (a,b): await pg.locator("#qm-result").wait_for(state="detached",timeout=10000)
        await asyncio.sleep(20)
        await lose(b,a,"a" if bP2 else "d"); await results(a,b,"round1")
        await b.locator("#qm-rematch").click(); await a.locator("#qm-rematch").click()
        for pg in (a,b): await pg.locator("#qm-result").wait_for(state="detached",timeout=10000)
        await asyncio.sleep(6); print("round2 score:",await txt(a,"#qm-score"))
        await bb.close(); await a.get_by_text("disconnected").first.wait_for(timeout=45000)
        await a.screenshot(path=f"{OUT}/quit.png"); print("quit overlay:",await txt(a,".mtile-overlay-panel"))
        # warm-up page state: does A's menu record survive a reload?
        await a.goto(URL); await a.locator("#account-elo").wait_for(timeout=60000); await asyncio.sleep(2)
        print("A after reload:",await txt(a,"#account-strip")); await ba.close()
try: asyncio.run(main()); ok=True; print("RUN COMPLETE")
except Exception as e: print("RUN FAILED",type(e).__name__,str(e)[:600])
d=[l for l in logs if "DESYNC" in l]; print("desyncs",len(d),d[:3]); print("pageerrors",errs[:5])
open(OUT+"/log.txt","w").write("\n".join(logs+errs))

ok=ok and not d and not errs
print("RESULT:","PASS" if ok else "FAIL"); sys.exit(0 if ok else 1)
