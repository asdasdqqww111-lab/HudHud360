#!/usr/bin/env python3
"""Build HudHud assets from the unmodified RC5 master (Pillow + numpy).
Run from any directory: python branding/make_assets.py
"""
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageOps

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
OUT = HERE / 'out'
ASSETS = ROOT / 'src/HudHud360.App/Assets'
DARK = '#0C0E12'
LIGHT = '#F3F4F6'
SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256, 512, 1024]
LANCZOS = Image.Resampling.LANCZOS


def clean(master):
    # This master contains both transparent white haze and baked-in white edge
    # pixels. Estimate the original ink locally; keep subpixel edge coverage,
    # not the white matte. Do not erase the gold's interior highlights.
    a = np.asarray(master, dtype=np.float32)
    rgb, alpha = a[:, :, :3], a[:, :, 3] / 255
    ink = (alpha > .95) & (rgb.min(2) < 156)
    def blur(values):
        im = Image.fromarray(np.uint8(values))
        return np.asarray(im.filter(ImageFilter.BoxBlur(2)), dtype=np.float32)
    weight = blur(255 * ink)
    local = np.stack([blur(c * ink) for c in rgb.transpose(2, 0, 1)], 2)
    local = np.clip(255 * local / np.maximum(weight[:, :, None], 1), 0, 255)
    coverage = np.clip((255 - rgb.min(2)) / np.maximum(255 - local.min(2), 1), 0, 1)
    edge = (rgb.min(2) >= 156) | (alpha < .95)
    alpha = np.where(edge, np.minimum(alpha, coverage), alpha)
    alpha[(weight == 0) | (alpha < .08)] = 0
    return np.where(edge[:, :, None], local, rgb), np.uint8(alpha * 255)


def gradient(value, stops):
    return np.stack([np.interp(value, list(stops), c) for c in zip(*stops.values())], 2)


def variant(rgb, alpha, night):
    r, g, b = rgb.transpose(2, 0, 1)
    y, x = np.indices(alpha.shape)
    # Separate gold and graphite by chroma, including the dark bronze shadows.
    # The two wordmarks are neutral; the separator and lower digits are gold.
    # Very dark bronze in the zero and tail belongs to the graphite inlay.
    # Reduce chroma noise there without changing the silhouette.
    gold = np.clip((r - b - 21) / 24, 0, 1)
    gold = np.where((g < 31) & ((x > 930) | (y > 385)), 0, gold)
    gold = np.where(y >= 510, ((x > 702) & (x < 755)) | (y > 664), gold)
    gold = gold[:, :, None]
    if night:
        silver = gradient(g, {0:(130,151,177), 12:(159,178,199), 30:(196,211,227), 72:(246,249,254), 150:(205,221,237)})
        # Keep the small eye and the internal seam of the crest distinct from
        # the surrounding bright gold. They never touch the background.
        eye = (x > 593) & (x < 633) & (y > 119) & (y < 141) & (g < 65)
        silver[eye] = (31, 38, 48)
        metal = gradient(g, {0:(177,119,33), 50:(206,140,38), 115:(239,170,43), 170:(255,197,68), 220:(255,225,145), 255:(255,244,196)})
        result = silver * (1 - gold) + metal * gold
    else:
        # Keep the original graphite. Compress the gold highlights on white,
        # retaining tonal separation rather than clipping them to a flat hue.
        metal = gradient(g, {0:(62,25,0), 55:(120,57,3), 115:(162,93,3), 175:(187,119,7), 226:(207,143,28), 255:(221,166,62)})
        # Use darker gold at exposed edges and on the tiny lower digits.
        inside = np.asarray(Image.fromarray(alpha).filter(ImageFilter.MinFilter(11))) == 255
        metal *= np.where(inside & (y < 510), 1.0, .86)[:, :, None]
        result = rgb * (1 - gold) + metal * gold
    result[alpha == 0] = 0
    return Image.fromarray(np.dstack((np.uint8(np.clip(result, 0, 255)), alpha)))


def fit(src, box):
    return ImageOps.contain(src, box, method=LANCZOS)


def center(canvas, src):
    canvas.alpha_composite(src, ((canvas.width - src.width) // 2, (canvas.height - src.height) // 2))
    return canvas


def splash(full, bg):
    card = Image.new('RGBA', (960, 600))
    ImageDraw.Draw(card).rounded_rectangle((0, 0, 959, 599), radius=36, fill=bg)
    return center(card, fit(full, (820, 508))).resize((480, 300), LANCZOS)


def icon(mark, size):
    # The Windows executable/taskbar cannot follow the in-app setting. Use a
    # stable charcoal tile with silver/gold ink and transparent rounded corners.
    n = size * 4
    tile = Image.new('RGBA', (n, n))
    ImageDraw.Draw(tile).rounded_rectangle((0, 0, n-1, n-1), radius=round(n*.22), fill=DARK)
    side = round(n * (.94 if size <= 32 else .88))
    center(tile, fit(mark, (side, side)))
    return tile.resize((size, size), LANCZOS)


def build():
    OUT.mkdir(exist_ok=True)
    ASSETS.mkdir(exist_ok=True)
    master = Image.open(HERE / 'source/logo-master.png').convert('RGBA')
    rgb, alpha = clean(master)
    # This lockup has a clear gap between the bird + 360 and the lettering.
    # Do not guess a split through a new logo if the master changes.
    if master.size != (1418, 797) or alpha[500:520].any():
        raise ValueError('Check master dimensions and lockup gap before regenerating')
    for night in (False, True):
        art = variant(rgb, alpha, night)
        full = art.crop(art.getbbox())
        top = art.crop((0, 0, art.width, 510))
        mark = top.crop(top.getbbox())
        padded = ImageOps.expand(full, border=47, fill=(0, 0, 0, 0))
        shipped = center(Image.new('RGBA', (1024, 599)), fit(padded, (1024, 599)))
        compact = center(Image.new('RGBA', (512, 320)), fit(mark, (482, 290)))
        suffix = '-dark' if night else ''
        shipped.save(ASSETS / f'logo-full{suffix}.png')
        shipped.save(OUT / f'hudhud360-logo-full{suffix}-1024.png')
        compact.save(ASSETS / f'mark{suffix}.png')
        splash(shipped, DARK if night else LIGHT).save(ASSETS / ('splash.png' if night else 'splash-light.png'))
        if not night:
            fit(full, (1024, 1024)).save(OUT / 'hudhud360-logo-1024.png')
            fit(full, (1024, 1024)).save(OUT / 'hudhud360-logo-master.png')
            fit(mark, (1024, 1024)).save(OUT / 'hudhud360-mark-1024.png')
            continue
        frames = {s: icon(mark, s) for s in SIZES}
        for s, frame in frames.items():
            frame.save(OUT / f'hudhud360-icon-{s}.png')
        frames[256].save(ASSETS / 'logo.png')
        frames[256].save(ASSETS / 'HudHud360.ico', sizes=[(s,s) for s in SIZES if s <= 256],
                         append_images=[frames[s] for s in SIZES if s < 256])
        for scale, suffix in [(1,''), (2,'-2x')]:
            for name, w, h, src, width in [('small',55,58,mark,48), ('large',164,314,shipped,150)]:
                bg = Image.new('RGBA', (w*scale, h*scale), DARK)
                center(bg, fit(src, (width*scale, h*scale))).convert('RGB').save(
                    ROOT / 'installer' / f'wizard-{name}{suffix}.bmp')


if __name__ == '__main__':
    build()
