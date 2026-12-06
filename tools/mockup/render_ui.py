# -*- coding: utf-8 -*-
"""Сборка окон DREDGE из выгрузки UiExport (JSON + спрайты) в разметку холста.

render_board(...) -> html-фрагмент абсолютно позиционированных элементов.
Режимы раскладки: native (как в игре, 1920x1080) и half (половина 960x1080,
масштаб S, правила размещения групп окон — RULES).
"""
import html, io, json, os, re

PROJ = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local")
EXP = os.path.join(PROJ, "uiexport")
S = 960 / 1300.0

# группа окна -> (режим, якорь в игре, точка в половине)
RULES = [
    ("GameCanvas/DockUI/DestinationButtonContainer", "world", None, None),
    ("Canvas/UIFocusObject", "world", None, None),
    ("GameCanvas/DockUI/DockProgress", "anchor", (960, 270), (480, 270)),
    ("GameCanvas/DockUI/DockNameContainer", "anchor", (960, 0), (480, 0)),
    ("GameCanvas/TopPanel", "anchor", (960, 0), (480, 0)),
    ("GameCanvas/PlayerSlidePanel", "anchor", (1920, 0), (960, 89)),
    ("GameCanvas/CursorProxy", "anchor", (1920, 0), (960, 89)),
    ("GameCanvas/HeldItemContainer", "anchor", (1920, 0), (960, 89)),
    ("Tooltip/", "anchor", (1920, 0), (960, 89)),
    ("GameCanvas/DestinationUI", "anchor", (0, 0), (0, 44)),
    ("GameCanvas/UpgradeGridPanel", "anchor", (0, 0), (0, 44)),
    ("GameCanvas/DialogueView", "anchor", (585, 1080), (10, 1074)),
    ("Canvas/ControlPromptPanel", "anchor", (1920, 1080), (960, 1080)),
    ("GameCanvas/CombinedMinigameView", "fit", (0, 540), (0, 390), 0.66),   # окно лова + лоток + подсказка: левая колонка, рядом с трюмом   # окно лова: низ слева, под трюмом
    ("GameCanvas/TutorialPopup", "anchor", (0, 540), (0, 540)),
    ("GameCanvas/Abilities/ActiveAbility", "anchor", (0, 1080), (0, 1080)),
    # окна каюты: на весь экран в игре -> в половине своего игрока, уменьшены до её ширины
    ("PopupCanvas/MapWindow", "fit", (960, 540), (480, 430), 0.62),
    ("PopupCanvas/QuestWindow", "fit", (960, 540), (480, 560), 0.555),
    ("PopupCanvas/EncyclopediaWindow", "fit", (960, 540), (480, 560), 0.53),
    ("PopupCanvas/MessagesWindow", "fit", (960, 540), (480, 560), 0.738),
    ("", "anchor", (960, 540), (480, 540)),
]

# порядок отрисовки в половине: диалог (портрет) — под панелями
def draw_rank(path):
    return 0 if path.startswith("GameCanvas/DialogueView") else 1


TINT_OVERRIDE = {"PromptBackground": (0, 0, 0)}
# (часть пути, начало имени спрайта, цвет): игра красит их вершинными эффектами
TINT_PATH = [("DestinationButton", "square", (14, 14, 14)), ("IconButton", "square", (14, 14, 14)),
             ("CombinedMinigameView", "square", (128, 30, 34)), ("", "Button_White", (16, 16, 16))]

# группы, которые игра рисует не спрайтами: вырезка из снимка игры (файл, x, y, w, h в игре)
REPLACE = {"GameCanvas/TopPanel": ("clock.png", (800, 0, 410, 132))}
COMPASS_HALF = (440, 4, 80, 74)       # x, y, w, h в половине
TIME_SCREEN = (960 - 100, 0, 201, 97)  # по центру всего экрана


def rule_for(path):
    for r in RULES:
        if path.startswith(r[0]):
            return r[1], r[2], r[3], (r[4] if len(r) > 4 else S)
    return RULES[-1][1], RULES[-1][2], RULES[-1][3], S


def hexcol(h):
    h = h.lstrip("#")
    r, g, b, a = (int(h[i:i + 2], 16) for i in (0, 2, 4, 6))
    return r, g, b, a / 255.0


def css_rgba(h):
    r, g, b, a = hexcol(h)
    return "rgba(%d,%d,%d,%.3f)" % (r, g, b, a)


TAG_RE = re.compile(r"<[^>]+>")


def rich_to_html(rich, plain):
    s = rich if rich else plain
    out, pos, stack = [], 0, []
    for m in TAG_RE.finditer(s):
        out.append(html.escape(s[pos:m.start()]))
        tag = m.group(0)[1:-1].strip()
        low = tag.lower()
        if low.startswith("color="):
            col = tag[6:].strip("\"'")
            out.append('<span style="color: %s">' % (col if col.startswith("#") else col))
            stack.append("span")
        elif low in ("/color",) and stack:
            out.append("</span>"); stack.pop()
        elif low in ("b",):
            out.append('<span style="font-weight: 700">'); stack.append("span")
        elif low in ("/b", "/i") and stack:
            out.append("</span>"); stack.pop()
        elif low in ("i",):
            out.append('<span style="font-style: italic">'); stack.append("span")
        elif low.startswith("sprite"):
            out.append('<span style="display: inline-block; width: 1.05em; height: 1.05em; border-radius: 50%; background: #f3eadb; color: #111; font-size: .8em; line-height: 1.3em; text-align: center; vertical-align: .05em">X</span>')
        elif low.startswith("br"):
            out.append("<br>")
        pos = m.end()
    out.append(html.escape(s[pos:]))
    out.extend("</span>" for _ in stack)
    return "".join(out).replace("\n", "<br>")


def align_css(al):
    h = "center"
    if "Left" in al: h = "left"
    elif "Right" in al: h = "right"
    v = "center"
    if al.startswith("Top"): v = "flex-start"
    elif al.startswith("Bottom") or al.startswith("Baseline"): v = "flex-end"
    jh = {"left": "flex-start", "right": "flex-end", "center": "center"}[h]
    return h, v, jh


class Board:
    def __init__(self, sprite_url, mode="half", offset_x=0):
        self.url = sprite_url      # имя файла спрайта -> url
        self.mode = mode
        self.ox = offset_x
        self.used = set()
        self.multiply = False
        self.dims = None           # имя спрайта -> (ширина, высота) файла

    def geom(self, n):
        cx, cy, rw, rh = n["cx"], n["cy"], n["rw"], n["rh"]
        k = 1.0
        if self.mode == "half" and n["path"].startswith("PopupCanvas/") and n["path"].endswith("/Container/Scrim"):
            # затемнение окна каюты — как в оригинале, на весь экран (на всю половину)
            return 480 + self.ox, 540, 960, 1080, 1.0
        if self.mode == "half":
            mode, a, b, kk = rule_for(n["path"])
            if mode == "world":
                cx, cy, k = cx - 480, cy, S
            else:
                cx, cy, k = (cx - a[0]) * kk + b[0], (cy - a[1]) * kk + b[1], kk
            rw, rh = rw * k, rh * k
        return cx + self.ox, cy, rw, rh, k

    def node(self, n):
        cx, cy, rw, rh, k = self.geom(n)
        if rw < 0.5 or rh < 0.5:
            return ""
        rot = n.get("rot", 0) % 360
        base = "position: absolute; left: %.1fpx; top: %.1fpx; width: %.1fpx; height: %.1fpx; box-sizing: border-box" % (cx - rw / 2, cy - rh / 2, rw, rh)
        if abs(rot) > 0.05 and abs(rot - 360) > 0.05:
            base += "; transform: rotate(%.2fdeg)" % (-rot)
        alpha = n.get("alpha", 1)
        parts = []
        img = n.get("image")
        raw = n.get("raw")
        if raw:
            u = self.sprite(raw["texture"])
            r, g, b, a = hexcol(raw["color"])
            parts.append('<img src="%s" alt="" style="%s; opacity: %.3f; display: block">' % (u, base, a * alpha))
        if img:
            parts.append(self.image(n, img, base, alpha, k))
        txt = n.get("text")
        if txt:
            parts.append(self.text(n, txt, base, alpha, k))
        return "\n".join(p for p in parts if p)

    def sprite(self, name):
        self.used.add(name)
        return self.url(name)

    def image(self, n, img, base, alpha, k):
        r, g, b, a = hexcol(img["color"])
        op = a * alpha
        if img["type"] == "Solid" or not img.get("sprite"):
            return '<div style="%s; background: rgba(%d,%d,%d,%.3f)"></div>' % (base, r, g, b, op)
        u = self.sprite(img["sprite"])
        for key, col in TINT_OVERRIDE.items():
            if img["sprite"].startswith(key):
                r, g, b = col
        for part, key, col in ([] if n.get("keep_color") else TINT_PATH):
            if part in n["path"] and img["sprite"].startswith(key):
                r, g, b = col
                break
        white = r > 245 and g > 245 and b > 245 and not n.get("silhouette")
        tint = "rgb(%d,%d,%d)" % (r, g, b)
        typ = img["type"]
        scale = (img.get("refPpu", 100) / max(img.get("ppu", 100), 0.001)) / max(img.get("ppuMul", 1), 0.001) * n.get("scale", 1) * k / max(n.get("scale", 1), 0.0001)
        # n["scale"] — масштаб в игре (у нас холст 1:1), k — масштаб половины
        scale = (img.get("refPpu", 100) / max(img.get("ppu", 100), 0.001)) / max(img.get("ppuMul", 1), 0.001) * abs(n.get("scale", 1)) * k
        if typ == "Sliced":
            L, B, R, T = img["border"]
            if L + B + R + T > 0:
                wT, wR, wB, wL = T * scale, R * scale, B * scale, L * scale
                if white:
                    return ('<div style="%s; opacity: %.3f; border-style: solid; border-width: %.1fpx %.1fpx %.1fpx %.1fpx; '
                            'border-image: url(%s) %d %d %d %d fill stretch"></div>' % (base, op, wT, wR, wB, wL, u, T, R, B, L))
                rw_, rh_ = n["rw"] * k, n["rh"] * k
                if self.multiply and not n.get("keep_color") and wL + wR <= rw_ + 0.5 and wT + wB <= rh_ + 0.5:
                    # умножение цвета на 9-slice спрайт: сам спрайт + слой цвета с mix-blend multiply по его маске
                    return ('<div style="%s; opacity: %.3f; border-style: solid; border-width: %.1fpx %.1fpx %.1fpx %.1fpx; '
                            'border-image: url(%s) %d %d %d %d fill stretch"></div>\n'
                            '<div style="%s; opacity: %.3f; background: %s; mix-blend-mode: multiply; -webkit-mask-box-image: url(%s) %d %d %d %d stretch; '
                            '-webkit-mask-box-image-width: %.1fpx %.1fpx %.1fpx %.1fpx"></div>'
                            % (base, op, wT, wR, wB, wL, u, T, R, B, L, base, op, tint, u, T, R, B, L, wT, wR, wB, wL))
                return ('<div style="%s; opacity: %.3f; background: %s; -webkit-mask-box-image: url(%s) %d %d %d %d stretch; '
                        '-webkit-mask-box-image-width: %.1fpx %.1fpx %.1fpx %.1fpx"></div>' % (base, op, tint, u, T, R, B, L, wT, wR, wB, wL))
        if typ == "Tiled" and sum(img["border"]) > 0:
            L, B, R, T = img["border"]
            wT, wR, wB, wL = T * scale, R * scale, B * scale, L * scale
            return ('<div style="%s; opacity: %.3f; border-style: solid; border-width: %.1fpx %.1fpx %.1fpx %.1fpx; '
                    'border-image: url(%s) %d %d %d %d fill round"></div>' % (base, op, wT, wR, wB, wL, u, T, R, B, L))
        if typ == "Tiled":
            sw, sh = img["size"]
            tw, th = sw * scale, sh * scale
            if white:
                return '<div style="%s; opacity: %.3f; background-image: url(%s); background-size: %.1fpx %.1fpx; background-repeat: repeat"></div>' % (base, op, u, tw, th)
            return ('<div style="%s; opacity: %.3f; background: %s; -webkit-mask-image: url(%s); -webkit-mask-size: %.1fpx %.1fpx; '
                    '-webkit-mask-repeat: repeat"></div>' % (base, op, tint, u, tw, th))
        fit = "contain" if img.get("preserveAspect") else "100% 100%"
        pos = "center"
        dim = self.dims(img["sprite"]) if self.dims else None
        if dim and img.get("size") and (abs(dim[0] - img["size"][0]) > 1 or abs(dim[1] - img["size"][1]) > 1):
            # спрайт в атласе обрезан по содержимому: картинка занимает часть прямоугольника
            # (offset — смещение обрезки от левого нижнего угла; без него — по центру)
            sw, sh = img["size"]
            rw, rh = n["rw"] * k, n["rh"] * k
            if img.get("preserveAspect"):
                sx = sy = min(rw / max(sw, 1), rh / max(sh, 1))
            else:
                sx, sy = rw / max(sw, 1), rh / max(sh, 1)
            x0, y0 = (rw - sw * sx) / 2, (rh - sh * sy) / 2
            fit = "%.1fpx %.1fpx" % (dim[0] * sx, dim[1] * sy)
            off = img.get("offset")
            if off:
                pos = "%.1fpx %.1fpx" % (x0 + off[0] * sx, y0 + (sh - off[1] - dim[1]) * sy)
        clip = ""
        fill = img.get("fill")
        if typ == "Filled" and fill is not None and fill < 0.999:
            m = img.get("fillMethod") or ""
            if m == "Horizontal":
                clip = "; clip-path: inset(0 %.1f%% 0 0)" % ((1 - fill) * 100)
            elif m == "Vertical":
                clip = "; clip-path: inset(%.1f%% 0 0 0)" % ((1 - fill) * 100)
            elif fill <= 0.001:
                return ""
            else:
                ang = fill * 360
                if white:
                    return ('<div style="%s; opacity: %.3f; background: url(%s) center/%s no-repeat; '
                            '-webkit-mask-image: conic-gradient(#000 0deg %.1fdeg, transparent %.1fdeg)"></div>' % (base, op, u, fit, ang, ang))
                return ('<div style="%s; opacity: %.3f; background: %s; -webkit-mask-image: url(%s), conic-gradient(#000 0deg %.1fdeg, transparent %.1fdeg); '
                        '-webkit-mask-size: %s, 100%% 100%%; -webkit-mask-position: center; -webkit-mask-repeat: no-repeat; -webkit-mask-composite: source-in; mask-composite: intersect"></div>'
                        % (base, op, tint, u, ang, ang, fit))
        if white:
            return '<div style="%s; opacity: %.3f; background: url(%s) %s/%s no-repeat%s"></div>' % (base, op, u, pos, fit, clip)
        if self.multiply and not n.get("silhouette"):
            # цвет Image в Unity умножается на спрайт: рисунок внутри спрайта сохраняется
            return ('<div style="%s; opacity: %.3f; background: url(%s) %s/%s no-repeat, %s; background-blend-mode: multiply; '
                    '-webkit-mask-image: url(%s); -webkit-mask-size: %s; -webkit-mask-position: %s; -webkit-mask-repeat: no-repeat%s"></div>'
                    % (base, op, u, pos, fit, tint, u, fit, pos, clip))
        return ('<div style="%s; opacity: %.3f; background: %s; -webkit-mask-image: url(%s); -webkit-mask-size: %s; '
                '-webkit-mask-position: %s; -webkit-mask-repeat: no-repeat%s"></div>' % (base, op, tint, u, fit, pos, clip))

    def text(self, n, t, base, alpha, k):
        val = t.get("value", "")
        if "at the right time to reel faster" in val:
            t = dict(t, rich='Нажмите <sprite=0> в <color=#5FC7C1>нужный момент</color>, чтобы подсечь <color=#7FD08C>быстрее</color>.')
        if "нет оборудования" in val:
            return ""
        r, g, b, a = hexcol(t["color"])
        h, v, jh = align_css(t.get("align", "Center"))
        size = t["size"] * k
        fam = "'Oswald', sans-serif"
        weight = 500 if (t.get("font") or "").startswith("Front Page") else 400
        upper = "; text-transform: uppercase" if t.get("upper") or (t.get("font") or "").startswith("Front Page") else ""
        ls = t.get("spacing", 0) / 100.0
        rich = t.get("rich")
        if rich and len(TAG_RE.sub("", rich)) > len(val) + 20:
            rich = None    # игра показывает только часть текста (обрезка TMP) — берём видимое
        body = rich_to_html(rich, val)
        # однострочная надпись в игре (поле по размеру текста): без переноса, лишнее уходит за край поля
        single = chr(10) not in val and n["rh"] < 1.9 * max(t["size"], 1)
        return ('<div style="%s; display: flex; align-items: %s; justify-content: %s; color: rgba(%d,%d,%d,%.3f); '
                'font-family: %s; font-weight: %d; font-size: %.1fpx; line-height: 1.22; letter-spacing: %.3fem; text-align: %s%s; '
                'overflow: visible; white-space: normal"><div style="%s">%s</div></div>'
                % (base, v, jh, r, g, b, a * alpha, fam, weight, size, ls, h, upper,
                   "white-space: nowrap; flex: none" if single else "width: 100%", body))

    def render(self, export_name, tutorial=False, replace_url=None, shared_time=True, only=None):
        d = json.load(io.open(os.path.join(EXP, export_name + ".clean.json"), encoding="utf-8"))
        if only:
            d["nodes"] = [n for n in d["nodes"] if any(n["path"].startswith(o) for o in only)]
        nodes = [n for n in d["nodes"] if not n["path"].startswith("GameCanvas/TutorialPopup")
                 and (export_name == "dock" or not n["path"].startswith("Canvas/UIFocusObject"))
                 and not (tutorial and n["path"].startswith("Tooltip/"))]
        extra = []
        if replace_url:
            pre = "GameCanvas/TopPanel"
            if any(n["path"].startswith(pre) for n in nodes):
                nodes = [n for n in nodes if not n["path"].startswith(pre)]
                if self.mode == "half":
                    x, y, w, h = COMPASS_HALF
                    extra.append('<img src="%s" alt="Компас игрока" style="position: absolute; left: %dpx; top: %dpx; width: %dpx; height: %dpx; display: block">'
                                 % (replace_url("compass.png"), x + self.ox, y, w, h))
                    if shared_time:
                        x, y, w, h = TIME_SCREEN
                        extra.append('<img src="%s" alt="Общее время" style="position: absolute; left: %dpx; top: %dpx; width: %dpx; height: %dpx; display: block">'
                                     % (replace_url("time.png"), x + self.ox, y, w, h))
                else:
                    img, (x, y, w, h) = REPLACE[pre]
                    extra.append('<img src="%s" alt="" style="position: absolute; left: %dpx; top: %dpx; width: %dpx; height: %dpx; display: block">'
                                 % (replace_url(img), x, y, w, h))
        if self.mode == "half":
            nodes = sorted(enumerate(nodes), key=lambda p: (draw_rank(p[1]["path"]), p[0]))
            nodes = [n for _, n in nodes]
        return "\n".join([x for x in (self.node(n) for n in nodes) if x] + extra)
