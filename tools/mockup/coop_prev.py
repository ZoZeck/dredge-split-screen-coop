import sys, io, os, subprocess
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import render_ui as R
P = R.PROJ
url = lambda n: "../uiexport/sprites/" + n
rurl = lambda n: "../screens/elements/" + n
bg = lambda b: '<img src="../screens/mock/%s.jpg" style="position:absolute;left:0;top:0;width:960px;height:1080px">' % b
for name, left, right in [("coop-fish", ("mg-FISHING_RADIAL", "bg_sea", True), ("fish", "bg_fish", False)),
                          ("coop-ship", ("dock", "bg_dock", False), ("ship", "bg_ship", False))]:
    b1 = R.Board(url, mode="half"); b2 = R.Board(url, mode="half")
    body = ('<div style="position:absolute;left:0;top:0;width:960px;height:1080px;overflow:hidden">' + bg(left[1]) + b1.render(left[0], tutorial=left[2], replace_url=rurl, shared_time=False) + '</div>'
            '<div style="position:absolute;left:960px;top:0;width:960px;height:1080px;overflow:hidden">' + bg(right[1]) + b2.render(right[0], tutorial=right[2], replace_url=rurl, shared_time=False) + '</div>'
            '<div style="position:absolute;left:958px;top:0;width:4px;height:1080px;background:#000"></div>'
            '<img src="../screens/elements/time.png" style="position:absolute;left:%dpx;top:%dpx;width:%dpx;height:%dpx">' % R.TIME_SCREEN)
    html = '<!doctype html><html><head><meta charset="utf-8"><style>body{margin:0}</style></head><body><div style="position:relative;width:1920px;height:1080px;overflow:hidden">%s</div></body></html>' % body
    f = os.path.join(P, "preview", name + ".html"); io.open(f, "w", encoding="utf-8").write(html)
    out = os.path.join(P, "layout", name + ".png")
    subprocess.run([r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--headless=new", "--disable-gpu", "--hide-scrollbars",
                    "--force-device-scale-factor=1", "--window-size=1920,1080", "--virtual-time-budget=3000",
                    "--user-data-dir=" + os.path.join(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local"), "edgeprof"),
                    "--screenshot=" + out, "file:///" + f.replace("\\", "/")], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
print("ok")
