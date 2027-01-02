#!/usr/bin/env python3
"""HudHud 360 static UI audit (Phase 5): proves the token/typography rules without a display.

Checks (exit 1 on any failure):
 1. No unjustified literal Black/White/#000000/#FFFFFF UI colours in App sources,
    except the documented paper/print surfaces (SheetPrinter, DocPrint, PreviewView,
    InkCanvas signature pads, chart-on-white paper, identity palette fallbacks).
 2. No combining-character strikethrough (S + U+0336 …) anywhere in sources.
 3. No mixed-script AI engine display name (Hebrew/Arabic mixing in ModelRegistry).
 4. No AARRGGBB colour with alpha < FF used as a window/background brush in XAML
    (excluding the documented drop-preview/shadow effects and the Platform.xaml fallbacks).
 5. Every Hud.Txt.* / Hud.Btn.* token referenced exists in Platform.xaml or ThemePalette.
Run from the repository root:  python3 tools/StaticUiAudit.py
"""
import pathlib, re, sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "HudHud360.App"
# Documented paper/print surfaces (white paper + black ink by design):
#   SheetPrinter/DocPrint/PreviewView = print pipeline; FieldEditor/ScreenView.Data InkCanvas pads =
#   signature paper; DesignSurface page/handles = the editable paper sheet itself; SheetChartView =
#   chart rendered on a white sheet (matches Excel); ThemeService.OnColor = contrast picker core.
PAPER_OK = ("SheetPrinter.cs", "DocPrint.cs", "PreviewView", "FieldEditor.cs", "ScreenView.Data.cs",
            "DesignSurface.cs", "SheetChartView.cs", "ThemeService.cs")
failures = []

def sources():
    for ext in ("*.cs", "*.xaml"):
        for f in APP.rglob(ext):
            if "obj" in f.parts or "bin" in f.parts: continue
            yield f

texts = {}
for f in sources():
    try: texts[f] = f.read_text(encoding="utf-8", errors="ignore")
    except OSError: pass

# 1) literal colours
lit = re.compile(r'Brushes\.(Black|White)\b|Foreground\s*=\s*"(Black|White)"|Color\s*=\s*"#(000000|FFFFFF)"')
for f, t in texts.items():
    if any(n in f.name for n in PAPER_OK): continue
    if f.name == "Platform.xaml": continue
    for m in lit.finditer(t):
        line = t[:m.start()].count("\n") + 1
        failures.append(f"[colors] {f.relative_to(ROOT)}:{line}: {m.group(0)}")

# 2) combining strikethrough
for f, t in texts.items():
    for m in re.finditer(r"S[\u0336\u0335]", t):
        line = t[:m.start()].count("\n") + 1
        failures.append(f"[strike] {f.relative_to(ROOT)}:{line}: combining strikethrough present")

# 3) AI engine name mixed script
ai = ROOT / "src" / "HudHud360.AI" / "ModelRegistry.cs"
if ai.exists():
    t = ai.read_text(encoding="utf-8", errors="ignore")
    for m in re.finditer(r'DisplayName = "([^"]+)"', t):
        name = m.group(1)
        if any("\u0590" <= c <= "\u05FF" for c in name) and any("\u0600" <= c <= "\u06FF" for c in name):
            failures.append(f"[ai-name] mixed-script engine name: {name}")

# 4) translucent AARRGGBB background literals in XAML (focus on Background/Fill attributes)
argb = re.compile(r'(Background|Fill)="(#[0-9A-Fa-f]{8})"')
for f, t in texts.items():
    if f.suffix != ".xaml": continue
    for m in argb.finditer(t):
        if m.group(2)[1:3].upper() != "FF":
            line = t[:m.start()].count("\n") + 1
            failures.append(f"[alpha] {f.relative_to(ROOT)}:{line}: {m.group(0)}")

# 5) token definitions exist
platform = (APP / "Themes" / "Platform.xaml").read_text(encoding="utf-8", errors="ignore")
palette = (ROOT / "src" / "HudHud360.Domain" / "Ui" / "ThemePalette.cs").read_text(encoding="utf-8", errors="ignore")
defined = set(re.findall(r'x:Key="([^"]+)"', platform)) | set(re.findall(r'\["([^"]+)"\] =', palette))
for f, t in texts.items():
    for m in re.finditer(r'(?:Hud\.Txt\.|Hud\.Btn\.)[A-Za-z]+', t):
        if m.group(0) not in defined:
            line = t[:m.start()].count("\n") + 1
            failures.append(f"[tokens] {f.relative_to(ROOT)}:{line}: undefined token {m.group(0)}")

if failures:
    print("STATIC UI AUDIT FAILED")
    for f in failures[:60]: print(" -", f)
    print(f"({len(failures)} findings)")
    sys.exit(1)
print("STATIC UI AUDIT PASSED (colors, strikethrough, AI name, alpha backgrounds, token definitions)")
