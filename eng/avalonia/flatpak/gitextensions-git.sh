#!/bin/bash
set -u

# parity-scaffolding: the prefix override supplies an owned package fixture in portable tests.
prefix=${GITEXTENSIONS_FLATPAK_PREFIX:-/app}
real_git="$prefix/libexec/git-core/git"
if [[ ${GITEXTENSIONS_HOST_GIT_SELECTED:-0} = 1 && ${GITEXTENSIONS_HOST_GIT_FALLBACK:-0} != 1 ]]; then
    exec "$prefix/bin/gitextensions-host-git" "$@"
fi
if [[ -n ${FLATPAK_ID:-} ]]; then
    # The host launcher above resolves its own prompt. Only bundled SSH can use this apphost.
    if [[ -z ${SSH_ASKPASS:-} || $SSH_ASKPASS == ssh-askpass ]]; then
        export SSH_ASKPASS="$prefix/bin/GitExtensions.Avalonia.AskPass" GITEXTENSIONS_ASKPASS=1
        export SSH_ASKPASS_REQUIRE=${SSH_ASKPASS_REQUIRE:-prefer}
    fi

    if [[ ${GITEXTENSIONS_CREDENTIAL_STORE:-host} = builtin ]]; then
        set -- -c credential.helper= -c "credential.helper=!\"$prefix/bin/GitExtensions.Avalonia\" --git-credential" "$@"
    else
        # Replace the configured helper list only for this process. The bridge visits that list
        # in host Git so decisions about helper order, URL scopes and storage remain with Git.
        set -- -c credential.helper= -c credential.useHttpPath=true -c "credential.helper=$prefix/bin/gitextensions-credential" "$@"
    fi
    if [[ ! -v GIT_ASKPASS ]]; then
        export GIT_ASKPASS="$prefix/bin/gitextensions-askpass" GIT_TERMINAL_PROMPT=0
    fi
fi
if [[ -z ${GITEXTENSIONS_HOST_PROXY_DIR:-} ]]; then exec "$real_git" "$@"; fi

editor="$prefix/bin/gitextensions-editor"
sequence_editor="$prefix/bin/gitextensions-sequence-editor"
if [[ ${GIT_EDITOR-} != "$editor" ]]; then
    if declare -p GIT_EDITOR >/dev/null 2>&1; then
        export GITEXTENSIONS_ORIGINAL_GIT_EDITOR="$GIT_EDITOR" GITEXTENSIONS_ORIGINAL_GIT_EDITOR_SET=1
    else
        unset GITEXTENSIONS_ORIGINAL_GIT_EDITOR
        export GITEXTENSIONS_ORIGINAL_GIT_EDITOR_SET=0
    fi
fi
if [[ ${GIT_SEQUENCE_EDITOR-} != "$sequence_editor" ]]; then
    if declare -p GIT_SEQUENCE_EDITOR >/dev/null 2>&1; then
        export GITEXTENSIONS_ORIGINAL_GIT_SEQUENCE_EDITOR="$GIT_SEQUENCE_EDITOR" GITEXTENSIONS_ORIGINAL_GIT_SEQUENCE_EDITOR_SET=1
    else
        unset GITEXTENSIONS_ORIGINAL_GIT_SEQUENCE_EDITOR
        export GITEXTENSIONS_ORIGINAL_GIT_SEQUENCE_EDITOR_SET=0
    fi
fi
export GIT_EDITOR="$editor" GIT_SEQUENCE_EDITOR="$sequence_editor"
export GIT_EXEC_PATH="$prefix/libexec/gitextensions"
export PATH="$GITEXTENSIONS_HOST_PROXY_DIR:$PATH"
exec "$real_git" "$@"
