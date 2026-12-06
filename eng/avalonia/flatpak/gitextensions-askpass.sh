#!/bin/bash
set -eu

if [[ -f /.flatpak-info ]]; then
    exec /app/bin/GitExtensions.Avalonia --git-askpass "$@"
fi

exec flatpak run --command=gitextensions-askpass "${GITEXTENSIONS_ASKPASS_APP_ID:?}" "$@"
