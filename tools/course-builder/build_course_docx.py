#!/usr/bin/env python3
"""Build a styled RTL Arabic DOCX course document from a small Markdown subset:
# / ## / ### headings, - bullets, 1. numbered, | tables |, ``` code ```, > quotes, --- rules, **bold**.
"""
import re
import sys

from docx import Document
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Mm, Pt, RGBColor

TEAL = RGBColor(0x0F, 0x76, 0x6E)
TEAL_DARK = RGBColor(0x11, 0x5E, 0x59)
GRAY = RGBColor(0x37, 0x41, 0x51)
LIGHT = "F3F4F6"


def _local(tag: str) -> str:
    return tag.split("}")[-1]


def insert_before(pPr, el, before_locals):
    for child in list(pPr):
        if _local(child.tag) in before_locals:
            child.addprevious(el)
            return
    pPr.append(el)


def set_para_rtl(p, align="right"):
    p.alignment = WD_ALIGN_PARAGRAPH.RIGHT if align == "right" else WD_ALIGN_PARAGRAPH.CENTER
    pPr = p._p.get_or_add_pPr()
    bidi = OxmlElement("w:bidi")
    bidi.set(qn("w:val"), "true")
    insert_before(pPr, bidi, ("spacing", "ind", "jc", "rPr", "sectPr", "pPrChange"))


def shade_para(p, fill):
    pPr = p._p.get_or_add_pPr()
    shd = OxmlElement("w:shd")
    shd.set(qn("w:val"), "clear")
    shd.set(qn("w:color"), "auto")
    shd.set(qn("w:fill"), fill)
    insert_before(pPr, shd, ("tabs", "spacing", "ind", "jc", "rPr", "sectPr"))


def bottom_border(p):
    pPr = p._p.get_or_add_pPr()
    pBdr = OxmlElement("w:pBdr")
    bottom = OxmlElement("w:bottom")
    bottom.set(qn("w:val"), "single")
    bottom.set(qn("w:sz"), "12")
    bottom.set(qn("w:space"), "1")
    bottom.set(qn("w:color"), "0F766E")
    pBdr.append(bottom)
    insert_before(pPr, pBdr, ("shd", "tabs", "spacing", "ind", "jc", "rPr", "sectPr"))


def style_run(r, size=12, bold=False, italic=False, color=None, mono=False, rtl=True):
    r.font.name = "Consolas" if mono else "Calibri"
    r.font.size = Pt(size)
    r.bold = bold
    r.italic = italic
    if color is not None:
        r.font.color.rgb = color
    rPr = r._r.get_or_add_rPr()
    rFonts = rPr.get_or_add_rFonts()
    rFonts.set(qn("w:cs"), "Consolas" if mono else "Calibri")
    if rtl:
        rtl_el = OxmlElement("w:rtl")
        rtl_el.set(qn("w:val"), "true")
        insert_before(rPr, rtl_el, ("lang", "w"))


def add_runs(p, text, size=12, bold=False, italic=False, color=None, mono=False, rtl=True):
    parts = text.split("**")
    for idx, part in enumerate(parts):
        if part == "":
            continue
        r = p.add_run(part)
        style_run(r, size=size, bold=bold or (idx % 2 == 1), italic=italic, color=color, mono=mono, rtl=rtl)


def set_cell_shading(cell, fill):
    tcPr = cell._tc.get_or_add_tcPr()
    shd = OxmlElement("w:shd")
    shd.set(qn("w:val"), "clear")
    shd.set(qn("w:color"), "auto")
    shd.set(qn("w:fill"), fill)
    tcPr.append(shd)


def add_table(doc, rows):
    if not rows:
        return
    ncols = max(len(r) for r in rows)
    table = doc.add_table(rows=len(rows), cols=ncols)
    table.autofit = True
    tblPr = table._tbl.tblPr
    bidi_visual = OxmlElement("w:bidiVisual")
    tblPr.append(bidi_visual)
    borders = OxmlElement("w:tblBorders")
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        el = OxmlElement(f"w:{edge}")
        el.set(qn("w:val"), "single")
        el.set(qn("w:sz"), "4")
        el.set(qn("w:space"), "0")
        el.set(qn("w:color"), "B7C9C6")
        borders.append(el)
    tblPr.append(borders)
    for ri, row in enumerate(rows):
        for ci in range(ncols):
            cell = table.cell(ri, ci)
            text = row[ci] if ci < len(row) else ""
            cell.text = ""
            p = cell.paragraphs[0]
            p.paragraph_format.space_after = Pt(2)
            p.paragraph_format.space_before = Pt(2)
            set_para_rtl(p)
            header = ri == 0
            if header:
                set_cell_shading(cell, "0F766E")
            add_runs(p, text, size=11, bold=header, color=RGBColor(0xFF, 0xFF, 0xFF) if header else None)
    doc.add_paragraph()


def main(src_path, dst_path):
    text = open(src_path, encoding="utf-8-sig").read()
    lines = text.split("\n")

    doc = Document()
    # page setup A4
    section = doc.sections[0]
    section.page_width = Mm(210)
    section.page_height = Mm(297)
    section.top_margin = Mm(18)
    section.bottom_margin = Mm(18)
    section.right_margin = Mm(20)
    section.left_margin = Mm(20)

    styles = doc.styles
    normal = styles["Normal"]
    normal.font.name = "Calibri"
    normal.font.size = Pt(12)
    normal.paragraph_format.space_after = Pt(6)
    normal.paragraph_format.line_spacing = 1.15
    n_rpr = normal.element.get_or_add_rPr()
    n_rpr.get_or_add_rFonts().set(qn("w:cs"), "Calibri")

    title_style = styles["Title"]
    title_style.font.name = "Calibri"
    title_style.font.size = Pt(28)
    title_style.font.bold = True
    title_style.font.color.rgb = TEAL

    h1 = styles["Heading 1"]
    h1.font.name = "Calibri"
    h1.font.size = Pt(19)
    h1.font.bold = True
    h1.font.color.rgb = TEAL
    h1.paragraph_format.space_before = Pt(14)
    h1.paragraph_format.space_after = Pt(8)

    h2 = styles["Heading 2"]
    h2.font.name = "Calibri"
    h2.font.size = Pt(15)
    h2.font.bold = True
    h2.font.color.rgb = TEAL_DARK
    h2.paragraph_format.space_before = Pt(14)
    h2.paragraph_format.space_after = Pt(6)

    h3 = styles["Heading 3"]
    h3.font.name = "Calibri"
    h3.font.size = Pt(13)
    h3.font.bold = True
    h3.font.color.rgb = GRAY
    h3.paragraph_format.space_before = Pt(10)
    h3.paragraph_format.space_after = Pt(4)

    # footer with page numbers
    footer_p = section.footer.paragraphs[0]
    footer_p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    set_para_rtl(footer_p, align="center")
    add_runs(footer_p, "دورة هدهد ٣٦٠ الشاملة — صفحة ", size=9, color=GRAY)
    for kind, val in (("begin", None), (None, "PAGE"), ("end", None)):
        r = footer_p.add_run()
        style_run(r, size=9, color=GRAY)
        if kind:
            el = OxmlElement("w:fldChar")
            el.set(qn("w:fldCharType"), kind)
            r._r.append(el)
        else:
            el = OxmlElement("w:instrText")
            el.set(qn("xml:space"), "preserve")
            el.text = " PAGE "
            r._r.append(el)

    title_done = False
    subtitle_done = False
    first_h1_done = False

    def heading(level_style, txt, page_break=False, size=None, color=None):
        p = doc.add_paragraph(style=level_style)
        if page_break:
            p.paragraph_format.page_break_before = True
        set_para_rtl(p)
        add_runs(p, txt, size=size or 12, bold=True, color=color)
        return p

    i = 0
    while i < len(lines):
        line = lines[i]
        stripped = line.strip()
        if stripped == "":
            i += 1
            continue

        if stripped.startswith("```"):
            i += 1
            block = []
            while i < len(lines) and not lines[i].strip().startswith("```"):
                block.append(lines[i])
                i += 1
            i += 1
            for code_line in block:
                p = doc.add_paragraph()
                p.alignment = WD_ALIGN_PARAGRAPH.LEFT
                p.paragraph_format.space_after = Pt(1)
                p.paragraph_format.space_before = Pt(0)
                shade_para(p, LIGHT)
                r = p.add_run(code_line if code_line else " ")
                style_run(r, size=10.5, mono=True, rtl=False)
            doc.add_paragraph()
            continue

        if stripped.startswith("|"):
            rows = []
            while i < len(lines) and lines[i].strip().startswith("|"):
                raw = lines[i].strip().strip("|")
                cells = [c.strip() for c in raw.split("|")]
                if not all(set(c) <= set("-: ") for c in cells):  # skip separator row
                    rows.append(cells)
                i += 1
            add_table(doc, rows)
            continue

        if line.startswith("# "):
            txt = line[2:].strip()
            if not title_done:
                p = doc.add_paragraph(style="Title")
                set_para_rtl(p, align="center")
                add_runs(p, txt, size=28, bold=True, color=TEAL)
                title_done = True
            else:
                heading("Heading 1", txt, page_break=first_h1_done, size=19, color=TEAL)
                first_h1_done = True
            i += 1
            continue

        if line.startswith("## "):
            txt = line[3:].strip()
            if title_done and not subtitle_done:
                p = doc.add_paragraph()
                set_para_rtl(p, align="center")
                add_runs(p, txt, size=15, italic=True, color=GRAY)
                subtitle_done = True
            else:
                heading("Heading 2", txt, size=15, color=TEAL_DARK)
            i += 1
            continue

        if line.startswith("### "):
            heading("Heading 3", line[4:].strip(), size=13, color=GRAY)
            i += 1
            continue

        if stripped == "---":
            p = doc.add_paragraph()
            bottom_border(p)
            p.paragraph_format.space_after = Pt(10)
            i += 1
            continue

        if stripped.startswith("> "):
            p = doc.add_paragraph()
            set_para_rtl(p)
            shade_para(p, "E6F2F0")
            add_runs(p, stripped[2:], size=11.5, italic=True, color=GRAY)
            i += 1
            continue

        m_bullet = re.match(r"^(\s*)[-•]\s+(.*)$", line)
        if m_bullet:
            level = len(m_bullet.group(1)) // 2
            p = doc.add_paragraph()
            set_para_rtl(p)
            p.paragraph_format.right_indent = Mm(6 + level * 6)
            p.paragraph_format.space_after = Pt(3)
            add_runs(p, "•  " + m_bullet.group(2), size=12)
            i += 1
            continue

        if re.match(r"^\s*\d+\.\s+", line):
            p = doc.add_paragraph()
            set_para_rtl(p)
            p.paragraph_format.space_after = Pt(3)
            add_runs(p, stripped, size=12)
            i += 1
            continue

        p = doc.add_paragraph()
        set_para_rtl(p)
        add_runs(p, stripped, size=12)
        i += 1

    cp = doc.core_properties
    cp.title = "دورة هدهد ٣٦٠ الشاملة"
    cp.subject = "من الصفر إلى بناء أنظمة أعمال احترافية"
    cp.comments = "Built from the actual HudHud 360 v1.1.0 frontend/code (manager buttons and studio sections verified in source)."

    doc.save(dst_path)
    print(f"saved {dst_path}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
