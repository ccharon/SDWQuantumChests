#!/usr/bin/env bash
# Runs the automated tests in the real game, without a visible window and without touching your saves, your Mods
# folder, or a game session you may have open. See ARCHITECTURE.md ("Automated tests").
#
# Usage: tests/run.sh [--single|--multi|--split|--broken|--static|--save NAME] [--filter TEXT] [--mod DIR] [--with MOD]... [--keep]
#   --single / --multi / --split / --broken / --static   run only that part (default: all)
#   --save NAME                     load a copy of this real save folder, and check that its pairs stay intact
#   --filter TEXT                   run only tests whose name contains TEXT
#   --mod DIR                       test an already built QuantumChests mod folder instead of building the source
#   --with MOD                      also load this mod from your real Mods folder, e.g. --with Automate
#   --keep                          keep the sandbox (logs, saves) even if everything passes
set -uo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
game="${STARDEW_PATH:-$HOME/.local/share/Steam/steamapps/common/Stardew Valley}"
parts="static single broken multi split"; filter=""; keep=""; mod=""; with=(); save=""
while [ $# -gt 0 ]; do
    case "$1" in
        --single|--multi|--split|--broken|--static) parts="${1#--}" ;;
        --save) parts="save"; save="$2"; shift ;;
        --filter) filter="$2"; shift ;;
        --mod) mod="$(realpath "$2")"; shift ;;
        --with) with+=("$2"); shift ;;
        --keep) keep=1 ;;
        *) sed -n '2,13p' "$0"; exit 2 ;;
    esac
    shift
done

for tool in dotnet python3; do
    command -v "$tool" >/dev/null || { echo "missing: $tool"; exit 2; }
done

sandbox="$(mktemp -d "${TMPDIR:-/tmp}/qc-tests.XXXXXX")"
failed=0

# SMAPI leaves this in the game folder if a test crashes the game, and would stop at it on the next start
crash_marker="$game/smapi-internal/StardewModdingAPI.crash.marker"
[ -e "$crash_marker" ] || trap 'rm -f "$crash_marker"' EXIT

# the display server creates sockets in the sandbox, whose paths are limited to 107 characters
if [ ${#sandbox} -gt 45 ]; then
    echo "the path of the temp folder is too long: $sandbox (set TMPDIR to a shorter one)"; rmdir "$sandbox"; exit 2
fi

if [[ $parts == *static* ]]; then
    echo "== static checks"
    python3 "$repo/tests/check_i18n.py" "$repo/i18n" || failed=1
fi

if [[ $parts != static ]]; then
    for tool in kwin_wayland dbus-run-session; do
        command -v "$tool" >/dev/null || { echo "missing: $tool (used as an invisible display)"; exit 2; }
    done
    [ -x "$game/StardewModdingAPI" ] || { echo "SMAPI not found in $game (set STARDEW_PATH)"; exit 2; }

    echo "== build"
    mkdir -p "$sandbox/Mods"
    build() { dotnet build "$1" --nologo -v quiet -clp:ErrorsOnly -p:GamePath="$game" -p:GameModsPath="$sandbox/Mods" -p:EnableModDeploy=true -p:EnableModZip=false; }
    if [ -n "$mod" ]; then cp -r "$mod" "$sandbox/Mods/QuantumChests"; else build "$repo/QuantumChests.csproj" || exit 1; fi
    build "$repo/tests/QuantumChests.IntegrationTests" || exit 1
    for name in "${with[@]}"; do cp -r "$game/Mods/$name" "$sandbox/Mods/" || exit 2; done
fi

# Start one game inside the current display. Its own HOME/XDG folders keep it away from the real saves and from
# Steam; $1 is the role, which is also the name of its folder.
start_game() {
    local role="$1" dir="$sandbox/$1"
    mkdir -p "$dir"/{home,config,data}
    (
        cd "$game" || exit 1
        exec env HOME="$dir/home" XDG_CONFIG_HOME="$dir/config" XDG_DATA_HOME="$dir/data" \
            SDL_VIDEODRIVER=x11 ALSOFT_DRIVERS=null SMAPI_MODS_PATH="$sandbox/Mods" \
            QC_TEST_ROLE="$role" QC_TEST_RESULTS="$dir/results.tsv" QC_TEST_FILTER="$filter" QC_TEST_SAVE="$save" \
            timeout -k 5 "${QC_TEST_TIMEOUT:-600}" ./StardewModdingAPI --no-terminal >"$dir/output.log" 2>&1
    )
}

# Run one role in an invisible display of its own. Two games can't share one: the compositor stops sending frames to
# the covered window, which freezes that game.
run_game() {
    local role="$1" run="$sandbox/$1/run"
    mkdir -p "$run" && chmod 700 "$run"
    printf '#!/usr/bin/env bash\nstart_game %s\n' "$role" >"$sandbox/$role.sh"
    chmod +x "$sandbox/$role.sh"
    env -u DISPLAY -u WAYLAND_DISPLAY XDG_RUNTIME_DIR="$run" XDG_CONFIG_HOME="$sandbox/$role/kwin" \
        dbus-run-session kwin_wayland --virtual --width 1280 --height 720 --xwayland \
        --no-lockscreen --no-global-shortcuts --exit-with-session "$sandbox/$role.sh" >"$sandbox/$role/display.log" 2>&1
}
export sandbox game filter save
export -f start_game

report() { # prints one role's results and checks its log
    local dir="$sandbox/$1" log="$sandbox/$1/config/StardewValley/ErrorLogs/SMAPI-latest.txt"
    if [ -f "$dir/results.tsv" ]; then
        while IFS=$'\t' read -r outcome name detail; do
            case "$outcome" in
                PASS) echo "  ok    $name" ;;
                FAIL) echo "  FAIL  $name"; echo "        ${detail:0:600}"; failed=1 ;;
            esac
        done <"$dir/results.tsv"
    fi
    if [ "$(tail -n 1 "$dir/results.tsv" 2>/dev/null)" != DONE ]; then
        echo "  FAIL  $1: the game didn't finish the tests, see $log"; failed=1
    fi
    [[ $1 == broken-* ]] && return # the mod is supposed to log errors there
    # anything the mod itself logs as an error, and any exception passing through its code, is a failure too
    if grep -nE '(ERROR|ALERT) +Quantum Chests\]|^ +at QuantumChests\.(Patch|Quantum|Content|Pair|Mod)' "$log" 2>/dev/null | head -n 20 | grep .; then
        echo "  FAIL  $1: errors in the SMAPI log, see $log"; failed=1
    fi
}

if [[ $parts == *single* ]]; then
    echo "== single player"
    run_game single
    report single
fi

if [[ $parts == *broken* ]]; then
    echo "== broken patches"
    for class in ObjectPlacementPatcher ChestPairStackPatcher ChestHitPreservePairPatcher CraftingRecipePairIdPatcher ChestSpriteFrames Runtime; do
        run_game "broken-$class"
        report "broken-$class"
    done
fi

if [[ $parts == *multi* ]]; then
    echo "== multiplayer"
    if ss -lun 2>/dev/null | grep -q ':24642 '; then
        echo "  FAIL  port 24642 is in use, so a multiplayer game is probably running"; failed=1
    else
        run_game farmhand &
        run_game host
        wait
        report host
        report farmhand
    fi
fi

if [[ $parts == *split* ]]; then
    echo "== split-screen"
    if ss -lun 2>/dev/null | grep -q ':24642 '; then
        echo "  FAIL  port 24642 is in use, so a multiplayer game is probably running"; failed=1
    else
        run_game split
        report split
    fi
fi

if [[ $parts == save ]]; then
    echo "== save $save"
    mkdir -p "$sandbox/save/config/StardewValley/Saves"
    cp -r "${XDG_CONFIG_HOME:-$HOME/.config}/StardewValley/Saves/$save" "$sandbox/save/config/StardewValley/Saves/" || exit 2
    run_game save
    report save
fi

if [ $failed = 0 ]; then
    echo "== all passed"
    [ -n "$keep" ] && echo "sandbox: $sandbox" || rm -rf "$sandbox"
else
    echo "== FAILED, logs kept in $sandbox"
fi
exit $failed
