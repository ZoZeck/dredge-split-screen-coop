# -*- coding: utf-8 -*-
"""Сцены половины экрана из настоящих элементов игры: позиции и превью."""
import io, json, os, sys
from PIL import Image

PROJ = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local")
EL = os.path.join(PROJ, "screens", "elements")
WORLD = os.path.join(PROJ, "screens", "world")
OUT = os.path.join(PROJ, "screens", "mock")
os.makedirs(OUT, exist_ok=True)
S = 960 / 1300.0


def size(name):
    w, h = Image.open(os.path.join(EL, name + ".png")).size
    return int(round(w * S)), int(round(h * S))


def bg(src, name):
    im = Image.open(os.path.join(WORLD, src)).convert("RGB").crop((480, 0, 1440, 1080))
    im.save(os.path.join(OUT, name + ".jpg"), quality=86)
    return name + ".jpg"


# фоны: центральная полоса 960 — то, что видит камера половины
BG = {
    "dock": bg("01-bg-dock.png", "bg_dock"),
    "fish": bg("02-bg-fish.png", "bg_fish"),
    "ship": bg("03-bg-ship.png", "bg_ship"),
    "sea": bg("01-bg-sea.png", "bg_sea"),
}


def place(name, x=None, y=None, right=None, bottom=None, cx=None, label=""):
    w, h = size(name)
    if right is not None: x = 960 - right - w
    if bottom is not None: y = 1080 - bottom - h
    if cx is not None: x = int(cx - w / 2)
    return {"el": name, "x": int(x), "y": int(y), "w": w, "h": h, "label": label}


clock_w, _ = size("clock")
CLOCK = place("clock", x=480 - int((960 - 800) * S), y=0, label="Часы и компас")
INV_Y = int(round(65 * S))          # трюм: панель с 120 вместо 65 (вирт.)
inv = lambda n: place(n, right=0, y=INV_Y, label="Трюм")
DLG = lambda n: place(n, x=10, bottom=6, label="Реплика и имя")
SHOP_Y = int(round(145 * S))        # магазин: тело с 240 (вирт.), заголовок ниже часов

SCENES = {
    "Dock": ("Причал", "dock", [
        CLOCK,
        place("dock_name", cx=480, y=int(round(150 * S)) - int(round(10 * S)), label="Название порта"),
        place("dock_debt", cx=480, y=229 - int(round(4 * S)), label="Долг за корабль"),
        place("btn_ship", cx=440, y=360, label="Кнопка места"),
        place("btn_fish", cx=800, y=455, label="Кнопка места, выбрана"),
        place("btn_hold", cx=420, y=633, label="Кнопка места"),
        place("dock_actions", cx=122, y=579, label="Ремонт, сон, меню"),
        place("dock_ytab", right=0, y=81, label="Трюм (Y)"),
        place("dock_prompts", right=0, bottom=0, label="Подсказки"),
    ]),
    "Fishmonger": ("Торговец рыбой", "fish", [
        place("fish_portrait", x=0, bottom=6 + size("fish_dialog")[1] - 40, label="Портрет, под панелями"),
        CLOCK,
        inv("fish_inventory"),
        DLG("fish_dialog"),
        place("fish_prompts", right=0, bottom=0, label="Подсказки"),
    ]),
    "Shipwright": ("Корабельщик", "ship", [
        place("ship_portrait", x=40, bottom=6 + size("ship_dialog")[1] - 40, label="Портрет, под панелями"),
        CLOCK,
        place("shop_panel", x=0, y=SHOP_Y, label="Магазин"),
        inv("inventory"),
        DLG("ship_dialog"),
        place("ship_prompts", right=0, bottom=0, label="Подсказки"),
    ]),
    "Sea": ("В море, трюм открыт", "sea", [
        CLOCK,
        inv("fish_inventory"),
        place("tooltip", right=size("fish_inventory")[0] + 6, y=330, label="Подсказка предмета"),
        place("sea_ability", x=0, bottom=0, label="Умения"),
        place("sea_prompts", right=0, bottom=0, label="Подсказки"),
    ]),
}

# превью для себя
for key, (title, b, items) in SCENES.items():
    im = Image.open(os.path.join(OUT, BG[b])).convert("RGBA")
    for it in items:
        e = Image.open(os.path.join(EL, it["el"] + ".png")).convert("RGBA").resize((it["w"], it["h"]), Image.LANCZOS)
        im.alpha_composite(e, (max(0, it["x"]), max(0, it["y"])) if it["x"] >= 0 and it["y"] >= 0 else (it["x"], it["y"]))
    im.convert("RGB").save(os.path.join(OUT, "preview_%s.jpg" % key), quality=85)

json.dump({k: {"title": v[0], "bg": BG[v[1]], "items": v[2]} for k, v in SCENES.items()},
          io.open(os.path.join(OUT, "scenes.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("ok")
