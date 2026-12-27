#!/usr/bin/env python3
"""Build docs/HudHud360-Complete-Book.pdf from docs/HudHud360-Complete-Book.md.

Pipeline: targeted Markdown subset -> ReportLab Platypus with Arabic segment shaping
(arabic_reshaper + python-bidi per word), manual measured line wrapping (ReportLab has no
bidi engine, so lines are wrapped logically and emitted in visual order per line),
Amiri fonts, manual RTL table of contents with page numbers (iterated to convergence),
PDF outline/bookmarks, cover page.

Font requirements (not committed): Amiri TTFs. Search order for Amiri-Regular.ttf:
  $HH360_AMIRI_DIR, tools/course-builder/fonts, /tmp/amiri-fonts/amiri-main/fonts
Get them from https://github.com/aliftype/amiri (fonts/ folder).
DejaVu fonts are read from the system (/usr/share/fonts/truetype/dejavu) for symbols/mono.
"""
import os
import re
import sys
from xml.sax.saxutils import escape as xesc

BOOK_MD = 'docs/HudHud360-Complete-Book.md'
OUT_PDF = 'docs/HudHud360-Complete-Book.pdf'

# ---------------------------------------------------------------- fonts
def find_amiri_dir():
    cands = []
    env = os.environ.get('HH360_AMIRI_DIR')
    if env:
        cands.append(env)
    cands += ['tools/course-builder/fonts', '/tmp/amiri-fonts/amiri-main/fonts']
    for d in cands:
        if os.path.exists(os.path.join(d, 'Amiri-Regular.ttf')):
            return d
    raise SystemExit('Amiri fonts not found. Set HH360_AMIRI_DIR or place TTFs in tools/course-builder/fonts '
                     '(https://github.com/aliftype/amiri -> fonts/).')

DEJAVU = '/usr/share/fonts/truetype/dejavu'
AMIRI_DIR = find_amiri_dir()

from reportlab.lib.pagesizes import A4
from reportlab.lib.units import mm
from reportlab.lib.colors import HexColor, white
from reportlab.lib.styles import ParagraphStyle
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import (BaseDocTemplate, Frame, HRFlowable, NextPageTemplate,
                                PageBreak, PageTemplate, Paragraph, Spacer, Table, TableStyle)

pdfmetrics.registerFont(TTFont('Amiri', os.path.join(AMIRI_DIR, 'Amiri-Regular.ttf')))
pdfmetrics.registerFont(TTFont('Amiri-Bold', os.path.join(AMIRI_DIR, 'Amiri-Bold.ttf')))
pdfmetrics.registerFont(TTFont('Amiri-Italic', os.path.join(AMIRI_DIR, 'Amiri-Italic.ttf')))
pdfmetrics.registerFont(TTFont('Amiri-BoldItalic', os.path.join(AMIRI_DIR, 'Amiri-BoldItalic.ttf')))
pdfmetrics.registerFontFamily('Amiri', normal='Amiri', bold='Amiri-Bold',
                              italic='Amiri-Italic', boldItalic='Amiri-BoldItalic')
pdfmetrics.registerFont(TTFont('DVS', os.path.join(DEJAVU, 'DejaVuSans.ttf')))
pdfmetrics.registerFont(TTFont('DVS-Bold', os.path.join(DEJAVU, 'DejaVuSans-Bold.ttf')))
pdfmetrics.registerFont(TTFont('Mono', os.path.join(DEJAVU, 'DejaVuSansMono.ttf')))
pdfmetrics.registerFont(TTFont('Mono-Bold', os.path.join(DEJAVU, 'DejaVuSansMono-Bold.ttf')))

from fontTools.ttLib import TTFont as FTFont

def cmap_of(path):
    return set(FTFont(path, lazy=True).getBestCmap().keys())

AMIRI_CMAP = cmap_of(os.path.join(AMIRI_DIR, 'Amiri-Regular.ttf')) | cmap_of(os.path.join(AMIRI_DIR, 'Amiri-Bold.ttf'))
DVS_CMAP = cmap_of(os.path.join(DEJAVU, 'DejaVuSans.ttf')) | cmap_of(os.path.join(DEJAVU, 'DejaVuSans-Bold.ttf'))

# Pictographs/symbols Amiri lacks -> DejaVu-covered equivalents (verified at runtime against cmap).
REPLACEMENTS = {
    '✅': '✔', '🔮': '✦', '👁': '◉', '📥': '⬇', '📤': '⬆', '📂': '▣',
    '🗑': '✕', '📦': '▦', '🏭': '▦', '＋': '+', '⧉': '◆',
}
_drop_report = {}

import arabic_reshaper
from bidi.algorithm import get_display

_reshaper = arabic_reshaper.ArabicReshaper(configuration={'delete_harakat': False})

def route_char(ch):
    """Return (fontkey, out_char) or None to drop."""
    o = ord(ch)
    if o in AMIRI_CMAP:
        return ('amiri', ch)
    if o in DVS_CMAP:
        return ('dvs', ch)
    rep = REPLACEMENTS.get(ch)
    if rep and ord(rep) in DVS_CMAP:
        _drop_report[ch] = f'replaced -> {rep}'
        return ('dvs', rep)
    _drop_report[ch] = 'dropped'
    return None

def word_markup(shaped, bold=False):
    runs = []
    for ch in shaped:
        r = route_char(ch)
        if r is None:
            continue
        fontkey, out = r
        if runs and runs[-1][0] == fontkey:
            runs[-1][1] += out
        else:
            runs.append([fontkey, out])
    parts = []
    for fontkey, txt in runs:
        e = xesc(txt)
        if fontkey == 'amiri':
            parts.append(f'<b>{e}</b>' if bold else e)
        else:
            parts.append(f'<font name="{"DVS-Bold" if bold else "DVS"}">{e}</font>')
    return ''.join(parts), [(t, f) for f, t in runs]

INLINE_RE = re.compile(r'(\*\*.+?\*\*|`.+?`)', re.S)

def inline_tokens(text):
    tokens = []
    for chunk in INLINE_RE.split(text):
        if not chunk:
            continue
        if chunk.startswith('**') and chunk.endswith('**') and len(chunk) > 4:
            style, inner = 'bold', chunk[2:-2]
        elif chunk.startswith('`') and chunk.endswith('`') and len(chunk) > 2:
            style, inner = 'code', chunk[1:-1]
        else:
            style, inner = 'normal', chunk
        for w in inner.split(' '):
            if w == '':
                continue
            if style == 'code':
                tokens.append({'markup': f'<font name="Mono">{xesc(w)}</font>', 'code': True,
                               'bold': False, 'runs': [(w, 'mono')], 'is_ar': False})
                continue
            is_ar = any('؀' <= c <= 'ۿ' and c.isalpha() for c in w)
            shaped = get_display(_reshaper.reshape(w)) if is_ar else w
            mk, runs = word_markup(shaped, bold=(style == 'bold'))
            if mk:
                tokens.append({'markup': mk, 'code': False, 'bold': style == 'bold',
                               'runs': runs, 'is_ar': is_ar})
    return tokens

def _font_for(fontkey, bold, style):
    if fontkey == 'mono':
        return 'Mono-Bold' if bold else 'Mono'
    if fontkey == 'dvs':
        return 'DVS-Bold' if bold else 'DVS'
    base = style.fontName
    if bold:
        return {'Amiri': 'Amiri-Bold', 'Amiri-Bold': 'Amiri-Bold',
                'Amiri-Italic': 'Amiri-BoldItalic', 'Amiri-BoldItalic': 'Amiri-BoldItalic'}.get(base, 'Amiri-Bold')
    return base

def token_width(tok, style):
    if tok['code']:
        return pdfmetrics.stringWidth(''.join(t for t, _ in tok['runs']), 'Mono', 10.5)
    total = 0.0
    for txt, fk in tok['runs']:
        total += pdfmetrics.stringWidth(txt, _font_for(fk, tok['bold'], style), style.fontSize)
    return total

def render_inline(text, width, style):
    """Wrap logically (measured), emit each line in visual (reversed-token) order."""
    toks = inline_tokens(text.strip())
    if not toks:
        return ''
    space_w = pdfmetrics.stringWidth(' ', _font_for('amiri', False, style), style.fontSize)
    lines = []
    cur, curw = [], 0.0
    for tok in toks:
        tw = token_width(tok, style)
        add = tw if not cur else tw + space_w
        if cur and curw + add > width:
            lines.append(cur)
            cur, curw = [tok], tw
        else:
            cur.append(tok)
            curw += add
    if cur:
        lines.append(cur)
    rendered = []
    for line in lines:
        rendered.append(' '.join(t['markup'] for t in reversed(line)))
    return '<br/>'.join(rendered)

def shape_plain(text):
    """Shaped+bidi plain string (canvas header text)."""
    return get_display(_reshaper.reshape(text))

# ---------------------------------------------------------------- styles
GOLD = HexColor('#C9A227')
GOLD_DARK = HexColor('#7A5C00')
GOLD_DEEP = HexColor('#5C4A12')
CREAM = HexColor('#FBF4E3')
CODE_BG = HexColor('#F5F1E6')

def st(name, **kw):
    base = dict(fontName='Amiri', alignment=2, textColor=HexColor('#2A2105'))
    base.update(kw)
    return ParagraphStyle(name, **base)

S = {
    'H1': st('H1', fontName='Amiri-Bold', fontSize=23, leading=30, textColor=GOLD_DEEP, spaceBefore=4, spaceAfter=10, keepWithNext=1),
    'H2': st('H2', fontName='Amiri-Bold', fontSize=16.5, leading=23, textColor=HexColor('#6B5510'), spaceBefore=16, spaceAfter=7, keepWithNext=1),
    'H3': st('H3', fontName='Amiri-Bold', fontSize=13.5, leading=19, spaceBefore=12, spaceAfter=5, keepWithNext=1),
    'Body': st('Body', fontSize=13, leading=23, spaceAfter=8),
    'Bullet': st('Bullet', fontSize=13, leading=22, spaceAfter=4, rightIndent=16),
    'Quote': st('Quote', fontName='Amiri-Italic', fontSize=12.5, leading=21),
    'Cell': st('Cell', fontSize=11.5, leading=17),
    'CellH': st('CellH', fontName='Amiri-Bold', fontSize=11.5, leading=17, textColor=white),
    'Code': ParagraphStyle('Code', fontName='Mono', fontSize=10, leading=14, alignment=0, textColor=HexColor('#333333')),
    'CoverTitle': st('CoverTitle', fontName='Amiri-Bold', fontSize=36, leading=46, textColor=GOLD_DARK, alignment=1, spaceAfter=10),
    'CoverSub': st('CoverSub', fontName='Amiri-Bold', fontSize=17, leading=26, textColor=HexColor('#6B5510'), alignment=1, spaceAfter=16),
    'CoverNote': st('CoverNote', fontSize=12.5, leading=21, alignment=1),
    'CoverSmall': st('CoverSmall', fontSize=13, leading=19, textColor=GOLD_DARK, alignment=1),
    'TOCHead': st('TOCHead', fontName='Amiri-Bold', fontSize=22, leading=28, textColor=GOLD_DEEP, spaceAfter=14),
    'TOCTitle1': st('TOCTitle1', fontName='Amiri-Bold', fontSize=13.5, leading=22, textColor=GOLD_DEEP),
    'TOCTitle2': st('TOCTitle2', fontSize=12, leading=19, textColor=HexColor('#3A2E08'), rightIndent=18),
    'TOCPage1': st('TOCPage1', fontName='Amiri-Bold', fontSize=12.5, leading=22, textColor=GOLD_DEEP, alignment=0),
    'TOCPage2': st('TOCPage2', fontSize=12, leading=19, textColor=HexColor('#3A2E08'), alignment=0),
}
FRAME_W = A4[0] - 108
COVER_W = A4[0] - 116

# ---------------------------------------------------------------- parsing
def parse_blocks(lines):
    blocks = []
    i, n = 0, len(lines)
    while i < n:
        line = lines[i]
        s = line.strip()
        if not s:
            i += 1
            continue
        if s.startswith('```'):
            code = []
            i += 1
            while i < n and not lines[i].strip().startswith('```'):
                code.append(lines[i])
                i += 1
            i += 1
            blocks.append(('code', code))
            continue
        m = re.match(r'^(#{1,4})\s+(.*)$', line)
        if m:
            lvl = min(len(m.group(1)), 3)
            blocks.append((f'h{lvl}', m.group(2).strip()))
            i += 1
            continue
        if s in ('---', '***', '___'):
            blocks.append(('hr', None))
            i += 1
            continue
        if s.startswith('|'):
            rows = []
            while i < n and lines[i].strip().startswith('|'):
                cells = [c.strip() for c in lines[i].strip().strip('|').split('|')]
                rows.append(cells)
                i += 1
            rows = [r for r in rows if not all(set(c) <= set('-: ') for c in r)]
            blocks.append(('table', rows))
            continue
        if s.startswith('>'):
            q = []
            while i < n and lines[i].strip().startswith('>'):
                q.append(re.sub(r'^>\s?', '', lines[i].strip()))
                i += 1
            blocks.append(('quote', ' '.join(q)))
            continue
        if re.match(r'^[-*]\s+', s):
            while i < n:
                mm = re.match(r'^[-*]\s+(.*)$', lines[i].strip())
                if not mm:
                    break
                blocks.append(('bullet', mm.group(1)))
                i += 1
            continue
        mn = re.match(r'^(\d+)[.)]\s+(.*)$', s)
        if mn:
            while i < n:
                mm = re.match(r'^(\d+)[.)]\s+(.*)$', lines[i].strip())
                if not mm:
                    break
                blocks.append(('numbered', (mm.group(1), mm.group(2))))
                i += 1
            continue
        para = [s]
        i += 1
        while i < n:
            ns = lines[i].strip()
            if not ns:
                break
            if ns.startswith(('#', '|', '>', '```')) or ns in ('---', '***', '___') \
                    or re.match(r'^[-*]\s+', ns) or re.match(r'^\d+[.)]\s+', ns):
                break
            para.append(ns)
            i += 1
        blocks.append(('p', ' '.join(para)))
    return blocks

def extract_cover(lines):
    """Return (title, subtitle, note, body_lines)."""
    idx = [k for k, l in enumerate(lines) if l.startswith('# ')]
    assert idx, 'no H1 found'
    t = idx[0]
    title = lines[t][2:].strip()
    sub = ''
    note_lines = []
    j = t + 1
    while j < len(lines):
        s = lines[j].strip()
        if s.startswith('## ') and not sub:
            sub = s[3:].strip()
            j += 1
            continue
        if s == '' or s.startswith('#'):
            j += 1
            continue
        while j < len(lines) and lines[j].strip() and not lines[j].strip().startswith('#'):
            note_lines.append(lines[j].strip())
            j += 1
        break
    body = lines[:t] + [''] * (j - t) + lines[j:]
    return title, sub, ' '.join(note_lines), body

# ---------------------------------------------------------------- doc template
class BookDoc(BaseDocTemplate):
    def __init__(self, *args, **kw):
        self.raw_texts = {}
        self.toc_data = {}
        self._seq = 0
        self._max_outline = -1
        super().__init__(*args, **kw)
        # NOTE: Frame's default 6pt paddings would shrink the usable width below FRAME_W
        # and make ReportLab re-break our pre-wrapped lines; zero them explicitly.
        cover_frame = Frame(58, 58, A4[0] - 116, A4[1] - 116, id='cover',
                            leftPadding=0, rightPadding=0, topPadding=0, bottomPadding=0)
        body_frame = Frame(54, 58, A4[0] - 108, A4[1] - 128, id='body',
                           leftPadding=0, rightPadding=0, topPadding=0, bottomPadding=0)
        self.addPageTemplates([
            PageTemplate(id='Cover', frames=[cover_frame], onPage=cover_decor),
            PageTemplate(id='Body', frames=[body_frame], onPage=body_decor),
        ])

    def handle_documentBegin(self):
        super().handle_documentBegin()
        self.toc_data = {}
        self._max_outline = -1

    def afterFlowable(self, flowable):
        if isinstance(flowable, Paragraph) and flowable.style.name in ('H1', 'H2'):
            key = getattr(flowable, '_toc_key', None)
            if not key:
                return
            level = 0 if flowable.style.name == 'H1' else 1
            raw = self.raw_texts.get(key, flowable.getPlainText())
            self.toc_data[key] = (level, raw, self.page)
            self.canv.bookmarkPage(key)
            eff = min(level, self._max_outline + 1)
            self._max_outline = eff
            self.canv.addOutlineEntry(raw, key, eff, False)

def cover_decor(canv, doc):
    canv.saveState()
    w, h = A4
    canv.setStrokeColor(GOLD)
    canv.setLineWidth(1.6)
    canv.rect(26, 26, w - 52, h - 52)
    canv.setLineWidth(0.6)
    canv.rect(33, 33, w - 66, h - 66)
    canv.restoreState()

def body_decor(canv, doc):
    canv.saveState()
    w, h = A4
    canv.setFillColor(HexColor('#8A6D1F'))
    canv.setFont('Amiri-Bold', 10.5)
    title = shape_plain('كتاب هدهد ٣٦٠ الشامل')
    tw = pdfmetrics.stringWidth(title, 'Amiri-Bold', 10.5)
    canv.drawString(w - 54 - tw, h - 42, title)
    canv.setStrokeColor(GOLD)
    canv.setLineWidth(0.7)
    canv.line(54, h - 50, w - 54, h - 50)
    canv.line(54, 48, w - 54, 48)
    canv.setFillColor(HexColor('#6B5510'))
    canv.setFont('Amiri', 11)
    canv.drawCentredString(w / 2, 32, str(doc.page))
    canv.restoreState()

def heading(text, style_name, doc):
    p = Paragraph(render_inline(text, FRAME_W, S[style_name]), S[style_name])
    doc._seq += 1
    key = f'bk{doc._seq}'
    p._toc_key = key
    doc.raw_texts[key] = text
    return p

def build_toc_table(entries):
    """entries: list of (level, raw_text, page_str)."""
    page_col = 44
    title_w = FRAME_W - page_col
    rows = []
    cmds = [
        ('VALIGN', (0, 0), (-1, -1), 'MIDDLE'),
        ('LEFTPADDING', (0, 0), (-1, -1), 2), ('RIGHTPADDING', (0, 0), (-1, -1), 2),
        ('TOPPADDING', (0, 0), (-1, -1), 2), ('BOTTOMPADDING', (0, 0), (-1, -1), 3),
    ]
    for ri, (level, raw, page) in enumerate(entries):
        if level == 0:
            tstyle, pstyle = S['TOCTitle1'], S['TOCPage1']
            indent = 0
        else:
            tstyle, pstyle = S['TOCTitle2'], S['TOCPage2']
            indent = 18
        rows.append([
            Paragraph(render_inline(raw, title_w - indent - 4, tstyle), tstyle),
            Paragraph(xesc(str(page)), pstyle),
        ])
        if level == 1:
            cmds.append(('LINEBELOW', (0, ri), (-1, ri), 0.4, HexColor('#E7DDBE')))
    tbl = Table(rows, colWidths=[title_w, page_col], repeatRows=0)
    tbl.setStyle(TableStyle(cmds))
    return tbl

def build_story(blocks, title, subtitle, note, doc, toc_entries):
    story = []
    # ---- cover
    story.append(Spacer(1, 92))
    story.append(Paragraph(render_inline('سلسلة كتب هدهد ٣٦٠ التعليمية', COVER_W, S['CoverSmall']), S['CoverSmall']))
    story.append(Spacer(1, 14))
    story.append(Paragraph(render_inline(title, COVER_W, S['CoverTitle']), S['CoverTitle']))
    story.append(Paragraph(render_inline(subtitle, COVER_W, S['CoverSub']), S['CoverSub']))
    story.append(HRFlowable(width='42%', thickness=1.4, color=GOLD, hAlign='CENTER', spaceBefore=6, spaceAfter=18))
    badge = Table([[Paragraph(render_inline('الإصدار 1.2.1 — الطبعة الأولى', 300 - 36, S['CoverNote']) + '<br/>' +
                               render_inline('ديسمبر ٢٠٢٦', 300 - 36, S['CoverNote']), S['CoverNote'])]],
                  colWidths=[300])
    badge.setStyle(TableStyle([
        ('BACKGROUND', (0, 0), (-1, -1), CREAM),
        ('BOX', (0, 0), (-1, -1), 0.8, GOLD),
        ('TOPPADDING', (0, 0), (-1, -1), 10), ('BOTTOMPADDING', (0, 0), (-1, -1), 12),
        ('LEFTPADDING', (0, 0), (-1, -1), 18), ('RIGHTPADDING', (0, 0), (-1, -1), 18),
        ('ALIGN', (0, 0), (-1, -1), 'CENTER'),
    ]))
    badge.hAlign = 'CENTER'
    story.append(badge)
    story.append(Spacer(1, 26))
    note_tbl = Table([[Paragraph(render_inline(note, FRAME_W * 0.86 - 12, S['CoverNote']), S['CoverNote'])]],
                     colWidths=[FRAME_W * 0.86])
    note_tbl.hAlign = 'CENTER'
    story.append(note_tbl)
    story.append(Spacer(1, 40))
    story.append(Paragraph(render_inline('من الصفر إلى الاحتراف', COVER_W, S['CoverSmall']), S['CoverSmall']))
    story.append(NextPageTemplate('Body'))
    story.append(PageBreak())
    # ---- TOC (manual, RTL)
    story.append(Paragraph(render_inline('المحتويات', FRAME_W, S['TOCHead']), S['TOCHead']))
    story.append(HRFlowable(width='100%', thickness=0.8, color=GOLD, spaceBefore=2, spaceAfter=12))
    story.append(build_toc_table(toc_entries))
    story.append(PageBreak())
    # ---- body
    first_h1 = True
    for kind, data in blocks:
        if kind == 'h1':
            if not first_h1:
                story.append(PageBreak())
            first_h1 = False
            story.append(heading(data, 'H1', doc))
            story.append(HRFlowable(width='100%', thickness=1.1, color=GOLD, spaceBefore=2, spaceAfter=8))
        elif kind == 'h2':
            story.append(heading(data, 'H2', doc))
        elif kind == 'h3':
            story.append(Paragraph(render_inline(data, FRAME_W, S['H3']), S['H3']))
        elif kind == 'p':
            story.append(Paragraph(render_inline(data, FRAME_W, S['Body']), S['Body']))
        elif kind == 'bullet':
            story.append(Paragraph(render_inline('• ' + data, FRAME_W - 16, S['Bullet']), S['Bullet']))
        elif kind == 'numbered':
            num, txt = data
            story.append(Paragraph(render_inline(f'{num}. ' + txt, FRAME_W - 16, S['Bullet']), S['Bullet']))
        elif kind == 'quote':
            tbl = Table([[Paragraph(render_inline(data, FRAME_W - 24, S['Quote']), S['Quote'])]], colWidths=[FRAME_W])
            tbl.setStyle(TableStyle([
                ('BACKGROUND', (0, 0), (-1, -1), CREAM),
                ('LINEAFTER', (0, 0), (0, -1), 2.2, GOLD),
                ('TOPPADDING', (0, 0), (-1, -1), 9), ('BOTTOMPADDING', (0, 0), (-1, -1), 10),
                ('LEFTPADDING', (0, 0), (-1, -1), 12), ('RIGHTPADDING', (0, 0), (-1, -1), 12),
            ]))
            story.append(Spacer(1, 4))
            story.append(tbl)
            story.append(Spacer(1, 8))
        elif kind == 'code':
            body = '<br/>'.join(xesc(l) if l.strip() else ' ' for l in data)
            tbl = Table([[Paragraph(body, S['Code'])]], colWidths=[FRAME_W])
            tbl.setStyle(TableStyle([
                ('BACKGROUND', (0, 0), (-1, -1), CODE_BG),
                ('BOX', (0, 0), (-1, -1), 0.6, HexColor('#D8C690')),
                ('TOPPADDING', (0, 0), (-1, -1), 8), ('BOTTOMPADDING', (0, 0), (-1, -1), 9),
                ('LEFTPADDING', (0, 0), (-1, -1), 10), ('RIGHTPADDING', (0, 0), (-1, -1), 10),
            ]))
            story.append(tbl)
            story.append(Spacer(1, 8))
        elif kind == 'table':
            rows = data
            if not rows:
                continue
            ncols = max(len(r) for r in rows)
            weights = []
            for c in range(ncols):
                cells_c = [(r[c] if c < len(r) else '') for r in rows]
                mx = max((len(x) for x in cells_c), default=0)
                longest_word = 0
                for x in cells_c:
                    clean = x.replace('**', '').replace('`', '')
                    for w in clean.split(' '):
                        longest_word = max(longest_word, len(w))
                weights.append(max(mx, longest_word * 3, 8))
            tot = float(sum(weights))
            widths = [FRAME_W * w / tot for w in weights]
            # enforce a readable minimum column width by redistributing from wider columns
            min_w = 56.0
            for _ in range(12):
                narrow = [i for i, w in enumerate(widths) if w < min_w]
                if not narrow:
                    break
                deficit = sum(min_w - widths[i] for i in narrow)
                for i in narrow:
                    widths[i] = min_w
                wide = [i for i in range(ncols) if i not in narrow]
                wide_tot = sum(widths[i] for i in wide) or 1.0
                for i in wide:
                    widths[i] -= deficit * widths[i] / wide_tot
            widths = widths[::-1]  # reversed: md col0 -> rightmost
            cell_rows = []
            for ri, r in enumerate(rows):
                style = S['CellH'] if ri == 0 else S['Cell']
                padded = (r + [''] * ncols)[:ncols]
                out_row = []
                for ci, txt in enumerate(reversed(padded)):
                    mk = render_inline(txt, widths[ci] - 14, style)
                    if ri == 0:
                        mk = f'<font color="#FFFFFF">{mk}</font>'
                    out_row.append(Paragraph(mk, style))
                cell_rows.append(out_row)
            tbl = Table(cell_rows, colWidths=widths, repeatRows=1)
            style_cmds = [
                ('BACKGROUND', (0, 0), (-1, 0), HexColor('#6B5510')),
                ('GRID', (0, 0), (-1, -1), 0.5, HexColor('#D8C690')),
                ('VALIGN', (0, 0), (-1, -1), 'MIDDLE'),
                ('TOPPADDING', (0, 0), (-1, -1), 5), ('BOTTOMPADDING', (0, 0), (-1, -1), 6),
                ('LEFTPADDING', (0, 0), (-1, -1), 7), ('RIGHTPADDING', (0, 0), (-1, -1), 7),
            ]
            for ri in range(1, len(rows)):
                if ri % 2 == 0:
                    style_cmds.append(('BACKGROUND', (0, ri), (-1, ri), HexColor('#FBF6E9')))
            tbl.setStyle(TableStyle(style_cmds))
            story.append(Spacer(1, 4))
            story.append(tbl)
            story.append(Spacer(1, 10))
        elif kind == 'hr':
            story.append(HRFlowable(width='100%', thickness=0.7, color=GOLD, spaceBefore=6, spaceAfter=10))
    return story

def main():
    src = os.environ.get('HH360_BOOK_MD', BOOK_MD)
    out = os.environ.get('HH360_BOOK_PDF', OUT_PDF)
    lines = open(src, encoding='utf-8').read().split('\n')
    title, subtitle, note, body_lines = extract_cover(lines)
    blocks = parse_blocks(body_lines)
    kinds = [b[0] for b in blocks]
    print(f'blocks: {len(blocks)} | h1={kinds.count("h1")} h2={kinds.count("h2")} p={kinds.count("p")} tables={kinds.count("table")} code={kinds.count("code")}')
    preview = []
    for kind, data in blocks:
        if kind == 'h1':
            preview.append((0, data, '·'))
        elif kind == 'h2':
            preview.append((1, data, '·'))
    entries = preview
    prev_pages = None
    doc = None
    for attempt in range(1, 5):
        doc = BookDoc(out, pagesize=A4, title='كتاب هدهد ٣٦٠ الشامل — من الصفر إلى الاحتراف',
                      author='HudHud360', leftMargin=54, rightMargin=54, topMargin=64, bottomMargin=58)
        story = build_story(blocks, title, subtitle, note, doc, entries)
        doc.build(story)
        ordered = [doc.toc_data[k] for k in sorted(doc.toc_data, key=lambda k: int(k[2:]))]
        pages = tuple(p for _, _, p in ordered)
        entries = [(lvl, raw, str(p)) for lvl, raw, p in ordered]
        print(f'pass {attempt}: {len(ordered)} entries, pages {pages[0]}..{pages[-1]}')
        if pages == prev_pages:
            print('TOC converged')
            break
        prev_pages = pages
    else:
        print('WARNING: TOC did not converge in 4 passes', file=sys.stderr)
    print('built:', out)
    if _drop_report:
        print('symbol report:')
        for ch, how in sorted(_drop_report.items()):
            print(f'  U+{ord(ch):04X} {ch!r}: {how}')
    else:
        print('symbol report: all covered')

if __name__ == '__main__':
    main()
