#!/usr/bin/env bash
set -euo pipefail

# parity-scaffolding: hosts runtime smoke windows in a disposable desktop session.
: "${GITEXTENSIONS_PRIVATE_XVFB:?Set the Xvfb executable for private runtime smoke}"

private_root=${TMPDIR:-/var/tmp}
temporary_home=false
if [[ "${1:-}" == --temporary-home ]]; then
    # Flatpak hides system temporary directories even with host filesystem access.
    private_root=${GITEXTENSIONS_WSL_MIRROR_PARENT:-$HOME}
    temporary_home=true
    shift
fi
private_session=$(mktemp -d "$private_root/ge.XXXXXX")
xvfb_pid=
cleanup()
{
    if [[ -n "$xvfb_pid" ]]; then
        kill "$xvfb_pid" 2>/dev/null || true
        wait "$xvfb_pid" 2>/dev/null || true
    fi
    rm -rf -- "$private_session"
}
trap cleanup EXIT

unset DISPLAY WAYLAND_DISPLAY SWAYSOCK AT_SPI_BUS_ADDRESS XAUTHORITY
export XDG_RUNTIME_DIR="$private_session/runtime"
export XAUTHORITY="$private_session/Xauthority"
export XDG_SESSION_TYPE=x11
export XDG_CONFIG_HOME="$private_session/config"
export XDG_DATA_HOME="$private_session/data"
export XDG_CACHE_HOME="$private_session/cache"
mkdir -m 700 "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME"
mkdir -m 700 "$XDG_RUNTIME_DIR"
touch "$XAUTHORITY"
chmod 600 "$XAUTHORITY"
cookie=$(mcookie)
xauth add :92 MIT-MAGIC-COOKIE-1 "$cookie"

"$GITEXTENSIONS_PRIVATE_XVFB" :92 -nolisten tcp -displayfd 3 -screen 0 1600x1050x24 -auth "$XAUTHORITY" -noreset \
    3>"$private_session/display" >"$private_session/xvfb.log" 2>&1 &
xvfb_pid=$!
for _ in {1..60}; do
    [[ -s "$private_session/display" ]] && break
    kill -0 "$xvfb_pid" 2>/dev/null || break
    sleep .1
done
if [[ ! -s "$private_session/display" ]]; then
    tail -n 20 "$private_session/xvfb.log" >&2
    echo 'error: the private X11 display could not start' >&2
    exit 1
fi
export DISPLAY=":$(cat "$private_session/display")"
xauth add "$DISPLAY" MIT-MAGIC-COOKIE-1 "$cookie"
xprop -root >/dev/null
export GITEXTENSIONS_SMOKE_PRIVATE_DISPLAY=1
unset GITEXTENSIONS_CAPTURE_SCRIPT
private_environment=()
if "$temporary_home"; then
    mkdir -m 700 "$private_session/home"
    private_environment=(env "HOME=$private_session/home" "NUGET_PACKAGES=${NUGET_PACKAGES:-$HOME/.nuget/packages}"
        GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1)
fi
"${private_environment[@]}" dbus-run-session -- "$@"
