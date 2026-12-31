#!/bin/bash
set -euo pipefail

# parity-scaffolding: checks credential delegation, the built-in storage and askpass through the installed Flatpak.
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
fixture=$(mktemp -d "${GITEXTENSIONS_WSL_MIRROR_PARENT:-$host_home/.local/share}/ge-credential-smoke.XXXXXXXX")
helper_dir=$(mktemp -d /tmp/ge-credential-host-path.XXXXXXXX)
portal_dir=$(mktemp -d /tmp/ge-credential-portal.XXXXXXXX)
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
    flatpak kill "$app" 2>/dev/null || true
    rm -rf -- "$fixture" "$helper_dir" "$portal_dir"
}
trap cleanup EXIT

mkdir "$fixture/repos"
git init -q "$fixture/seed"
git -C "$fixture/seed" -c user.name=Fixture -c user.email=fixture@example.invalid \
    -c commit.gpgSign=false commit --allow-empty -qm Fixture
git clone -q --bare "$fixture/seed" "$fixture/repos/private.git"
git -C "$fixture/seed" rev-parse HEAD >"$evidence/expected-head.txt"
git config --file "$fixture/host.gitconfig" credential.helper ge-smoke-host
git config --file "$fixture/miss.gitconfig" credential.helper '!cat >/dev/null'
touch "$fixture/empty.gitconfig"
(cd "$fixture" && sha256sum host.gitconfig empty.gitconfig miss.gitconfig >"$evidence/config-before.sha256")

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
(umask 077
 openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=127.0.0.1' \
     -addext 'subjectAltName=IP:127.0.0.1' -keyout "$fixture/git-test.key" -out "$fixture/git-test.pem" 2>"$evidence/tls.log")
python3 "$script_dir/https-credential-fixture.py" "$fixture/repos" "$fixture/port" "$evidence/http.jsonl" \
    "$fixture/git-test.pem" "$fixture/git-test.key" &
server_pid=$!

# The test Secret backend is offered to the session's portal; a desktop keyring takes its place in use.
mkdir -p "$portal_dir/portals"
cp /usr/share/xdg-desktop-portal/portals/*.portal "$portal_dir/portals/"
printf '[portal]\nDBusName=org.freedesktop.impl.portal.desktop.gitextensionstest\nInterfaces=org.freedesktop.impl.portal.Secret;\n' \
    >"$portal_dir/portals/gitextensionstest.portal"
printf '[preferred]\ndefault=gtk;\norg.freedesktop.impl.portal.Secret=gitextensionstest;\n' \
    >"$portal_dir/portals/gitextensions-test-portals.conf"
export XDG_DESKTOP_PORTAL_DIR="$portal_dir/portals"
export XDG_CURRENT_DESKTOP=GitExtensions-Test

export WAYLAND_DISPLAY=ge-credential-smoke
weston --backend=x11-backend.so --renderer=pixman --debug --idle-time=0 \
    --socket="$WAYLAND_DISPLAY" --width=950 --height=700 --log="$evidence/weston.log" &
weston_pid=$!
for _ in {1..100}; do
    [[ -s "$fixture/port" && -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]] && break
    sleep .1
done
[[ -s "$fixture/port" && -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]]

dbus-run-session -- bash -s -- "$fixture" "$evidence" "$app" "$script_dir" "$host_home" <<'SESSION'
set -euo pipefail
fixture=$1
evidence=$2
app=$3
script_dir=$4
host_home=$5
url="https://127.0.0.1:$(< "$fixture/port")/private.git"
weston=$(sed -n 's/.*x11 output .* window id \([0-9]*\).*/\1/p' "$evidence/weston.log" | head -n1)
[[ -n "$weston" ]]
xdotool windowfocus --sync "$weston"
app_data="$HOME/.var/app/$app/data"
store_file="$app_data/keyrings/default.keyring"

portal_pid=
frontend_pid=
cloning=
trap 'for pid in "$cloning" "$frontend_pid" "$portal_pid"; do if [[ -n "$pid" ]]; then kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; fi; done' EXIT

start_portal()
{
    python3 "$script_dir/secret-portal-fixture.py" "$evidence/secret-portal.log" "$(python3 -c 'import secrets; print(secrets.token_hex(32))')" &
    portal_pid=$!
    for _ in {1..100}; do
        grep -qx ready "$evidence/secret-portal.log" 2>/dev/null && return
        sleep .1
    done
    echo 'The test Secret backend did not start.' >&2
    return 1
}

# mode: bundled or host Git. store: host or builtin. config: the host Git configuration.
clone_repo()
{
    local mode=$1 store=$2 config=$3 name=$4
    shift 4
    local target=0
    if [[ $mode == host ]]; then target=1; fi
    timeout -k 3 40 flatpak run --user "$@" --command=/app/bin/git --env=GIT_CONFIG_NOSYSTEM=1 \
        --env="GIT_SSL_CAINFO=$fixture/git-test.pem" --env="GIT_CONFIG_GLOBAL=$fixture/$config.gitconfig" --env="GITEXTENSIONS_HOST_GIT_SELECTED=$target" \
        --env="GITEXTENSIONS_CREDENTIAL_STORE=$store" \
        "$app" clone "$url" "$fixture/$name" >"$evidence/$name.log" 2>&1
    git -C "$fixture/$name" rev-parse HEAD | cmp "$evidence/expected-head.txt"
}

forget()
{
    flatpak run --user --command=GitExtensions.Avalonia "$app" --git-credential forget </dev/null >>"$evidence/forget.log" 2>&1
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

# Clones while answering the graphical username and password prompts.
clone_with_prompt()
{
    clone_repo "$@" &
    cloning=$!
    local username_prompt password_prompt
    username_prompt=$(wait_for_prompt)
    accept fixture-user
    password_prompt=$(wait_for_prompt "$username_prompt")
    accept "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN"
    if [[ $2 == host && $3 != miss ]]; then
        wait_for_prompt "$password_prompt" >/dev/null
        # No has initial focus. Only an explicit move to Yes authorizes a write.
        if [[ $4 == *-decline ]]; then xdotool key Return; else xdotool key shift+Tab Return; fi
    fi
    wait "$cloning"
    cloning=
}

# Only a stdio connection to the packaged server can reach this disposable repository.
ssh-keygen -q -t ed25519 -N '' -f "$fixture/host_key"
ssh-keygen -q -t ed25519 -N fixturepass -f "$fixture/identity"
printf 'restrict,command="/app/bin/git-upload-pack %s/repos/private.git" %s\n' "$fixture" "$(cat "$fixture/identity.pub")" >"$HOME/fixture_authorized_keys"
cat >"$fixture/sshd_config" <<EOF
HostKey $fixture/host_key
# Stay under the private HOME so sshd can verify the directory permissions.
AuthorizedKeysFile $HOME/fixture_authorized_keys
PasswordAuthentication no
KbdInteractiveAuthentication no
AuthenticationMethods publickey
DisableForwarding yes
PermitTTY no
EOF
cat >"$fixture/ssh_config" <<EOF
Host fixture.invalid
    ProxyCommand /app/sbin/sshd -i -e -f $fixture/sshd_config
    IdentityAgent none
    IdentitiesOnly yes
    IdentityFile $fixture/identity
    UserKnownHostsFile $fixture/known_hosts
    GlobalKnownHostsFile /dev/null
    StrictHostKeyChecking ask
    NumberOfPasswordPrompts 1
EOF

ssh_fetch()
{
    local step=$1
    timeout -k 3 40 flatpak run --user --command=/app/bin/git --env=GIT_CONFIG_NOSYSTEM=1 \
        --env="GIT_CONFIG_GLOBAL=$fixture/empty.gitconfig" --env=GITEXTENSIONS_HOST_GIT_SELECTED=0 \
        --env=SSH_ASKPASS=ssh-askpass --env="GIT_SSH_COMMAND=/app/bin/ssh -F $fixture/ssh_config" \
        "$app" -C "$fixture/ssh" fetch fixture.invalid:private.git HEAD >"$evidence/ssh-$step.log" 2>&1
}

git init -q "$fixture/ssh"
ssh_fetch reject &
cloning=$!
question=$(wait_for_prompt)
xdotool key Tab Return
status=0
wait "$cloning" || status=$?
cloning=
[[ $status == 128 && ! -s "$fixture/known_hosts" ]]
grep -F 'Host key verification failed' "$evidence/ssh-reject.log" >/dev/null
ssh_fetch accept &
cloning=$!
question=$(wait_for_prompt "$question")
xdotool key Return
password=$(wait_for_prompt "$question")
accept fixturepass
wait "$cloning"
cloning=
git -C "$fixture/ssh" rev-parse FETCH_HEAD | cmp "$evidence/expected-head.txt"
[[ -s "$fixture/known_hosts" ]]
ssh_fetch cancel &
cloning=$!
wait_for_prompt "$password" >/dev/null
xdotool key Escape
status=0
wait "$cloning" || status=$?
cloning=
[[ $status == 128 ]]
grep -F 'Permission denied' "$evidence/ssh-cancel.log" >/dev/null
printf 'bundled ssh host-reject=passed trust=passed encrypted-key=passed known-host-cancel=passed\n' | tee -a "$evidence/results.txt"

portal_requests()
{
    grep -c 'RetrieveSecret' "$evidence/secret-portal.log" || true
}

start_portal
# Start the frontend in this session so it reads this session's portal directory.
# D-Bus activation may otherwise start it with a different environment.
/usr/libexec/xdg-desktop-portal --verbose >"$evidence/desktop-portal.log" 2>&1 &
frontend_pid=$!
gdbus wait --session --timeout 8 org.freedesktop.portal.Desktop
gdbus call --session --timeout 8 --dest org.freedesktop.portal.Desktop \
    --object-path /org/freedesktop/portal/desktop --method org.freedesktop.DBus.Properties.Get \
    org.freedesktop.portal.Secret version >"$evidence/portal-version.txt"
grep -Fq 'uint32 1' "$evidence/portal-version.txt"
flatpak run --user --command=sh "$app" -c '
    if command -v git-credential-ge-smoke-host; then exit 1; fi
    flatpak-spawn --host /bin/sh -c "command -v git-credential-ge-smoke-host"
' >"$evidence/host-helper-location.txt"
legacy="$app_data/GitExtensions"
mkdir -p "$legacy"
touch "$legacy/credentials" "$legacy/credentials.lock" "$legacy/credentials.new"
forget
[[ ! -e "$legacy/credentials" && ! -e "$legacy/credentials.lock" && ! -e "$legacy/credentials.new" ]]
printf 'legacy-store removed=passed\n' | tee -a "$evidence/results.txt"
for mode in bundled host; do
    forget
    # A configured host helper answers; the built-in storage is never opened.
    opened=$(portal_requests)
    clone_repo "$mode" host host "$mode-helper"
    [[ $(portal_requests) == "$opened" ]]

    # A refusal leaves the next clone needing both credentials and fresh consent.
    clone_with_prompt "$mode" host empty "$mode-decline"
    clone_with_prompt "$mode" host empty "$mode-fallback"
    [[ -s "$store_file" ]]
    if grep -qF -- "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN" "$store_file"; then exit 1; fi
    opened=$(portal_requests)
    flatpak run --user --command=GitExtensions.Avalonia "$app" --git-credential probe </dev/null
    [[ $(portal_requests) == "$opened" ]]
    if grep -F 'MESA-EGL' "$evidence/$mode-fallback.log"; then exit 1; fi
    printf '%s silent-probe=passed prompt-stderr=passed\n' "$mode" | tee -a "$evidence/results.txt"
    clone_repo "$mode" host empty "$mode-fallback-stored"

    # A configured helper miss must still prompt despite the valid sandbox credential.
    opened=$(portal_requests)
    clone_with_prompt "$mode" host miss "$mode-configured-miss"
    [[ $(portal_requests) == "$opened" ]]
    printf '%s consent-declined=passed consent-granted=passed configured-miss=passed\n' "$mode" | tee -a "$evidence/results.txt"

    # Forget erases only the built-in storage: the next built-in clone prompts again.
    forget
    clone_with_prompt "$mode" builtin host "$mode-forgotten"

    # A fresh Git invocation fetches from the TLS repository with the stored credential.
    target=0
    if [[ $mode == host ]]; then target=1; fi
    timeout -k 3 40 flatpak run --user --command=/app/bin/git --env=GIT_CONFIG_NOSYSTEM=1 \
        --env="GIT_SSL_CAINFO=$fixture/git-test.pem" --env="GIT_CONFIG_GLOBAL=$fixture/host.gitconfig" \
        --env="GITEXTENSIONS_HOST_GIT_SELECTED=$target" --env=GITEXTENSIONS_CREDENTIAL_STORE=builtin \
        --env=GIT_ASKPASS=/bin/false --env=GIT_TERMINAL_PROMPT=0 \
        "$app" -C "$fixture/$mode-forgotten" fetch origin >"$evidence/$mode-fetch.log" 2>&1
    git -C "$fixture/$mode-forgotten" rev-parse FETCH_HEAD | cmp "$evidence/expected-head.txt"

    forget
    clone_repo "$mode" builtin empty "$mode-cancel" &
    cloning=$!
    wait_for_prompt >/dev/null
    xdotool key Escape
    cancelled=0
    wait "$cloning" || cancelled=$?
    cloning=
    [[ $cancelled == 128 && ! -d "$fixture/$mode-cancel/.git" ]]
    printf '%s helper=passed fallback=passed builtin=passed fetch=passed forget=passed cancel=%s\n' "$mode" "$cancelled" | tee -a "$evidence/results.txt"
done

# Without the host-command permission both Git choices use bundled Git and the built-in storage.
forget
clone_with_prompt host host host denied-first --no-talk-name=org.freedesktop.Flatpak
clone_repo bundled host host denied-stored --no-talk-name=org.freedesktop.Flatpak
grep -F 'Using the bundled Git' "$evidence/denied-first.log" >/dev/null
printf 'no-host-permission bundled=passed builtin=passed\n' | tee -a "$evidence/results.txt"

# Without a Secret portal, consecutive invocations both ask for credentials.
kill "$portal_pid"
wait "$portal_pid" 2>/dev/null || true
portal_pid=
flatpak kill "$app" 2>/dev/null || true
rm -f -- "$store_file"
# The frontend can still advertise Secret after the backend exits. Probe an absent
# portal on an unreachable bus, then exercise actual Git requests with the dead backend.
status=0
flatpak run --user --command=env "$app" DBUS_SESSION_BUS_ADDRESS=unix:path=/nonexistent /app/bin/GitExtensions.Avalonia --git-credential probe </dev/null >/dev/null 2>&1 || status=$?
[[ $status == 3 ]]
clone_with_prompt bundled builtin empty no-portal-first
clone_repo bundled builtin empty no-portal-second &
cloning=$!
wait_for_prompt >/dev/null
xdotool key Escape
status=0
wait "$cloning" || status=$?
cloning=
grep -rlF -- "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN" "$HOME/.var/app/$app" "$fixture" >"$evidence/no-portal-written.txt" || true
[[ $status == 128 && ! -e "$store_file" && ! -s "$evidence/no-portal-written.txt" ]]
printf 'no-portal requested-again=passed disk=unchanged\n' | tee -a "$evidence/results.txt"
(cd "$fixture" && sha256sum --check "$evidence/config-before.sha256") >"$evidence/config-preserved.txt"
SESSION
