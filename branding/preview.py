import os
from PIL import Image, ImageDraw
H=os.path.dirname(os.path.abspath(__file__)); o=os.path.join(H,'out')
sizes=[16,20,24,32,48,64,128,256]
W=1500; Hh=760
sheet=Image.new('RGB',(W,Hh),(0x0C,0x0E,0x12))
ImageDraw.Draw(sheet).rectangle([0,Hh//2,W,Hh],fill=(0xF3,0xF3,0xF3))
for row,(y0) in enumerate((20,Hh//2+20)):
    x=20
    for s in sizes:
        im=Image.open(os.path.join(o,f'hudhud360-icon-{s}.png'))
        sheet.paste(im,(x,y0),im)                              # actual size
        if s<=64:
            big=im.resize((s*4,s*4),Image.NEAREST); sheet.paste(big,(x,y0+max(s,40)+20),big)  # 4x pixel zoom
            x+=max(s*4,s)+30
        else: x+=s+30
sheet.save(os.path.join(o,'qa-sizes.png'))
