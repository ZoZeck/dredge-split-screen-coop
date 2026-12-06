import sys, io, os, subprocess
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import render_ui as R
from PIL import Image

P = R.PROJ
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
PROF = os.path.join(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local"), "edgeprof")


def page(body, w, h, bg=None):
    bgimg = '<img src="../screens/mock/%s" style="position:absolute;left:0;top:0;width:%dpx;height:%dpx">' % (bg, w, h) if bg else ""
    return ('<!doctype html><html><head><meta charset="utf-8"><style>body{margin:0;background:#101018}</style></head><body>'
            '<div style="position:relative;width:%dpx;height:%dpx;overflow:hidden;background:#101018">%s\n%s</div></body></html>' % (w, h, bgimg, body))


url = lambda n: "../uiexport/sprites/" + n
rurl = lambda n: "../screens/elements/" + n
MG = ["mg-FISHING_RADIAL", "mg-FISHING_PENDULUM", "mg-FISHING_BALL_CATCHER", "mg-FISHING_DIAMOND", "mg-FISHING_SPIRAL", "mg-DREDGE_RADIAL"]
JOBS = [("ship", "bg_ship.jpg", False), ("fish", "bg_fish.jpg", False), ("dock", "bg_dock.jpg", False),
        ("sea-inv", "bg_sea.jpg", False), ("harvest", "bg_sea.jpg", False)] + [(m, "bg_sea.jpg", True) for m in MG] + [
        ("storage", "bg_dock.jpg", False), ("cabin", "bg_sea.jpg", False), ("radial", "bg_sea.jpg", False),
        ("w-MapButton", "bg_sea.jpg", False), ("w-JournalButton", "bg_sea.jpg", False), ("w-MessagesButton", "bg_sea.jpg", False),
        ("w-EncyclopediaButton", "bg_sea.jpg", False), ("tray", "bg_sea.jpg", False)]
only = sys.argv[1:]
shots = []
for name, bg, tut in JOBS:
    if only and name not in only:
        continue
    b = R.Board(url, mode="half")
    f = os.path.join(P, "preview", "half-%s.html" % name)
    io.open(f, "w", encoding="utf-8").write(page(b.render(name, tutorial=tut, replace_url=rurl), 960, 1080, bg))
    out = os.path.join(P, "layout", "snap-half-%s.png" % name)
    subprocess.run([EDGE, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=1",
                    "--window-size=960,1080", "--virtual-time-budget=3000", "--user-data-dir=" + PROF,
                    "--screenshot=" + out, "http://localhost:8765/preview/half-%s.html" % name],
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
    shots.append(out)
sheet = Image.new("RGB", (6 * 320, 2 * 360), (30, 30, 30))
for i, f in enumerate(shots):
    sheet.paste(Image.open(f).convert("RGB").resize((320, 360)), ((i % 6) * 320, (i // 6) * 360))
sheet.save(os.path.join(P, "layout", "halves.png"))
print("ok", len(shots))
