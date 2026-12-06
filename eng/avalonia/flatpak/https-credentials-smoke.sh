#!/bin/bash
set -euo pipefail

# parity-scaffolding: checks credential delegation and askpass through the installed Flatpak.
script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
if [[ ${1:-} != --private ]]; then
    evidence=$(realpath -m -- "${1:?usage: https-credentials-smoke.sh <evidence-directory>}")
    export FLATPAK_USER_DIR=${FLATPAK_USER_DIR:-${XDG_DATA_HOME:-$HOME/.local/share}/flatpak}
    export GITEXTENSIONS_PRIVATE_XVFB
    GITEXTENSIONS_PRIVATE_XVFB=${GITEXTENSIONS_PRIVATE_XVFB:-$(command -v Xvfb)}
    : "${GITEXTENSIONS_PRIVATE_XVFB:?Xvfb is required for the private credential smoke}"
    exec bash "$script_dir/../with-private-x11.sh" --temporary-home bash "$0" --private "$evidence" "$HOME"
fi

evidence=$2
host_home=$3
app=${GITEXTENSIONS_FLATPAK_APP_ID:-com.github.gitextensions.GitExtensions.Avalonia.P83Smoke}
mkdir -p "$evidence"
: > "$evidence/results.txt"
fixture=$(mktemp -d "$host_home/.local/share/ge-credential-smoke.XXXXXXXX")
helper_dir=$(mktemp -d /tmp/ge-credential-host-path.XXXXXXXX)
weston_pid=
server_pid=
cleanup()
{
    for pid in "$server_pid" "$weston_pid"; do
        if [[ -n "$pid" ]]; then
            kill "$pid" 2>/dev/null || true
            wait "$pid" 2>/dev/null || true
        fi
    done
    rm -rf -- "$fixture" "$helper_dir"
}
trap cleanup EXIT

mkdir "$fixture/repos"
git init -q "$fixture/seed"
git -C "$fixture/seed" -c user.name=Fixture -c user.email=fixture@example.invalid \
    -c commit.gpgSign=false commit --allow-empty -qm Fixture
git clone -q --bare "$fixture/seed" "$fixture/repos/private.git"
git config --file "$fixture/host.gitconfig" credential.helper ge-smoke-host
touch "$fixture/empty.gitconfig"
(cd "$fixture" && sha256sum host.gitconfig empty.gitconfig >"$evidence/config-before.sha256")

cat >"$helper_dir/git-credential-ge-smoke-host" <<'EOF'
#!/bin/bash
while IFS= read -r line && [[ -n "$line" ]]; do :; done
if [[ "$1" == get ]]; then
    printf 'username=fixture-user\npassword=%s\n' "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN"
fi
EOF
chmod 700 "$helper_dir/git-credential-ge-smoke-host"
export PATH="$helper_dir:$PATH"
export GITEXTENSIONS_AUTH_FIXTURE_TOKEN
GITEXTENSIONS_AUTH_FIXTURE_TOKEN=$(python3 -c 'import secrets; print(secrets.token_urlsafe(20))')
python3 "$script_dir/https-credential-fixture.py" "$fixture/repos" "$fixture/port" "$evidence/http.jsonl" &
server_pid=$!

export WAYLAND_DISPLAY=ge-credential-smoke
weston --backend=x11-backend.so --renderer=pixman --debug --idle-time=0 \
    --socket="$WAYLAND_DISPLAY" --width=950 --height=700 --log="$evidence/weston.log" &
weston_pid=$!
for _ in {1..100}; do
    [[ -s "$fixture/port" && -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]] && break
    sleep .1
done
[[ -s "$fixture/port" && -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]]

dbus-run-session -- bash -s -- "$fixture" "$evidence" "$app" <<'SESSION'
set -euo pipefail
fixture=$1
evidence=$2
app=$3
url="http://127.0.0.1:$(< "$fixture/port")/private.git"
weston=$(sed -n 's/.*x11 output .* window id \([0-9]*\).*/\1/p' "$evidence/weston.log" | head -n1)
[[ -n "$weston" ]]
xdotool windowfocus --sync "$weston"
flatpak run --user --command=sh "$app" -c '
    if command -v git-credential-ge-smoke-host; then exit 1; fi
    flatpak-spawn --host /bin/sh -c "command -v git-credential-ge-smoke-host"
' >"$evidence/host-helper-location.txt"

cloning=
trap 'if [[ -n "$cloning" ]]; then kill "$cloning" 2>/dev/null || true; wait "$cloning" 2>/dev/null || true; fi' EXIT

clone_repo()
{
    local mode=$1 config=$2 name=$3
    local target=0
    if [[ $mode == host ]]; then target=1; fi
    timeout -k 3 40 flatpak run --user --command=/app/bin/git --env=GIT_CONFIG_NOSYSTEM=1 \
        --env="GIT_CONFIG_GLOBAL=$fixture/$config.gitconfig" --env="GITEXTENSIONS_HOST_GIT_SELECTED=$target" \
        "$app" clone "$url" "$fixture/$name" >"$evidence/$name.log" 2>&1
}

wait_for_prompt()
{
    local previous=${1:-} surface
    for _ in {1..150}; do
        surface=$(weston-debug scene-graph | sed -n "s/.*PID \([0-9]*\), surface ID \([0-9]*\), top-level window 'Git Extensions'.*/\1:\2/p" | head -n1)
        if [[ -n "$surface" && "$surface" != "$previous" ]]; then printf '%s\n' "$surface"; return; fi
        sleep .1
    done
    echo 'The Git credential prompt did not appear.' >&2
    return 1
}

accept()
{
    printf '%s' "$1" | xdotool type --clearmodifiers --file -
    xdotool key Return
}

for mode in bundled host; do
    clone_repo "$mode" host "$mode-helper"
    git -C "$fixture/seed" rev-parse HEAD >"$evidence/expected-head.txt"
    git -C "$fixture/$mode-helper" rev-parse HEAD | cmp "$evidence/expected-head.txt"

    clone_repo "$mode" empty "$mode-askpass" &
    cloning=$!
    username_prompt=$(wait_for_prompt)
    accept fixture-user
    password_prompt=$(wait_for_prompt "$username_prompt")
    accept "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN"
    wait "$cloning"
    cloning=
    git -C "$fixture/$mode-askpass" rev-parse HEAD | cmp "$evidence/expected-head.txt"

    clone_repo "$mode" empty "$mode-cancel" &
    cloning=$!
    wait_for_prompt "$password_prompt" >/dev/null
    xdotool key Escape
    cancelled=0
    wait "$cloning" || cancelled=$?
    cloning=
    [[ $cancelled == 128 && ! -d "$fixture/$mode-cancel/.git" ]]
    printf '%s helper=passed askpass=passed cancel=%s\n' "$mode" "$cancelled" | tee -a "$evidence/results.txt"
done
(cd "$fixture" && sha256sum --check "$evidence/config-before.sha256") >"$evidence/config-preserved.txt"
SESSION
