using GitExtensions.Platform.Host;
using GitExtensions.Platform.Terminal;
using GitExtensions.Shims.WinForms;
using GitUI.Compat;

internal static class GitTestIsolation
{
    internal static IOsShell DesktopShell { get; } = new BlockedOsShell();

    internal static void Install(string directory)
    {
        string globalConfig = Path.Combine(directory, "git-global.config");
        string systemConfig = Path.Combine(directory, "git-system.config");
        File.WriteAllText(globalConfig, """
            [core]
                editor = true
            [diff]
                tool = gitextensions-tests
                guitool = gitextensions-tests
            [difftool]
                prompt = false
            [difftool "gitextensions-tests"]
                cmd = false
            [merge]
                tool = gitextensions-tests
                guitool = gitextensions-tests
            [mergetool]
                prompt = false
            [mergetool "gitextensions-tests"]
                cmd = false
                trustExitCode = true
            """ + "\n");
        File.WriteAllText(systemConfig, string.Empty);

        // Keep the process isolated through teardown so late Git work cannot fall back to the owner profile.
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", globalConfig);
        Environment.SetEnvironmentVariable("GIT_CONFIG_SYSTEM", systemConfig);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        Environment.SetEnvironmentVariable("GIT_CONFIG", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_PARAMETERS", null);
        Environment.SetEnvironmentVariable("GIT_EDITOR", "true");
        Environment.SetEnvironmentVariable("GIT_SEQUENCE_EDITOR", "true");
        Environment.SetEnvironmentVariable("GIT_EXTERNAL_DIFF", null);
        Environment.SetEnvironmentVariable("GIT_DIFFTOOL_EXTCMD", null);
        Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "0");
        Environment.SetEnvironmentVariable("GIT_ASKPASS", "false");
        Environment.SetEnvironmentVariable("GIT_SSH_COMMAND", "ssh -F none -o BatchMode=yes");
        Environment.SetEnvironmentVariable("BROWSER", "true");

        ShimHost.OsShell = DesktopShell;
        TerminalLauncher.TestAccessor.StartDefaultProcess = start => throw BlockedLaunch(start.FileName);
        ExternalToolLauncher.TestAccessor.Current = new ExternalToolLauncher(
            () => false,
            _ => null,
            (command, _) => throw BlockedLaunch(command),
            start => throw BlockedLaunch(start.FileName));
    }

    private static AssertionException BlockedLaunch(string command)
        => new($"A test tried to launch '{command}' without substituting the external process.");

    private sealed class BlockedOsShell : IOsShell
    {
        public bool TryLaunch(string target, OsShellLaunchKind kind)
            => throw BlockedLaunch(kind.ToString());
    }
}
