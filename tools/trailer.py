"""Мини-трейлер для README: склейка половин экрана из разных дублей (команда стенда record).

  python tools/trailer.py <папка с дублями> <выход.gif|.webp> [папка для кадров монтажа]
  Для README: TRAILER_W=960 TRAILER_FPS=15 python tools/trailer.py local/trailer docs/images/trailer.webp
  GIF для Steam (до 5 МБ): TRAILER_W=560 TRAILER_FPS=12 TRAILER_COLORS=160 python tools/trailer.py local/trailer docs/images/trailer.gif

Каждый кадр трейлера — левая половина из одного дубля, правая из другого: игроки
в разных местах карты в одно и то же игровое время (время на съёмке остановлено,
общие часы на шве совпадают).
"""
import os
import sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

W = int(os.environ.get('TRAILER_W', 640))   # размер GIF (TRAILER_W=960 — для монтажа)
H = W * 9 // 16
FPS = int(os.environ.get('TRAILER_FPS', 12))
SRC_FPS = 15


def frames(root, take):
    d = os.path.join(root, take)
    return sorted(os.path.join(d, f) for f in os.listdir(d) if f.endswith('.jpg'))


def half(path, side):
    im = Image.open(path).convert('RGB')
    w, h = im.size
    return im.crop((0, 0, w // 2, h)) if side == 'L' else im.crop((w // 2, 0, w, h))


def pair(lpath, rpath):
    l, r = half(lpath, 'L'), half(rpath, 'R')
    im = Image.new('RGB', (l.width * 2, l.height))
    im.paste(l, (0, 0)); im.paste(r, (l.width, 0))
    return im.resize((W, H), Image.LANCZOS)


def segment(root, ltake, lstart, rtake, rstart, seconds):
    lf, rf = frames(root, ltake), frames(root, rtake)
    out = []
    for i in range(int(seconds * FPS)):
        k = int(i * SRC_FPS / FPS)
        out.append(pair(lf[min(lstart + k, len(lf) - 1)], rf[min(rstart + k, len(rf) - 1)]))
    return out


MASK = Image.new('L', (W, H), 0)
MASK.paste(255, (W // 2, 0, W, H))   # правая половина


def fade(a, b, n):
    return [Image.blend(a, b, (i + 1) / (n + 1)) for i in range(n)]


def end_card(hero_path, seconds):
    hero = Image.open(hero_path).convert('RGB')
    hh = round(W * hero.height / hero.width)
    card = Image.new('RGB', (W, H), (8, 6, 10))
    card.paste(hero.resize((W, hh), Image.LANCZOS), (0, (H - hh) // 2 - 18))
    f = ImageFont.truetype('C:/Windows/Fonts/bahnschrift.ttf', 17)
    f.set_variation_by_name('SemiBold SemiCondensed')
    d = ImageDraw.Draw(card)
    text = 'TWO BOATS  ·  TWO GAMEPADS  ·  ONE SCREEN'
    tw = d.textlength(text, font=f)
    d.text(((W - tw) / 2, (H + hh) / 2 - 4), text, font=f, fill=(232, 222, 206))
    return [card] * int(seconds * FPS)


def label(frames, text, side):
    """Крупная надпись по центру по высоте, вплотную к шву: слева — до середины, справа — от середины."""
    f = ImageFont.truetype('C:/Windows/Fonts/impact.ttf', int(H * 0.2))
    gap = int(W * 0.025)
    out = []
    for im in frames:
        im = im.copy().convert('RGBA')
        sh = Image.new('RGBA', im.size, (0, 0, 0, 0)); d = ImageDraw.Draw(sh)
        txt = Image.new('RGBA', im.size, (0, 0, 0, 0)); dt = ImageDraw.Draw(txt)
        spacing = int(H * 0.008)
        widths = [dt.textlength(ch, font=f) for ch in text]
        total = sum(widths) + spacing * (len(text) - 1)
        box = f.getbbox(text)
        y = H / 2 - (box[1] + box[3]) / 2
        x = W / 2 - gap - total if side == 'L' else W / 2 + gap
        for ch, w in zip(text, widths):
            d.text((x + 3, y + 4), ch, font=f, fill=(10, 8, 12, 200))
            dt.text((x, y), ch, font=f, fill=(250, 244, 232, 255))
            x += w + spacing
        im = Image.alpha_composite(im, sh.filter(ImageFilter.GaussianBlur(5)))
        out.append(Image.alpha_composite(im, txt).convert('RGB'))
    return out


def concat_lr(left, right):
    """Левая половина из одного ряда кадров, правая — из другого (одинаковой длины)."""
    return [Image.merge('RGB', [Image.composite(r.getchannel(c), l.getchannel(c), MASK) for c in 'RGB'])
            for l, r in zip(left, right)]


def main(root, out, frames_dir=None):
    s1 = segment(root, 'shotA', 0, 'ds2', 0, 2.0)                  # закат: Большая Соль | Хребет Дьявола
    # Дальше половины меняются по очереди: сначала левая, через 1–1,5 с — правая.
    #   P1: ловит рыбу 4,5 с -> резко ночь: идёт к огням форта под сиянием
    #   P2: ещё 1,5 с «Ускорение» -> разговор с торговцем 4,5 с -> резко ночь: монстр, удар, уход на «Ускорении»
    # Финал — встреча двух лодок днём; кончается через 1 с после главного момента:
    #   pass  — дубль meet2, лодки расходятся бортами на кадре 100;
    #   crash — дубль crash, лодки сталкиваются лоб в лоб на кадре 45.
    take, event = {'pass': ('meet2', 100), 'crash': ('crash', 45)}[os.environ.get('TRAILER_END', 'crash')]
    day_l = 4.0                                  # левая половина днём 4 с, правая — на 1,5 с меньше
    l0 = event + SRC_FPS - int(day_l * SRC_FPS)  # первый кадр дня слева
    meet_l = label(segment(root, take, l0, take, l0, day_l), 'SPLIT', 'L')
    meet_r = label(segment(root, take, l0 + int(1.5 * SRC_FPS), take, l0 + int(1.5 * SRC_FPS), day_l - 1.5), 'SCREEN', 'R')
    # P1: ловит рыбу 4,5 с -> ночь у форта 4,5 с -> день, встреча + «SPLIT»
    # P2: «Ускорение» 1,5 с -> торговец 4,5 с -> ночь, монстр 4,5 с (обрезано, пока лодки ещё идут) -> день (тот же момент дубля) + «SCREEN»
    left = segment(root, 'shotB', 0, 'shotB', 0, 4.5) + segment(root, 'calm', 0, 'calm', 0, 4.5) + meet_l
    right = (segment(root, 'ds2', 30, 'ds2', 30, 1.5) + segment(root, 'npc', 8, 'npc', 8, 4.5)
             + segment(root, 'shotD', 36, 'shotD', 36, 4.5) + meet_r)
    seq = s1 + concat_lr(left, right)
    if frames_dir:
        os.makedirs(frames_dir, exist_ok=True)
        for i, im in enumerate(seq):
            im.save(os.path.join(frames_dir, f'trailer_{i:04d}.png'))
    if out.endswith('.webp'):
        # анимированный WebP: полные цвета, сжатие как у видео (GIF — максимум 256 цветов, крупнее)
        seq[0].save(out, save_all=True, append_images=seq[1:], duration=int(1000 / FPS), loop=0, quality=82, method=4)
        print(out, len(seq), 'frames', round(len(seq) / FPS, 1), 's', os.path.getsize(out) // 1024, 'KB')
        return
    # GIF: одна палитра на все кадры (по выборке кадров) — неподвижное (интерфейс, небо) не
    # меняется от кадра к кадру, и GIF хранит только изменившееся; так файл в разы меньше.
    colors = int(os.environ.get('TRAILER_COLORS', 140))
    dither = Image.Dither.FLOYDSTEINBERG if os.environ.get('TRAILER_DITHER', '0') == '1' else Image.Dither.NONE
    sample = seq[::max(1, len(seq) // 24)]
    sheet = Image.new('RGB', (W, H * len(sample)))
    for i, im in enumerate(sample):
        sheet.paste(im, (0, i * H))
    palette = sheet.quantize(colors=colors, method=Image.Quantize.MEDIANCUT)
    pal = [im.quantize(palette=palette, dither=dither) for im in seq]
    pal[0].save(out, save_all=True, append_images=pal[1:], duration=int(1000 / FPS), loop=0, optimize=True, disposal=1)
    print(out, len(seq), 'frames', round(len(seq) / FPS, 1), 's', os.path.getsize(out) // 1024, 'KB')


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else None)
