using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GitCommands.Git;

/// <summary>
///  Builds the <c>wsl.exe</c> prefix that runs a command inside a WSL distro, bypassing the
///  distro's default login shell and, when <see cref="AppSettings.WslSourceShellRc"/> is set,
///  sourcing the user's shell rc file first.
/// </summary>
/// <remarks>
///  <para>
///   Shared by <see cref="GitExecutor"/> (GitModule's git execution) and the UI process dialogs
///   (<c>FormProcess</c>), so that both launch WSL commands the same way.
///  </para>
///  <para>
///   By default the prefix is <c>-d &lt;distro&gt; --cd "&lt;dir&gt;" --exec</c> and the command is run directly.
///   With <see cref="AppSettings.WslSourceShellRc"/> set (opt-in, it costs a shell start per command), the flow is:
///  </para>
///  <list type="number">
///   <item>Probe the distro's default login shell, once per distro (cached; see <see cref="ProbeDefaultShell"/>).</item>
///   <item>Map that shell to its rc file and a wrapper script (see <see cref="GetConfigFileAndWrapper"/>).
///    A shell without a wrapper (csh/tcsh) or a failed probe falls back to the default prefix.</item>
///   <item>Insert <c>&lt;shell&gt; [--norc -i] -c "&lt;wrapper&gt;"</c> after <c>--exec</c>
///    (see <see cref="BuildExecPrefix"/>), so the line becomes
///    <c>wsl -d &lt;distro&gt; --cd "&lt;dir&gt;" --exec /bin/bash --norc -i -c "&lt;wrapper&gt;" git &lt;args&gt;</c>.</item>
///  </list>
///  <para>
///   The wrapper sources the rc file (its output redirected away) and then runs <c>exec "$0" "$@"</c>: the arguments
///   after the <c>-c</c> script become <c>$0</c> (git) and <c>$@</c> (git's arguments), so git still receives them as
///   separate argv entries, not re-parsed or glob-expanded by the shell. bash is started with <c>-i</c> because the stock
///   ~/.bashrc returns early in non-interactive shells, and with <c>--norc</c> so that it does not also read ~/.bashrc
///   by itself (unredirected, a second time).
///  </para>
/// </remarks>
public static partial class WslCommandBuilder
{
    // The default shell (and its rc file) is a stable per-distro property, so it is probed once and cached.
    // null: the shell could not be probed or has no supported wrapper, so git is exec'ed directly.
    private static readonly ConcurrentDictionary<string, (string Shell, string Wrapper)?> _wslShellCache = new(StringComparer.OrdinalIgnoreCase);

    // The rc file's own output (banners, ssh-agent pids) must not reach the command's stdout or stderr, so both are redirected away; the exec's output is left untouched.
    // Bourne shell syntax: it is only used by the bash/zsh/ksh/sh/dash wrappers (fish sources nothing, csh/tcsh is not wrapped).
    private const string BourneRcOutputRedirect = " >/dev/null 2>&1";

    // bash is started interactively (to pass the .bashrc guard) with its automatic rc loading suppressed; see BuildExecPrefix. bash requires long options (--norc) before short ones (-i).
    private const string BashInteractiveArguments = "--norc -i";

    // Matches the rc wrapper that BuildExecPrefix inserts after `--exec`: the shell, bash's interactive arguments and the
    // double-quoted `-c` script. The script must end like one of the wrappers ($@ or $argv), so that an unwrapped
    // `--exec git -c "name=value"` is never matched.
    [GeneratedRegex(@"(?<= --exec) \S+(?: " + BashInteractiveArguments + @")? -c ""(?:[^""\\]|\\.)*(?:\\""\$@\\""|\$argv)""")]
    private static partial Regex RcWrapperRegex { get; }

    /// <summary>
    ///  Builds the <c>wsl.exe</c> prefix for running a command in the given distro, or an empty
    ///  string when the distro is empty (i.e. the working directory is not a WSL path).
    /// </summary>
    /// <param name="distro">The WSL distro name, as returned by <c>PathUtil.GetWslDistro</c>.</param>
    /// <param name="workingDir">The repository working directory (a WSL path).</param>
    public static string GetWslExecPrefix(string distro, string workingDir)
    {
        if (string.IsNullOrEmpty(distro))
        {
            return string.Empty;
        }

        // In some WSL environments the current working directory is not passed along to the git command without using the `--cd` argument. Adding it to
        // the command line is required for these environments. For those that do not need it using the argument is just redundant.
        // `--exec` bypasses the distro's default login shell. Without it, wsl.exe re-parses the command line through that shell
        // (e.g. zsh), which glob-expands patterns like "--exclude=refs/sessions/**" before git ever sees them. zsh's default
        // "nomatch" behaviour then aborts the whole command with a non-zero exit and no output when the pattern matches nothing,
        // which silently empties revision/diff output for any repo whose distro defaults to zsh (or any shell) with that setting.
        // Sourcing the rc file is opt-in: it starts a shell for every command, and the shell is not even probed when it is off.
        (string Shell, string Wrapper)? shellAndWrapper = AppSettings.WslSourceShellRc ? GetCachedShellAndWrapper(distro) : null;
        return BuildExecPrefix(distro, workingDir, shellAndWrapper);
    }

    /// <summary>
    ///  Removes the rc wrapper added by <see cref="GetWslExecPrefix"/> from a logged command line, leaving
    ///  <c>wsl ... --exec git ...</c>.
    /// </summary>
    /// <remarks>
    ///  The wrapper script is quoted for <c>CreateProcess</c> and contains <c>$0</c>, <c>$@</c> and <c>\"</c>, which
    ///  shells such as pwsh and (Cygwin) bash re-interpret when the line is pasted, so the command breaks there.
    /// </remarks>
    /// <param name="commandLine">The command line as logged.</param>
    internal static string RemoveRcWrapper(string commandLine)
        => RcWrapperRegex.Replace(commandLine, "", count: 1);

    private static string BuildExecPrefix(string distro, string workingDir, (string Shell, string Wrapper)? shellAndWrapper)
    {
        string prefix = $"-d {distro} --cd {workingDir.RemoveTrailingPathSeparator().Quote()} --exec";
        if (shellAndWrapper is not { } resolved)
        {
            return prefix;
        }

        (string shell, string wrapper) = resolved;

        // Only bash needs `-i` to pass its .bashrc interactive guard; the other supported shells stay non-interactive.
        // An interactive bash reads ~/.bashrc by itself before running `-c`, outside the output redirect and a second time in
        // addition to the wrapper's explicit `source`. `--norc` suppresses that automatic read so the rc file is only run once, redirected.
        // zsh/ksh/sh/dash are non-interactive here and do not read their rc files automatically, and fish reads config.fish exactly once.
        string interactive = shell.EndsWith("bash", StringComparison.OrdinalIgnoreCase) ? $" {BashInteractiveArguments}" : "";
        return $"{prefix} {shell}{interactive} -c \"{wrapper}\"";
    }

    private static (string Shell, string Wrapper)? GetCachedShellAndWrapper(string distro)
        => _wslShellCache.GetOrAdd(distro, static distroName => ResolveWrapper(ProbeDefaultShell(distroName)));

    private static (string Shell, string Wrapper)? ResolveWrapper(string? shell)
        => shell is not null && GetConfigFileAndWrapper(shell) is { } configFileAndWrapper ? (shell, configFileAndWrapper.Wrapper) : null;

    // Resolves the distro's default login shell (field 7 of the user's /etc/passwd entry). Returns null when the probe
    // fails (e.g. no getent in a minimal distro, or no WSL on the host): assuming a shell such as bash could make every
    // command fail on a distro that does not have it, so the caller then exec's the command directly as before.
    private static string? ProbeDefaultShell(string distro)
    {
        try
        {
            var probe = new Executable(() => AppSettings.WslCommand, "", $"-d {distro} --exec sh -c \"getent passwd $(id -un) | cut -d: -f7\"");
            using var process = probe.Start(redirectOutput: true, outputEncoding: Encoding.UTF8, throwOnErrorExit: false);
            string shell = process.StandardOutput.ReadToEnd().Trim();
            int exitCode = process.WaitForExit();

            // wsl.exe writes its diagnostics (e.g. "no distribution with the supplied name") to stdout, sometimes in UTF-16,
            // and may still exit 0. The output is only trusted when it looks like a single shell name or path: no whitespace
            // and no null bytes (a UTF-16 diagnostic decoded as UTF-8 leaves a null byte after every character).
            return exitCode == 0 && IsValidShellName(shell) ? shell : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsValidShellName(string shell)
        => !string.IsNullOrWhiteSpace(shell) && !shell.Any(static c => char.IsWhiteSpace(c) || c == '\0');

    /// <summary>
    ///  Maps a shell to the rc file that holds the user's shell-level configuration and to the
    ///  wrapper script that sources it before exec'ing the command passed as argv.
    /// </summary>
    /// <returns>The rc file and wrapper, or <see langword="null"/> when the shell is not supported (e.g. csh/tcsh).</returns>
    private static (string ConfigFile, string Wrapper)? GetConfigFileAndWrapper(string shell)
    {
        // The wrapper sources the user's rc file and then replaces the shell process with the
        // command, which arrives as argv entries rather than a shell string (so it is not
        // re-parsed or glob-expanded). The source command's stdout and stderr are redirected
        // away so that rc-file output (banners, ssh-agent pids) cannot corrupt the command's
        // output; the exec's own output is left untouched.
        //
        // bash runs the wrapper interactively (see BuildExecPrefix), so the stock Ubuntu ~/.bashrc guard
        // (`case $- in *i*) ;; *) return;; esac`) passes. The other shells are non-interactive, so an rc
        // file of theirs that returns early in non-interactive shells skips everything below its guard.
        //
        // The optional rc file is only sourced when it is readable: a non-interactive POSIX shell (sh/dash)
        // terminates when `.` cannot find its file, which would skip the exec that follows.
        //
        // The syntax differs per shell:
        //  - bash/zsh/ksh: `source` builtin; the command and its arguments arrive as $0 and $@.
        //  - sh/dash: POSIX sh has no `source` builtin, so the POSIX `.` builtin is used; the
        //    positional parameters are still $0 and $@.
        //  - fish: reads config.fish on every start (also for `-c`), so nothing is sourced
        //    explicitly (it would run twice); the arguments arrive as the $argv list.
        // Any other shell (csh/tcsh, ...) uses different syntax and a different rc file, and is
        // not supported: the caller then runs the command without sourcing anything.

        // The basename is compared as a span (no slice or lower-case copy is allocated); only
        // the selected config-file and wrapper strings are allocated.
        ReadOnlySpan<char> name = shell;
        int slash = Math.Max(shell.LastIndexOf('/'), shell.LastIndexOf('\\'));
        if (slash >= 0)
        {
            name = shell.AsSpan(slash + 1);
        }

        if (name.Equals("bash", StringComparison.OrdinalIgnoreCase))
        {
            return ("~/.bashrc", SourceAndExec("source", "~/.bashrc"));
        }

        if (name.Equals("zsh", StringComparison.OrdinalIgnoreCase))
        {
            return ("~/.zshrc", SourceAndExec("source", "~/.zshrc"));
        }

        if (name.Equals("ksh", StringComparison.OrdinalIgnoreCase) || name.Equals("ksh93", StringComparison.OrdinalIgnoreCase))
        {
            return ("~/.kshrc", SourceAndExec("source", "~/.kshrc"));
        }

        if (name.Equals("sh", StringComparison.OrdinalIgnoreCase) || name.Equals("dash", StringComparison.OrdinalIgnoreCase))
        {
            return ("~/.profile", SourceAndExec(".", "~/.profile"));
        }

        if (name.Equals("fish", StringComparison.OrdinalIgnoreCase))
        {
            return ("~/.config/fish/config.fish", "exec $argv");
        }

        return null;

        static string SourceAndExec(string sourceCommand, string configFile)
            => $"[ -r {configFile} ] && {sourceCommand} {configFile}{BourneRcOutputRedirect}; exec \\\"$0\\\" \\\"$@\\\"";
    }

    internal readonly struct TestAccessor
    {
        internal static string BashArguments => BashInteractiveArguments;

        internal static bool IsShellProbed(string distro) => _wslShellCache.ContainsKey(distro);

        internal static (string ConfigFile, string Wrapper)? GetConfigFileAndWrapper(string shell)
            => WslCommandBuilder.GetConfigFileAndWrapper(shell);

        internal static string GetWslExecPrefix(string distro, string workingDir, string? probedShell)
            => BuildExecPrefix(distro, workingDir, ResolveWrapper(probedShell));
    }
}
