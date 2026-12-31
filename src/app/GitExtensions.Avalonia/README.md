# Git Extensions Avalonia

A cross-platform user interface for Git Extensions built with [Avalonia](https://avaloniaui.net/).
It runs on Windows, Linux, and macOS from a single code base and coexists with the classic
Windows Forms application in this repository: both share the same underlying engine
(`GitCommands`, `GitExtensions.Extensibility`, and related projects), and the Windows Forms
application remains fully intact and buildable.

On the first normal start without a saved telemetry preference, the application asks for
permission and saves the answer in the shared Git Extensions settings. Only an opt-in enables
the upstream Application Insights client. Change this choice under Settings > General.

## Status

Early development. The application currently provides a repository browser with commit
history, graph and branch/tag labels, the files in a selected revision, and a colored diff
viewer. The Repository menu can refresh the view, and Commands > Fetch all runs Git in the
ported process dialog and reloads the repository afterwards. Commands > Checkout branch can
switch between existing local branches, with merge/reset handling for local changes. Remote
checkout and auto-stash are not yet available. Commands > Create branch can create a branch
at the selected revision, optionally check it out, and supports orphan branches in empty
repositories. Right-clicking a revision provides the same checkout-branch and create-branch
actions for that commit. Commands > Commit opens the commit dialog, which displays staged
and unstaged files with a selected-file diff, stages or unstages selected files or all files,
edits the commit message, and creates normal commits through the process dialog. Amend,
fixup/squash, commit templates/history, and signing options are not yet available. Commit
and push opens the reduced push dialog, which pushes the current branch to the same branch
on a selected remote and supports force-with-lease. URL, tag, multiple-branch, and remote
management push options are being ported incrementally. Commands > Pull/Fetch opens the
reduced pull dialog, which supports merge pulls, rebase pulls, and fetch-only from a selected
configured remote. URL pulls, auto-stash, tag/prune/unshallow options, scripts, submodule
follow-up, and conflict recovery remain deferred with the remaining dialogs. Browse hotkeys
use the same persisted `Keys` values and XML settings as the Windows Forms application: F5
refreshes, the currently implemented configurable Browse commands are dispatched through
their upstream command IDs, and Escape closes dialogs without closing the repository browser.
Revision columns can be resized at their cell dividers. A preview line follows the drag,
then the width commits on release; losing capture restores the original fill sizing.
Repository refresh preserves typing focus in an open repository dropdown; otherwise
initialization focuses the revision list.
Dashboard loads repository-host actions before the remaining plugins, then refreshes its host links.
Error reports use the original-shaped review form with exception details, reproduction steps,
Copy, Send and Quit, Quit, and Ignore when permitted. Sending requires reproduction steps and
confirmation, then opens the fork's issue form. Fatal exceptions are handed to an independent
reporter process using the same Avalonia executable. Its dedicated reporter role starts without
normal application services, plugins or settings-saving callbacks. Recoverable errors retain
the in-application report flow.
If the startup settings XML is damaged, an installed copy offers to delete its settings
directory after confirmation and then offers to restart. A portable copy shows the damaged
file and repair guidance.
Modal dialogs and file choosers block input to the Git Extensions windows that were visible
when they opened. Closing an owner cancels its pending confirmation and dismisses follow-up
prompts addressed to it. A modeless window opened during a modal remains usable and participates
in the next modal's input block. On Windows, Browse forwards registered close-all and taskbar
close requests to the active modal, then requests its own close. Its taskbar thumbnail toolbar
offers Commit, Push, Pull and Close all
windows, and opened repositories are added to the Recent category of the jump list. The Avalonia
application uses its own taskbar identity, so it does not share a taskbar group or jump list with
the WinForms application. The taskbar button shows the progress of running commands, and a
coloured dot for the working-directory status when the Browse status display is enabled. On
macOS the Dock menu lists the ten most recent repositories followed by Commit, Push, Pull and Close
all windows, which closes the windows of that instance only; the Dock icon shows the progress bar
and the status dot. On Linux, launchers that read the `com.canonical.Unity.LauncherEntry` signal
(Ubuntu Dock, Dash to Dock, Dash to Panel, KDE Plasma, Plank) show the progress of running
commands and request attention while the working directory has changes; opened repositories are
added to the shared recently-used list that KDE's task manager offers. These entries reopen the
repository in the current application launch mode, including framework-dependent .NET runs and
Flatpak. Repository shortcuts preserve directory names with trailing spaces where the filesystem supports them.
Stock GNOME Shell and COSMIC show neither yet. The desktop entry also offers Commit, Push, Pull and Close all windows: the first
three act in the most recently used Browse window (or start Git Extensions when none is running),
and Close all windows asks every running instance to close. Each instance closes its active dialog first
and respects a canceled close.
Dialogs that originally expose context help provide a Help icon in their footer and the F1 key.
Both open the same manual section; an invalid section disables the help action.
On Windows and macOS, an installed single-page manual at `help/index.html` next to the application provides offline Help and F1.
On an installed Windows copy, the app also checks the registered Git Extensions directory for a shared manual.
Automatic setup preserves the registered directory of an existing WinForms installation.
Windows portable mode uses its own directory and leaves the shared registration untouched.
Linux opens the matching online section through its desktop portal, which accepts local files by descriptor without a section anchor.
Splitter settings retain the container size, logical DPI, font size and collapsed states as
well as the distance. Restoring a layout follows its ratio or fixed pane; distances rejected
during opening are retried after layout. Earlier native handle-sized records are converted
without treating the handle as the full container.
HOME repair searches the original candidate locations for readable `.gitconfig` or compatible
XDG configuration. If HOME already names an existing directory, repair is offered only when
there is a better candidate. The dialog suggests the first match while preserving the original
default, user-profile and custom choices.
On Windows, Open in Visual Studio searches the latest supported Enterprise, Professional
or Community installation, including previews, using the installer's `vswhere` utility.
Open with requests the Windows system application chooser, the Linux XDG portal chooser,
or a macOS application-bundle picker. Choosing an application opens the selected file with
it; cancelling leaves the file alone. The macOS picker uses AppKit directly because the
current Avalonia storage provider filters application bundles out of file-picker results.
On Windows, selecting Plink enables PuTTY recovery when Clone lists branches and when remote
commands run. Users can load a private key through Pageant, confirm an unknown host key, and
retry the operation. The PuTTY retry after host-key registration uses Plink’s noninteractive
mode to avoid waiting for another console prompt. Linux and macOS use OpenSSH and the process dialog's existing input.
On Linux with `setsid` available, commands shown in the process dialog run in an isolated
process group so cancelling the dialog also terminates descendant processes, including
children that have been re-parented.
On macOS, the build compiles a small native launcher that creates the process group before
executing Git. The launcher preserves the command PID and redirected streams so cancellation
uses the same process-tree behavior as Linux.
Interactive terminal sessions on Linux use the inherited Git credential configuration.
Tools > Git bash opens an external terminal in the repository directory. Linux uses the
`TERMINAL` environment variable when set, then `xdg-terminal-exec` to honor the desktop's
configured default terminal, followed by `x-terminal-emulator`, GNOME Terminal, Konsole, or
xterm; Windows prefers Windows Terminal and falls back to Command Prompt; macOS opens
Terminal.app. Linux launch removes inherited Snap-specific GTK/GIO overrides so a system
terminal can start correctly when Git Extensions was launched from a Snap-hosted IDE.
In Flatpak, external terminals run on the host through `flatpak-spawn --host`, using the
host's PATH and desktop default terminal. This requires the manifest's
`--talk-name=org.freedesktop.Flatpak` permission and a running Flatpak host-command service.
If that permission is revoked or the service is unavailable, the terminal action reports
that host tools are not available in this Flatpak installation. Configured Gource also uses
the host launcher. Git and OpenSSH are bundled for repository and SSH operations.
The manifest forwards the host SSH agent. HTTPS authentication uses Git's configured
credential-helper protocol, but a host helper executable is not assumed to be runnable inside
the sandbox; Secret Service/keyring integration requires a compatible bundled helper and
explicit packaging support.

On Windows, build-server sign-in first uses the configured credential helper. If it has no
stored value, the app can read the original application's per-user encrypted build-server
files. Conflicting or unreadable old stores prompt for credentials rather than selecting an
account. The old files stay unchanged; saving the dialog writes to the current helper.
Other platforms keep using their configured helper and the same credential dialog.

Known diff/merge tools and editor suggestions retain the shared installation lookup first.
On unconfined Linux, an additional lookup searches PATH, then installed Flatpak applications
by their known IDs. On macOS it checks the executables inside system and user application
bundles, then /opt/homebrew/bin and /usr/local/bin. Explicit configured paths and custom
commands take priority. Inside the application Flatpak, discovery queries the host's PATH
and installed Flatpak applications through the host-command service.
Flatpak tool and editor commands use file forwarding so the selected application can read
files created by the host's Git in a private temporary directory.

Git settings retain host-valid commands. Bundled Git translates external editor and diff/merge
launches through the host service without rewriting those settings. The built-in editor uses
the installed Flatpak application ID with file forwarding, so the same saved command works
from the host's Git. Before using temporary storage, startup checks that the host can read the
same file in its cache directory; sandbox-private `/tmp` is not used for these tool files.
When only a registered tool's Flatpak application is installed, the bundled Git helper uses
an app-local launch proxy with file forwarding. Native host executables take priority.
On macOS, edit/reword uses a POSIX sequence-editor command instead of GNU-only `sed` flags.

The Flatpak uses its bundled Git by default. In Settings → Paths, select **Use Git installed
on the host** to run host Git through the existing Git command setting. The host must provide
Git 2.43.0 or later. If Git is missing, too old, or host-command permission is unavailable,
the launcher uses bundled Git and reports the fallback. Clear the option to select bundled Git.

On Linux, file and folder dialogs use the XDG FileChooser portal and pass their owning window
when the desktop supports it. Opening a file or URI and
showing a path in the file manager use the XDG OpenURI portal. If the desktop portal or its
backend is unavailable, Git Extensions reports the failure and does not fall back to an
unconfined toolkit dialog or invoke `xdg-open` directly.

## Requirements

- [.NET SDK](https://dotnet.microsoft.com/download) 10.0 or later
- [Git](https://git-scm.com/) available on `PATH` or a configured Windows installation
- On Linux, `setsid` from util-linux for reliable process-tree cleanup (included by standard
  desktop distributions; descendant traversal remains available when it is absent)
- On Linux, `xdg-desktop-portal` and a desktop-appropriate backend such as
  `xdg-desktop-portal-gtk`, `xdg-desktop-portal-gnome`, or `xdg-desktop-portal-kde`
- On minimal Linux installations, the desktop libraries required by Avalonia:
  `libice6`, `libsm6`, `libfontconfig1`, `libwayland-client0`, `libxkbcommon0`, and `libegl1`
- On macOS, the Xcode Command Line Tools (`cc`) to build the process-group launcher
- A desktop environment:
  - Windows 10 or later
  - Linux with an X11 or Wayland session (standard desktop distributions work out of the box)
  - macOS 12 or later on Apple Silicon

On Windows, automatic Git discovery also checks `GITEXT_GIT` (an installation directory
ending in a path separator), the Git installer registry, standard and per-user installations,
and legacy locations. An explicitly selected executable keeps priority.
Shell discovery checks the installation's `usr\bin` and `bin` folders when the configured
executable is `cmd\git.exe` or `bin\git.exe`.
If startup cannot find Git, choose its executable in the file picker or open the
installation instructions from the startup prompt.

## Building

```
git clone https://github.com/gitextensions/gitextensions.git
cd gitextensions
dotnet build src/app/GitExtensions.Avalonia/GitExtensions.Avalonia.csproj
```

The shared engine projects build their cross-platform flavor only when the `BuildAvalonia`
MSBuild property is set (or when building on a non-Windows system), so that the existing
Windows Forms solution and its pipelines are never affected by the Avalonia port. The
property is applied automatically: building `GitExtensions.Avalonia.slnx` (the separate
solution in the repository root containing only the Avalonia application and the projects
it uses) sets it through the solution name, and building or running the Avalonia projects
directly picks it up from the `Directory.Build.rsp` next to each of them. Only when building
a shared engine project itself for `net10.0` on Windows (for example
`dotnet build src/app/GitCommands -f net10.0`) does `-p:BuildAvalonia=true` still need to be
passed explicitly. IDE design-time builds do not read `.rsp` files, so on Windows open
`GitExtensions.Avalonia.slnx` rather than an individual Avalonia project.

### AXAML previewer

The VS Code Avalonia previewer currently requires the classic solution format and design-time
plugin references. Launch its dedicated workspace from PowerShell so both properties are
available to the editor process. Exit every running VS Code process first; a new window owned
by an existing process does not inherit these variables.

If the Windows Forms solution was built most recently, first restore the Avalonia project graph.
The two build modes share intermediate restore files, and a stale Windows Forms evaluation can
leave the Avalonia status item at **loading** or make a valid preview time out:

```powershell
dotnet build eng/avalonia/GitExtensions.Avalonia.sln `
  -p:BuildAvalonia=true -p:BuildAvaloniaDesigner=true
```

```powershell
$env:BuildAvalonia = "true"
$env:BuildAvaloniaDesigner = "true"
code --new-window eng/avalonia/GitExtensions.Avalonia.code-workspace
Remove-Item Env:BuildAvalonia
Remove-Item Env:BuildAvaloniaDesigner
```

On Linux or macOS, launch the same preview workspace from a shell:

```console
BuildAvalonia=true BuildAvaloniaDesigner=true \
  code --new-window eng/avalonia/GitExtensions.Avalonia.code-workspace
```

Open an `.axaml` file and choose **Show Preview** from the Avalonia extension. The preview
workspace uses `eng/avalonia/GitExtensions.Avalonia.sln`, because the Avalonia language server
does not currently consume the repository's `.slnx` solution.

The account **Sign In** item is unrelated to project evaluation and is not required for the
previewer. If **Show Preview** is unavailable or the status remains at **loading**, verify that
VS Code was started as a fresh process with both variables above and repeat the explicit
Avalonia build before investigating the view itself.

`BuildAvaloniaDesigner` changes only the design-time dependency graph. Normal application and
solution builds continue to place bundled plugins below `Plugins` for MEF discovery without
referencing them from the entry assembly.

The Avalonia application builds on all three operating systems with the commands above;
the git submodules are not required for it. Building the complete solution including the
Windows Forms application additionally requires the submodules
(`git submodule update --init --recursive`) and, for running it, Windows.

## Running

```
dotnet run --project src/app/GitExtensions.Avalonia -- browse /path/to/repository
```

On Linux and macOS, spellcheck uses the existing Dictionaries folder from a configured installation
directory when available. The bundled dictionaries beside the application are the fallback. Bundled
plugins also resolve from the application directory when launching the managed DLL with `dotnet`.

The command-line `reset` and `revert` commands accept file and directory paths.
A file argument matches its literal Git path.
A directory argument selects files in that directory and its descendants.

### Fonts

Git Extensions bundles Open Sans at 8.5 pt for the interface and commit messages and Cascadia Mono for
fixed-width text, including diff and blame. The font pickers list these alongside installed
fonts. Explicit choices take precedence. Leaving the defaults untouched keeps the corresponding
shared settings unset, so the Windows Forms application can use its own defaults.

Install system fonts for scripts outside the bundled families, including Chinese and Japanese.
The application uses the system fallback fonts available to it, including inside Flatpak.
The Fonts directory contains the licenses, release versions and checksums.

### Embedded Console

The Browse Console tab starts the configured shell in the repository's working directory using a
pseudoterminal. Type in the terminal and use Ctrl+C to interrupt a command. The default console style
uses Tomorrow in light mode and Tomorrow Night in dark mode. It follows application theme changes
while the shell is running. An explicitly selected ConEmu palette stays active across theme
changes. The cursor blinks in the palette's foreground color. A bell leaves the terminal's colors
steady. Console style settings also retain font selection. If a pseudoterminal cannot start, the tab
uses the redirected plain-text shell with a line input. The Windows backend
uses ConPTY, which requires Windows 10 version 1809 or later.

Flatpak starts the shell inside the sandbox by default. To use the host, enable **Use the host shell
for Console and user scripts** under **Console style**, then restart Git Extensions. Console opens the
selected host shell through the Flatpak host-command service and passes it the terminal
descriptors. If the service is unavailable or access is denied, Console shows a message and starts
the sandbox shell. On hosts with a separate sandbox device mount, use `tty -s` to check the
terminal descriptor. Bare `tty` can fail to find its pathname from the host.

Process dialogs use the configured terminal when **Use Console Emulator for console output in
command dialogs** is enabled under **Advanced** settings. Choose Plain text in Console style or
turn the option off to use redirected output. With the option off, the output uses the application's
monospace font setting. Redirected output also takes over if a terminal cannot start.
On Windows, macOS and Linux outside Flatpak, Git Extensions ships a companion askpass apphost
for Git and OpenSSH. Ordinary launches use the main executable. Git keeps its normal precedence
for `GIT_ASKPASS` and `core.askPass`. Git Extensions preserves an inherited custom `SSH_ASKPASS`
and restores the user's original value in terminals. If a Windows
Git Extensions installation supplies `GitExtSshAskPass.exe`, the shared Git launcher still uses
that helper. PuTTY keeps its own prompts. In Flatpak, bundled Git uses the companion
prompt for OpenSSH host keys and encrypted keys. A forwarded SSH agent can supply loaded
keys. Host Git resolves its own SSH prompt on the host.

By default, Git uses the configured credential helpers. On Linux the application can use
libsecret for built-in storage through **Settings → Paths → Credentials**. Outside Flatpak,
libsecret uses the desktop's system keyring.
In Flatpak, an empty **Command used to run git** means the default `git` on the
sandbox PATH, which runs bundled Git 2.56.1. The built-in credential store uses the
sandbox keyring unlocked by the Secret portal. Both bundled and
host Git in Flatpak can use the host credential helpers or built-in storage. The built-in
storage can read and forget existing entries when no host helper is available. Git Extensions
asks before saving a new or changed credential in the sandbox keyring in that case. Declining
leaves the keyring unchanged. An empty result from a configured host helper stays with that
helper. Selecting built-in storage explicitly allows writes without a fallback question.
**Forget saved credentials** also appears with host helpers selected when the sandbox
contains saved entries. It only removes entries saved by Git Extensions. Settings checks
whether the Secret portal is present without requesting the keyring password.
Git Extensions prompts for a
username and password or token when the selected helper supplies no credential. An operation
you start can unlock the keyring or show a credential prompt. On Linux, automatic Background Fetch
runs suppress interactive authentication and keyring unlocking. On Windows and macOS, Background
Fetch uses the ordinary Git environment.
The host-shell option also controls user scripts that return a revision, run in a process
window or run in the background. On Linux and macOS, foreground PowerShell scripts run
in the script dialog. Close the dialog after reading the output, or use Abort while a
script is running. The Git Extensions alias starts the current installation.
Maintenance scripts generated by the application, including Find Large Files cleanup, always
run inside Flatpak with bundled Git, even when host Git and the host shell are selected.


### Maintainer testing builds

Every successful merge to `master` in the development fork creates an
[Avalonia maintainer prerelease](https://github.com/begota98/gitextensions/releases) with a
Windows x64 portable archive, an offline Linux x64 Flatpak bundle, and an Apple Silicon macOS
application archive. These are unsigned development snapshots intended for
maintainer testing and issue reports, not production releases. The release title and notes
identify the exact source commit, and `SHA256SUMS.txt` covers every attached package.

Crash reports from the Avalonia error dialog open the
[fork issue form](https://github.com/begota98/gitextensions/issues/new). Help and Dashboard
issue links follow the original application.

Install the Flatpak bundle with:

```console
flatpak install --user ./GitExtensions-Avalonia-*-linux-x64.flatpak
```

The bundle has no automatic update channel; download and install a newer maintainer build to
update it. Windows may display a SmartScreen warning for the unsigned archive. macOS packages
are not Developer ID signed or notarized, so Gatekeeper may require the tester to approve the
downloaded application explicitly.

Some distribution-built .NET SDKs report a distribution-specific runtime identifier. For
example, Arch Linux packages can report `arch-x64`, while native NuGet assets use the portable
Linux identifiers. If restore, build, or launch reports a missing runtime/native asset, select
the matching portable RID explicitly:

```console
dotnet build src/app/GitExtensions.Avalonia/GitExtensions.Avalonia.csproj -r linux-x64
dotnet run --project src/app/GitExtensions.Avalonia -r linux-x64 -- browse /path/to/repository
```

Use `linux-arm64` on ARM64. An ordinary Microsoft-provided SDK already reports a portable RID,
so the shorter commands above remain the default. The Flatpak build selects its release RID
explicitly as part of publishing.

The first command-line argument names the command, for example `browse`. Commands that take a
repository path accept it after the command. Pass the path as one shell argument. On Linux and
macOS, quotes that are part of a path are preserved. Use `compare HEAD~1 HEAD` to open a diff between
the two revisions in the repository discovered from the current directory. Without arguments
the application starts without an opened repository. The standalone `--` separates `dotnet run`
options from application arguments; `--browse` is not a command. If the explicit MSBuild
property is used on Windows, it must remain before that separator:

```
dotnet run --project src/app/GitExtensions.Avalonia -p:BuildAvalonia=true -- browse .
```

FileViewer previews WebP and AVIF images from the working tree and from Git blobs.
The application includes the AVIF fallback codec.

## Debugging

Build and launch the application with debug symbols from the repository root:

```console
dotnet run --project src/app/GitExtensions.Avalonia \
  --configuration Debug -- browse .
```

On Windows the explicit-property form is:

```powershell
dotnet run --project src/app/GitExtensions.Avalonia `
  -p:BuildAvalonia=true --configuration Debug -- browse .
```

For breakpoint debugging, open `GitExtensions.Avalonia.slnx` in Visual Studio or VS Code,
select `GitExtensions.Avalonia` as the startup project, and use `browse .` as the application
arguments. The equivalent executable launched by the debugger is:

```console
dotnet artifacts/Debug/bin/GitExtensions.Avalonia/net10.0/GitExtensions.Avalonia.dll browse .
```

Script commands using `{gitextensions}` or `{gitex}` follow the current launch mode. When the
application runs from a DLL, the script passes that DLL to `dotnet` before its own arguments.
The built-in Git editor command also follows the current launch mode when Git opens a message file.

On Linux, Git Extensions prefers Avalonia's native Wayland backend when the named
compositor provides the required protocol versions. If the Wayland check fails,
Git Extensions logs the reason and uses X11 when it can open the display named by
`DISPLAY`. An X11-only session also uses that display. If both checks fail,
startup prints a diagnostic and exits. The development runtime harness exercises
both backends.
If the Wayland backend's private key-repeat hook is unavailable, startup logs a warning and
modal dialogs continue to block owner input. The opening key may continue to repeat on dismissal.
The Flatpak release candidate uses Wayland. On a desktop without a Wayland session it receives
the X11 display instead (`--socket=fallback-x11`). Flatpak hides X11 whenever a Wayland socket
exists, so a compositor that lacks the required protocol versions cannot fall back. Startup then
suggests launching once without the Wayland socket so Flatpak exposes X11.
Run `flatpak run --nosocket=wayland com.github.gitextensions.GitExtensions.Avalonia`.

On Linux, the compositor draws the window frame when it offers server-side decorations.
When the application draws its own frame, the title bar follows the desktop's button
layout and color scheme if the Settings portal provides them.
Avalonia uses the desktop file chooser portal when it can attach the chooser to its owner. On
Wayland compositors without the xdg-foreign export protocol, Avalonia opens its own file picker.
Opening files, folders and URLs through the desktop uses `org.freedesktop.portal.OpenURI`.
Contributors can exercise portal routing on Linux after a Debug build:

```console
bash eng/avalonia/portal-conformance.sh eng/avalonia/parity-evidence/portal
```

For a local Exit gate from Windows, `-PrivateRuntime` runs the Windows smoke on its own
Win32 desktop and the Linux smokes in private Xvfb and Weston sessions. If Xvfb is outside
the WSL PATH, specify its Linux path with `-PrivateLinuxXvfb`. Add `-IncludeFlatpak` to
include the confined smoke in the same receipt.
The confined smoke uses Xvfb and xdotool to check credential helpers, the built-in storage,
forgetting, the graphical prompt, and cancellation with bundled Git and with host Git, and the
fallbacks without host permission or a Secret portal.

The harness uses a temporary XDG profile and throwaway repository outside the working tree.
The release-shaped Flatpak manifest and repeatable smoke/action commands are documented in
`eng/avalonia/flatpak/README.md`. Every Flatpak permission example uses
`--filesystem=host`.

The Avalonia application uses the shared MEF plugin infrastructure, but scans the separate
`UserPlugins.Avalonia` directory under the Git Extensions local application-data folder.
It does not load the Windows Forms `UserPlugins` directory because existing plugins can carry
Windows-only UI and `System.Drawing` dependencies. Portable user plugins can use the separate
directory without affecting the Windows Forms installation. In the Flatpak this resolves to
`$XDG_DATA_HOME/GitExtensions/UserPlugins.Avalonia`, normally
`~/.var/app/com.github.gitextensions.GitExtensions.Avalonia/data/GitExtensions/UserPlugins.Avalonia`
for the release candidate. The application creates and checks this directory before MEF
initialization. If it cannot be created or enumerated, startup continues with bundled plugins
only and writes a diagnostic; it never falls back to the Windows Forms or host plugin directory.

## Testing

```
dotnet test tests/app/UnitTests/GitUI.Avalonia.Tests/GitUI.Avalonia.Tests.csproj
```

The tests run headlessly (no display required) on all three operating systems. This
includes golden-image tests that render known commit topologies with the graph renderer
and compare the pixels against the images in the `GoldenImages` folder of the test
project. After an intended rendering change, regenerate the images by running the tests
once with the environment variable `GITEXT_UPDATE_GOLDEN_IMAGES=1`, review the new
images, and commit them.

The Linux gate requires the `secret-tool` CLI to verify that Git Extensions can read credentials
written by another libsecret client. On Debian and Ubuntu, install `libsecret-tools`.

Windows runtime validation through the Exit gate requires PowerShell hosted on
.NET 10 or later. It tests the registry boundary before launching the application,
then uses a disposable process-local HKCU hive. It compares the user's real Git
Extensions registry values, kinds and subkeys before and after the run, failing
on any difference without restoring them. Portable settings and repositories stay
inside the disposable runtime.

## Project layout

The UI lives in `src/app/GitUI.Avalonia`, which mirrors the file structure of the Windows
Forms project `src/app/GitUI`: each ported form or control sits at the same relative path
and keeps the same class and member names, with an `.axaml` file taking the role of the
`.Designer.cs`. Code is written in the same code-behind style used throughout Git
Extensions - named control fields and event handlers, no view models. Framework-neutral
sources are compiled directly from `src/app/GitUI` as links. `src/app/GitExtensions.Shims.WinForms`
provides headless stand-ins for the few Windows Forms types referenced by the shared
engine projects. `src/app/ICSharpCode.TextEditor.Portable` links the original editor's
syntax scanner and embedded definitions. AvaloniaEdit supplies the document and renders
the resulting tokens without loading the Windows Forms editor.

## Packaging Git and credentials

Ship Git 2.43.0 or newer, or declare it as a dependency for native packages. On Windows
and macOS, Git continues to use the configured credential helpers. A Windows installer,
portable package, or MSIX uses the same Git helper policy, as does the macOS application bundle.
A sandboxed Mac App Store package is outside the current build targets.

On Linux, make the libsecret runtime available for the optional built-in keyring
(libsecret-1-0 on Debian and Ubuntu, libsecret on RPM distributions). A desktop Secret
Service provides the keyring for unconfined packages, including AppImage and classic
snap. The Flatpak runtime includes libsecret and uses the XDG Secret portal to unlock
its own keyring. Retain the desktop portal and GTK backend for the Flatpak interaction
routes. Strict snap confinement is outside the current build targets.

## Notes for contributors

The repository disables Avalonia build telemetry for Visual Studio, command-line, CI and
packaging builds. `Directory.Build.targets` clears `UsedAvaloniaProducts` after Avalonia's
props load so that Avalonia.BuildServices skips the `AvaloniaStats` target. After updating
Avalonia, check a detailed build log for the skipped target. Signing into Avalonia's
Community tools on the same machine makes Avalonia ignore the environment opt-out
(`AVALONIA_TELEMETRY_OPTOUT=1`). The repository setting skips the task before it can make
that decision. The application's own telemetry setting is separate.

- Changes must not break the Windows Forms application; both user interfaces are built and
  shipped side by side.
- New dialogs are scaffolded from their Windows Forms layout:
  `dotnet run --project eng/tools/WinFormsToAxaml -- path/to/Form.Designer.cs` prints an
  `.axaml` starting point (`-o <file>` writes it) with the original control names kept and
  `TODO:WinForms` comments for everything that needs a manual decision.
- Follow the repository coding guidelines (`.github/copilot-instructions.md`) and the
  Windows Forms control naming conventions (`.github/ui_design_guidelines.md`).
- Keep this document up to date when build or runtime requirements change.

Show in folder selects the requested file through Explorer on Windows, Finder on macOS,
or the XDG desktop portal on Linux. A Linux desktop without FileManager1 support falls
back to opening the containing folder, as specified by the portal standard.
