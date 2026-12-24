#!/usr/bin/env bash
set -euo pipefail

REPO="fubarberry/CrawlOnlineMod"
BRANCH="${CRAWL_BRANCH:-main}"
GAME_DIR="${CRAWL_GAME_DIR:-}"
FORCE_BEPINEX=0
UNINSTALL=0

BEPINEX_VERSION="5.4.23.2"
BEPINEX_LINUX_URL="https://github.com/BepInEx/BepInEx/releases/download/v${BEPINEX_VERSION}/BepInEx_linux_x64_${BEPINEX_VERSION}.zip"

usage() {
    cat <<EOF
Crawl Online Multiplayer Mod - Linux Installer / Updater

Usage:
  ./install.sh [options] [game-dir]
  curl -fsSL https://raw.githubusercontent.com/${REPO}/main/install.sh | bash
  curl -fsSL https://raw.githubusercontent.com/${REPO}/main/install.sh | bash -s -- --game-dir /path/to/Crawl

Options:
  --game-dir <path>   Path to your Crawl Steam installation directory
  --branch <branch>   Git branch to install from (default: main)
  --force-bepinex     Re-download and reinstall BepInEx ${BEPINEX_VERSION}
  --uninstall         Remove the CrawlOnline plugin
  -h, --help          Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --game-dir)
            if [[ $# -lt 2 ]]; then
                echo "Error: --game-dir requires a path argument." >&2
                exit 1
            fi
            GAME_DIR="$2"
            shift 2
            ;;
        --game-dir=*)
            GAME_DIR="${1#--game-dir=}"
            shift
            ;;
        --branch)
            if [[ $# -lt 2 ]]; then
                echo "Error: --branch requires a branch name." >&2
                exit 1
            fi
            BRANCH="$2"
            shift 2
            ;;
        --branch=*)
            BRANCH="${1#--branch=}"
            shift
            ;;
        --force-bepinex)
            FORCE_BEPINEX=1
            shift
            ;;
        --uninstall)
            UNINSTALL=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        -*)
            echo "Error: Unknown option '$1'" >&2
            usage >&2
            exit 1
            ;;
        *)
            if [[ -z "${GAME_DIR}" ]]; then
                GAME_DIR="$1"
                shift
            else
                echo "Error: Unexpected argument '$1'" >&2
                usage >&2
                exit 1
            fi
            ;;
    esac
done

if ! command -v curl >/dev/null 2>&1; then
    echo "Error: 'curl' is required but not installed." >&2
    exit 1
fi

is_crawl_dir() {
    local d="$1"
    [[ -n "${d}" && -d "${d}" && ( -f "${d}/Crawl.x86_64" || -f "${d}/Crawl.x86" ) ]]
}

detect_crawl_dir() {
    if is_crawl_dir "."; then
        pwd -P
        return 0
    fi

    local steam_roots=(
        "${HOME}/.local/share/Steam"
        "${HOME}/.steam/steam"
        "${HOME}/.steam/root"
        "${HOME}/.var/app/com.valvesoftware.Steam/.local/share/Steam"
    )

    local root candidate vdf lib_path
    for root in "${steam_roots[@]}"; do
        candidate="${root}/steamapps/common/Crawl"
        if is_crawl_dir "${candidate}"; then
            (cd "${candidate}" && pwd -P)
            return 0
        fi

        vdf="${root}/steamapps/libraryfolders.vdf"
        if [[ -f "${vdf}" ]]; then
            while IFS= read -r lib_path; do
                lib_path="${lib_path//\\\\/\\}"
                candidate="${lib_path}/steamapps/common/Crawl"
                if is_crawl_dir "${candidate}"; then
                    (cd "${candidate}" && pwd -P)
                    return 0
                fi
            done < <(sed -nE 's/^[[:space:]]*"path"[[:space:]]+"([^"]+)".*/\1/p' "${vdf}")
        fi
    done

    return 1
}

if [[ -n "${GAME_DIR}" ]]; then
    if ! is_crawl_dir "${GAME_DIR}"; then
        echo "Error: '${GAME_DIR}' does not appear to be a valid Crawl installation (missing Crawl.x86_64 / Crawl.x86)." >&2
        exit 1
    fi
    GAME_DIR="$(cd "${GAME_DIR}" && pwd -P)"
else
    if GAME_DIR="$(detect_crawl_dir)"; then
        echo "Detected Crawl installation: ${GAME_DIR}"
    else
        echo "Could not automatically locate your Crawl installation."
        if [[ -r /dev/tty ]]; then
            printf "Enter path to your Crawl folder: " >/dev/tty
            IFS= read -r GAME_DIR </dev/tty || true
            # Strip optional surrounding quotes
            GAME_DIR="${GAME_DIR%\"}"
            GAME_DIR="${GAME_DIR#\"}"
            GAME_DIR="${GAME_DIR%\'}"
            GAME_DIR="${GAME_DIR#\'}"
            # Expand leading ~
            if [[ "${GAME_DIR}" == "~/"* ]]; then
                GAME_DIR="${HOME}/${GAME_DIR#\~/}"
            fi
            if ! is_crawl_dir "${GAME_DIR}"; then
                echo "Error: '${GAME_DIR}' does not appear to be a valid Crawl installation (missing Crawl.x86_64 / Crawl.x86)." >&2
                exit 1
            fi
            GAME_DIR="$(cd "${GAME_DIR}" && pwd -P)"
        else
            echo "Error: Non-interactive shell and Crawl not found. Re-run with --game-dir /path/to/Crawl" >&2
            exit 1
        fi
    fi
fi

if [[ "${UNINSTALL}" -eq 1 ]]; then
    PLUGIN_DIR="${GAME_DIR}/BepInEx/plugins/CrawlOnline"
    if [[ -d "${PLUGIN_DIR}" ]]; then
        rm -rf "${PLUGIN_DIR}"
        echo "Removed ${PLUGIN_DIR}"
    else
        echo "CrawlOnline plugin is not installed at ${PLUGIN_DIR}"
    fi
    echo "To completely remove BepInEx as well, delete:"
    echo "  run_bepinex.sh, libdoorstop.so, .doorstop_version, libmonosgen-2.0.so, and BepInEx/"
    echo "and clear Crawl's Steam Launch Options."
    exit 0
fi

TMPDIR_WORK="$(mktemp -d)"
trap 'rm -rf "${TMPDIR_WORK}"' EXIT

extract_zip() {
    local zip_path="$1"
    local dest_dir="$2"
    if command -v unzip >/dev/null 2>&1; then
        unzip -oq "${zip_path}" -d "${dest_dir}"
    elif command -v python3 >/dev/null 2>&1; then
        python3 - "${zip_path}" "${dest_dir}" <<'PY'
import sys, zipfile
zip_path, dest_dir = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(zip_path, "r") as zf:
    zf.extractall(dest_dir)
PY
    else
        echo "Error: Either 'unzip' or 'python3' is required to extract BepInEx." >&2
        exit 1
    fi
}

download_file() {
    local url="$1"
    local dest="$2"
    local tmp_dest="${dest}.tmp"
    curl -fsSL -o "${tmp_dest}" "${url}"
    if [[ ! -s "${tmp_dest}" ]]; then
        rm -f "${tmp_dest}"
        echo "Error: Downloaded file was empty: ${url}" >&2
        exit 1
    fi
    mv -f "${tmp_dest}" "${dest}"
}

# Resolve latest commit SHA via GitHub API to bypass raw CDN cache staleness
API_URL="https://api.github.com/repos/${REPO}/commits/${BRANCH}"
COMMIT_SHA=""
if API_JSON="$(curl -fsSL -H "User-Agent: CrawlOnlineInstaller" -H "Accept: application/vnd.github.v3+json" "${API_URL}" 2>/dev/null)"; then
    COMMIT_SHA="$(printf '%s\n' "${API_JSON}" | sed -nE 's/^[[:space:]]*"sha"[[:space:]]*:[[:space:]]*"([0-9a-f]{40})".*/\1/p' | head -n 1)"
fi

if [[ -n "${COMMIT_SHA}" ]]; then
    SHORT_SHA="${COMMIT_SHA:0:7}"
    RAW_BASE="https://raw.githubusercontent.com/${REPO}/${COMMIT_SHA}"
    CACHE_QS=""
    VERSION_TAG="${COMMIT_SHA}"
    echo "Installing from ${REPO}@${BRANCH} (commit ${SHORT_SHA})..."
else
    TS="$(date +%s)"
    RAW_BASE="https://raw.githubusercontent.com/${REPO}/${BRANCH}"
    CACHE_QS="?t=${TS}"
    VERSION_TAG="${BRANCH}"
    echo "Warning: Could not resolve latest commit SHA via GitHub API; falling back to branch '${BRANCH}'."
fi

# 1. Install BepInEx Linux x64 if missing or forced
if [[ "${FORCE_BEPINEX}" -eq 1 || ! -f "${GAME_DIR}/BepInEx/core/BepInEx.dll" || ! -f "${GAME_DIR}/libdoorstop.so" ]]; then
    echo "Downloading BepInEx ${BEPINEX_VERSION} (Linux x64)..."
    BEPINEX_ZIP="${TMPDIR_WORK}/bepinex_linux_x64.zip"
    curl -fsSL -o "${BEPINEX_ZIP}" "${BEPINEX_LINUX_URL}"
    if [[ ! -s "${BEPINEX_ZIP}" ]]; then
        echo "Error: Failed to download BepInEx archive." >&2
        exit 1
    fi
    echo "Extracting BepInEx into ${GAME_DIR}..."
    extract_zip "${BEPINEX_ZIP}" "${GAME_DIR}"
    chmod +x "${GAME_DIR}/libdoorstop.so"
else
    echo "BepInEx is already installed (use --force-bepinex to reinstall)."
fi

# 2. Always install our Steam-compatible run_bepinex.sh AFTER BepInEx extraction
echo "Updating run_bepinex.sh..."
download_file "${RAW_BASE}/prebuilt/run_bepinex.sh${CACHE_QS}" "${GAME_DIR}/run_bepinex.sh"
chmod +x "${GAME_DIR}/run_bepinex.sh"

# 3. Ensure libmonosgen-2.0.so symlink exists for MonoMod on Crawl's Unity 5.4 Mono
if [[ ! -e "${GAME_DIR}/libmonosgen-2.0.so" && -f "${GAME_DIR}/Crawl_Data/Mono/x86_64/libmono.so" ]]; then
    ln -sf "Crawl_Data/Mono/x86_64/libmono.so" "${GAME_DIR}/libmonosgen-2.0.so"
    echo "Created symlink libmonosgen-2.0.so -> Crawl_Data/Mono/x86_64/libmono.so"
fi

# 4. Ensure BepInEx.cfg exists with HideManagerGameObject = true
CFG_DIR="${GAME_DIR}/BepInEx/config"
CFG_FILE="${CFG_DIR}/BepInEx.cfg"
mkdir -p "${CFG_DIR}"
if [[ ! -f "${CFG_FILE}" ]]; then
    echo "Installing default BepInEx.cfg..."
    download_file "${RAW_BASE}/prebuilt/BepInEx.cfg${CACHE_QS}" "${CFG_FILE}"
elif grep -qE '^[[:space:]]*HideManagerGameObject[[:space:]]*=[[:space:]]*false' "${CFG_FILE}"; then
    echo "Updating HideManagerGameObject = true in existing BepInEx.cfg..."
    sed -i -E 's/^([[:space:]]*HideManagerGameObject[[:space:]]*=[[:space:]]*)false/\1true/' "${CFG_FILE}"
fi

# 5. Always download latest CrawlOnline.dll
PLUGIN_DIR="${GAME_DIR}/BepInEx/plugins/CrawlOnline"
mkdir -p "${PLUGIN_DIR}"
echo "Updating CrawlOnline.dll..."
download_file "${RAW_BASE}/prebuilt/CrawlOnline.dll${CACHE_QS}" "${PLUGIN_DIR}/CrawlOnline.dll"
printf '%s\n' "${VERSION_TAG}" > "${PLUGIN_DIR}/.version"

echo ""
echo "================================================================"
echo " Crawl Online Mod installed successfully!"
echo " Location : ${PLUGIN_DIR}/CrawlOnline.dll"
echo " Version  : ${VERSION_TAG}"
echo "================================================================"
echo ""
echo "First-time Steam setup (Linux):"
echo "  Right-click Crawl in Steam -> Properties -> Launch Options:"
echo "    ./run_bepinex.sh %command%"
echo ""
echo "In-game: press F9 to open/hide the Crawl Online lobby window."
echo "To update later, simply re-run this installer!"
