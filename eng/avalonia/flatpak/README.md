# Flatpak release candidate

`com.github.gitextensions.GitExtensions.Avalonia.json` is the release-shaped candidate used
for confined development verification. It packages the self-contained application, Git
2.51.0, OpenSSH 10.0p2, the desktop entry, AppStream metainfo, icon, application themes, and
the Freedesktop 25.08 runtime. The application uses Wayland and receives network, GPU,
SSH-agent, `--filesystem=host` access, and host-command permission
(`--talk-name=org.freedesktop.Flatpak`). It receives the X11 display only on a desktop without
a Wayland socket (`--socket=fallback-x11`). The smoke checks that X11-only start on its private
display. P10 performs the final runtime
and dependency re-pin, clean-checkout reproducibility check, and distribution decision.

From a native Linux checkout, build and smoke an isolated application ID with:

```console
bash eng/avalonia/flatpak/build-and-smoke.sh /tmp/gitextensions-flatpak-smoke
```

For faster repeated runs, publish once to a directory distinct from the script's staging
directory and pass it as prebuilt input:

```console
dotnet publish src/app/GitExtensions.Avalonia/GitExtensions.Avalonia.csproj \
  -c Release -p:BuildAvalonia=true -r linux-x64 --self-contained true -m:1 \
  --output /tmp/gitextensions-flatpak-publish
GITEXTENSIONS_FLATPAK_PREBUILT=/tmp/gitextensions-flatpak-publish \
  bash eng/avalonia/flatpak/build-and-smoke.sh /tmp/gitextensions-flatpak-smoke
```

The smoke stages the same bundled plugins as the maintainer release. Set
`GITEXTENSIONS_FLATPAK_CONFIGURATION=Debug` to reuse a Debug build. For prebuilt input,
either include the staged Plugins directory or retain the matching configuration's plugin output.
The confined Browse must load each assembly and display its GitHub menu with a local repository.

The smoke uses `com.github.gitextensions.GitExtensions.Avalonia.P83Smoke`, a throwaway
repository under `~/.local/share`, isolated Flatpak settings, an inaccessible-plugin probe,
a custom theme, and a nested Wayland compositor. It validates the installed permissions and
captures the compositor-rendered window. It also observes the session bus for the
`com.canonical.Unity.LauncherEntry` update the confined Browse sends, and reads the repository
it records in the shared `recently-used.xbel` with GLib's bookmark parser; the application's
host data directory points at a scratch copy so the user's own file is never written. Finally it
checks that the exported desktop entry offers the Commit, Push, Pull and Close all windows actions
and starts Close all windows from a second sandbox, which must close the running Browse over the
session bus. None of this needs a permission beyond the ones above. Generated publish and builder output remain ignored.

After the smoke has installed that isolated ID, run every confined host-facing action:

```console
bash eng/avalonia/flatpak/confined-action-sweep.sh /tmp/gitextensions-flatpak-actions
```

The action sweep drives the application's XDG file and open portals (including cancel), an
SSH push through the forwarded `ssh-agent`, a custom mergetool, sandbox-local Git credential
storage/fill protocol, both theme roots, plugin-directory behavior, and product process-group
cancellation. External
terminals use `flatpak-spawn --host --watch-bus` and the host's PATH. Revoking host-command
permission produces an explicit unavailable error. Configured Gource uses the same host
launcher; its avatar directory comes from the host-visible temporary storage selected at startup.

The package keeps stock Git under `/app/libexec/git-core`. Its `/app/bin/git` launcher selects
a private helper overlay for external editor and diff/merge launches; saved Git configuration
is unchanged and remains usable by host Git. At startup, known host tools are queried through
the host service and temporary storage is accepted only after a host read of the same probe
file succeeds. App-local launch proxies are never stored in the user's Git configuration.

Settings → Paths → Credentials chooses where HTTPS credentials are kept. Both choices work with
bundled and host Git:

- **Host credential helpers** (default). Bundled Git sends Git credential protocol requests to
  host Git through the host-command permission, and host Git runs the helpers configured on the
  host in their usual environment, including helpers that use the host keyring. Host-Git mode
  runs those helpers directly. A configured helper that has no entry for the remote is not
  replaced: Git asks in the Git Extensions prompt and the helper stores the answer.
- **Built-in storage (sandbox keyring)**. Git starts the application as its credential helper
  (`GitExtensions.Avalonia --git-credential`). Libsecret keeps the encrypted keyring in
  `~/.var/app/<app-id>/data/keyrings/default.keyring` and uses the desktop Secret portal
  to unlock it. Host Git reaches the same keyring through the installed application.
  **Forget saved credentials** removes entries written by Git Extensions.

If no host helper is available, Git Extensions can still read or forget existing sandbox entries.
Saving a new or changed credential there requires your approval. Declining leaves the current
operation free to finish without saving. Background operations cannot approve a write. A
configured helper that returns an empty answer never triggers this fallback.

Without the host-command permission (`flatpak override --user
--no-talk-name=org.freedesktop.Flatpak <app-id>`), Settings disables the host Git and host
helper choices and shows the command that grants it again. Bundled Git runs with the same
consent rule unless you explicitly selected built-in storage.

The Flatpak gate runs the installed application's credential smoke after startup and
retains the results under its credentials evidence directory. To run just the
credential smoke in a private Wayland session:

```console
bash eng/avalonia/flatpak/https-credentials-smoke.sh /tmp/gitextensions-flatpak-credentials
```

The packaged tests exercise direct, process-window and detached user scripts with the host
shell setting off and on. Generated cleanup scripts always use bundled Git inside Flatpak.
The credential smoke checks refusal, approval and a configured helper with no matching entry.
It uses OpenSSL, Xvfb and xdotool. It clones from a disposable HTTPS loopback server with bundled
Git and with host Git: through a host-only helper, through the built-in storage when the host has
no helper and when it is selected, by fetching in a fresh Git invocation, again after forgetting, and with the prompt cancelled. It also checks that removing the host-command permission uses bundled Git and that credentials
are requested again when the Secret portal is unavailable. It checks that legacy store files are
removed and that no test token is written in plaintext. A small test Secret backend
(`secret-portal-fixture.py`) stands in for the desktop's keyring behind the session's portal.

Settings → Paths offers an optional host-Git launcher; bundled Git remains the default.
`/app/bin/gitextensions-host-git` forwards the working directory, Git/SSH environment,
standard streams and exit status through `flatpak-spawn --host --watch-bus`. Its host process
group guard also stops descendants on cancellation. Only a missing, unsupported or unavailable
host Git causes fallback before the requested operation starts; a failed Git command is not
replayed. The application supplies the original minimum Git version and translated fallback
messages. When the default `ssh-askpass` name is not on the host `PATH`, the launcher uses the
first executable askpass program in the standard distribution locations, so host SSH can ask
for a key passphrase; an explicit `SSH_ASKPASS` is kept as set. Port-owned text uses the existing translator with `English.Avalonia.xlf` and optional
language-specific companion catalogs.

Both harnesses are parity scaffolding and use only disposable application data and
repositories outside the working tree.
