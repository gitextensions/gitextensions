using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using NSubstitute;

namespace GitCommandsTests_Git;

partial class CommandsTests
{
    [TestCase(@"C:\repos\feature", null, "worktree remove --force \"C:/repos/feature\"")]
    [TestCase(@"C:\my repos\work tree", null, "worktree remove --force \"C:/my repos/work tree\"")]
    [TestCase(@"\\wsl$\Ubuntu\home\me\wt", "Ubuntu", "worktree remove --force \"/home/me/wt\"")]
    public void TryRemoveWorktree_should_let_git_remove_the_worktree(string worktreePath, string? wslDistro, string expectedArguments)
    {
        // git deletes the directory itself, which is what makes symlinks in a \\wsl$ worktree work
        // with WSL git, and it also removes the administrative files, so no prune is run.
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable, wslDistro);

        using (executable.StageOutput(expectedArguments, ""))
        {
            bool removed = module.TryRemoveWorktree(worktreePath, out string? errorMessage);

            removed.Should().BeTrue();
            errorMessage.Should().BeNull();
        }

        executable.Verify();
    }

    [Test]
    public void TryRemoveWorktree_should_delete_the_directory_and_prune_if_git_refuses()
    {
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable);
        string worktreePath = CreateTemporaryWorktreeDirectory();

        try
        {
            using (executable.StageOutput($"worktree remove --force \"{worktreePath.ToPosixPath()}\"", "", exitCode: 128, error: "fatal: cannot remove a locked working tree"))
            using (executable.StageOutput("worktree prune", ""))
            {
                bool removed = module.TryRemoveWorktree(worktreePath, out string? errorMessage);

                removed.Should().BeTrue();
                errorMessage.Should().BeNull();
                Directory.Exists(worktreePath).Should().BeFalse();
            }

            executable.Verify();
        }
        finally
        {
            DeleteTemporaryWorktreeDirectory(worktreePath);
        }
    }

    [Test]
    public void TryRemoveWorktree_should_report_the_error_if_prune_fails()
    {
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable);
        string worktreePath = CreateTemporaryWorktreeDirectory();

        try
        {
            using (executable.StageOutput($"worktree remove --force \"{worktreePath.ToPosixPath()}\"", "", exitCode: 128, error: "fatal: cannot remove a locked working tree"))
            using (executable.StageOutput("worktree prune", "", exitCode: 128, error: "fatal: unable to prune\n"))
            {
                bool removed = module.TryRemoveWorktree(worktreePath, out string? errorMessage);

                removed.Should().BeFalse();
                errorMessage.Should().Be("fatal: unable to prune");
                Directory.Exists(worktreePath).Should().BeFalse();
            }

            executable.Verify();
        }
        finally
        {
            DeleteTemporaryWorktreeDirectory(worktreePath);
        }
    }

    [Test]
    public void TryRemoveWorktree_should_report_both_errors_if_the_directory_cannot_be_deleted_either()
    {
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable);
        string worktreePath = CreateTemporaryWorktreeDirectory();

        try
        {
            using (new FileStream(Path.Combine(worktreePath, "locked.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (executable.StageOutput($"worktree remove --force \"{worktreePath.ToPosixPath()}\"", "", exitCode: 128, error: "fatal: failed to delete"))
            {
                bool removed = module.TryRemoveWorktree(worktreePath, out string? errorMessage);

                removed.Should().BeFalse();
                errorMessage.Should().Contain("fatal: failed to delete");
                errorMessage.Should().Contain("locked.txt");
            }

            executable.Verify();
        }
        finally
        {
            DeleteTemporaryWorktreeDirectory(worktreePath);
        }
    }

    [Test]
    public void TryRemoveWorktreeUnlessRefused_should_let_git_remove_the_worktree()
    {
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable);

        using (executable.StageOutput("worktree remove --force \"C:/repos/feature\"", ""))
        {
            bool removed = module.TryRemoveWorktreeUnlessRefused(@"C:\repos\feature", out string? errorMessage);

            removed.Should().BeTrue();
            errorMessage.Should().BeNull();
        }

        executable.Verify();
    }

    [TestCase(128, true, "fatal: cannot remove a locked working tree\n", "fatal: cannot remove a locked working tree")]
    [TestCase(128, false, "fatal: 'feature' is not a working tree\n", "fatal: 'feature' is not a working tree")]
    [TestCase(255, true, "", "")]
    public void TryRemoveWorktreeUnlessRefused_should_keep_the_directory_if_git_refuses_or_still_lists_it(int exitCode, bool isListed, string error, string expectedErrorMessage)
    {
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable);
        string worktreePath = CreateTemporaryWorktreeDirectory();
        module.GetWorktrees().Returns(isListed ? [new GitWorktree(worktreePath, GitWorktreeHeadType.Branch, Sha1: null, "branch", IsDeleted: false)] : []);

        try
        {
            using (executable.StageOutput($"worktree remove --force \"{worktreePath.ToPosixPath()}\"", "", exitCode: exitCode, error: error))
            {
                bool removed = module.TryRemoveWorktreeUnlessRefused(worktreePath, out string? errorMessage);

                removed.Should().BeFalse();
                errorMessage.Should().Be(expectedErrorMessage);
                Directory.Exists(worktreePath).Should().BeTrue();
            }

            executable.Verify();
        }
        finally
        {
            DeleteTemporaryWorktreeDirectory(worktreePath);
        }
    }

    [Test]
    public void TryRemoveWorktreeUnlessRefused_should_delete_what_git_left_without_pruning()
    {
        // git removed the administrative files, but failed to delete the directory. Any other git command would fail the test.
        MockExecutable executable = new();
        IGitModule module = CreateModule(executable);
        string worktreePath = CreateTemporaryWorktreeDirectory();
        module.GetWorktrees().Returns([]);

        try
        {
            using (executable.StageOutput($"worktree remove --force \"{worktreePath.ToPosixPath()}\"", "", exitCode: 255, error: "error: failed to delete"))
            {
                bool removed = module.TryRemoveWorktreeUnlessRefused(worktreePath, out string? errorMessage);

                removed.Should().BeTrue();
                errorMessage.Should().BeNull();
                Directory.Exists(worktreePath).Should().BeFalse();
            }

            executable.Verify();
        }
        finally
        {
            DeleteTemporaryWorktreeDirectory(worktreePath);
        }
    }

    [Test]
    public void TryRemoveWorktreeUnlessRefused_should_keep_a_locked_worktree_and_the_missing_ones()
    {
        // Runs git, since telling a refusal from a directory which was deleted only in part depends on it.
        using ReferenceRepository repository = new();
        IGitModule module = repository.Module;
        string directory = Path.Combine(Path.GetTempPath(), $"ge-worktrees-{Guid.NewGuid():N}");
        string locked = Path.Combine(directory, "locked");
        string busy = Path.Combine(directory, "busy");
        string offline = Path.Combine(directory, "offline");

        try
        {
            foreach (string path in new[] { locked, busy, offline })
            {
                module.GitExecutable.GetOutput($"worktree add --detach {path.ToPosixPath().Quote()}");
            }

            File.WriteAllText(Path.Combine(locked, "marker"), "");
            module.GitExecutable.GetOutput($"worktree lock --reason \"agent working\" {locked.ToPosixPath().Quote()}");
            Directory.Move(offline, $"{offline}-saved");

            module.TryRemoveWorktreeUnlessRefused(locked, out string? lockedError).Should().BeFalse();
            lockedError.Should().Contain("agent working");
            File.Exists(Path.Combine(locked, "marker")).Should().BeTrue();

            using (new FileStream(Path.Combine(busy, "open.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                module.TryRemoveWorktreeUnlessRefused(busy, out string? busyError).Should().BeFalse();
                busyError.Should().Contain("open.txt");
            }

            module.GetWorktrees().Skip(1).Select(worktree => Path.GetFileName(worktree.Path)).Should().BeEquivalentTo("locked", "offline");
        }
        finally
        {
            DeleteTemporaryWorktreeDirectory(directory);
        }
    }

    private static IGitModule CreateModule(MockExecutable executable, string? wslDistro = null)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(executable);
        module.GetPathForGitExecution(Arg.Any<string?>()).Returns(callInfo => PathUtil.GetPathForGitExecution(callInfo.Arg<string?>(), wslDistro));
        return module;
    }

    private static string CreateTemporaryWorktreeDirectory()
    {
        string worktreePath = Path.Combine(Path.GetTempPath(), $"ge-worktree-{Guid.NewGuid():N}");
        Directory.CreateDirectory(worktreePath);
        File.WriteAllText(Path.Combine(worktreePath, ".git"), "gitdir: elsewhere");
        return worktreePath;
    }

    private static void DeleteTemporaryWorktreeDirectory(string worktreePath)
    {
        if (Directory.Exists(worktreePath))
        {
            Directory.Delete(worktreePath, recursive: true);
        }
    }
}
