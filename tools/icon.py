"""Иконка установщика (installer/icon.ico): квадратный кадр с лодкой и названием мода,
как на обложке README.

  python tools/icon.py <кадр.png> <выход.ico> [превью.png]

Крупные размеры (64–256) — кадр с надписью «DREDGE / SPLIT-SCREEN CO-OP»; мелкие (16–48)
— только «DREDGE» крупно: мелкий текст на значке всё равно не прочитать.
Кадр — тот же, что у обложки (команда стенда heroshot).
"""
import sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

IMPACT = 'C:/Windows/Fonts/impact.ttf'
CREAM = (250, 240, 226)
SHADOW = (40, 22, 26)
BIG = 1024


def spaced_left(d, xy, text, f, spacing, fill):
    x, y = xy
    for ch in text:
        d.text((x, y), ch, font=f, fill=fill)
        x += d.textlength(ch, font=f) + spacing


def spaced_width(d, text, f, spacing):
    return sum(d.textlength(ch, font=f) for ch in text) + spacing * (len(text) - 1)


def with_shadow(base, draw_text, blur):
    sh = Image.new('RGBA', base.size, (0, 0, 0, 0))
    draw_text(ImageDraw.Draw(sh), SHADOW + (210,))
    base = Image.alpha_composite(base, sh.filter(ImageFilter.GaussianBlur(blur)))
    fg = Image.new('RGBA', base.size, (0, 0, 0, 0))
    draw_text(ImageDraw.Draw(fg), CREAM + (255,))
    return Image.alpha_composite(base, fg)


def square(shot):
    """Квадрат слева от середины кадра: левая лодка внизу справа, над ней — небо под надпись."""
    w, h = shot.size
    side = h
    x0 = round(w * 0.085)
    return shot.crop((x0, 0, x0 + side, side)).resize((BIG, BIG), Image.LANCZOS).convert('RGBA')


def big_icon(shot):
    base = square(shot)
    # затемнение сверху слева — надпись читается
    shade = Image.new('RGBA', base.size, (0, 0, 0, 0))
    ImageDraw.Draw(shade).ellipse([-420, -380, 900, 560], fill=SHADOW + (120,))
    base = Image.alpha_composite(base, shade.filter(ImageFilter.GaussianBlur(120)))
    title = ImageFont.truetype(IMPACT, 250)
    sub = ImageFont.truetype(IMPACT, 84)
    left, top = 56, 60

    def text(d, fill):
        spaced_left(d, (left, top), 'DREDGE', title, 18, fill)
        y = top + title.getbbox('DREDGE')[3] + 26
        d.line([(left + 4, y), (left + 840, y)], fill=fill, width=7)
        spaced_left(d, (left + 2, y + 22), 'SPLIT-SCREEN CO-OP', sub, 9, fill)

    return with_shadow(base, text, 12)


def small_icon(shot):
    base = square(shot)
    shade = Image.new('RGBA', base.size, SHADOW + (90,))
    base = Image.alpha_composite(base, shade)
    d0 = ImageDraw.Draw(base)
    f = ImageFont.truetype(IMPACT, 420)
    spacing = 6
    tw = spaced_width(d0, 'DREDGE', f, spacing)
    f = ImageFont.truetype(IMPACT, int(420 * (BIG - 70) / tw))   # во всю ширину
    tw = spaced_width(d0, 'DREDGE', f, spacing)
    box = f.getbbox('DREDGE')
    x = (BIG - tw) / 2
    y = (BIG - (box[3] - box[1])) / 2 - box[1] - 40

    def text(d, fill):
        spaced_left(d, (x, y), 'DREDGE', f, spacing, fill)
        d.rectangle([60, y + box[3] + 40, BIG - 60, y + box[3] + 80], fill=fill)   # «полоса» как на обложке

    return with_shadow(base, text, 16)


def main(src, dst, preview=None):
    shot = Image.open(src).convert('RGB')
    big, small = big_icon(shot), small_icon(shot)
    sizes = [256, 128, 64, 48, 32, 24, 16]
    frames = [(big if s >= 64 else small).resize((s, s), Image.LANCZOS) for s in sizes]
    frames[0].save(dst, format='ICO', sizes=[(s, s) for s in sizes], append_images=frames[1:])
    if preview:
        sheet = Image.new('RGBA', (256 + 128 + 64 + 48 + 32 + 24 + 16 + 8 * 7, 256), (30, 30, 34, 255))
        x = 0
        for fr in frames:
            sheet.paste(fr, (x, 0), fr)
            x += fr.width + 8
        sheet.save(preview)
    print(dst, sizes)


if __name__ == '__main__':
    main(*sys.argv[1:4])
