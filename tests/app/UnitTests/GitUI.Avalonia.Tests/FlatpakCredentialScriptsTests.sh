#!/bin/bash
set -euo pipefail
root=$1
sources=$2
native_git=$3
scenario=$4
if command -v cygpath >/dev/null 2>&1; then
    root=$(cygpath -u "$root")
    sources=$(cygpath -u "$sources")
    native_git=$(cygpath -u "$native_git")
fi
export HOME="$root/home" XDG_CACHE_HOME="$root/cache" GIT_CONFIG_GLOBAL="$root/global" GIT_CONFIG_SYSTEM="$root/system" GIT_CONFIG_NOSYSTEM=1
mkdir -p "$HOME" "$root/package/libexec/git-core" "$root/host-bin" "$root/repository"
: > "$GIT_CONFIG_GLOBAL"
: > "$GIT_CONFIG_SYSTEM"
export GITEXTENSIONS_CREDENTIAL_TEST_ROOT="$root"

# The packaged Git records each call.
cat > "$root/package/libexec/git-core/git" <<SH
#!/bin/bash
printf '%s\0' "\$@" >> "$root/bundled.log"
exec "$native_git" "\$@"
SH
chmod +x "$root/package/libexec/git-core/git"
bash "$sources/gitextensions-install-tools.sh" "$root/package" >/dev/null
rm -f "$root/bundled.log"

# The application's built-in storage: records each request and answers from a fixed entry.
cat > "$root/package/bin/GitExtensions.Avalonia" <<SH
#!/bin/bash
[[ \${1:-} = --git-credential ]] || exit 2
request=\$(cat)
printf '%s\n%s\n--\n' "\$2" "\$request" >> "$root/store.log"
if [[ \$2 = get ]]; then printf 'username=builtin-user\npassword=builtin-pass\n'; fi
SH
chmod +x "$root/package/bin/GitExtensions.Avalonia"

export GITEXTENSIONS_FLATPAK_PREFIX="$root/package" GITEXTENSIONS_FLATPAK_SPAWN="$root/spawn" FLATPAK_ID=org.example.Test
export GIT_TERMINAL_PROMPT=0 GIT_ASKPASS=
cat > "$root/spawn" <<'SH'
#!/bin/bash
printf '%s\0' "$@" >> "$GITEXTENSIONS_CREDENTIAL_TEST_ROOT/spawn.log"
if [[ ${GITEXTENSIONS_CREDENTIAL_TEST_DENIED:-} = 1 ]]; then exit 77; fi
# Like flatpak-spawn, pass on only the named variables of the calling Git's configuration.
unset GIT_CONFIG_PARAMETERS GIT_CONFIG_COUNT
while [[ $# -gt 0 ]]; do
    case "$1" in
        --directory=*) cd -- "${1#*=}"; shift;;
        --env=*) export "${1#*=}"; shift;;
        --unset-env=*) unset "${1#*=}"; shift;;
        --host|--watch-bus|--forward-fd=9) shift;;
        *) break;;
    esac
done
# Under Git for Windows the variable returns from native Git in Windows form, which PATH cannot hold.
root=$GITEXTENSIONS_CREDENTIAL_TEST_ROOT
if command -v cygpath >/dev/null 2>&1; then root=$(cygpath -u "$root"); fi
export PATH="$root/host-bin:/usr/bin:/bin"
# A host without Git: the bridge needs only /bin/sh and shell builtins there.
if [[ ${GITEXTENSIONS_CREDENTIAL_TEST_NO_HOST_GIT:-} = 1 ]]; then PATH="$root/no-host-git"; fi
exec "$@"
SH
chmod +x "$root/spawn"
printf '#!/bin/bash\nprintf "%%s\\0" "$@" >> %q\nexec %q "$@"\n' "$root/host.log" "$native_git" > "$root/host-bin/git"
chmod +x "$root/host-bin/git"

# The host's flatpak command runs a command of the installed application inside its sandbox.
cat > "$root/host-bin/flatpak" <<SH
#!/bin/bash
printf '%s\0' "\$@" >> "$root/flatpak.log"
[[ \$1 = run ]] || exit 2
shift
command=
while [[ \$1 = --* ]]; do
    case "\$1" in --command=*) command=\${1#*=};; esac
    shift
done
[[ \$1 = org.example.Test ]] || exit 2
shift
exec "$root/package/bin/\$command" "\$@"
SH
chmod +x "$root/host-bin/flatpak"

host_helper()
{
    git config --file "$GIT_CONFIG_GLOBAL" credential.helper "!f() { cat >/dev/null; if [ \"\$1\" = get ]; then $1; fi; }; f"
}

fill()
{
    printf 'protocol=https\nhost=example.com\npath=owner/repository.git\n\n' | "$root/package/bin/git" credential fill > "$root/output" 2> "$root/error"
}

cd "$root/repository"
case "$scenario" in
bundled-builtin)
    export GITEXTENSIONS_CREDENTIAL_STORE=builtin
    host_helper 'echo username=host-user; echo password=host-pass'
    fill
    grep -Fx 'password=builtin-pass' "$root/output"
    test ! -e "$root/spawn.log"
    ;;
bridge-host)
    host_helper 'echo username=host-user; echo password=host-pass'
    fill
    grep -Fx 'password=host-pass' "$root/output"
    test ! -e "$root/store.log"
    ;;
bridge-entry-missing)
    host_helper 'true'
    status=0
    fill || status=$?
    test "$status" != 0
    test -s "$root/host.log"
    test ! -e "$root/store.log"
    ;;
bridge-no-helper|bridge-denied|bridge-no-host-git)
    case "$scenario" in
    bridge-denied) export GITEXTENSIONS_CREDENTIAL_TEST_DENIED=1;;
    bridge-no-host-git) export GITEXTENSIONS_CREDENTIAL_TEST_NO_HOST_GIT=1; mkdir "$root/no-host-git"; host_helper 'echo password=host-pass';;
    esac
    fill
    grep -Fx 'password=builtin-pass' "$root/output"
    grep -Fx 'get' "$root/store.log"
    grep -Fx 'host=example.com' "$root/store.log"
    ;;
host-git-builtin|host-git-no-helper|host-git-helper)
    case "$scenario" in
    host-git-builtin) export GITEXTENSIONS_CREDENTIAL_STORE=builtin; host_helper 'echo password=host-pass';;
    host-git-helper) host_helper 'echo username=host-user; echo password=host-pass';;
    esac
    export GITEXTENSIONS_HOST_GIT_SELECTED=1
    fill
    tr '\0' '\n' < "$root/host.log" > "$root/host.txt"
    helper='credential.helper=!flatpak run --command=GitExtensions.Avalonia org.example.Test --git-credential'
    if [[ $scenario = host-git-helper ]]; then
        grep -Fx 'password=host-pass' "$root/output"
        test ! -e "$root/store.log"
        ! grep -Fx "$helper" "$root/host.txt"
        test ! -e "$root/flatpak.log"
    else
        grep -Fx 'password=builtin-pass' "$root/output"
        grep -Fx 'get' "$root/store.log"
        grep -Fx "$helper" "$root/host.txt"
        grep -Fx 'credential.helper=' "$root/host.txt"
    fi
    test ! -e "$root/bundled.log"
    ;;
*) exit 2;;
esac
if [[ -e $root/store.log ]]; then
    # The built-in storage keys credentials by host, so no request carries the repository path.
    ! grep '^path=' "$root/store.log"
fi
test -z "$(ls -A "$root/cache/GitExtensions/HostGit" 2>/dev/null)"
