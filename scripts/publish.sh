#!/usr/bin/env bash
# Cross-publish from Linux/macOS. Requires .NET 10 SDK and zip.
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT=$(pwd)
VER=$(grep -oP '(?<=<Version>)[^<]+' Directory.Build.props | head -1)
PUB="$ROOT/artifacts/publish/HudHud360"
PORT="$ROOT/artifacts/portable/HudHud360"
PAYLOAD="$ROOT/src/HudHud360.Installer/Payload/app.zip"
rm -rf "$ROOT/artifacts" "$ROOT/release"
mkdir -p "$ROOT/release" "$(dirname "$PAYLOAD")"

dotnet test tests/HudHud360.Tests -c Release -m:1
dotnet publish src/HudHud360.App -c Release -r win-x64 --self-contained true -p:DebugType=none -o "$PUB" -m:1
dotnet publish src/HudHud360.PluginHost -c Release -r win-x64 --self-contained true -p:DebugType=none -o "$PUB" -m:1
dotnet publish src/HudHud360.Agent -c Release -r win-x64 --self-contained true -p:DebugType=none -o "$PUB" -m:1
python3 scripts/gen-notices.py
cp THIRD-PARTY-NOTICES.txt "$PUB/"
mkdir -p "$PUB/licenses"; cp -r licenses/. "$PUB/licenses/"

for f in HudHud360.exe HudHud360.dll HudHud360.deps.json HudHud360.runtimeconfig.json HudHud360.PluginHost.exe HudHud360.Agent.exe; do
  test -s "$PUB/$f" || { echo "missing required publish file: $f" >&2; exit 1; }
done
rm -f "$PAYLOAD"
(cd "$PUB" && zip -qr -3 "$PAYLOAD" .)
zip -T "$PAYLOAD" >/dev/null
python3 - "$PAYLOAD" <<'PY'
import sys, zipfile
required = {'HudHud360.exe','HudHud360.dll','HudHud360.deps.json','HudHud360.runtimeconfig.json','HudHud360.PluginHost.exe','HudHud360.Agent.exe'}
with zipfile.ZipFile(sys.argv[1]) as z:
    names = [n.replace('\\','/').rstrip('/') for n in z.namelist() if not n.endswith('/')]
    if any(n.startswith('/') or any(p in {'.','..'} or ':' in p for p in n.split('/')) for n in names): raise SystemExit('unsafe payload path')
    missing = required - set(names)
    if missing: raise SystemExit('payload missing: ' + ', '.join(sorted(missing)))
PY

dotnet publish src/HudHud360.Installer -c Release -r win-x64 --self-contained true -p:DebugType=none -o "$ROOT/artifacts/installer" -m:1
SETUP="$ROOT/release/HudHud360-$VER-setup.zip"
(cd "$ROOT/artifacts/installer" && zip -qr -3 "$SETUP" .)
zip -T "$SETUP" >/dev/null
python3 - "$SETUP" "$PAYLOAD" <<'PY'
import zipfile, sys, pathlib
with zipfile.ZipFile(sys.argv[1]) as z:
    for name in ('HudHud360-Setup.exe','hostfxr.dll','hostpolicy.dll','coreclr.dll'):
        assert z.getinfo(name).file_size > 0, name
    assert pathlib.Path(sys.argv[2]).read_bytes() in z.read('HudHud360-Setup.dll'), 'Installer payload mismatch'
PY

mkdir -p "$(dirname "$PORT")"; cp -r "$PUB" "$PORT"
printf 'هدهد ٣٦٠ — الوضع المحمول: تُحفظ البيانات في المجلد HudHud360Data بجوار HudHud360.exe\r\n' > "$PORT/portable.flag"
cp docs/README-Portable.txt "$PORT/"
ZIP="$ROOT/release/HudHud360-$VER-win-x64-portable.zip"
(cd "$ROOT/artifacts/portable" && zip -qr -3 "$ZIP" HudHud360)
zip -T "$ZIP" >/dev/null
sha256sum "$ZIP" "$SETUP" "$PAYLOAD" | awk '{print $1"  "$2}' > "$ROOT/release/checksums-$VER.txt"
echo "Done -> $ZIP and $SETUP"
