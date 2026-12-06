#!/bin/bash
set -u

# parity-scaffolding: the transport override supplies a host-service fixture in portable tests.
spawn=${GITEXTENSIONS_FLATPAK_SPAWN:-/usr/bin/flatpak-spawn}
case "${1:-}" in
    get) operation=fill ;;
    store) operation=approve ;;
    erase) operation=reject ;;
    *) exit 1 ;;
esac

arguments=(--host --watch-bus "--directory=$PWD" --env=GIT_ASKPASS= --env=GIT_TERMINAL_PROMPT=0)
for name in HOME GIT_CONFIG_GLOBAL GIT_CONFIG_SYSTEM GIT_CONFIG_NOSYSTEM; do
    if [[ -v $name ]]; then arguments+=("--env=$name=${!name}"); fi
done

# The host Git parses the original configuration and speaks Git's credential protocol on
# these pipes. Its terminal and askpass fallbacks are disabled so the outer Git owns prompting.
"$spawn" "${arguments[@]}" git credential "$operation" 2>/dev/null
