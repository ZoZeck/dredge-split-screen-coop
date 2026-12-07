"""Обложка README: широкий кадр из игры (команда стенда heroshot) + название мода.

  python tools/hero.py <кадр.png> <выход.jpg>

Шрифт — Impact (есть в Windows), как в трейлере.
"""
import sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

FONT = 'C:/Windows/Fonts/bahnschrift.ttf'
IMPACT = 'C:/Windows/Fonts/impact.ttf'
W = 2400                    # ширина обложки
CREAM = (250, 240, 226)
SHADOW = (40, 22, 26)


def font(size, style):
    f = ImageFont.truetype(FONT, size)
    f.set_variation_by_name(style)
    return f


def spaced(draw, xy_center_top, text, f, spacing, fill):
    """Текст с разрядкой по центру; возвращает высоту строки."""
    widths = [draw.textlength(ch, font=f) for ch in text]
    total = sum(widths) + spacing * (len(text) - 1)
    x = xy_center_top[0] - total / 2
    for ch, w in zip(text, widths):
        draw.text((x, xy_center_top[1]), ch, font=f, fill=fill)
        x += w + spacing
    return f.getbbox(text)[3]


def spaced_left(draw, xy, text, f, spacing, fill):
    """Текст с разрядкой от левого края; возвращает высоту строки."""
    x, y = xy
    for ch in text:
        draw.text((x, y), ch, font=f, fill=fill)
        x += draw.textlength(ch, font=f) + spacing
    return f.getbbox(text)[3]


def layer(size, draw_fn):
    im = Image.new('RGBA', size, (0, 0, 0, 0))
    draw_fn(ImageDraw.Draw(im))
    return im


def main(src, dst):
    shot = Image.open(src).convert('RGB')
    h = round(W * shot.height / shot.width)
    base = shot.resize((W, h), Image.LANCZOS).convert('RGBA')

    # Шрифт — Impact, как надписи SPLIT | SCREEN в трейлере
    title = ImageFont.truetype(IMPACT, 168)
    sub = ImageFont.truetype(IMPACT, 56)
    left, top = 118, 80

    def text(d, fill):
        th = spaced_left(d, (left, top), 'DREDGE', title, 14, fill)
        y = top + th + 18
        d.line([(left + 4, y), (left + 510, y)], fill=fill, width=4)
        spaced_left(d, (left + 2, y + 14), 'SPLIT-SCREEN CO-OP', sub, 6, fill)

    # лёгкое затемнение слева сверху — для читаемости, закат по центру не трогаем
    shade = layer(base.size, lambda d: d.ellipse([-500, -400, 1150, 560], fill=SHADOW + (95,)))
    base = Image.alpha_composite(base, shade.filter(ImageFilter.GaussianBlur(140)))
    sh = layer(base.size, lambda d: text(d, SHADOW + (200,)))
    base = Image.alpha_composite(base, sh.filter(ImageFilter.GaussianBlur(9)))
    base = Image.alpha_composite(base, layer(base.size, lambda d: text(d, CREAM + (255,))))
    base.convert('RGB').save(dst, quality=90, optimize=True, progressive=True)
    print(dst, base.size)


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
