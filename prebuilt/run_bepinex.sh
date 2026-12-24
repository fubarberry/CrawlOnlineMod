#!/bin/sh
# BepInEx + Steam Linux launcher for Crawl (x86_64)
#
# Steam Launch Options:
#   ./run_bepinex.sh %command%
#
# Direct CLI usage:
#   ./run_bepinex.sh
#   ./run_bepinex.sh ./Crawl.x86_64 --local-host --name HostP1

set -u

BASEDIR=$(cd "$(dirname "$0")" && pwd -P)
SELF="${BASEDIR}/$(basename "$0")"
LOGFILE="${BASEDIR}/bepinex_launch.log"

log_msg() {
    printf '[%s] %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "$1" >> "${LOGFILE}" 2>/dev/null || true
}

log_msg "--- invoked: cwd=$(pwd) argc=$# args=[$*]"

# Check whether we are wrapping a Steam launch command (reaper / steam-launch-wrapper / _v2-entry-point).
# On modern Steam Linux, the command looks like:
#   .../reaper SteamLaunch AppId=293780 -- .../steam-launch-wrapper -- .../Crawl.x86 [game args...]
# or with Steam Linux Runtime:
#   .../reaper SteamLaunch AppId=293780 -- .../steam-launch-wrapper -- .../_v2-entry-point --verb=waitforexitandrun -- .../Crawl.x86_64 [game args...]
# We must insert SELF immediately AFTER the LAST '--' so LD_PRELOAD only applies to the game executable,
# NOT to Steam's reaper/wrapper processes.
is_steam_wrapper=0
for arg in "$@"; do
    case "$arg" in
        SteamLaunch|*steam-launch-wrapper*|*_v2-entry-point*)
            is_steam_wrapper=1
            break
            ;;
    esac
done

if [ "$is_steam_wrapper" -eq 1 ]; then
    # Find index (1-based) of the last '--' argument
    idx=0
    last_dd=0
    for arg in "$@"; do
        idx=$((idx + 1))
        if [ "$arg" = "--" ]; then
            last_dd=$idx
        fi
    done

    if [ "$last_dd" -gt 0 ]; then
        # Rebuild argv with SELF inserted immediately after arg #last_dd.
        # Use a temporary positional list via eval-safe quoting.
        count=$#
        i=0
        rebuilt=""
        quote_sh() {
            # Single-quote a string safely for POSIX sh
            printf "'"
            printf "%s" "$1" | sed "s/'/'\\\\''/g"
            printf "'"
        }
        while [ "$#" -gt 0 ]; do
            i=$((i + 1))
            rebuilt="${rebuilt} $(quote_sh "$1")"
            if [ "$i" -eq "$last_dd" ]; then
                rebuilt="${rebuilt} $(quote_sh "${SELF}")"
            fi
            shift
        done
        log_msg "steam wrapper detected (last_dd=${last_dd}/${count}); re-exec:${rebuilt}"
        # Allow optional dry-run inspection without launching Steam binaries
        if [ "${BEPINEX_DRY_RUN:-0}" = "1" ]; then
            printf 'WRAPPER_EXEC:%s\n' "${rebuilt}"
            exit 0
        fi
        eval "exec ${rebuilt}"
    fi
fi

# Direct game invocation (either standalone or re-entered from Steam wrapper above)
executable_path=""
if [ "$#" -gt 0 ] && [ -x "$1" ]; then
    executable_path="$1"
    shift
else
    executable_path="${BASEDIR}/Crawl.x86_64"
fi

# Normalize relative executable paths
case "$executable_path" in
    /*) ;;
    *) executable_path="${BASEDIR}/${executable_path}" ;;
esac

# Promote 32-bit Crawl.x86 -> 64-bit Crawl.x86_64 on x86_64 Linux so it matches 64-bit libdoorstop.so
arch_m=$(uname -m)
exec_base=$(basename "$executable_path")
if [ "$arch_m" = "x86_64" ] && [ "$exec_base" = "Crawl.x86" ] && [ -x "${BASEDIR}/Crawl.x86_64" ]; then
    log_msg "promoting ${executable_path} -> ${BASEDIR}/Crawl.x86_64 (host is x86_64)"
    executable_path="${BASEDIR}/Crawl.x86_64"
fi

if [ ! -x "$executable_path" ]; then
    log_msg "ERROR: executable not found or not executable: ${executable_path}"
    echo "BepInEx launcher error: executable not found or not executable: ${executable_path}" >&2
    exit 1
fi

# Resolve symlinks if present
while [ -L "$executable_path" ]; do
    link_target=$(readlink "$executable_path")
    case "$link_target" in
        /*) executable_path="$link_target" ;;
        *) executable_path="$(dirname "$executable_path")/${link_target}" ;;
    esac
done

# MonoMod's DetourNativeMonoPlatform looks for libmonosgen-2.0.so to obtain mono_pagesize/mono_mprotect
# (Crawl's Unity 5.4 Mono mscorlib lacks Environment.SystemPageSize needed by DetourNativeLibcPlatform).
if [ ! -e "${BASEDIR}/libmonosgen-2.0.so" ] && [ -f "${BASEDIR}/Crawl_Data/Mono/x86_64/libmono.so" ]; then
    ln -sf "Crawl_Data/Mono/x86_64/libmono.so" "${BASEDIR}/libmonosgen-2.0.so"
    log_msg "created symlink libmonosgen-2.0.so -> Crawl_Data/Mono/x86_64/libmono.so"
fi

# Export Doorstop configuration using absolute paths
export DOORSTOP_ENABLED="1"
export DOORSTOP_TARGET_ASSEMBLY="${BASEDIR}/BepInEx/core/BepInEx.Preloader.dll"
export DOORSTOP_IGNORE_DISABLED_ENV="0"
export DOORSTOP_MONO_DLL_SEARCH_PATH_OVERRIDE=""
export DOORSTOP_MONO_DEBUG_ENABLED="0"
export DOORSTOP_MONO_DEBUG_ADDRESS="127.0.0.1:10000"
export DOORSTOP_MONO_DEBUG_SUSPEND="0"

doorstop_so="${BASEDIR}/libdoorstop.so"
if [ -n "${LD_LIBRARY_PATH:-}" ]; then
    export LD_LIBRARY_PATH="${BASEDIR}:${LD_LIBRARY_PATH}"
else
    export LD_LIBRARY_PATH="${BASEDIR}"
fi

if [ -n "${LD_PRELOAD:-}" ]; then
    export LD_PRELOAD="${doorstop_so}:${LD_PRELOAD}"
else
    export LD_PRELOAD="${doorstop_so}"
fi

log_msg "exec: ${executable_path} [$*] | DOORSTOP_TARGET_ASSEMBLY=${DOORSTOP_TARGET_ASSEMBLY} | LD_PRELOAD=${LD_PRELOAD}"

if [ "${BEPINEX_DRY_RUN:-0}" = "1" ]; then
    printf 'GAME_EXEC:%s\n' "${executable_path}"
    printf 'GAME_ARGS:'
    for a in "$@"; do printf ' [%s]' "$a"; done
    printf '\n'
    printf 'LD_PRELOAD:%s\n' "${LD_PRELOAD}"
    printf 'DOORSTOP_TARGET_ASSEMBLY:%s\n' "${DOORSTOP_TARGET_ASSEMBLY}"
    exit 0
fi

exec "$executable_path" "$@"
