"""Retake the picture behind the title menu.

    python MTile.Web/smoke/menu_scene.py <url of a served AOT build> [out dir]

Opens ?shot=menu (the `menu` stage, Stages/MenuStage.cs) and writes to MTile.Web/wwwroot:
    menu-scene.webp    the whole shot
    menu-rabbit.webp   one loop of the rabbit's idle, cut from the same shot, transparent
                       where nothing moves
then prints the numbers for the --scene-* variables in mtile-theme.css. Use an AOT build: the
plain dev build runs too slowly to catch a loop. MTILE_SMOKE_BROWSER picks the browser.
"""
import asyncio, base64, io, os, sys
from PIL import Image, ImageChops, ImageFilter, ImageStat
from playwright.async_api import async_playwright

URL = sys.argv[1].rstrip("/") + "/?shot=menu"
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "wwwroot")
W, H = 3072, 1296            # wider than most screens; the sides are cropped to fit
LOOP_S, FPS = (1.0, 5.0), 12  # allowed loop lengths; the cleanest one wins
RECORD_S = 9.0
# Generous box around the rabbit, as fractions of the shot.
BOX = (0.79, 0.44, 0.90, 0.70)

GRAB = """async ([bx, by, bw, bh, ms]) => {
    const src = document.getElementById('theCanvas'), real = window.theInstance, shots = [];
    const copy = (x, y, w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h;
        c.getContext('2d').drawImage(src, x, y, w, h, 0, 0, w, h); return c; };
    let full = null, start = 0, done;
    const finished = new Promise(r => done = r);
    // The canvas can only be read in the same task that drew it, so hook the tick.
    window.theInstance = { invokeMethod: (...a) => {
        const alive = real.invokeMethod(...a), now = performance.now();
        if (!full) { full = copy(0, 0, src.width, src.height); start = now; }
        if (now - start < ms) shots.push([now - start, copy(bx, by, bw, bh)]); else done();
        return alive; } };
    await finished; window.theInstance = real;
    const png = c => c.toDataURL('image/png').split(',')[1];
    return [png(full), shots.map(([t, c]) => [t / 1000, png(c)])];
}"""


def image(b64):
    return Image.open(io.BytesIO(base64.b64decode(b64))).convert("RGB")


async def main():
    async with async_playwright() as p:
        b = await p.chromium.launch(executable_path=os.environ.get("MTILE_SMOKE_BROWSER", "/usr/bin/chromium"),
                                    args=["--use-angle=metal"] if sys.platform == "darwin" else [])
        pg = await b.new_page(viewport={"width": W, "height": H}, device_scale_factor=1)
        await pg.goto(URL)
        await pg.locator("#open-menu").wait_for(timeout=120000)
        await asyncio.sleep(6)   # landing, dust and camera settle
        x0, y0, x1, y1 = int(BOX[0] * W), int(BOX[1] * H), int(BOX[2] * W), int(BOX[3] * H)
        full, shots = await pg.evaluate(GRAB, [x0, y0, x1 - x0, y1 - y0, 1000 * RECORD_S])
        await b.close()

    full, shots = image(full), [(t, image(s)) for t, s in shots]
    small = [f.convert("L").resize((f.width // 2, f.height // 2)) for _, f in shots]
    gap = lambda i, j: ImageStat.Stat(ImageChops.difference(small[i], small[j])).mean[0]
    best, first, last = min((gap(i, j), i, j) for i in range(len(shots)) for j in range(i + 1, len(shots))
                            if LOOP_S[0] <= shots[j][0] - shots[i][0] <= LOOP_S[1])
    length = shots[last][0] - shots[first][0]
    count = round(length * FPS)
    frames = [min(shots[first:last], key=lambda s: abs(s[0] - shots[first][0] - k * length / count))[1] for k in range(count)]
    full.paste(frames[0], (x0, y0))   # the still matches the loop's first frame
    print(f"{len(shots)} frames recorded, loop {length:.2f}s, seam {best:.2f} against {gap(first, first + 5):.2f} for five ordinary frames")
    # Everything that changes in any frame, grown a little so edges blend.
    moving = Image.new("L", frames[0].size)
    for f in frames[1:]:
        moving = ImageChops.lighter(moving, ImageChops.difference(frames[0], f).convert("L"))
    mask = moving.point(lambda v: 255 if v > 10 else 0).filter(ImageFilter.MaxFilter(9)).filter(ImageFilter.GaussianBlur(2))
    l, t, r, btm = mask.getbbox()
    cut = []
    for f in frames:
        f = f.copy(); f.putalpha(mask); cut.append(f.crop((l, t, r, btm)))
    full.save(os.path.join(OUT, "menu-scene.webp"), quality=82, method=6)
    cut[0].save(os.path.join(OUT, "menu-rabbit.webp"), save_all=True, append_images=cut[1:],
                duration=round(1000 * length / count), loop=0, quality=85, method=6)
    for n in ("menu-scene.webp", "menu-rabbit.webp"):
        print(n, os.path.getsize(os.path.join(OUT, n)) // 1024, "KB")
    print(f"--scene-aspect: {W / H:.4f}; --rabbit-x: {(x0 + l) / W:.5f}; --rabbit-y: {(y0 + t) / H:.5f}; "
          f"--rabbit-w: {(r - l) / W:.5f}; --rabbit-h: {(btm - t) / H:.5f};")

asyncio.run(main())
