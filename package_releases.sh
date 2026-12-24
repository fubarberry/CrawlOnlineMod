#!/usr/bin/env bash
set -euo pipefail

MOD_DIR="$(cd "$(dirname "$0")" && pwd -P)"
if [[ -n "${GAME_DIR:-}" ]]; then
    GAME_DIR="$(cd "${GAME_DIR}" && pwd -P)"
elif [[ -d "${MOD_DIR}/game" ]]; then
    GAME_DIR="$(cd "${MOD_DIR}/game" && pwd -P)"
else
    GAME_DIR="$(cd "${MOD_DIR}/.." && pwd -P)"
fi
DIST_DIR="${MOD_DIR}/dist"
PLUGIN_DLL="${GAME_DIR}/BepInEx/plugins/CrawlOnline/CrawlOnline.dll"
WIN_BEPINEX_ZIP="${1:-/tmp/bepinex_win_x86.zip}"
LIN_BEPINEX_ZIP="${2:-/tmp/bepinex.zip}"
VERSION="0.1.0"

if [[ ! -f "${PLUGIN_DLL}" ]]; then
    echo "Missing ${PLUGIN_DLL} — build CrawlOnline.csproj first." >&2
    exit 1
fi
if [[ ! -f "${WIN_BEPINEX_ZIP}" ]]; then
    echo "Missing Windows x86 BepInEx zip: ${WIN_BEPINEX_ZIP}" >&2
    exit 1
fi
if [[ ! -f "${LIN_BEPINEX_ZIP}" ]]; then
    echo "Missing Linux x64 BepInEx zip: ${LIN_BEPINEX_ZIP}" >&2
    exit 1
fi

mkdir -p "${DIST_DIR}"

python3 - "${GAME_DIR}" "${MOD_DIR}" "${DIST_DIR}" "${PLUGIN_DLL}" "${WIN_BEPINEX_ZIP}" "${LIN_BEPINEX_ZIP}" "${VERSION}" <<'PY'
import os
import sys
import zipfile

game_dir, mod_dir, dist_dir, plugin_dll, win_zip, lin_zip, version = sys.argv[1:8]

INSTALL_WINDOWS = """Crawl Online Multiplayer Mod v{ver} — Windows Installation (32-bit x86)
====================================================================

Crawl.exe on Windows Steam is 32-bit (x86). This package already includes the
matching BepInEx 5.4.23.2 (Windows x86) loader and CrawlOnline.dll.

Install (3 steps — NO Steam launch options required!):
1. In Steam, right-click Crawl -> Manage -> Browse local files.
2. Extract ALL contents of this zip directly into the Crawl folder
   (so winhttp.dll, doorstop_config.ini, and BepInEx\\ sit next to Crawl.exe).
3. Click Play in Steam.

Playing Online:
- Press F9 in-game to show/hide the Crawl Online lobby window.
- Click "Host Steam Lobby (Friends Only)" or "Public".
- Invite friends using "Invite Steam Friends (Overlay)" or the in-window
  "Friends List -> Invite" buttons.
- Windows and Linux players can play together seamlessly over Steam Lobbies!
- For local/LAN testing without Steam, expand "Local / LAN Test Mode (UDP)".

Logs / Troubleshooting:
- BepInEx writes logs to BepInEx\\LogOutput.log.
- To uninstall, delete winhttp.dll, doorstop_config.ini, .doorstop_version,
  and the BepInEx folder.
""".format(ver=version)

INSTALL_LINUX = """Crawl Online Multiplayer Mod v{ver} — Linux Installation (x86_64)
=================================================================

This package includes BepInEx 5.4.23.2 (Linux x64), the fixed Steam-compatible
run_bepinex.sh launcher, and CrawlOnline.dll.

Install (3 steps):
1. In Steam, right-click Crawl -> Manage -> Browse local files.
2. Extract ALL contents of this zip directly into the Crawl folder
   (so run_bepinex.sh, libdoorstop.so, and BepInEx/ sit next to Crawl.x86_64).
   Make sure permissions are executable:
     chmod +x run_bepinex.sh libdoorstop.so
3. In Steam, right-click Crawl -> Properties -> Launch Options and set:
     ./run_bepinex.sh %command%
   Then click Play in Steam.

Playing Online:
- Press F9 in-game to show/hide the Crawl Online lobby window.
- Click "Host Steam Lobby (Friends Only)" or "Public".
- Invite friends using "Invite Steam Friends (Overlay)" or the in-window
  "Friends List -> Invite" buttons.
- Windows and Linux players can play together seamlessly over Steam Lobbies!

Logs / Troubleshooting:
- Launcher log: bepinex_launch.log
- BepInEx/mod log: BepInEx/LogOutput.log
""".format(ver=version)

def add_bytes(zf, arcname, data, mode=0o644):
    zi = zipfile.ZipInfo(arcname)
    zi.create_system = 3  # Unix mode bits preserved
    zi.external_attr = (mode & 0xFFFF) << 16
    zi.compress_type = zipfile.ZIP_DEFLATED
    zf.writestr(zi, data)

def copy_zip_contents(src_zip, dst_zf, skip_names=None, mode_overrides=None):
    skip_names = skip_names or set()
    mode_overrides = mode_overrides or {}
    with zipfile.ZipFile(src_zip, "r") as sz:
        for info in sz.infolist():
            name = info.filename
            if name.endswith("/") or name in skip_names:
                continue
            data = sz.read(name)
            mode = mode_overrides.get(name)
            if mode is None:
                mode = (info.external_attr >> 16) & 0o7777
                if mode == 0:
                    mode = 0o644
            add_bytes(dst_zf, name, data, mode)

# 1. Windows release zip
bepinex_cfg = os.path.join(game_dir, "BepInEx", "config", "BepInEx.cfg")
win_out = os.path.join(dist_dir, f"CrawlOnline-Windows-v{version}.zip")
with zipfile.ZipFile(win_out, "w", zipfile.ZIP_DEFLATED) as zf:
    copy_zip_contents(win_zip, zf)
    with open(plugin_dll, "rb") as f:
        add_bytes(zf, "BepInEx/plugins/CrawlOnline/CrawlOnline.dll", f.read(), 0o644)
    if os.path.isfile(bepinex_cfg):
        with open(bepinex_cfg, "rb") as f:
            add_bytes(zf, "BepInEx/config/BepInEx.cfg", f.read(), 0o644)
    add_bytes(zf, "INSTALL_WINDOWS.txt", INSTALL_WINDOWS.replace("\n", "\r\n").encode("utf-8"), 0o644)

# 2. Linux release zip (with fixed run_bepinex.sh and +x libdoorstop.so)
lin_out = os.path.join(dist_dir, f"CrawlOnline-Linux-v{version}.zip")
with zipfile.ZipFile(lin_out, "w", zipfile.ZIP_DEFLATED) as zf:
    copy_zip_contents(
        lin_zip,
        zf,
        skip_names={"run_bepinex.sh"},
        mode_overrides={"libdoorstop.so": 0o755},
    )
    with open(os.path.join(game_dir, "run_bepinex.sh"), "rb") as f:
        add_bytes(zf, "run_bepinex.sh", f.read(), 0o755)
    with open(plugin_dll, "rb") as f:
        add_bytes(zf, "BepInEx/plugins/CrawlOnline/CrawlOnline.dll", f.read(), 0o644)
    if os.path.isfile(bepinex_cfg):
        with open(bepinex_cfg, "rb") as f:
            add_bytes(zf, "BepInEx/config/BepInEx.cfg", f.read(), 0o644)
    add_bytes(zf, "INSTALL_LINUX.txt", INSTALL_LINUX.encode("utf-8"), 0o644)

# 3. Plugin-only zip (for existing BepInExPack Crawl / r2modman / Thunderstore installs)
plug_out = os.path.join(dist_dir, f"CrawlOnline-PluginOnly-v{version}.zip")
with zipfile.ZipFile(plug_out, "w", zipfile.ZIP_DEFLATED) as zf:
    with open(plugin_dll, "rb") as f:
        add_bytes(zf, "BepInEx/plugins/CrawlOnline/CrawlOnline.dll", f.read(), 0o644)
    readme_path = os.path.join(mod_dir, "README.md")
    if os.path.isfile(readme_path):
        with open(readme_path, "rb") as f:
            add_bytes(zf, "README.md", f.read(), 0o644)

for p in (win_out, lin_out, plug_out):
    print(f"Created {p} ({os.path.getsize(p):,} bytes)")
PY
