using System.Collections.Concurrent;
using System.Linq;
using System.Text;

namespace GitCommands.Git;

/// <summary>
///  Builds the <c>wsl.exe</c> prefix that runs a command inside a WSL distro, bypassing the
///  distro's default login shell and sourcing the user's shell rc file first.
/// </summary>
/// <remarks>
///  Shared by <see cref="GitExecutor"/> (GitModule's git execution) and the UI process dialogs
///  (<c>FormProcess</c>), so that every command launched through WSL sources the user's shell
///  configuration (e.g. an auto-launched ssh-agent) before running git.
/// </remarks>
public static class WslCommandBuilder
{
    // The default shell (and its rc file) is a stable per-distro property, so it is probed once and cached.
    private static readonly ConcurrentDictionary<string, (string Shell, string ConfigFile, string Wrapper)> _wslShellCache = new(StringComparer.OrdinalIgnoreCase);

    // The rc file's own output (banners, ssh-agent pids) must not reach the command's stdout or stderr, so both are redirected away; the exec's output is left untouched.
    private const string RcOutputRedirect = " 2>/dev/null >/dev/null";

    // The fallback shell when the probe is not possible (e.g. no WSL on the host).
    private const string DefaultShell = "bash";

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
        (string shell, _, string wrapper) = GetWslShellConfigAndWrapper(distro);
        return $"-d {distro} --cd {workingDir.RemoveTrailingPathSeparator().Quote()} --exec {shell} -i -c \"{wrapper}\"";
    }

    private static (string Shell, string ConfigFile, string Wrapper) GetWslShellConfigAndWrapper(string distro)
        => _wslShellCache.GetOrAdd(distro, _ =>
        {
            string shell = ProbeDefaultShell(distro);
            (string configFile, string wrapper) = GetConfigFileAndWrapper(shell);
            return (shell, configFile, wrapper);
        });

    // Resolves the distro's default login shell (field 7 of the user's /etc/passwd entry). Falls back to bash when the
    // probe is not possible (e.g. no WSL on the host) so the command line degrades to the previous behaviour.
    private static string ProbeDefaultShell(string distro)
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
            return exitCode == 0 && IsValidShellName(shell) ? shell : DefaultShell;
        }
        catch
        {
            return DefaultShell;
        }
    }

    private static bool IsValidShellName(string shell)
        => !string.IsNullOrWhiteSpace(shell) && !shell.Any(static c => char.IsWhiteSpace(c) || c == '\0');

    /// <summary>
    ///  Maps a shell to the rc file that holds the user's shell-level configuration and to the
    ///  wrapper script that sources it before exec'ing the command passed as argv.
    /// </summary>
    internal static (string ConfigFile, string Wrapper) GetConfigFileAndWrapper(string shell)
    {
        // The wrapper sources the user's rc file and then replaces the shell process with the
        // command, which arrives as argv entries rather than a shell string (so it is not
        // re-parsed or glob-expanded). The source command's stdout and stderr are redirected
        // away so that rc-file output (banners, ssh-agent pids) cannot corrupt the command's
        // output; the exec's own output is left untouched.
        //
        // The `-i` flag is required because bash's .bashrc is guarded by `case $-` and returns
        // early in a non-interactive shell, which would skip the user's shell-level setup (e.g.
        // an auto-launched ssh-agent). All supported shells accept `-i` (for fish it is a
        // no-op: fish is always interactive).
        //
        // The syntax differs per shell:
        //  - bash/zsh/ksh: `source` builtin; the command and its arguments arrive as $0 and $@.
        //  - sh/dash: POSIX sh has no `source` builtin, so the POSIX `.` builtin is used; the
        //    positional parameters are still $0 and $@.
        //  - fish: `source` exists, but the arguments arrive as the $argv list rather than $0/$@.
        // Unknown shells keep the previous best-effort `source` + $0/$@ behaviour.

        // The basename is compared as a span (no slice or lower-case copy is allocated); only
        // the selected config-file and wrapper strings are allocated.
        ReadOnlySpan<char> name = shell;
        int slash = Math.Max(shell.LastIndexOf('/'), shell.LastIndexOf('\\'));
        if (slash >= 0)
        {
            name = shell.AsSpan(slash + 1);
        }

        string configFile;
        if (name.Equals("bash", StringComparison.OrdinalIgnoreCase))
        {
            configFile = "~/.bashrc";
        }
        else if (name.Equals("zsh", StringComparison.OrdinalIgnoreCase))
        {
            configFile = "~/.zshrc";
        }
        else if (name.Equals("ksh", StringComparison.OrdinalIgnoreCase) || name.Equals("ksh93", StringComparison.OrdinalIgnoreCase))
        {
            configFile = "~/.kshrc";
        }
        else if (name.Equals("fish", StringComparison.OrdinalIgnoreCase))
        {
            configFile = "~/.config/fish/config.fish";
        }
        else
        {
            // sh, dash and unknown shells fall back to ~/.profile.
            configFile = "~/.profile";
        }

        string wrapper;
        if (name.Equals("fish", StringComparison.OrdinalIgnoreCase))
        {
            // fish: `source` exists, but the command and its arguments arrive as the $argv list
            // rather than $0/$@.
            wrapper = $"source {configFile}{RcOutputRedirect}; exec $argv";
        }
        else if (name.Equals("sh", StringComparison.OrdinalIgnoreCase) || name.Equals("dash", StringComparison.OrdinalIgnoreCase))
        {
            // POSIX sh has no `source` builtin, so the POSIX `.` builtin is used; the
            // positional parameters are still $0 and $@.
            wrapper = $". {configFile}{RcOutputRedirect}; exec \\\"$0\\\" \\\"$@\\\"";
        }
        else
        {
            // bash, zsh, ksh and unknown shells: `source` builtin; the command and its
            // arguments arrive as $0 and $@.
            wrapper = $"source {configFile}{RcOutputRedirect}; exec \\\"$0\\\" \\\"$@\\\"";
        }

        return (configFile, wrapper);
    }
}
