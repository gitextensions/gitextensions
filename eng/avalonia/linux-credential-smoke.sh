#!/usr/bin/env bash
set -euo pipefail

# parity-scaffolding: exercises the installed helper with a disposable Git repository and keyring.
if [[ ${1:-} != --session ]]; then
    evidence=$(realpath -m -- "$1")
    mkdir -p "$evidence"
    cd "$(dirname "$0")/.."/..
    root=$(mktemp -d "$PWD/.credential-smoke.XXXXXXXX")
    trap 'rm -rf -- "$root"' EXIT
    export HOME="$root/home" XDG_DATA_HOME="$root/data" XDG_CACHE_HOME="$root/cache" XDG_CONFIG_HOME="$root/config"
    mkdir -p "$HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME" "$XDG_CONFIG_HOME"
    dbus-run-session -- bash "$PWD/eng/avalonia/linux-credential-smoke.sh" --session "$root" "$evidence"
    exit
fi

root=$2
evidence=$3
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL="$root/gitconfig"
: > "$GIT_CONFIG_GLOBAL"
git config --global user.name "Credential Fixture"
git config --global user.email "credential-fixture@example.invalid"
sha256sum "$GIT_CONFIG_GLOBAL" > "$evidence/config-before.sha256"

if command -v gnome-keyring-daemon >/dev/null; then
    backend=secret-service
    printf 'Disposable test keyring\n' | gnome-keyring-daemon --unlock --components=secrets >"$evidence/keyring-daemon.txt"
else
    backend=file
    export SECRET_BACKEND=file SECRET_FILE_TEST_PATH="$root/test.keyring" SECRET_FILE_TEST_PASSWORD=disposable-keyring
fi

app="$PWD/artifacts/Debug/bin/GitExtensions.Avalonia/net10.0/GitExtensions.Avalonia"
"$app" --git-credential probe >"$evidence/probe.log" 2>&1
export GIT_CONFIG_COUNT=2 GIT_CONFIG_KEY_0=credential.helper GIT_CONFIG_VALUE_0=
export GIT_CONFIG_KEY_1=credential.helper GIT_CONFIG_VALUE_1="!\"$app\" --git-credential"
export GITEXTENSIONS_KEYRING_MAY_UNLOCK=1
export GITEXTENSIONS_AUTH_FIXTURE_TOKEN
GITEXTENSIONS_AUTH_FIXTURE_TOKEN=$(python3 -c 'import secrets; print(secrets.token_urlsafe(20))')
export GIT_TERMINAL_PROMPT=0
cat >"$root/askpass" <<'ASKPASS'
#!/bin/sh
case "$1" in
    Username*) printf 'fixture-user\n';;
    Password*) printf '%s\n' "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN";;
    *) exit 1;;
esac
ASKPASS
chmod 700 "$root/askpass"
export GIT_ASKPASS="$root/askpass"
export LC_ALL=C

git init -q "$root/seed"
git -C "$root/seed" -c commit.gpgSign=false commit --allow-empty -qm Fixture
mkdir "$root/repositories"
git clone -q --bare "$root/seed" "$root/repositories/private.git"
git -C "$root/seed" rev-parse HEAD >"$evidence/expected-head.txt"
(umask 077
 openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=127.0.0.1' \
     -addext 'subjectAltName=IP:127.0.0.1' -keyout "$root/git-test.key" -out "$root/git-test.pem" 2>"$evidence/tls.log")
export GIT_SSL_CAINFO="$root/git-test.pem"
python3 eng/avalonia/flatpak/https-credential-fixture.py "$root/repositories" "$root/port" "$evidence/http.jsonl" \
    "$root/git-test.pem" "$root/git-test.key" &
server=$!
trap 'kill "$server" 2>/dev/null || true; wait "$server" 2>/dev/null || true' EXIT
for _ in {1..100}; do
    [[ -s "$root/port" ]] && break
    sleep .1
done
[[ -s "$root/port" ]]
url="https://127.0.0.1:$(< "$root/port")/private.git"

timeout -k 3 45 git clone "$url" "$root/checkout" >"$evidence/clone.log" 2>&1
git -C "$root/checkout" rev-parse HEAD | cmp "$evidence/expected-head.txt"
export GIT_ASKPASS=/bin/false
timeout -k 3 45 git -C "$root/checkout" fetch origin >"$evidence/fetch.log" 2>&1
git -C "$root/checkout" rev-parse FETCH_HEAD | cmp "$evidence/expected-head.txt"
if [[ $backend == file ]]; then
    [[ -s "$SECRET_FILE_TEST_PATH" ]]
    if grep -qF -- "$GITEXTENSIONS_AUTH_FIXTURE_TOKEN" "$SECRET_FILE_TEST_PATH"; then exit 1; fi
fi

"$app" --git-credential forget >"$evidence/forget.log" 2>&1
status=0
timeout -k 3 45 git -C "$root/checkout" fetch origin >"$evidence/fetch-after-forget.log" 2>&1 || status=$?
[[ $status == 128 ]]
sha256sum --check "$evidence/config-before.sha256" >"$evidence/config-preserved.txt"
printf 'backend=%s clone=passed fetch=passed forget=passed\n' "$backend" >"$evidence/results.txt"
