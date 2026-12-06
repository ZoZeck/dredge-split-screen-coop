# -*- coding: utf-8 -*-
"""Доски макета «как в игре» — кооп, весь экран 1920x1080.

Источник — выгрузка самой игры в коопе (tools/export-ui.sh -> local/uiexport-coop):
игра сама разложила обе половины, поэтому элементы ставятся по их экранным
координатам (Board mode="native"), без правил переразмещения.

Фон доски — снимок мира без интерфейса (bg-<тег>.png). Группы, которые игра
рисует не спрайтами (часы, компас — шейдеры), берутся вырезкой из сверочного
снимка того же кадра.

Запуск:
  python tools/mockup/gen_coop.py --assets    # список файлов для загрузки -> local/coop_upload.txt
  python tools/mockup/gen_coop.py --preview [тег…]  # локальная сборка + снимок Edge + сверка со снимком игры
                                                    #   -> local/preview-coop/cmp-<доска>.png
  python tools/mockup/gen_coop.py             # доски холста + canvas.json -> local/canvas/project
Ссылки на загруженные файлы: local/coop_urls.json (имя файла -> url).
"""
import io, json, os, re, sys, glob, subprocess, datetime
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import render_ui as R

LOCAL = os.path.normpath(os.path.join(HERE, "..", "..", "local"))
EXP = os.path.join(LOCAL, "uiexport-coop")
SHOTS = os.path.join(LOCAL, "screens-coop")
ASSETS = os.path.join(LOCAL, "coop-assets")
OUT = os.path.join(LOCAL, "canvas", "project")
PREV = os.path.join(LOCAL, "preview-coop")
URLS = os.path.join(LOCAL, "coop_urls.json")
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
os.makedirs(ASSETS, exist_ok=True)

# Разделы холста: id -> заголовок ряда
SECTIONS = [
    ("dock", "У причала: у каждого своё меню причала и свои окна"),
    ("sea", "В море: трюм, каюта, умения, угрозы"),
    ("fish", "Лов: окно лова, улов, лоток"),
    ("mg", "Мини-игры лова — шесть видов"),
    ("cabin", "Окна каюты — в половине своего игрока, игра идёт"),
    ("shared", "Общие экраны: пауза и сон — одни на двоих"),
]

# Доски: тег выгрузки -> (файл доски, заголовок, раздел)
BOARDS = [
    ("c01-dock-both", "C01-DockBoth", "Оба у причала: меню причала у каждого", "dock"),
    ("c02-storage-market", "C02-StorageMarket", "P1 склад + трюм, P2 торговец рыбой", "dock"),
    ("c17-market-tooltips", "C17-MarketTooltips", "Подсказки предметов: P1 у торговца, P2 на складе", "dock"),
    ("c18-sellall-shipshop", "C18-SellallShipshop", "P1 продал всё — уведомление; P2 в лавке корабельщика, подсказка предмета", "dock"),
    ("c19-research", "C19-Research", "P1 — окно исследований (шестерёнка у причала), P2 на складе", "dock"),
    ("c27-upgrade-both", "C27-UpgradeBoth", "Окно улучшений корабля у обоих", "dock"),
    ("c03-shipwright-dialogue", "C03-ShipwrightDialogue", "P1 корабельщик, P2 разговор с жителем", "dock"),
    ("c04-cargo-tooltips", "C04-CargoTooltips", "Трюм открыт, подсказка предмета у обоих", "sea"),
    ("c05-cabin-tabs", "C05-CabinTabs", "Трюм: вкладка «Каюта» у обоих", "sea"),
    ("c24-held-item", "C24-HeldItem", "Предмет в руке: P1 переносит рыбу по трюму", "sea"),
    ("c09-radial-both", "C09-RadialBoth", "Радиальное меню умений у обоих", "sea"),
    ("c15-edge-warning-damage", "C15-EdgeDamage", "Край мира у обоих, урон корпусу у P2", "sea"),
    ("c16-night-panic", "C16-NightPanic", "Ночь: паника у P1, P2 спокоен", "sea"),
    ("c22-inspect-buoy", "C22-InspectBuoy", "Осмотр буя у P2, P1 у причала", "sea"),
    ("c06-harvest-window", "C06-HarvestWindow", "Окно лова у P1, P2 в море", "fish"),
    ("c08-caught-tray-tooltip", "C08-CaughtTray", "Рыба поймана: окно лова, лоток улова, подсказка рыбы, трюм", "fish"),
    ("c26-fishing-p2", "C26-FishingP2", "Лов у P2: окно лова и мини-игра в его половине, P1 у причала", "fish"),
    ("c07-mg-fishing-radial", "C07-MgRadial", "Круг", "mg"),
    ("c07-mg-fishing-pendulum", "C07-MgPendulum", "Маятник", "mg"),
    ("c07-mg-fishing-ball-catcher", "C07-MgBallCatcher", "Ловец шаров", "mg"),
    ("c07-mg-fishing-diamond", "C07-MgDiamond", "Ромб", "mg"),
    ("c07-mg-fishing-spiral", "C07-MgSpiral", "Спираль", "mg"),
    ("c07-mg-dredge-radial", "C07-MgDredge", "Драга", "mg"),
    ("c10-map-journal", "C10-MapJournal", "P1 карта, P2 журнал", "cabin"),
    ("c11-messages-encyclopedia", "C11-MessagesEncyclopedia", "P1 сообщения, P2 энциклопедия", "cabin"),
    ("c21-map-both", "C21-MapBoth", "Карта у обоих одновременно", "cabin"),
    ("c20-pause-by-p1", "C20-PauseByP1", "Пауза (поставил P1) — на весь экран", "shared"),
    ("c12-pause-by-p2", "C12-PauseByP2", "Пауза (поставил P2) — на весь экран", "shared"),
    ("c13-sleep-waiting", "C13-SleepWaiting", "Сон: P1 выбрал отдых и ждёт P2", "shared"),
    ("c14-sleep-both", "C14-SleepBoth", "Сон: оба выбрали отдых — ночь идёт", "shared"),
]

# Группы, нарисованные не спрайтами (шейдеры): вырезка из сверочного снимка, вшитая в фон.
# (префикс пути, узел-рамка вырезки или None — рамка по всей группе)
CROP_PREFIXES = [("CoopSharedClock", None), ("GameCanvas/CoopHalf_P1/TopPanel", None), ("GameCanvas_P2/CoopHalf_P2/TopPanel", None)]
for _pc in ("PopupCanvas", "PopupCanvas_P2"):
    _m = _pc + "/CoopPopupHalf/MapWindow/Container/Map/Background"
    CROP_PREFIXES.append((_m, _m))
    # окно исследований: неоткрытые снасти игра рисует белыми силуэтами (материал), в выгрузке их не отличить
    _r = _pc + "/CoopPopupHalf/ResearchWindow/Container/Window"
    CROP_PREFIXES.append((_r + "/TabbedPanelContainer/Panels", _r + "/Image"))


def unwrap(o):
    if isinstance(o, dict):
        if "$values" in o:
            return [unwrap(x) for x in o["$values"]]
        return {k: unwrap(v) for k, v in o.items() if k != "$type"}
    if isinstance(o, list):
        return [unwrap(x) for x in o]
    return o


def shot(tag, bg=False):
    """Снимок игры: <время>-<тег>.png или <тег>.png (bg — мир без интерфейса)."""
    name = ("bg-" if bg else "") + tag
    files = sorted(glob.glob(os.path.join(SHOTS, "*%s.png" % name)))
    files = [f for f in files if os.path.basename(f)[:-4].endswith(name)
             and (bg or ("bg-" + tag not in os.path.basename(f) and "bg0-" + tag not in os.path.basename(f)))]
    return max(files, key=os.path.getmtime) if files else None


def rect(n):
    return n["cx"] - n["rw"] / 2, n["cy"] - n["rh"] / 2, n["cx"] + n["rw"] / 2, n["cy"] + n["rh"] / 2


def prepare(tag):
    """Чистый JSON и фон доски. Возвращает (nodes, файлы для загрузки, вырезки).
    Фон — кадр без интерфейса; группы, которые игра рисует шейдером (часы, компас),
    вшиты в фон вырезкой из сверочного кадра (crops — их пути, чтобы не рисовать повторно)."""
    raw = json.load(io.open(os.path.join(EXP, tag + ".json"), encoding="utf-8"))
    d = unwrap(raw)
    io.open(os.path.join(EXP, tag + ".clean.json"), "w", encoding="utf-8").write(json.dumps(d, ensure_ascii=False))
    nodes = d["nodes"]
    bg, ref = shot(tag, bg=True), shot(tag)
    files, crops = [], []
    if not bg:
        return nodes, files, crops
    im = Image.open(bg).convert("RGB")
    if ref:
        rim = Image.open(ref).convert("RGB")
        for pre, frame in CROP_PREFIXES:
            grp = [n for n in nodes if n["path"].startswith(pre)]
            if frame:
                grp = [n for n in nodes if n["path"] == frame] if grp else []
            if not grp:
                continue
            hx = half_of(grp[0]["path"]) or (0, 1920)
            x0 = max(hx[0], int(min(rect(n)[0] for n in grp)))
            y0 = max(0, int(min(rect(n)[1] for n in grp)))
            x1 = min(hx[1], int(max(rect(n)[2] for n in grp)) + 1)
            y1 = min(1080, int(max(rect(n)[3] for n in grp)) + 1)
            if x1 - x0 < 4 or y1 - y0 < 4:
                continue
            if frame:
                # окно поверх затемнения: вырезка отдельной картинкой на месте своего узла
                name = "crop-%s-%s-%d.jpg" % (tag, "p2" if "_P2" in pre else "p1", len(crops))
                rim.crop((x0, y0, x1, y1)).save(os.path.join(ASSETS, name), quality=88)
                files.append(os.path.join(ASSETS, name))
                crops.append((pre, frame, name, (x0, y0, x1 - x0, y1 - y0)))
            else:
                im.paste(rim.crop((x0, y0, x1, y1)), (x0, y0))
                crops.append((pre, None, None, None))
    # уведомления на макете переставлены (adjust): их место в вырезках — снова мир из кадра без интерфейса
    bg0 = shot("bg0-" + tag)   # фон до уведомлений, если сценарий его снял
    bg0 = bg0 if bg0 and os.path.basename(bg0)[:-4].endswith("bg0-" + tag) else None
    clean = Image.open(bg0 or bg).convert("RGB")
    for n in nodes:
        if "/NotificationHolder/" in n["path"] and n["path"].endswith("/Backplate"):
            x0, y0, x1, y1 = (int(v) for v in rect(n))
            hx = half_of(n["path"]) or (0, 1920)
            box = (max(hx[0], x0 - 2), max(0, y0 - 2), min(hx[1], x1 + 2), min(1080, y1 + 2))
            im.paste(clean.crop(box), box[:2])
    jpg = os.path.join(ASSETS, "bg-%s.jpg" % tag)
    im.save(jpg, quality=84)
    files.append(jpg)
    return nodes, files, crops


def sprites_needed(nodes):
    out = set()
    for n in nodes:
        img = n.get("image")
        if img and img.get("sprite"):
            out.add(img["sprite"])
        raw = n.get("raw")
        if raw and raw.get("texture"):
            out.add(raw["texture"])
    return out


# Группы, которых игрок на экране не видит (выгружаются, но скрыты анимацией).
HIDDEN = []
# Затемнение вокруг окон каюты/исследований: в кадре его нет поверх мира — мир под окном
# затемняет сама игра (оно уже в фоне без интерфейса).
_POPUP_SCRIM = re.compile(r"^(PopupCanvas(_P2)?/CoopPopupHalf|GameCanvas(_P2)?/CoopHalf_P[12])/[^/]+Window/Container/Scrim$")


def half_of(path):
    """Половина экрана, в которой живёт элемент (x0, x1), или None для общих (часы, пауза)."""
    seg = path.split("/")[:2]
    if any("_P2" in x for x in seg):
        return (960, 1920)
    if any(x in ("CoopHalf_P1", "CoopPromptHalf_P1", "CoopPopupHalf", "UIFocusObject", "CoopTooltipHalf") for x in seg):
        return (0, 960)
    return None


def clip_nodes(nodes):
    """Обрезка по маскам (Mask/RectMask2D): потомок маски виден только внутри её прямоугольника.
    Возвращает список (node, css-добавка) без полностью скрытых элементов."""
    masks = [(n["path"] + "/", rect(n)) for n in nodes if n.get("mask")]
    out = []
    for n in nodes:
        if any(h in n["path"] for h in HIDDEN) or _POPUP_SCRIM.match(n["path"]):
            continue
        x0, y0, x1, y1 = rect(n)
        cx0, cy0, cx1, cy1 = x0, y0, x1, y1
        hx = half_of(n["path"])
        if hx:
            cx0, cx1 = max(cx0, hx[0]), min(cx1, hx[1])
        for pre, (mx0, my0, mx1, my1) in masks:
            if n["path"].startswith(pre):
                cx0, cy0, cx1, cy1 = max(cx0, mx0), max(cy0, my0), min(cx1, mx1), min(cy1, my1)
        if cx1 - cx0 < 0.5 or cy1 - cy0 < 0.5:
            continue
        extra = ""
        if (cx0, cy0, cx1, cy1) != (x0, y0, x1, y1) and abs(n.get("rot", 0) % 360) < 0.05:
            extra = "; clip-path: inset(%.1fpx %.1fpx %.1fpx %.1fpx)" % (cy0 - y0, x1 - cx1, y1 - cy1, cx0 - x0)
        out.append((n, extra))
    return out


_DIMS = {}


def sprite_dims(name):
    if name not in _DIMS:
        p = os.path.join(EXP, "sprites", name)
        _DIMS[name] = Image.open(p).size if os.path.exists(p) else None
    return _DIMS[name]


NOTE_LEFT, NOTE_TOP = -74, 107.4   # левый край подложки уведомления от края половины (уходит за край, как у P1), верх — под часами
SELECTED = "#0D262EFF"   # подложка выбранной кнопки (игра красит её через Selectable, в выгрузке цвета нет)
_DEST_ROOT = re.compile(r"/DestinationButton: [^/]+$")


def adjust(nodes):
    """Поправки к выгрузке там, где игра рисует не так, как записано в Image."""
    sel = [n for n in nodes if n["path"].endswith("/Selector") and "UIFocusObject" in n["path"]]
    # Портрет собеседника в половине с открытой лавкой игра прячет маской (маски в выгрузке нет):
    # места под портрет между лавкой и трюмом не остаётся.
    shop = {h for h in ("GameCanvas/CoopHalf_P1/", "GameCanvas_P2/CoopHalf_P2/")
            if sum(1 for n in nodes if n["path"].startswith(h + "CoopOffset_DestinationUI")) > 20}
    # Обучающая подсказка «Rotate camera…» висит в выгрузке, но на экране её нет (настоящие — по-русски).
    stale = {n["path"].rsplit("/TutorialText", 1)[0] for n in nodes
             if n["path"].endswith("/TutorialPopup/TutorialText") and "Rotate camera" in (n.get("text") or {}).get("value", "")}
    # Уведомления — решение владельца (комментарий к C15, 2026-12-06): у левого края своей половины,
    # ниже часов и компаса, чтобы ничего не перекрывать. Мод пока ставит их у P2 правее, над компасом.
    shift = {}
    for n in nodes:
        if "/NotificationHolder/" in n["path"] and n["path"].endswith("/Backplate"):
            hx = half_of(n["path"]) or (0, 960)
            root = n["path"][:-len("/Backplate")]
            shift[root] = (hx[0] + NOTE_LEFT + n["rw"] / 2 - n["cx"], NOTE_TOP + n["rh"] / 2 - n["cy"])
    # Подсказка мини-игры видна, только пока мини-игра идёт (кнопка «Подсечь»); до начала и после улова её нет.
    for h in ("GameCanvas/", "GameCanvas_P2/"):
        mg = [n for n in nodes if n["path"].startswith(h) and "/CombinedMinigameView/" in n["path"]]
        # подсказку круга («…в нужный момент…») сейв уже прошёл — игра её не показывает
        done = {n["path"].rsplit("/TutorialText", 1)[0] for n in mg if n["path"].endswith("/TutorialPopup/TutorialText")
                and any(k in (n.get("text") or {}).get("value", "") for k in ("нужный момент", "at the right time"))}
        stale |= done
        if mg and not any((n.get("text") or {}).get("value", "").strip().lower().startswith("подсечь") for n in mg):
            stale |= {n["path"] for n in mg if n["path"].endswith("/Container/TutorialPopup")}
    out = []
    for n in nodes:
        for root, (dx, dy) in shift.items():
            if n["path"] == root or n["path"].startswith(root + "/"):
                n = dict(n, cx=n["cx"] + dx, cy=n["cy"] + dy)
        if any(n["path"] == p or n["path"].startswith(p + "/") for p in stale):
            continue
        if n["path"].endswith("/HintImage/Image"):
            # подсказка улова — белый силуэт рыбы (шейдер игры)
            n = dict(n, image=dict(n["image"], color="#FFFFFFFF"), silhouette=True)
        if "/CharacterPortraitContainer/" in n["path"] and any(n["path"].startswith(h) for h in shop):
            continue
        img = n.get("image") or {}
        spr = img.get("sprite") or ""
        if _DEST_ROOT.search(n["path"]) and spr.startswith("square"):
            continue   # прозрачная область нажатия кнопки причала
        if spr.startswith("Button_White") and any(abs(s["cx"] - n["cx"]) < 8 and abs(s["cy"] - n["cy"]) < 8 for s in sel):
            n = dict(n, image=dict(img, color=SELECTED), keep_color=True)
        out.append(n)
    return out


def render_inner(tag, nodes, crops, url):
    """Разметка доски: фон, элементы игры, вырезки. url(имя файла) -> адрес."""
    b = R.Board(url, mode="native")
    b.multiply = True
    b.dims = sprite_dims
    nodes = adjust(nodes)
    frames = {c[1]: c for c in crops if c[1]}
    body = [n for n in nodes if n["path"] in frames or not any(n["path"].startswith(c[0]) for c in crops)]
    inner = ['<img src="%s" alt="Мир глазами игроков" style="position: absolute; left: 0px; top: 0px; width: 1920px; height: 1080px; display: block">'
             % url("bg-%s.jpg" % tag)]
    # портрет собеседника игра рисует под окнами магазина и трюма
    body = [n for n in body if "/DialogueView/" in n["path"]] + [n for n in body if "/DialogueView/" not in n["path"]]
    # значок перехода между сеткой магазина и трюмом игра рисует поверх трюма
    body = [n for n in body if "/JumpShortcut/" not in n["path"]] + [n for n in body if "/JumpShortcut/" in n["path"]]
    for n, extra in clip_nodes(body):
        if n["path"] in frames:
            _, _, name, (x, y, w, hh) = frames[n["path"]]
            inner.append('<img src="%s" alt="" style="position: absolute; left: %dpx; top: %dpx; width: %dpx; height: %dpx; display: block">'
                         % (url(name), x, y, w, hh))
            continue
        h = b.node(n)
        if h and extra:
            h = h.replace("box-sizing: border-box", "box-sizing: border-box" + extra)
        if h:
            inner.append(h)
    return "\n".join(inner), b.used


# --- оформление доски холста ---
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
a{color:#9fd6d2}a:hover{color:#ffffff}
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
    rules = {}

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


def board_html(title, w, h, inner, root_style="overflow: hidden; background: #101018; font-family: Oswald, sans-serif"):
    inner, css = hoist(inner)
    return ((HEAD % title).replace("</style>", css + "\n</style>", 1)
            + '<div style="position: relative; width: %dpx; height: %dpx; %s">\n' % (w, h, root_style)
            + inner + '\n</div>\n' + TAIL % (w, h))


def page_html(w, h, inner):
    """Локальная страница для сверки (без формата холста)."""
    return ('<!doctype html><html><head><meta charset="utf-8">'
            '<link href="https://fonts.googleapis.com/css2?family=Oswald:wght@400;500&display=swap" rel="stylesheet">'
            '<style>body{margin:0;background:#101018}</style></head><body>'
            '<div style="position:relative;width:%dpx;height:%dpx;overflow:hidden;font-family:Oswald,sans-serif">%s</div></body></html>' % (w, h, inner))


def edge_shot(html_file, png, w=1920, h=1080):
    subprocess.run([EDGE, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=1",
                    "--allow-file-access-from-files", "--window-size=%d,%d" % (w, h), "--virtual-time-budget=4000",
                    "--user-data-dir=" + os.path.join(LOCAL, "edgeprof"),
                    "--screenshot=" + png, "file:///" + html_file.replace("\\", "/")],
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=90)


def local_url(n):
    for d in (ASSETS, os.path.join(EXP, "sprites")):
        p = os.path.join(d, n)
        if os.path.exists(p):
            return "file:///" + p.replace("\\", "/")
    return "MISSING:" + n


# --- обзорная доска (Main) ---
MAIN_W, MAIN_H = 1400, 1180


def main_board(present):
    sec = []
    for sid, stitle in SECTIONS:
        items = [(f, t) for tag, f, t, s in BOARDS if s == sid and f in present]
        if not items:
            continue
        li = "\n".join('<li style="margin: 0; padding: 0; font: 400 19px/28px Oswald, sans-serif; color: #d9d4c7">%s</li>' % R.html.escape(t) for f, t in items)
        sec.append('<div style="display: flex; flex-direction: column; gap: 8px">'
                   '<h2 style="margin: 0; font: 500 22px/30px Oswald, sans-serif; color: #9fd6d2; letter-spacing: .02em">%s</h2>'
                   '<ul style="margin: 0; padding: 0 0 0 20px; display: flex; flex-direction: column; gap: 2px">%s</ul></div>' % (R.html.escape(stitle), li))
    rules = [
        ("Половина — свой интерфейс", "Каждый игрок видит свои окна в своей половине 960×1080: трюм, причал, окно лова, каюта, подсказки, рамка выбора и подсказки управления."),
        ("Часы одни на двоих", "Время в игре общее — циферблат стоит по центру экрана, на стыке половин. Компас и глаз рассудка — у каждого свои."),
        ("Пауза и сон — на весь экран", "Паузу ставит любой игрок, она общая. Сон — только когда оба у причала и оба выбрали отдых; до этого первый ждёт."),
        ("Геймпад у каждого свой", "Курсор и выбор кнопок не переходят в половину другого игрока."),
    ]
    rl = "\n".join('<div style="display: flex; flex-direction: column; gap: 6px; padding: 20px 22px; background: #1d1d28; border-radius: 6px">'
                   '<h3 style="margin: 0; font: 500 21px/28px Oswald, sans-serif; color: #f3eadb">%s</h3>'
                   '<p style="margin: 0; font: 400 17px/25px Oswald, sans-serif; color: #c4bfb3">%s</p></div>' % (R.html.escape(a), R.html.escape(b)) for a, b in rules)
    inner = ('<div style="width: %dpx; height: %dpx; box-sizing: border-box; padding: 56px 64px; display: flex; flex-direction: column; gap: 36px">'
             '<div style="display: flex; flex-direction: column; gap: 10px">'
             '<div style="font: 500 15px/20px Oswald, sans-serif; color: #9a958a; letter-spacing: .12em; text-transform: uppercase">DREDGE · локальный кооп · экран пополам</div>'
             '<h1 style="margin: 0; font: 500 48px/58px Oswald, sans-serif; color: #f3eadb">Интерфейс коопа — как его видят игроки</h1>'
             '<p style="margin: 0; font: 400 19px/28px Oswald, sans-serif; color: #c4bfb3; max-width: 1120px">Каждая доска — кадр игры 1920×1080, собранный из выгрузки самой игры в коопе: спрайты, тексты и положение каждого элемента — как на экране. Фон — тот же кадр без интерфейса.</p></div>'
             '<div style="display: grid; grid-template-columns: 1fr 1fr; gap: 16px">%s</div>'
             '<div style="display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 28px 40px">%s</div>'
             '</div>'
             % (MAIN_W, MAIN_H, rl, "\n".join(sec)))
    return board_html("Интерфейс коопа — обзор", MAIN_W, MAIN_H, inner, root_style="background: #14141c; font-family: Oswald, sans-serif")


def canvas_json(present):
    path = os.path.join(OUT, "canvas.json")
    d = json.load(io.open(path, encoding="utf-8")) if os.path.exists(path) else {
        "v": 3, "createdOnFiles": {"v": 1, "at": datetime.datetime.utcnow().strftime("%Y-%m-%dT%H:%M:%SZ")},
        "title": "DREDGE сплит-скрин: раскладка интерфейса", "launch": {"view": "canvas"}, "pages": [], "designSystems": []}
    boards = {"Main.dc.html": {"x": 0, "y": 0, "w": MAIN_W, "h": MAIN_H, "title": "Обзор: правила интерфейса коопа"}}
    order = ["Main.dc.html"]
    notes = {}
    W, H, GX, GY, TITLE = 1920, 1080, 80, 120, 300
    y = MAIN_H + GY + TITLE
    for sid, stitle in SECTIONS:
        items = [(f, t) for tag, f, t, s in BOARDS if s == sid and f in present]
        if not items:
            continue
        per_row = 3 if len(items) in (5, 6) else min(len(items), 5)
        rows = (len(items) + per_row - 1) // per_row
        notes[sid] = {"x": 0, "y": y - TITLE + 20, "text": stitle, "kind": "title1", "maxW": per_row * W + (per_row - 1) * GX}
        for i, (f, t) in enumerate(items):
            key = f + ".dc.html"
            boards[key] = {"x": (i % per_row) * (W + GX), "y": y + (i // per_row) * (H + GY), "w": W, "h": H, "title": t}
            order.append(key)
        y += rows * (H + GY) + TITLE
    d["boards"], d["order"], d["notes"] = boards, order, notes
    io.open(path, "w", encoding="utf-8").write(json.dumps(d, ensure_ascii=False, indent=1))
    return d


def compare(fname, tag, mock_png):
    """Сверка: сверху снимок игры, снизу доска; уменьшено вдвое."""
    ref = shot(tag)
    if not ref or not os.path.exists(mock_png):
        return None
    a = Image.open(ref).convert("RGB").resize((960, 540))
    b = Image.open(mock_png).convert("RGB").resize((960, 540))
    im = Image.new("RGB", (960, 1084), (255, 0, 255))
    im.paste(a, (0, 0)); im.paste(b, (0, 544))
    out = os.path.join(PREV, "cmp-%s.png" % fname)
    im.save(out)
    return out


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    assets_only = "--assets" in sys.argv
    preview = "--preview" in sys.argv
    urls = json.load(io.open(URLS, encoding="utf-8")) if os.path.exists(URLS) else {}
    old = json.load(io.open(os.path.join(LOCAL, "sprite_urls.json"), encoding="utf-8")) if os.path.exists(os.path.join(LOCAL, "sprite_urls.json")) else {}
    R.EXP = EXP
    need_files, need_sprites, plans = [], set(), []
    for tag, fname, title, sec in BOARDS:
        if args and not any(a in tag for a in args):
            continue
        if not os.path.exists(os.path.join(EXP, tag + ".json")):
            print("нет выгрузки:", tag)
            continue
        nodes, files, crops = prepare(tag)
        need_files += files
        need_sprites |= render_inner(tag, nodes, crops, lambda n: n)[1]   # только то, что рисуется
        plans.append((tag, fname, title, nodes, crops))
    if assets_only:
        missing = [f for f in need_files if os.path.basename(f) not in urls]
        missing_sprites = sorted(s for s in need_sprites if s not in urls and s not in old)
        listing = [os.path.abspath(f) for f in missing] + [os.path.abspath(os.path.join(EXP, "sprites", s)) for s in missing_sprites]
        io.open(os.path.join(LOCAL, "coop_upload.txt"), "w", encoding="utf-8").write("\n".join(listing))
        print("к загрузке:", len(listing), "->", os.path.join(LOCAL, "coop_upload.txt"))
        return
    if preview:
        os.makedirs(PREV, exist_ok=True)
        for tag, fname, title, nodes, crops in plans:
            inner, _ = render_inner(tag, nodes, crops, local_url)
            f = os.path.join(PREV, fname + ".html")
            io.open(f, "w", encoding="utf-8").write(page_html(1920, 1080, inner))
            png = os.path.join(PREV, fname + ".png")
            edge_shot(f, png)
            print(fname, compare(fname, tag, png))
        return

    def url(n):
        return urls.get(n) or old.get(n) or ("MISSING:" + n)
    missing = set()
    present = set()
    for tag, fname, title, nodes, crops in plans:
        inner, used = render_inner(tag, nodes, crops, url)
        missing |= {u for u in used if not (urls.get(u) or old.get(u))}
        for c in [("", "", "bg-%s.jpg" % tag)] + [c for c in crops if c[2]]:
            if c[2] not in urls:
                missing.add(c[2])
        io.open(os.path.join(OUT, fname + ".dc.html"), "w", encoding="utf-8").write(board_html(title, 1920, 1080, inner))
        present.add(fname)
    if not args:
        io.open(os.path.join(OUT, "Main.dc.html"), "w", encoding="utf-8").write(main_board(present))
        canvas_json(present)
    print("досок:", len(present), "нет ссылок:", len(missing), sorted(missing)[:8])


if __name__ == "__main__":
    main()
