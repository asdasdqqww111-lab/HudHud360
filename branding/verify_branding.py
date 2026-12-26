#!/usr/bin/env python3
"""Verify RC5 logo assets and WPF references. Requires Pillow + numpy.
Pass an optional path to HudHud360.dll to verify embedded resources as well.
"""
import hashlib
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
import numpy as np
from PIL import Image, ImageColor
from make_assets import HERE, ROOT, OUT, ASSETS, SIZES, DARK, LIGHT, splash

APP = ASSETS.parent
# Fingerprint of the unmodified source/ logo shipped in the RC5 archive.
MASTER = 'bafb42f4203114794632e64fbaaf1059a08bc74f8ba71b8691c073fe9215072c'


def check(ok, name):
    if not ok:
        raise ValueError(name)
    print('  PASS ', name, flush=True)


def lum(rgb):
    x = np.array(rgb, dtype=float) / 255
    return np.where(x <= .04045, x/12.92, ((x+.055)/1.055)**2.4) @ [.2126,.7152,.0722]


def check_contrast(img, color, size, full):
    # Composite first. Measure the inner strokes, not the transparent padding
    # or the anti-aliased fringe. Separately check both wordmarks and the bird.
    frame = img.resize(size,Image.Resampling.LANCZOS)
    bg = ImageColor.getrgb(color)
    surface = Image.new('RGBA', size, bg)
    surface.alpha_composite(frame)
    fg, back = lum(np.asarray(surface)[:,:,:3]), lum(bg)
    ratio = (np.maximum(fg, back)+.05)/(np.minimum(fg, back)+.05)
    ink = np.asarray(frame.getchannel('A')) >= 230
    y, x = np.indices(ink.shape)
    if full:
        words = ink & (y >= .655*size[1]) & (y < .79*size[1])
        for half in (x < .49*size[0], x > .54*size[0]):
            values = ratio[words & half]
            if not values.size or np.percentile(values,5) < 4.5:
                raise ValueError(f'Wordmark contrast {size} on {color}')
        ink &= y < .62*size[1]
    if not ink.any() or np.median(ratio[ink]) < 3:
        raise ValueError(f'Mark contrast {size} on {color}')


check(hashlib.sha256((HERE/'source/logo-master.png').read_bytes()).hexdigest() == MASTER,
      'original RC5 master unchanged')
check(Image.open(HERE/'source/logo-master.png').getchannel('A').getextrema() == (0,255), 'master transparency')
for stem, size, widths in [('logo-full',(1024,599),[146,168,210,252,336,410,1024]),
                           ('mark',(512,320),[48,60,64,67,72,96,128,512])]:
    day, night = [Image.open(ASSETS/f'{stem}{s}.png') for s in ('','-dark')]
    check(day.mode == night.mode == 'RGBA' and day.size == night.size == size, f'{stem} dimensions')
    check(day.getchannel('A').tobytes() == night.getchannel('A').tobytes() and day.tobytes() != night.tobytes(),
          f'{stem} identical silhouettes and distinct palettes')
    for img, colors in [(day,[LIGHT,'#FFFFFF']),(night,[DARK,'#16181D','#23252A'])]:
        l,t,r,b = img.getbbox()
        check(min(l,t,img.width-r,img.height-b) >= 8, f'{stem} {colors[0]} clear margins')
        for w in widths:
            h = round(w * img.height/img.width)
            small = np.asarray(img.resize((w,h),Image.Resampling.LANCZOS).getchannel('A'))
            if max(small[[0,-1]].max(),small[:,[0,-1]].max()) > 20:
                raise ValueError(f'{stem} touching edge at {w}')
            for color in colors:
                check_contrast(img,color,(w,h),stem == 'logo-full')
        check(True, f'{stem} contrast + padding on {colors}, widths {widths}')
        if stem == 'logo-full':
            suffix = '-dark' if img is night else ''
            check((ASSETS/f'{stem}{suffix}.png').read_bytes() == (OUT/f'hudhud360-logo-full{suffix}-1024.png').read_bytes(), 'full asset chain')
            file = 'splash.png' if img is night else 'splash-light.png'
            card = Image.open(ASSETS/file)
            check(card.size == (480,300) and card.tobytes() == splash(img,colors[0]).tobytes(), f'{file} one centered logo')

ico = Image.open(ASSETS/'HudHud360.ico').ico
check((ASSETS/'logo.png').read_bytes() == (OUT/'hudhud360-icon-256.png').read_bytes(), 'icon chain')
for n in SIZES:
    frame = Image.open(OUT/f'hudhud360-icon-{n}.png')
    check(frame.size == (n,n) and (n > 256 or ((n,n) in ico.sizes() and ico.getimage((n,n)).tobytes()==frame.tobytes())), f'icon {n}')
for scale, suffix in [(1,''), (2,'-2x')]:
    for name,w,h in [('small',55,58),('large',164,314)]:
        wizard = Image.open(ROOT/'installer'/f'wizard-{name}{suffix}.bmp')
        check(wizard.size == (w*scale,h*scale) and len(wizard.getcolors(1<<20))>20, f'{name} {scale}x wizard')

proj = ET.parse(APP/'HudHud360.App.csproj')
resources = {e.get('Include').replace('\\','/') for e in proj.iter('Resource')}
check(not list(proj.iter('SplashScreen')) and all('Assets/'+a.name in resources for a in ASSETS.iterdir()), 'no duplicate native splash; all artwork embedded')
manager = ET.parse(APP/'Manager/ManagerWindow.xaml')
images = [i for i in manager.iter() if i.tag.endswith('}Image') and 'Hh.BrandFull' in i.get('Source','')]
check(len(images)==1 and images[0].get('Stretch')=='Uniform' and not images[0].get('Height'), 'one auto-height sidebar logo including About')
check(not any('Brand.Name' in e.get('Text','') or e.get('Text')=='هدهد ٣٦٠' for e in manager.iter()), 'no duplicate caption')
for folder in [ROOT/'src', ROOT/'installer']:
    for f in folder.rglob('*'):
        if f.suffix not in ('.xaml','.cs','.csproj','.iss','.props','.targets') or {'bin','obj'}.intersection(f.parts):
            continue
        src = f.read_text(encoding='utf-8-sig')
        if re.search(r'logo-(old|legacy|v1|backup|placeholder)|old-logo|alt-logo|logo_alt|temp-logo',src,re.I):
            raise ValueError(f'Stale logo in {f}')
        for tag in re.findall(r'<Image\b[^>]*(?:logo-full|Hh\.Brand)[^>]*>',src):
            if 'Stretch="Uniform"' not in tag:
                raise ValueError(f'Unsafe image sizing in {f}')
check('Ui.Text(Brand.Name,' not in (APP/'Home/UserHomeWindow.cs').read_text(encoding='utf-8'), 'no external name in home header')
check('Ui.BrandFull(' in (APP/'Infrastructure/LoginWindow.cs').read_text(encoding='utf-8'), 'login full logo')
dll = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/'artifacts/publish/HudHud360/HudHud360.dll'
if dll.is_file() or len(sys.argv)>1:
    subprocess.run(['dotnet','run','--project',str(HERE/'tools/VerifyEmbedded'),'-c','Release','--',str(dll),str(ASSETS)],check=True)
else:
    print('  SKIP  no built assembly supplied')
print('Branding checks passed.')
