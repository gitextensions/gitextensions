using GitCommands.Git;

namespace GitCommandsTests.Git;

[TestFixture]
public class GitExecutorTests
{
    // Regression test for: WSL-routed git commands returned no revisions/diff output at all.
    //
    // wsl.exe, unless told to `--exec` (bypass the distro's default login shell), reconstructs
    // the received argv into a single command line and runs it through that shell (e.g. zsh).
    // The revision grid's own filter includes glob-like arguments such as
    // "--exclude=refs/sessions/**", which are meant to be interpreted by git itself, not by a
    // shell. Routed through a shell, they get glob-expanded against real files before git ever
    // sees them; when nothing matches, zsh's default "nomatch" option aborts the whole command
    // with a non-zero exit and zero output, which GitExtensions then rendered as "no commits".
    // Passing `--exec` makes wsl.exe invoke git directly, without a shell in between, matching
    // how the equivalent native Windows git invocation already behaves.
    //
    // The `-c` wrapper sources the user's shell rc file before running git, so that
    // shell-level configuration (e.g. an auto-launched ssh-agent) is available to the git
    // process. The shell is the distro's default (probed, e.g. /bin/bash) rather than a
    // hardcoded bash, so users of other shells get their own rc file sourced. The git command
    // and its arguments are passed as separate argv entries ($0 and $@, or $argv for fish)
    // rather than as a shell string, so they are not re-parsed or glob-expanded.
    [TestCase(@"\\wsl$\Ubuntu\home\user\repo\", "Ubuntu")]
    [TestCase(@"\\wsl.localhost\Ubuntu-20.04\home\user\repo\", "Ubuntu-20.04")]
    public void GitExecutable_for_wsl_working_dir_uses_exec_to_bypass_the_distro_shell(string workingDir, string expectedDistro)
    {
        GitExecutor executor = new(new GitDirectoryResolver(), workingDir);

        executor.WslDistro.Should().Be(expectedDistro);
        // The shell is the distro's default (probed), so match a shell path rather than a
        // hardcoded shell name. For a shell without a supported wrapper (e.g. tcsh) the command
        // is exec'ed directly, without a shell and wrapper.
        executor.GitExecutable.PrefixArguments.Should().Contain("--exec")
            .And.MatchRegex(@"--cd\s+\S+\s+--exec\s+(?:\S+(?:\s+--norc\s+-i)?\s+-c\s+.+\s+)?git\s*$");
    }

    [TestCase("/bin/bash")]
    [TestCase("/usr/bin/zsh")]
    [TestCase("/usr/bin/fish")]
    public void GetWslExecPrefix_sources_rc_file_before_running_git(string probedShell)
    {
        // The prefix must source the user's rc file (with its output redirected away) so that
        // shell-level config (e.g. an auto-launched ssh-agent) is available to the git process,
        // and must pass the git command and its arguments as separate argv entries ($0 and $@,
        // or $argv for fish) to avoid re-parsing/glob expansion. The quotes around $0 and $@
        // are escaped (\") so that Windows' command-line parser passes them to the shell as
        // literal quotes. bash is run interactively (--norc -i: its automatic rc read is suppressed so the rc file runs once, redirected) so its .bashrc's interactive guard is
        // passed and the user's shell-level setup (e.g. an ssh-agent) runs; the other supported
        // shells stay non-interactive, so -i is optional here. fish already reads config.fish on
        // every start, so its wrapper is just `exec $argv` with nothing sourced explicitly.
        WslCommandBuilder.TestAccessor.GetWslExecPrefix("Ubuntu", "/home/user/repo", probedShell).Should()
            .MatchRegex(@"--exec\s+\S+(?:\s+--norc\s+-i)?\s+-c\s+""(?:\[ -r \S+ \] && (?:source|\.)\s+\S+ 2>/dev/null >/dev/null; exec .+|exec \$argv)""$");
    }

    // A failed probe (e.g. no getent in a minimal distro) must not assume a shell that may not be installed.
    [TestCase(null)]
    [TestCase("tcsh")]
    public void GetWslExecPrefix_without_a_supported_shell_execs_git_directly(string? probedShell)
        => WslCommandBuilder.TestAccessor.GetWslExecPrefix("Ubuntu", "/home/user/repo", probedShell).Should().Be(@"-d Ubuntu --cd ""/home/user/repo"" --exec");

    [Test]
    public void GitExecutable_for_non_wsl_working_dir_has_no_wsl_prefix()
    {
        GitExecutor executor = new(new GitDirectoryResolver(), @"c:\repo\");

        executor.WslDistro.Should().BeEmpty();
        executor.GitExecutable.PrefixArguments.Should().BeEmpty();
        executor.GitExecutable.Should().BeSameAs(executor.GitWindowsExecutable);
    }

    [TestCase("/bin/bash", "~/.bashrc")]
    [TestCase("bash", "~/.bashrc")]
    [TestCase("/usr/bin/zsh", "~/.zshrc")]
    [TestCase("ksh", "~/.kshrc")]
    [TestCase("ksh93", "~/.kshrc")]
    [TestCase("/bin/sh", "~/.profile")]
    [TestCase("/bin/dash", "~/.profile")]
    [TestCase("/usr/bin/fish", "~/.config/fish/config.fish")]
    public void GetConfigFileAndWrapper_maps_shell_to_rc_file(string shell, string expectedConfigFile)
    {
        var result = WslCommandBuilder.TestAccessor.GetConfigFileAndWrapper(shell);

        result.Should().NotBeNull();
        result.Value.ConfigFile.Should().Be(expectedConfigFile);
    }

    [TestCase("/bin/bash", "[ -r ~/.bashrc ] && source ~/.bashrc 2>/dev/null >/dev/null; exec \\\"$0\\\" \\\"$@\\\"")]
    [TestCase("/usr/bin/zsh", "[ -r ~/.zshrc ] && source ~/.zshrc 2>/dev/null >/dev/null; exec \\\"$0\\\" \\\"$@\\\"")]
    [TestCase("/bin/sh", "[ -r ~/.profile ] && . ~/.profile 2>/dev/null >/dev/null; exec \\\"$0\\\" \\\"$@\\\"")]
    [TestCase("/bin/dash", "[ -r ~/.profile ] && . ~/.profile 2>/dev/null >/dev/null; exec \\\"$0\\\" \\\"$@\\\"")]
    [TestCase("/usr/bin/fish", "exec $argv")]
    public void GetConfigFileAndWrapper_generates_shell_specific_wrapper(string shell, string expectedWrapper)
    {
        var result = WslCommandBuilder.TestAccessor.GetConfigFileAndWrapper(shell);

        result.Should().NotBeNull();
        result.Value.Wrapper.Should().Be(expectedWrapper);
    }

    [TestCase("tcsh")]
    [TestCase("/bin/csh")]
    [TestCase("/usr/bin/nologin")]
    public void GetConfigFileAndWrapper_returns_null_for_unsupported_shells(string shell)
        => WslCommandBuilder.TestAccessor.GetConfigFileAndWrapper(shell).Should().BeNull();
}
