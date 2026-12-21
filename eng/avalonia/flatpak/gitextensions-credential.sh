#!/bin/bash
set -u

# parity-scaffolding: the prefix and transport overrides supply package and host-service fixtures in portable tests.
prefix=${GITEXTENSIONS_FLATPAK_PREFIX:-/app}
spawn=${GITEXTENSIONS_FLATPAK_SPAWN:-/usr/bin/flatpak-spawn}
case "${1:-}" in
    get) operation=fill ;;
    store) operation=approve ;;
    erase) operation=reject ;;
    *) exit 1 ;;
esac

request=$(cat)
arguments=(--host --watch-bus "--directory=$PWD" --env=GIT_ASKPASS= --env=GIT_TERMINAL_PROMPT=0)
for name in HOME GIT_CONFIG_GLOBAL GIT_CONFIG_SYSTEM GIT_CONFIG_NOSYSTEM; do
    if [[ -v $name ]]; then arguments+=("--env=$name=${!name}"); fi
done

# The host Git parses the original configuration and speaks Git's credential protocol on
# these pipes. Its terminal and askpass fallbacks are disabled so the outer Git owns prompting.
# The marker line shows that host Git runs and that at least one helper is configured there.
marker=gitextensions-host-credential-helper
response=$(printf '%s\n' "$request" | "$spawn" "${arguments[@]}" /bin/sh -c '
command -v git >/dev/null 2>&1 || exit 0
git config --get-regexp "^credential\..*helper$" 2>/dev/null | grep -q "^[^ ]* ." || exit 0
printf "%s\n" "$1"
exec git credential "$2"
' gitextensions-credential "$marker" "$operation" 2>/dev/null)
status=$?
if [[ $response == "$marker" || $response == "$marker"$'\n'* ]]; then
    response=${response#"$marker"}
    response=${response#$'\n'}
    if [[ -n $response ]]; then printf '%s\n' "$response"; fi
    exit "$status"
fi

# Without host Git, a host helper or the host-command service, the built-in storage answers. It
# keys credentials by host, as it does when selected, so drop the path this bridge asks Git for.
printf '%s\n' "$request" | grep -v '^path=' | exec "$prefix/bin/GitExtensions.Avalonia" --git-credential-fallback "$1"
