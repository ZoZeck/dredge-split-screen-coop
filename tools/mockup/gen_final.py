import sys, io, os, json
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import render_ui as R
OUT = os.path.join(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local"), "canvas", "project")
MAPF = os.path.join(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local"), "sprite_urls.json")
BG = {"bg_dock": "/_blob/510a36edc773c01188a9606acd8f6207", "bg_fish": "/_blob/8e601445a3039ae23805b0b6b8907acb",
      "bg_ship": "/_blob/3fc7ed1f60f23eac27b8a53c4d4fdcee", "bg_sea": "/_blob/66c3f5261fc47fd9f3eb181194f8bc8a"}
CLOCK = "/_blob/b2b171cb61b15b4d7abf62660ce31663"
urls = json.load(open(MAPF, encoding="utf-8")) if os.path.exists(MAPF) else {}
collect = "--collect" in sys.argv
used = set()
def url(n):
    used.add(n)
    return urls.get(n, "MISSING:" + n)
SHOT = {"clock.png": CLOCK, "time.png": "/_blob/6c6343cf5889201b2c88040a26804dd9", "compass.png": "/_blob/d82d6e20f02e592a0aa8495381c2b1f0"}
rurl = lambda n: SHOT[n]
MG = [("mg-FISHING_RADIAL", "MgRadial", "Мини-игра: круг (обычная рыба)"),
      ("mg-FISHING_PENDULUM", "MgPendulum", "Мини-игра: маятник"),
      ("mg-FISHING_BALL_CATCHER", "MgBallCatcher", "Мини-игра: ловец шаров"),
      ("mg-FISHING_DIAMOND", "MgDiamond", "Мини-игра: ромб"),
      ("mg-FISHING_SPIRAL", "MgSpiral", "Мини-игра: спираль"),
      ("mg-DREDGE_RADIAL", "MgDredge", "Мини-игра: драга")]
BOARDS = [("dock", "Dock", "Причал", "bg_dock", False), ("fish", "Fishmonger", "Торговец рыбой", "bg_fish", False),
          ("ship", "Shipwright", "Корабельщик", "bg_ship", False), ("sea-inv", "Sea", "В море, трюм открыт", "bg_sea", False),
          ("harvest", "Harvest", "Окно лова", "bg_sea", False)] + [(a, b, c, "bg_sea", True) for a, b, c in MG]
HEAD = '''<!doctype html>
<html lang="ru">
<head>
<meta charset="utf-8">
<title>%s</title>
<script src="./support.js"></script>
</head>
<body>
<x-dc>
<helmet>
<link rel="preconnect" href="https://fonts.googleapis.com">
<link href="https://fonts.googleapis.com/css2?family=Oswald:wght@400;500&amp;display=swap" rel="stylesheet">
<style>
body{margin:0}
a{color:#4b4afb}a:hover{color:#2f2ed8}
</style>
</helmet>
'''
TAIL = '''</x-dc>
<script type="text/x-dc" data-dc-script data-props='{"$preview":{"width":%d,"height":%d}}'>
class Component extends DCLogic {
renderVals() {
return {};
}
}
</script>
</body>
</html>
'''
import re as _re
_STYLE = _re.compile(r'style="([^"]*)"')
def hoist(inner):
    """url() из inline-стилей -> классы в <helmet> (так требует формат холста)."""
    rules, classes = {}, []
    def fix(m):
        decls = [d.strip() for d in m.group(1).split(";") if d.strip()]
        moved = [d for d in decls if "url(" in d]
        if not moved:
            return m.group(0)
        key = "; ".join(moved)
        if key not in rules:
            rules[key] = "u%d" % len(rules)
        keep = "; ".join(d for d in decls if "url(" not in d)
        return 'class="%s" style="%s"' % (rules[key], keep)
    out = _STYLE.sub(fix, inner)
    css = "\n".join(".%s{%s}" % (c, k) for k, c in rules.items())
    return out, css
def write(fname, title, w, h, inner):
    inner, css = hoist(inner)
    s = (HEAD % title).replace("</style>", css + "\n</style>", 1) + ('<div style="position: relative; width: %dpx; height: %dpx; overflow: hidden; background: #101018; font-family: Oswald, sans-serif">\n' % (w, h)) + inner + '\n</div>\n' + TAIL % (w, h)
    if not collect:
        io.open(os.path.join(OUT, fname), "w", encoding="utf-8").write(s)
    return len(s)
def bgimg(bg, x=0):
    return '<img src="%s" alt="Мир, камера игрока" style="position: absolute; left: %dpx; top: 0px; width: 960px; height: 1080px; display: block">' % (BG[bg], x)
sizes = {}
for exp, fname, title, bg, tut in BOARDS:
    b = R.Board(url, mode="half")
    sizes[fname] = write(fname + ".dc.html", title, 960, 1080, bgimg(bg) + "\n" + b.render(exp, tutorial=tut, replace_url=rurl))
# новые состояния: половина экрана
NL = chr(10)
for exp, fname, title, bg in [("storage", "Storage", "Склад и трюм", "bg_dock"), ("cabin", "Cabin", "Трюм: вкладка «Каюта»", "bg_sea"),
                              ("radial", "Radial", "Радиальное меню умений", "bg_sea"), ("tray", "Tray", "Улов: лоток под окном лова", "bg_sea"),
                              ("w-MapButton", "WinMap", "Карта", "bg_sea"), ("w-JournalButton", "WinJournal", "Журнал поручений", "bg_sea"),
                              ("w-MessagesButton", "WinMessages", "Сообщения", "bg_sea"), ("w-EncyclopediaButton", "WinEncyclopedia", "Энциклопедия", "bg_sea")]:
    b = R.Board(url, mode="half")
    sizes[fname] = write(fname + ".dc.html", title, 960, 1080, bgimg(bg) + NL + b.render(exp, replace_url=rurl))
def shared(exp, prefix, fname, title):
    left = R.Board(url, mode="half"); right = R.Board(url, mode="half"); top = R.Board(url, mode="native")
    inner = ('<div style="position: absolute; left: 0px; top: 0px; width: 960px; height: 1080px; overflow: hidden">' + bgimg("bg_dock") + NL +
             left.render("dock", replace_url=rurl, shared_time=False) + "</div>" + NL +
             '<div style="position: absolute; left: 960px; top: 0px; width: 960px; height: 1080px; overflow: hidden">' + bgimg("bg_sea") + NL +
             right.render("sea-inv", replace_url=rurl, shared_time=False, only=["GameCanvas/TopPanel"]) + "</div>" + NL +
             '<div style="position: absolute; left: 958px; top: 0px; width: 4px; height: 1080px; background: #000000"></div>' + NL +
             ('<img src="%s" alt="Общее время" style="position: absolute; left: %dpx; top: %dpx; width: %dpx; height: %dpx; display: block">' % ((SHOT["time.png"],) + R.TIME_SCREEN)) + NL +
             top.render(exp, only=[prefix]))
    sizes[fname] = write(fname + ".dc.html", title, 1920, 1080, inner)
shared("rest", "TimePassCanvas", "SharedRest", "Сон: общий для обоих")
shared("pause", "SettingsDialog", "SharedPause", "Пауза: общая для обоих")
# кооп целиком: P1 ловит рыбу, P2 у торговца
b1 = R.Board(url, mode="half"); b2 = R.Board(url, mode="half")
inner = ('<div style="position: absolute; left: 0px; top: 0px; width: 960px; height: 1080px; overflow: hidden">' + bgimg("bg_sea") + "\n" +
         b1.render("mg-FISHING_RADIAL", tutorial=True, replace_url=rurl, shared_time=False) + "</div>\n" +
         '<div style="position: absolute; left: 960px; top: 0px; width: 960px; height: 1080px; overflow: hidden">' + bgimg("bg_fish") + "\n" +
         b2.render("fish", replace_url=rurl, shared_time=False) + "</div>\n" +
         '<div style="position: absolute; left: 958px; top: 0px; width: 4px; height: 1080px; background: #000000"></div>\n' +
         '<img src="%s" alt="Общее время для обоих игроков" style="position: absolute; left: %dpx; top: %dpx; width: %dpx; height: %dpx; display: block">'
         % ((SHOT["time.png"],) + R.TIME_SCREEN))
sizes["Coop"] = write("Coop.dc.html", "Кооп: P1 рыбачит, P2 у торговца", 1920, 1080, inner)
if collect:
    json.dump(sorted(used), open(os.path.join(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local"), "sprites_used.json"), "w"), indent=0)
    print(len(used), "sprites used")
else:
    print(sizes, "missing:", [u for u in used if u not in urls])
