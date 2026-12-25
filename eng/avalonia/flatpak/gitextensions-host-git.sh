#!/bin/bash
set -u

# parity-scaffolding: prefix and transport overrides supply owned package/service fixtures in tests.
prefix=${GITEXTENSIONS_FLATPAK_PREFIX:-/app}
spawn=${GITEXTENSIONS_FLATPAK_SPAWN:-/usr/bin/flatpak-spawn}
cache=${XDG_CACHE_HOME:-${TMPDIR:-/tmp}}/GitExtensions/HostGit
fallback()
{
    case "$1" in
        missing) message=${GITEXTENSIONS_HOST_GIT_MISSING_MESSAGE:-Host Git was not found. Using the bundled Git.};;
        old) message=${GITEXTENSIONS_HOST_GIT_OLD_MESSAGE:-Host Git is older than the required version. Using the bundled Git.};;
        *) message=${GITEXTENSIONS_HOST_GIT_UNAVAILABLE_MESSAGE:-Host Git is not available in this Flatpak installation. Using the bundled Git.};;
    esac
    shift
    printf '%s\n' "$message" >&2
    if [[ -n ${askpass:-} ]]; then rm -f -- "$askpass"; fi
    export GITEXTENSIONS_HOST_GIT_FALLBACK=1
    exec "$prefix/bin/git" "$@"
}

if [[ ! -x "$spawn" ]]; then fallback unavailable "$@"; fi
if ! mkdir -p "$cache" || ! chmod 700 "$cache"; then fallback unavailable "$@"; fi
state=$(mktemp "$cache/request.XXXXXXXX") || fallback unavailable "$@"
trap 'rm -f -- "$state"' EXIT
exec 8< "$state"
exec 9> "$state"
rm -f -- "$state"
trap - EXIT
arguments=(--host --watch-bus --forward-fd=9 "--directory=$PWD")
if [[ -n ${FLATPAK_ID:-} && ! -v GIT_ASKPASS ]]; then
    # Host Git needs an executable it can reach outside the sandbox. The file contains
    # only a trampoline back to the installed application and is removed after Git exits.
    askpass=$(mktemp "$cache/askpass.XXXXXXXX") || fallback unavailable "$@"
    trap 'rm -f -- "$askpass"' EXIT
    if ! install -m700 "$prefix/bin/gitextensions-askpass" "$askpass"; then
        rm -f -- "$askpass"
        fallback unavailable "$@"
    fi
    arguments+=("--env=GIT_ASKPASS=$askpass" --env=GIT_TERMINAL_PROMPT=0 "--env=GITEXTENSIONS_ASKPASS_APP_ID=$FLATPAK_ID")
fi
if [[ -n ${FLATPAK_ID:-} ]]; then
    # The built-in credential storage answers when it is selected or the host has no helper.
    arguments+=("--env=GITEXTENSIONS_CREDENTIAL_APP_ID=$FLATPAK_ID" "--env=GITEXTENSIONS_CREDENTIAL_STORE=${GITEXTENSIONS_CREDENTIAL_STORE:-host}")
fi
# Keep the user's Git config entries and remove the application credential overrides.
config_start=${GITEXTENSIONS_CREDENTIAL_CONFIG_START:-}
if [[ $config_start =~ ^[0-9]{1,9}$ ]] && [[ $config_start = 0 || $config_start != 0* ]] &&
    [[ ${GIT_CONFIG_COUNT:-} = "$((config_start + 2))" ]]; then
    unset "GIT_CONFIG_KEY_$config_start" "GIT_CONFIG_VALUE_$config_start"
    unset "GIT_CONFIG_KEY_$((config_start + 1))" "GIT_CONFIG_VALUE_$((config_start + 1))"
    export GIT_CONFIG_COUNT=$config_start
fi
while IFS= read -r name; do
    case "$name" in
        GIT_EXEC_PATH|GIT_TEMPLATE_DIR) continue;;
        GIT_TERMINAL_PROMPT)
            if [[ -n ${askpass:-} ]]; then continue; fi
            ;;
        GIT_EDITOR)
            if [[ ${!name} = "$prefix/bin/gitextensions-editor" ]]; then
                if [[ ${GITEXTENSIONS_ORIGINAL_GIT_EDITOR_SET:-0} = 1 ]]; then
                    arguments+=("--env=$name=$GITEXTENSIONS_ORIGINAL_GIT_EDITOR")
                else
                    arguments+=("--unset-env=$name")
                fi
                continue
            fi
            ;;
        GIT_SEQUENCE_EDITOR)
            if [[ ${!name} = "$prefix/bin/gitextensions-sequence-editor" ]]; then
                if [[ ${GITEXTENSIONS_ORIGINAL_GIT_SEQUENCE_EDITOR_SET:-0} = 1 ]]; then
                    arguments+=("--env=$name=$GITEXTENSIONS_ORIGINAL_GIT_SEQUENCE_EDITOR")
                else
                    arguments+=("--unset-env=$name")
                fi
                continue
            fi
            ;;
        GIT_SSH)
            if [[ ${!name} = "$prefix/bin/ssh" ]]; then arguments+=(--env=GIT_SSH=ssh); continue; fi
            ;;
        GIT_SSH_COMMAND)
            value=${!name}
            if [[ $value = "$prefix/bin/ssh "* ]]; then
                arguments+=("--env=$name=ssh ${value#"$prefix/bin/ssh "}")
                continue
            fi
            ;;
        SSH_AUTH_SOCK)
            # The host service retains its real agent socket, not Flatpak's mapped socket name.
            if [[ ${!name} = /run/flatpak/ssh-auth ]]; then continue; fi
            ;;
    esac
    case "$name" in
        GIT_*|GCM_*|DFT_*|GITEXTENSIONS_KEYRING_MAY_UNLOCK|SSH_ASKPASS|SSH_ASKPASS_REQUIRE|SSH_AUTH_SOCK|HOME|TERM|LANG|LANGUAGE|LC_*|DISPLAY|TMPDIR)
            arguments+=("--env=$name=${!name}")
            ;;
    esac
done < <(compgen -e)

minimum=${GITEXTENSIONS_HOST_GIT_MIN_VERSION:-2.43.0}
"$spawn" "${arguments[@]}" /bin/sh -c '
trap '\''kill -KILL "-$$"'\'' INT HUP TERM
exec 3<&0
/bin/sh -c '\''
minimum=$1
shift
if ! command -v git >/dev/null 2>&1; then printf "missing\n" >&9; exit 69; fi
version=$(git --version) || { printf "missing\n" >&9; exit 69; }
version=${version#git version }
major=${version%%.*}
rest=${version#*.}
minor=${rest%%.*}
patch=${rest#*.}
patch=${patch%%[!0-9]*}
required_major=${minimum%%.*}
rest=${minimum#*.}
required_minor=${rest%%.*}
required_patch=${rest#*.}
case "$major:$minor:${patch:-0}" in *[!0-9:]*|:*|*::*) printf "old\n" >&9; exit 69;; esac
if test "$major" -lt "$required_major" ||
   { test "$major" -eq "$required_major" && test "$minor" -lt "$required_minor"; } ||
   { test "$major" -eq "$required_major" && test "$minor" -eq "$required_minor" && test "${patch:-0}" -lt "$required_patch"; }
then
    printf "old\n" >&9
    exit 69
fi
printf "started\n" >&9
exec 9>&-
# The startup environment names the askpass program without a path. Distributions often
# install it outside PATH, so use a standard location when the bare name does not resolve.
# parity-scaffolding: the candidate override supplies owned askpass fixtures in tests.
if test "${SSH_ASKPASS:-}" = ssh-askpass && ! command -v ssh-askpass >/dev/null 2>&1; then
    for candidate in ${GITEXTENSIONS_HOST_ASKPASS_CANDIDATES:-/usr/libexec/ssh/ssh-askpass /usr/lib/ssh/ssh-askpass /usr/libexec/openssh/ssh-askpass /usr/lib/openssh/ssh-askpass /usr/bin/ksshaskpass /usr/libexec/seahorse/ssh-askpass /usr/lib/seahorse/ssh-askpass}; do
        if test -x "$candidate"; then export SSH_ASKPASS="$candidate"; break; fi
    done
fi
# parity-scaffolding: records the actual host Git PID for the confined cancellation proof.
export GITEXTENSIONS_HOST_GIT_PID=$$
if test -n "${GITEXTENSIONS_CREDENTIAL_APP_ID:-}" && {
    test "${GITEXTENSIONS_CREDENTIAL_STORE:-}" = builtin ||
    ! git config --get-regexp "^credential\\..*helper$" 2>/dev/null | grep -q "^[^ ]* ."
}; then
    # The installed application runs again, inside its sandbox, as the credential helper.
    helper=--git-credential-fallback
    if test "${GITEXTENSIONS_CREDENTIAL_STORE:-}" = builtin; then helper=--git-credential; fi
    set -- -c credential.helper= -c "credential.helper=!flatpak run --command=GitExtensions.Avalonia --env=GITEXTENSIONS_KEYRING_MAY_UNLOCK=${GITEXTENSIONS_KEYRING_MAY_UNLOCK:-1} $GITEXTENSIONS_CREDENTIAL_APP_ID $helper" "$@"
fi
unset GITEXTENSIONS_CREDENTIAL_STORE
exec git "$@"
'\'' gitextensions-host-git-version "$@" <&3 3<&- &
exec 3<&-
child=$!
wait "$child"
exit "$?"
' gitextensions-host-git "$minimum" "$@"
status=$?
exec 9>&-
IFS= read -r disposition <&8 || disposition=
exec 8<&-
if [[ "$disposition" = started ]]; then exit "$status"; fi
fallback "${disposition:-unavailable}" "$@"
