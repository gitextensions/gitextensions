#!/bin/bash
set -eu

if [ "${GITEXTENSIONS_KEYRING_MAY_UNLOCK:-1}" = 0 ]; then
    exit 1
fi

if [[ -f /.flatpak-info ]]; then
    exec /app/bin/GitExtensions.Avalonia --git-askpass "$@"
fi

exec flatpak run --command=gitextensions-askpass "${GITEXTENSIONS_ASKPASS_APP_ID:?}" "$@"
