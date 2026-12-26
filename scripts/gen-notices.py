#!/usr/bin/env python3
"""Generates THIRD-PARTY-NOTICES.txt from the packages that actually ship (project.assets.json of App, Agent, PluginHost)
and their nuspec metadata in the local NuGet cache. Run after a restore:  python3 scripts/gen-notices.py"""
import json, os, re, sys
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
cache = os.environ.get("NUGET_PACKAGES") or os.path.expanduser("~/.nuget/packages")
pkgs = {}
for proj in ("src/HudHud360.App", "src/HudHud360.Agent", "src/HudHud360.PluginHost"):
    assets = os.path.join(root, proj, "obj", "project.assets.json")
    if not os.path.exists(assets): sys.exit(f"missing {assets} – run dotnet restore first")
    for libs in json.load(open(assets))["targets"].values():
        for k, v in libs.items():
            if v.get("type") == "package": pkgs[k] = True
def tag(x, t):
    m = re.search(rf"<{t}[^>]*>(.*?)</{t}>", x, re.S); return m.group(1).strip() if m else ""
rows, kinds = [], set()
for k in sorted(pkgs, key=str.lower):
    name, ver = k.split("/")
    d = os.path.join(cache, name.lower(), ver.lower())
    nus = [f for f in os.listdir(d) if f.endswith(".nuspec")] if os.path.isdir(d) else []
    x = open(os.path.join(d, nus[0]), encoding="utf-8").read() if nus else ""
    lic = tag(x, "license") or tag(x, "licenseUrl") or "UNKNOWN"
    if lic == "LICENSE.md" and name.lower() == "questpdf": lic = "QuestPDF License (see licenses/QuestPDF-LICENSE.md)"
    kinds.add(lic)
    rows.append(f"{name} {ver}\n  License: {lic}\n  Copyright: {tag(x, 'copyright') or tag(x, 'authors')}\n  Project: {tag(x, 'projectUrl')}\n")
if any(r for r in rows if "UNKNOWN" in r): sys.exit("a package has no license metadata – review manually")
mit = """MIT License\n\nPermission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:\n\nThe above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.\n\nTHE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.\n"""
apache = "Apache License, Version 2.0 – full text: https://www.apache.org/licenses/LICENSE-2.0 (a copy is also available at licenses.nuget.org/Apache-2.0).\nUnless required by applicable law or agreed to in writing, software distributed under the License is distributed on an \"AS IS\" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND.\n"
# bundled font files (not NuGet packages): shipped next to the reporting engine in Fonts/
fonts = ["Noto Naskh Arabic, Noto Kufi Arabic (Regular, Bold) – Fonts/NotoNaskhArabic-*.ttf, Fonts/NotoKufiArabic-*.ttf\n  License: SIL Open Font License 1.1 (see licenses/Noto-Arabic-OFL.txt; also Fonts/OFL-Noto-Arabic.txt)\n  Copyright: 2022 The Noto Project Authors (https://github.com/notofonts/arabic)\n  Use: embedded in generated PDFs and used for on-screen report rendering; files are unmodified.\n",
         "Noto Sans (Regular, Bold, Italic) – Fonts/NotoSans-*.ttf\n  License: SIL Open Font License 1.1 (see licenses/Noto-Sans-OFL.txt; also Fonts/OFL-Noto-Sans.txt)\n  Copyright: 2022 The Noto Project Authors (https://github.com/notofonts/latin-greek-cyrillic)\n  Use: embedded in generated PDFs and used for on-screen report rendering; files are unmodified.\n"]
fonts.append("HudHud Symbols – outline subset and Unicode remap of Tabler Icons Webfont 3.60.0. Copyright (c) 2020-2026 Paweł Kuna. MIT, see licenses/Tabler-Icons-MIT.txt.\n")
for f in ("licenses/Tabler-Icons-MIT.txt", "licenses/Noto-Arabic-OFL.txt", "licenses/Noto-Sans-OFL.txt"):
    if not os.path.exists(os.path.join(root, f)): sys.exit(f"missing {f}")
out = ["HudHud 360 – Third-party notices", "=" * 40, "", "This product includes the following third-party components:", ""] + rows + ["", "Bundled fonts:", ""] + fonts
out += ["", "-" * 40, "MIT-licensed components (text of the MIT License):", "", mit, "-" * 40, apache,
        "-" * 40, "QuestPDF: see licenses/QuestPDF-LICENSE.md and licenses/QuestPDF-ExternalDependencyLicenses/ (shipped with this product)."]
open(os.path.join(root, "THIRD-PARTY-NOTICES.txt"), "w", encoding="utf-8").write("\n".join(out))
print(f"{len(rows)} packages, licenses: {sorted(kinds)}")
