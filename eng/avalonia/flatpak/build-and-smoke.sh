#!/usr/bin/env bash
set -euo pipefail

# parity-scaffolding: validates development confinement before release packaging replaces it.

evidence_dir=${1:-}
if [[ -z "$evidence_dir" ]]; then
    echo "usage: build-and-smoke.sh <evidence-directory>" >&2
    exit 2
fi

for tool in dotnet flatpak flatpak-builder git weston weston-screenshooter dbus-monitor python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "error: required command '$tool' is not installed" >&2
        exit 1
    fi
done

repo_root="$(git rev-parse --show-toplevel)"
flatpak_root="$repo_root/eng/avalonia/flatpak"
manifest="$flatpak_root/com.github.gitextensions.GitExtensions.Avalonia.json"
configuration=${GITEXTENSIONS_FLATPAK_CONFIGURATION:-Release}
case "$configuration" in
    Debug|Release) ;;
    *) echo "error: invalid Flatpak build configuration" >&2; exit 2 ;;
esac
publish_root="$repo_root/artifacts/$configuration/flatpak-publish"
flatpak_cache_root="$HOME/.cache/gitextensions-avalonia/p83"
build_root="$flatpak_cache_root/build"
state_root="$flatpak_cache_root/state"
smoke_manifest="$flatpak_cache_root/smoke-manifest.json"
packaging_root="$flatpak_cache_root/packaging"
package_app_id="com.github.gitextensions.GitExtensions.Avalonia"
app_id="com.github.gitextensions.GitExtensions.Avalonia.P83Smoke"
flatpak_home="$HOME/.var/app/$app_id"
smoke_parent="$HOME/.local/share/gitextensions-parity-smoke"
smoke_repo="$smoke_parent/repository"
data_root="$flatpak_home/data"
user_plugins_directory="$data_root/GitExtensions/UserPlugins.Avalonia"
unreachable_user_plugins_path="$user_plugins_directory"

case "$publish_root" in
    "$repo_root"/artifacts/"$configuration"/flatpak-publish) ;;
    *)
        echo "error: refusing unsafe publish path '$publish_root'" >&2
        exit 2
        ;;
esac
case "$smoke_parent" in
    "$HOME"/.local/share/gitextensions-parity-smoke) ;;
    *)
        echo "error: refusing unsafe smoke path '$smoke_parent'" >&2
        exit 2
        ;;
esac
case "$flatpak_cache_root" in
    "$HOME"/.cache/gitextensions-avalonia/p83) ;;
    *)
        echo "error: refusing unsafe Flatpak cache path '$flatpak_cache_root'" >&2
        exit 2
        ;;
esac
case "$flatpak_home" in
    "$HOME"/.var/app/com.github.gitextensions.GitExtensions.Avalonia.P83Smoke) ;;
    *)
        echo "error: refusing unsafe Flatpak home path '$flatpak_home'" >&2
        exit 2
        ;;
esac

settings_directory="$flatpak_home/config/GitExtensions/GitExtensions"
git_config_global="$flatpak_home/config/git/config"
rm -rf -- "$flatpak_home" "$smoke_parent"
mkdir -p \
    "$evidence_dir" \
    "$publish_root" \
    "$build_root" \
    "$state_root" \
    "$packaging_root" \
    "$smoke_repo" \
    "$settings_directory" \
    "$(dirname "$git_config_global")" \
    "$data_root/GitExtensions"
find "$publish_root" -mindepth 1 -maxdepth 1 ! -name .gitignore -exec rm -rf -- {} +
touch "$git_config_global"

cat > "$settings_directory/GitExtensions.settings" <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<dictionary>
  <item><key><string>TelemetryEnabled</string></key><value><string>false</string></value></item>
  <item><key><string>CheckForUpdates</string></key><value><string>false</string></value></item>
  <item>
    <key><string>CheckSettings</string></key>
    <value><string>false</string></value>
  </item>
  <item>
    <key><string>translation</string></key>
    <value><string>English</string></value>
  </item>
  <item>
    <key><string>uitheme_v2</string></key>
    <value><string>P83Confined</string></value>
  </item>
  <item>
    <key><string>uithemeisbuiltin_v2</string></key>
    <value><string>false</string></value>
  </item>
</dictionary>
EOF

case "$user_plugins_directory" in
    "$flatpak_home"/data/GitExtensions/UserPlugins.Avalonia) ;;
    *)
        echo "error: refusing unsafe user-plugin fixture path '$user_plugins_directory'" >&2
        exit 2
        ;;
esac
case "$unreachable_user_plugins_path" in
    "$flatpak_home"/data/GitExtensions/UserPlugins.Avalonia) ;;
    *)
        echo "error: refusing unsafe inaccessible-plugin fixture path '$unreachable_user_plugins_path'" >&2
        exit 2
        ;;
esac
rm -rf -- "$unreachable_user_plugins_path"
printf 'inaccessible user-plugin fixture\n' > "$unreachable_user_plugins_path"

prebuilt_publish=${GITEXTENSIONS_FLATPAK_PREBUILT:-}
if [[ -n "$prebuilt_publish" ]]; then
    if [[ ! -x "$prebuilt_publish/GitExtensions.Avalonia" ]]; then
        echo "error: prebuilt Flatpak input does not contain an executable Linux publish" >&2
        exit 1
    fi
    cp -a "$prebuilt_publish/." "$publish_root/"
else
    dotnet publish "$repo_root/src/app/GitExtensions.Avalonia/GitExtensions.Avalonia.csproj" \
        -c "$configuration" \
        -p:BuildAvalonia=true \
        -r linux-x64 \
        --self-contained true \
        -m:1 \
        --output "$publish_root"
fi

stage_project="$repo_root/eng/avalonia/Stage-MaintainerPublish.proj"
if [[ -z "$prebuilt_publish" || ! -d "$publish_root/Plugins" ]]; then
    dotnet msbuild "$stage_project" -nologo "-p:PublishDirectory=$publish_root" "-p:Configuration=$configuration"
fi

mkdir -p "$settings_directory/Themes"
cp "$publish_root/Themes/dark.css" "$settings_directory/Themes/P83Confined.css"

desktop_source="$flatpak_root/$package_app_id.desktop"
metainfo_source="$flatpak_root/$package_app_id.metainfo.xml"
desktop="$packaging_root/$app_id.desktop"
metainfo="$packaging_root/$app_id.metainfo.xml"
logo="$repo_root/setup/assets/Logo/git-extensions-logo-512px.png"
sed -e 's/\r$//' -e "s/$package_app_id/$app_id/g" "$desktop_source" > "$desktop"
sed -e 's/\r$//' -e "s/$package_app_id/$app_id/g" "$metainfo_source" > "$metainfo"

cp "$flatpak_root"/gitextensions-*.sh "$flatpak_cache_root/"

sed \
    -e "s/$package_app_id/$app_id/g" \
    -e "s#\"path\": \"publish\"#\"path\": \"$publish_root\"#" \
    -e "s#\"path\": \"$app_id.desktop\"#\"path\": \"$desktop\"#" \
    -e "s#\"path\": \"$app_id.metainfo.xml\"#\"path\": \"$metainfo\"#" \
    -e "s#\"path\": \"../../../setup/assets/Logo/git-extensions-logo-512px.png\"#\"path\": \"$logo\"#" \
    "$manifest" > "$smoke_manifest"

git -C "$smoke_repo" init --quiet --initial-branch=main
git -C "$smoke_repo" config user.name "P0.6 Flatpak Smoke"
git -C "$smoke_repo" config user.email "p06-flatpak@example.invalid"
printf 'flatpak smoke\n' > "$smoke_repo/smoke.txt"
git -C "$smoke_repo" add smoke.txt
if ! git -C "$smoke_repo" rev-parse --verify HEAD >/dev/null 2>&1; then
    git -C "$smoke_repo" -c commit.gpgSign=false commit --quiet -m initial
fi

flatpak remote-add --user --if-not-exists flathub \
    https://dl.flathub.org/repo/flathub.flatpakrepo
cached_builder_arguments=()
if [[ -n "${GITEXTENSIONS_FLATPAK_SOURCE_CACHE:-}" ]]; then
    cp -a --reflink=auto -- "$GITEXTENSIONS_FLATPAK_SOURCE_CACHE/git" "$state_root/"
    if [[ -d "$GITEXTENSIONS_FLATPAK_SOURCE_CACHE/downloads" ]]; then
        cp -a --reflink=auto -- "$GITEXTENSIONS_FLATPAK_SOURCE_CACHE/downloads" "$state_root/"
    fi
    if [[ -d "$GITEXTENSIONS_FLATPAK_SOURCE_CACHE/cache" ]]; then
        cp -a --reflink=auto -- "$GITEXTENSIONS_FLATPAK_SOURCE_CACHE/cache" "$state_root/"
    fi
    cached_builder_arguments=(--disable-download)
fi
flatpak-builder \
    "${cached_builder_arguments[@]}" \
    --user \
    --disable-rofiles-fuse \
    --state-dir="$state_root" \
    --install-deps-from=flathub \
    --force-clean \
    --install \
    "$build_root" \
    "$smoke_manifest"

stdout_log="$evidence_dir/stdout.log"
stderr_log="$evidence_dir/stderr.log"
capture_log="$evidence_dir/capture.log"
screenshot="$evidence_dir/window.png"
manifest_output="$evidence_dir/smoke.json"
weston_log="$evidence_dir/weston.log"
backend_log="$evidence_dir/backend-evidence.txt"
permissions_log="$evidence_dir/flatpak-permissions.txt"
plugin_discovery_log="$evidence_dir/plugin-discovery.txt"
unreachable_stdout_log="$evidence_dir/plugin-unreachable-stdout.log"
unreachable_stderr_log="$evidence_dir/plugin-unreachable-stderr.log"
launcher_log="$evidence_dir/launcher-entry.log"
recent_log="$evidence_dir/recently-used.txt"
actions_log="$evidence_dir/launcher-actions.txt"
# Flatpak derives HOST_XDG_DATA_HOME from the host XDG_DATA_HOME. Scope that directory to the
# application launches and keep resolving the runtime and package from the same user installation.
host_data="$smoke_parent/host-data"
flatpak_user_dir="${FLATPAK_USER_DIR:-${XDG_DATA_HOME:-$HOME/.local/share}/flatpak}"
mkdir -p "$host_data"
run_confined_app()
{
    XDG_DATA_HOME="$host_data" FLATPAK_USER_DIR="$flatpak_user_dir" flatpak run --user "$@"
}

rm -f -- \
    "$launcher_log" \
    "$recent_log" \
    "$actions_log" \
    "$stdout_log" \
    "$stderr_log" \
    "$capture_log" \
    "$screenshot" \
    "$manifest_output" \
    "$weston_log" \
    "$backend_log" \
    "$permissions_log" \
    "$plugin_discovery_log" \
    "$unreachable_stdout_log" \
    "$unreachable_stderr_log"

flatpak info --user --show-permissions "$app_id" >"$permissions_log"
grep -Fx 'org.freedesktop.Flatpak=talk' "$permissions_log" >/dev/null
flatpak run --user --command=/bin/sh "$app_id" -c 'test -x /usr/bin/flatpak-spawn'
filesystem_permissions="$(sed -n 's/^filesystems=//p' "$permissions_log")"
case ";$filesystem_permissions" in
    *";host;"*) ;;
    *)
        echo "error: installed Flatpak does not grant --filesystem=host" >&2
        cat "$permissions_log" >&2
        exit 1
        ;;
esac
# X11 is offered only when the session has no Wayland socket. Flatpak lists x11 beside fallback-x11.
socket_permissions="$(sed -n 's/^sockets=//p' "$permissions_log")"
case ";$socket_permissions" in
    *";fallback-x11;"*) ;;
    *)
        echo "error: installed Flatpak does not grant --socket=fallback-x11" >&2
        cat "$permissions_log" >&2
        exit 1
        ;;
esac

outer_display=${DISPLAY:-}
if [[ -z "$outer_display" ]]; then
    echo "error: DISPLAY is not set for the nested Flatpak Wayland session" >&2
    exit 1
fi

weston_runtime="$smoke_parent/weston-runtime"
if [[ "${GITEXTENSIONS_SMOKE_PRIVATE_DISPLAY:-}" == 1 ]]; then
    # Keep the socket under the short, sandbox-visible private session directory.
    weston_runtime="$XDG_RUNTIME_DIR/weston"
fi
weston_socket="wayland-flatpak-p06"
mkdir -p "$weston_runtime"
chmod 700 "$weston_runtime"
rm -f -- "$weston_runtime/$weston_socket" "$weston_runtime/$weston_socket.lock"
env -u WAYLAND_DISPLAY \
    DISPLAY="$outer_display" \
    XDG_RUNTIME_DIR="$weston_runtime" \
    weston \
        --backend=x11-backend.so \
        --socket="$weston_socket" \
        --width=1280 \
        --height=900 \
        --renderer=pixman \
        --idle-time=0 \
        --debug \
        --log="$weston_log" >>"$weston_log" 2>&1 &
weston_pid=$!
for _ in {1..30}; do
    [[ -S "$weston_runtime/$weston_socket" ]] && break
    if ! kill -0 "$weston_pid" 2>/dev/null; then
        wait "$weston_pid" || true
        echo "error: nested Flatpak Weston exited before its Wayland socket appeared" >&2
        sed -n '1,160p' "$weston_log" >&2
        exit 1
    fi
    sleep 1
done
if [[ ! -S "$weston_runtime/$weston_socket" ]]; then
    echo "error: nested Flatpak Weston did not create its Wayland socket" >&2
    exit 1
fi

flatpak_pid=
monitor_pid=
cleanup()
{
    if [[ -n "$monitor_pid" ]]; then
        kill -TERM "$monitor_pid" 2>/dev/null || true
        wait "$monitor_pid" 2>/dev/null || true
    fi
    flatpak kill "$app_id" 2>/dev/null || true
    if [[ -n "$flatpak_pid" ]]; then
        wait "$flatpak_pid" 2>/dev/null || true
    fi
    kill -TERM "$weston_pid" 2>/dev/null || true
    wait "$weston_pid" 2>/dev/null || true
}
trap cleanup EXIT

wait_for_flatpak_start()
{
    local process_id=$1
    for _ in {1..30}; do
        if ! kill -0 "$process_id" 2>/dev/null; then
            wait "$process_id" || true
            return 1
        fi
        if flatpak ps --columns=application | grep -Fx "$app_id" >/dev/null 2>&1; then
            return 0
        fi
        sleep 1
    done

    return 1
}

reject_failure_signatures()
{
    local description=$1
    shift
    if grep -Eiq 'Unhandled exception|fatal error|JIT debugger|Avalonia.*error|(^|[[:space:]])[[:alnum:]_.]+Exception:' "$@"; then
        echo "error: $description logs contain a failure signature" >&2
        for log in "$@"; do
            sed -n '1,160p' "$log" >&2
        done
        exit 1
    fi
}

# First prove that an inaccessible UserPlugins.Avalonia entry does not abort confined startup.
run_confined_app \
    --nosocket=x11 \
    --nosocket=fallback-x11 \
    --env=XDG_RUNTIME_DIR="$weston_runtime" \
    --env=WAYLAND_DISPLAY="$weston_socket" \
    --env=LIBGL_ALWAYS_SOFTWARE=1 \
    --env=MESA_LOADER_DRIVER_OVERRIDE=llvmpipe \
    --env=GALLIUM_DRIVER=llvmpipe \
    --env=GIT_CONFIG_GLOBAL="$git_config_global" \
    "$app_id" \
    browse \
    "$smoke_repo" >"$unreachable_stdout_log" 2>"$unreachable_stderr_log" &
flatpak_pid=$!
if ! wait_for_flatpak_start "$flatpak_pid"; then
    echo "error: confined application did not start with an inaccessible user-plugin directory" >&2
    sed -n '1,160p' "$unreachable_stderr_log" >&2
    exit 1
fi
unreachable_diagnostic="User plugin discovery is disabled because '$unreachable_user_plugins_path' is inaccessible:"
for _ in {1..60}; do
    grep -Fq "$unreachable_diagnostic" "$unreachable_stderr_log" && break
    kill -0 "$flatpak_pid" 2>/dev/null || break
    sleep 0.5
done
if ! kill -0 "$flatpak_pid" 2>/dev/null; then
    echo "error: confined application exited during the inaccessible user-plugin probe" >&2
    sed -n '1,160p' "$unreachable_stderr_log" >&2
    exit 1
fi
if ! grep -Fq "$unreachable_diagnostic" "$unreachable_stderr_log"; then
    echo "error: confined application did not report the inaccessible user-plugin directory" >&2
    sed -n '1,160p' "$unreachable_stderr_log" >&2
    exit 1
fi
reject_failure_signatures "confined inaccessible-user-plugin probe" \
    "$unreachable_stdout_log" \
    "$unreachable_stderr_log"
flatpak kill "$app_id" 2>/dev/null || true
wait "$flatpak_pid" 2>/dev/null || true
flatpak_pid=
for _ in {1..20}; do
    if ! flatpak ps --columns=application | grep -Fx "$app_id" >/dev/null 2>&1; then
        break
    fi
    sleep 0.25
done

rm -f -- "$unreachable_user_plugins_path"

# The launcher signal is a session-bus broadcast; observe it from outside the sandbox.
dbus-monitor --session "type='signal',interface='com.canonical.Unity.LauncherEntry'" >"$launcher_log" 2>&1 &
monitor_pid=$!

run_confined_app \
    --nosocket=x11 \
    --nosocket=fallback-x11 \
    --env=XDG_RUNTIME_DIR="$weston_runtime" \
    --env=WAYLAND_DISPLAY="$weston_socket" \
    --env=LIBGL_ALWAYS_SOFTWARE=1 \
    --env=MESA_LOADER_DRIVER_OVERRIDE=llvmpipe \
    --env=GALLIUM_DRIVER=llvmpipe \
    --env=GIT_CONFIG_GLOBAL="$git_config_global" \
    --env=GITEXTENSIONS_FLATPAK_PLUGIN_SMOKE=1 \
    "$app_id" \
    browse \
    "$smoke_repo" >"$stdout_log" 2>"$stderr_log" &
flatpak_pid=$!
if ! wait_for_flatpak_start "$flatpak_pid"; then
    echo "error: confined application exited before capture" >&2
    sed -n '1,160p' "$stderr_log" >&2
    exit 1
fi
for _ in {1..60}; do
    [[ -d "$user_plugins_directory" ]] && break
    kill -0 "$flatpak_pid" 2>/dev/null || break
    sleep 0.5
done
if [[ ! -d "$user_plugins_directory" ]] || [[ ! -r "$user_plugins_directory" ]]; then
    echo "error: confined application did not create a readable XDG user-plugin directory" >&2
    exit 1
fi

# Wait for the asynchronous registration and inspect the actual Browse menu, even without a remote.
for _ in {1..60}; do
    grep -Fxq 'repository-host-menu=GitHub' "$stdout_log" && break
    kill -0 "$flatpak_pid" 2>/dev/null || break
    sleep 0.5
done
python3 - "$stage_project" "$stdout_log" <<'PY'
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

expected = {"GitExtensions.Plugins." + node.attrib["Include"] for node in ET.parse(sys.argv[1]).iter("Plugin")}
lines = Path(sys.argv[2]).read_text().splitlines()
loaded = {line.removeprefix("bundled-plugin=") for line in lines if line.startswith("bundled-plugin=")}
if not expected or expected != loaded:
    raise SystemExit(f"Unexpected plugin assemblies, missing {expected - loaded}, extra {loaded - expected}")
if "repository-host-menu=GitHub" not in lines:
    raise SystemExit("The confined Browse window did not expose its GitHub menu")
print(f"Confined Browse loaded {len(loaded)} bundled plugins and exposed the GitHub menu")
PY

cat > "$plugin_discovery_log" <<EOF
directory=<XDG_DATA_HOME>/GitExtensions/UserPlugins.Avalonia
normal=created-and-readable
unreachable=bundled-plugins-only
unreachableDiagnostic=plugin-unreachable-stderr.log
winFormsUserPluginsFallback=false
EOF
grep -E '^(bundled-plugin|repository-host-menu)=' "$stdout_log" >> "$plugin_discovery_log"

printf '%s\n' \
    'selector=WAYLAND_DISPLAY present' \
    'flatpakSockets=wayland' \
    'runtimeOverrides=--nosocket=x11,--nosocket=fallback-x11' \
    'captureProvider=weston-screenshooter' >"$backend_log"

# Browse records the repository once it has opened it; capture only after that, not after a fixed delay.
for _ in {1..120}; do
    grep -Fq "$(basename "$smoke_repo")" "$host_data/recently-used.xbel" 2>/dev/null && break
    kill -0 "$flatpak_pid" 2>/dev/null || break
    sleep 0.5
done
sleep 5
rm -f -- "$evidence_dir"/wayland-screenshot-*.png
(
    cd "$evidence_dir"
    XDG_RUNTIME_DIR="$weston_runtime" \
        WAYLAND_DISPLAY="$weston_socket" \
        weston-screenshooter
) >"$capture_log" 2>&1
generated_screenshots=("$evidence_dir"/wayland-screenshot-*.png)
if [[ ${#generated_screenshots[@]} -ne 1 ]] || [[ ! -f "${generated_screenshots[0]}" ]]; then
    echo "error: Weston did not produce exactly one confined screenshot" >&2
    exit 1
fi
mv -- "${generated_screenshots[0]}" "$screenshot"

if [[ ! -s "$screenshot" ]]; then
    echo "error: confined screenshot provider produced no image" >&2
    exit 1
fi
reject_failure_signatures "confined runtime" "$stdout_log" "$stderr_log"

# The confined Browse reaches the host launchers: its status sends a launcher entry update, and the
# opened repository is recorded in the shared recently-used file, read here with GLib's own parser.
launcher_uri="application://$app_id.desktop"
for _ in {1..40}; do
    grep -Fq "\"$launcher_uri\"" "$launcher_log" && break
    sleep 0.5
done
if ! grep -Fq 'member=Update' "$launcher_log" || ! grep -Fq "\"$launcher_uri\"" "$launcher_log"; then
    echo "error: the confined application sent no launcher entry update for $launcher_uri" >&2
    sed -n '1,80p' "$launcher_log" >&2
    exit 1
fi
python3 - "$host_data/recently-used.xbel" "$smoke_repo" "$app_id" >"$recent_log" <<'PY'
import sys

import gi

gi.require_version("GLib", "2.0")
from gi.repository import GLib

path, repository, application = sys.argv[1:4]
bookmarks = GLib.BookmarkFile()
bookmarks.load_from_file(path)
uri = GLib.filename_to_uri(repository, None)
assert bookmarks.has_item(uri), bookmarks.get_uris()
assert bookmarks.has_application(uri, application), bookmarks.get_applications(uri)
assert bookmarks.get_mime_type(uri) == "inode/directory", bookmarks.get_mime_type(uri)
print(f"uri={uri}")
print(f"title={bookmarks.get_title(uri)}")
print(f"applications={','.join(bookmarks.get_applications(uri))}")
PY

# The exported desktop entry offers the thumbnail-toolbar actions, and Close all windows, started from
# a second sandbox the way a launcher starts it, reaches the running Browse over the session bus.
exported_desktop="$(flatpak info --user --show-location "$app_id")/export/share/applications/$app_id.desktop"
grep -Fx 'Actions=commit;push;pull;close-all;' "$exported_desktop" >/dev/null
grep -F -- '--launcher-action close-all' "$exported_desktop" >/dev/null
run_confined_app \
    "$app_id" \
    --launcher-action close-all >>"$actions_log" 2>&1
closed_by_action=false
for _ in {1..40}; do
    if ! kill -0 "$flatpak_pid" 2>/dev/null; then
        closed_by_action=true
        break
    fi
    sleep 0.5
done
if [[ "$closed_by_action" != true ]]; then
    echo "error: the Close all windows desktop action did not close the confined Browse" >&2
    sed -n '1,80p' "$actions_log" >&2
    exit 1
fi
wait "$flatpak_pid" 2>/dev/null || true
flatpak_pid=
{
    printf 'desktopEntry=%s\n' "$(grep -Fx 'Actions=commit;push;pull;close-all;' "$exported_desktop")"
    printf 'closeAllExec=%s\n' "$(grep -F -- '--launcher-action close-all' "$exported_desktop")"
    printf 'closeAll=running Browse exited\n'
} >>"$actions_log"

# Weston lacks the exported parent handle needed by Avalonia's Wayland portal picker.
# Exercise the same installed app over X11 for the portal and independent clipboard checks.
GITEXTENSIONS_PORTAL_CONFORMANCE_FLATPAK_APP_ID="$app_id" \
    env -u WAYLAND_DISPLAY bash "$repo_root/eng/avalonia/portal-conformance.sh" "$evidence_dir/portal"

# An X11-only desktop has no Wayland socket, so fallback-x11 grants the X11 display. Only a private
# display can prove this; the developer session also exposes a Wayland socket.
x11_fallback=not-run
x11_log="$evidence_dir/x11-fallback.txt"
x11_stdout_log="$evidence_dir/x11-stdout.log"
x11_stderr_log="$evidence_dir/x11-stderr.log"
rm -f -- "$x11_log" "$x11_stdout_log" "$x11_stderr_log"
if [[ "${GITEXTENSIONS_SMOKE_PRIVATE_DISPLAY:-}" == 1 ]]; then
    if [[ -e "$XDG_RUNTIME_DIR/${WAYLAND_DISPLAY:-wayland-0}" ]] || ! command -v xdotool >/dev/null 2>&1; then
        echo "error: the X11-only probe needs xdotool and a session without a Wayland socket" >&2
        exit 1
    fi
    run_confined_app \
        --env=LIBGL_ALWAYS_SOFTWARE=1 \
        --env=GIT_CONFIG_GLOBAL="$git_config_global" \
        "$app_id" \
        browse \
        "$smoke_repo" >"$x11_stdout_log" 2>"$x11_stderr_log" &
    flatpak_pid=$!
    if ! wait_for_flatpak_start "$flatpak_pid"; then
        echo "error: the confined application did not start on an X11-only display" >&2
        sed -n '1,160p' "$x11_stderr_log" >&2
        exit 1
    fi
    x11_window=
    for _ in {1..60}; do
        x11_window=$(xdotool search --onlyvisible --name 'Git Extensions' 2>/dev/null | head -n1 || true)
        [[ -n "$x11_window" ]] && break
        kill -0 "$flatpak_pid" 2>/dev/null || break
        sleep 0.5
    done
    if [[ -z "$x11_window" ]]; then
        echo "error: the confined application showed no X11 window on an X11-only display" >&2
        sed -n '1,160p' "$x11_stderr_log" >&2
        exit 1
    fi
    reject_failure_signatures "confined X11-only runtime" "$x11_stdout_log" "$x11_stderr_log"
    printf 'display=%s\nwaylandSocket=absent\nwindow=%s\ntitle=%s\n' \
        "$DISPLAY" "$x11_window" "$(xdotool getwindowname "$x11_window")" >"$x11_log"
    flatpak kill "$app_id" 2>/dev/null || true
    wait "$flatpak_pid" 2>/dev/null || true
    flatpak_pid=
    x11_fallback=passed
fi

screenshot_sha256="$(sha256sum "$screenshot" | cut -d' ' -f1)"
session_host=nestedWestonOnWslgX11
if [[ -n "${GITEXTENSIONS_SMOKE_PRIVATE_DISPLAY:-}" ]]; then
    session_host=nestedWestonOnPrivateX11
fi
cat > "$manifest_output" <<EOF
{
  "schemaVersion": 1,
  "appId": "$app_id",
  "packageAppId": "$package_app_id",
  "runtime": "org.freedesktop.Platform//25.08",
  "confined": true,
  "backend": "wayland",
  "backendAssembly": "Avalonia.Wayland.dll",
  "backendEvidence": "Wayland-only sandbox plus compositor-native screenshot",
  "x11Fallback": "$x11_fallback",
  "sessionHost": "$session_host",
  "command": "browse <dedicated-smoke-repository>",
  "filesystemGrant": "--filesystem=host",
  "theme": "P83Confined",
  "themeSource": "<XDG_CONFIG_HOME>/GitExtensions/GitExtensions/Themes/P83Confined.css",
  "gitConfigGlobal": "<XDG_CONFIG_HOME>/git/config",
  "userPluginsDirectory": "<XDG_DATA_HOME>/GitExtensions/UserPlugins.Avalonia",
  "userPluginsNormal": "created-and-readable",
  "userPluginsUnreachable": "bundled-plugins-only",
  "pluginDiscoveryEvidence": "plugin-discovery.txt",
  "launcherEntryEvidence": "launcher-entry.log",
  "recentlyUsedEvidence": "recently-used.txt",
  "launcherActionsEvidence": "launcher-actions.txt",
  "permissionsEvidence": "flatpak-permissions.txt",
  "screenshot": "window.png",
  "screenshotSha256": "$screenshot_sha256",
  "stdout": "stdout.log",
  "stderr": "stderr.log"
}
EOF

printf 'Flatpak smoke passed; screenshot=%s\n' "$screenshot_sha256"
