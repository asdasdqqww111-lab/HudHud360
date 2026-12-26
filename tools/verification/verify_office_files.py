#!/usr/bin/env python3
"""Independent validation of HudHud360-generated Office files.

Opens the samples produced by tools/OfficeSmoke (the production code paths) with libraries that
share no code with HudHud360: python-pptx for .pptx, python-docx for .docx, openpyxl for .xlsx,
plus raw ZIP integrity checks. Any failed assertion exits non-zero.

Usage:  python verify_office_files.py <folder-containing-sample-files>
Expects: sample.pptx, sample.docx, sample.xlsx with the markers written by OfficeSmoke.
"""
import sys
import zipfile
from pathlib import Path

# Windows consoles often default to cp1252, which cannot print the Arabic markers checked below.
for _stream in (sys.stdout, sys.stderr):
    try:
        if (_stream.encoding or "").lower() != "utf-8":
            _stream.reconfigure(encoding="utf-8")
    except (AttributeError, ValueError):
        pass


def fail(msg: str) -> None:
    print(f"FAIL: {msg}")
    sys.exit(1)


def check(cond: bool, msg: str) -> None:
    print(("PASS: " if cond else "FAIL: ") + msg)
    if not cond:
        sys.exit(1)


def shape_texts(slide) -> list[str]:
    texts = []
    for shape in slide.shapes:
        if shape.has_text_frame:
            texts.append(shape.text)
    return texts


def check_zip(path: Path, required_parts: list[str]) -> None:
    check(path.is_file() and path.stat().st_size > 0, f"{path.name} exists and is non-empty")
    with zipfile.ZipFile(path) as z:
        bad = z.testzip()
        check(bad is None, f"{path.name} ZIP integrity (bad entry: {bad})")
        names = set(z.namelist())
        for part in required_parts:
            check(part in names, f"{path.name} contains part {part}")


def main() -> int:
    folder = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("office-sample")
    pptx_path, docx_path, xlsx_path = folder / "sample.pptx", folder / "sample.docx", folder / "sample.xlsx"

    # --- raw package integrity (no HudHud360 code involved) ---
    check_zip(pptx_path, ["[Content_Types].xml", "ppt/presentation.xml", "ppt/slides/slide1.xml"])
    check_zip(docx_path, ["[Content_Types].xml", "word/document.xml"])
    check_zip(xlsx_path, ["[Content_Types].xml", "xl/workbook.xml"])

    # --- PPTX via python-pptx ---
    from pptx import Presentation

    prs = Presentation(str(pptx_path))
    check(len(prs.slides) == 3, f"pptx slide count == 3 (got {len(prs.slides)})")
    all_text = "\n".join(t for s in prs.slides for t in shape_texts(s))
    for marker in ["تقرير التحقق", "الملخص", "سطر أول للتحقق", "سطر ثانٍ للتحقق",
                   "البيانات الرقمية", "القيمة الأولى", "القيمة الثانية"]:
        check(marker in all_text, f"pptx contains marker: {marker}")
    title_texts = shape_texts(prs.slides[0])
    check(any("تقرير التحقق" in t for t in title_texts), "pptx first slide carries the presentation title")

    # --- DOCX via python-docx ---
    from docx import Document

    doc = Document(str(docx_path))
    doc_text = "\n".join(p.text for p in doc.paragraphs)
    for marker in ["تقرير التحقق", "عنوان رئيسي للتحقق", "فقرة تحقق مستقلة من محتوى المستند"]:
        check(marker in doc_text, f"docx contains marker: {marker}")

    # --- XLSX via openpyxl ---
    from openpyxl import load_workbook

    wb = load_workbook(str(xlsx_path), data_only=True)
    ws = wb["Sheet1"] if "Sheet1" in wb.sheetnames else wb.active
    check(str(ws["A1"].value) == "Name", f"xlsx A1 == Name (got {ws['A1'].value!r})")
    check(str(ws["B1"].value) == "Balance", f"xlsx B1 == Balance (got {ws['B1'].value!r})")
    check(str(ws["A2"].value) == "Customer", f"xlsx A2 == Customer (got {ws['A2'].value!r})")
    check(str(ws["B2"].value) == "42", f"xlsx B2 == 42 (got {ws['B2'].value!r})")
    check(str(ws["A3"].value) == "Supplier", f"xlsx A3 == Supplier (got {ws['A3'].value!r})")
    check(str(ws["B3"].value) == "7", f"xlsx B3 == 7 (got {ws['B3'].value!r})")

    print("ALL OFFICE CHECKS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
