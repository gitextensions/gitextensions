using GitExtensions.Extensibility.Git;
using GitUI;

namespace GitUITests.GitUICommandsTests;

public sealed class WorktreeDeleteAllTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory().FullName;
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void KeepProtectedWorktrees_should_keep_the_main_worktree_and_the_current_worktree_found_by_its_id()
    {
        string gitDir = Path.Combine(_tempDir, "project", ".git");
        Directory.CreateDirectory(gitDir);
        string main = Path.Combine(_tempDir, "project");
        string current = CreateLinkedWorktree("current", Path.Combine(gitDir, "worktrees", "current"));
        string other = CreateLinkedWorktree("other", Path.Combine(gitDir, "worktrees", "other"));

        // Opened through a junction, the git directory of the current worktree is not the path git uses,
        // e.g. where its ".git" file holds a relative path. Its id, the last folder, is the same.
        (List<string> toDelete, List<string> kept) = GitUICommands.TestAccessor.KeepProtectedWorktrees(
            [main, current, other],
            ["earlier (locked)"],
            Path.Combine(_tempDir, "junction", "project", ".git", "worktrees", "current") + Path.DirectorySeparatorChar,
            gitDir + Path.DirectorySeparatorChar);

        toDelete.Should().Equal(other);
        kept.Should().Equal(
            "earlier (locked)",
            string.Format(TranslatedStrings.WorktreeKeptMain, main),
            string.Format(TranslatedStrings.WorktreeKeptCurrent, current));
    }

    [Test]
    public void KeepProtectedWorktrees_should_find_a_worktree_whose_git_file_holds_a_relative_path()
    {
        string gitDir = Path.Combine(_tempDir, "project", ".git");
        string worktree = CreateLinkedWorktree("relative", Path.Combine(gitDir, "worktrees", "relative"), "../../project/.git/worktrees/relative");

        (List<string> toDelete, List<string> kept) = GitUICommands.TestAccessor.KeepProtectedWorktrees(
            [worktree], [], Path.Combine(gitDir, "worktrees", "relative"), gitDir);

        toDelete.Should().BeEmpty();
        kept.Should().Equal(string.Format(TranslatedStrings.WorktreeKeptCurrent, worktree));
    }

    [Test]
    public void KeepProtectedWorktrees_should_keep_a_worktree_whose_git_file_does_not_point_into_this_repository()
    {
        // git refuses to remove it, and its directory would then be deleted.
        string gitDir = Path.Combine(_tempDir, "project", ".git");
        string one = CreateLinkedWorktree("one", Path.Combine(gitDir, "worktrees", "one"));
        string foreign = CreateLinkedWorktree("foreign", Path.Combine(_tempDir, "other", ".git", "worktrees", "foreign"));
        string noGitFile = Path.Combine(_tempDir, "project.worktrees", "no-git-file");
        Directory.CreateDirectory(noGitFile);

        (List<string> toDelete, List<string> kept) = GitUICommands.TestAccessor.KeepProtectedWorktrees(
            [one, foreign, noGitFile], [], Path.Combine(gitDir, "worktrees", "current"), gitDir);

        toDelete.Should().Equal(one);
        kept.Should().Equal(
            string.Format(TranslatedStrings.WorktreeKeptOtherRepository, foreign),
            string.Format(TranslatedStrings.WorktreeKeptOtherRepository, noGitFile));
    }

    [Test]
    public void KeepProtectedWorktrees_should_delete_the_others_when_the_main_worktree_is_current()
    {
        string gitDir = Path.Combine(_tempDir, "project", ".git");
        string worktree = CreateLinkedWorktree("one", Path.Combine(gitDir, "worktrees", "one"));

        (List<string> toDelete, List<string> kept) = GitUICommands.TestAccessor.KeepProtectedWorktrees([worktree], [], gitDir, gitDir);

        toDelete.Should().Equal(worktree);
        kept.Should().BeEmpty();
    }

    [TestCase(@"C:\wt\outer\inner", @"C:\wt\outer", true)]
    [TestCase(@"C:\wt\outer\inner", @"C:\wt\outer\", true)]
    [TestCase(@"C:\wt\outer/inner", @"C:\wt\outer", true)]
    [TestCase(@"c:\wt\outer\inner", @"C:\wt\outer", true)]
    [TestCase(@"C:\wt\outer-sibling", @"C:\wt\outer", false)]
    [TestCase(@"C:\wt\outer", @"C:\wt\outer", false)]
    [TestCase(@"C:\wt\outer\", @"C:\wt\outer", false)]
    [TestCase(@"D:\x", @"D:\", true)]
    [TestCase(@"D:\", @"D:\", false)]
    [TestCase(@"\\server\share\x", @"\\server\share", true)]
    [TestCase(@"\\server\share\x", @"\\server\share\", true)]
    [TestCase(@"\\server\shared\x", @"\\server\share", false)]
    public void IsInWorktreeDirectory_should_match_whole_folders_including_roots(string path, string directory, bool expected)
        => GitUICommands.IsInWorktreeDirectory(path, directory).Should().Be(expected);

    [Test]
    public void RemoveWorktrees_should_refuse_a_worktree_locked_after_the_tree_was_loaded()
    {
        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [@"C:\wt\agent\one", @"C:\wt\agent\locked", @"C:\wt\agent\reason"],
            [
                Worktree(@"C:\wt\agent\one"),
                Worktree(@"C:\wt\agent\locked") with { IsLocked = true },
                Worktree(@"C:\wt\agent\reason") with { IsLocked = true, LockReason = "in use" },
            ]);

        removed.Should().Equal(@"C:\wt\agent\one");
        failures.Should().BeEquivalentTo(
            Failure(@"C:\wt\agent\locked", TranslatedStrings.WorktreeLocked),
            Failure(@"C:\wt\agent\reason", string.Format(TranslatedStrings.WorktreeLockedWithReason, "in use")));
    }

    [Test]
    public void RemoveWorktrees_should_refuse_a_worktree_locked_or_missing_since_another_was_removed()
    {
        // Removing a large worktree takes a while.
        List<GitWorktree> worktrees = [Worktree(@"C:\wt\first-one"), Worktree(@"C:\wt\locked"), Worktree(@"D:\wt\gone")];

        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [.. worktrees.Select(worktree => worktree.Path)],
            worktrees,
            path =>
            {
                worktrees[0] = worktrees[0] with { IsLocked = true };
                worktrees[1] = worktrees[1] with { IsDeleted = true };
                return null;
            });

        removed.Should().Equal(@"C:\wt\first-one");
        failures.Should().Equal(
            Failure(@"C:\wt\locked", TranslatedStrings.WorktreeLocked),
            Failure(@"D:\wt\gone", TranslatedStrings.WorktreeMissing));
    }

    [Test]
    public void RemoveWorktrees_should_refuse_a_missing_worktree_but_not_the_one_around_it()
    {
        // E.g. its drive was unplugged while the confirmation was shown. The lock is shown first, as in the confirmation.
        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [@"D:\wt\locked", @"C:\wt\outer", @"C:\wt\outer\missing"],
            [
                Worktree(@"D:\wt\locked") with { IsDeleted = true, IsLocked = true },
                Worktree(@"C:\wt\outer"),
                Worktree(@"C:\wt\outer\missing") with { IsDeleted = true },
            ]);

        removed.Should().Equal(@"C:\wt\outer");
        failures.Should().BeEquivalentTo(
            Failure(@"D:\wt\locked", TranslatedStrings.WorktreeLocked),
            Failure(@"C:\wt\outer\missing", TranslatedStrings.WorktreeMissing));
    }

    [Test]
    public void RemoveWorktrees_should_remove_nested_worktrees_first()
    {
        string[] toDelete = [@"C:\wt\outer", @"C:\wt\outer\inner", @"C:\wt\other", @"C:\wt\outer\inner\deepest"];

        (List<string> removed, List<string> failures) = RemoveWorktrees(toDelete, [.. toDelete.Select(Worktree)]);

        removed.Should().Equal(@"C:\wt\outer\inner\deepest", @"C:\wt\outer\inner", @"C:\wt\outer", @"C:\wt\other");
        failures.Should().BeEmpty();
    }

    [Test]
    public void RemoveWorktrees_should_refuse_a_worktree_containing_one_which_is_kept()
    {
        // "locked" was locked after the tree was loaded, "current" is the current worktree
        // and "added" was added outside the app since.
        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [@"C:\wt\a", @"C:\wt\a\locked", @"C:\wt\b", @"C:\wt\c", @"C:\wt\d", @"C:\wt\e", @"C:\wt\e\removed"],
            [
                Worktree(@"C:\wt\project") with { IsMain = true },
                Worktree(@"C:\wt\a"),
                Worktree(@"C:\wt\a\locked") with { IsLocked = true },
                Worktree(@"C:\wt\b"),
                Worktree(@"C:\wt\b\current"),
                Worktree(@"C:\wt\c"),
                Worktree(@"C:\wt\c\added"),
                Worktree(@"C:\wt\d"),
                Worktree(@"C:\wt\d\missing") with { IsDeleted = true },
                Worktree(@"C:\wt\e"),
                Worktree(@"C:\wt\e\removed"),
            ]);

        removed.Should().BeEquivalentTo(@"C:\wt\d", @"C:\wt\e\removed", @"C:\wt\e");
        failures.Should().BeEquivalentTo(
            Failure(@"C:\wt\a\locked", TranslatedStrings.WorktreeLocked),
            Contains(@"C:\wt\a", @"C:\wt\a\locked"),
            Contains(@"C:\wt\b", @"C:\wt\b\current"),
            Contains(@"C:\wt\c", @"C:\wt\c\added"));
    }

    [TestCase("in use")]
    [TestCase("")]
    public void RemoveWorktrees_should_refuse_a_worktree_containing_one_which_failed(string errorMessage)
    {
        // git no longer lists a worktree which it removed only in part. The drive letter case can differ.
        List<GitWorktree> worktrees =
        [
            Worktree(@"c:\wt\outer\middle\inner"),
            Worktree(@"C:\wt\outer\sibling"),
            Worktree(@"C:\wt\outer\middle"),
            Worktree(@"C:\wt\outer-2"),
            Worktree(@"C:\wt\outer"),
        ];

        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [.. worktrees.Select(worktree => worktree.Path)],
            worktrees,
            path => path == @"c:\wt\outer\middle\inner" ? errorMessage : null);

        removed.Should().Equal(@"C:\wt\outer\sibling", @"C:\wt\outer-2");
        failures.Should().Equal(
            Failure(@"c:\wt\outer\middle\inner", errorMessage),
            Contains(@"C:\wt\outer\middle", @"c:\wt\outer\middle\inner"),
            Contains(@"C:\wt\outer", @"c:\wt\outer\middle\inner"));
    }

    [Test]
    public void RemoveWorktrees_should_remove_a_worktree_around_one_whose_directory_is_gone()
    {
        // "unlisted" was removed outside the app since, and only the administrative files of "partly" could not be removed.
        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [@"C:\wt\a", @"C:\wt\a\unlisted", @"C:\wt\b", @"C:\wt\b\partly"],
            [Worktree(@"C:\wt\a"), Worktree(@"C:\wt\b"), Worktree(@"C:\wt\b\partly")],
            path => path == @"C:\wt\b\partly" ? "prune failed" : null,
            gone: [@"C:\wt\a\unlisted", @"C:\wt\b\partly"]);

        removed.Should().BeEquivalentTo(@"C:\wt\a", @"C:\wt\b");
        failures.Should().BeEquivalentTo(
            Failure(@"C:\wt\a\unlisted", TranslatedStrings.WorktreeNotListed),
            Failure(@"C:\wt\b\partly", "prune failed"));
    }

    [Test]
    public void RemoveWorktrees_should_report_an_exception_and_go_on()
    {
        string[] toDelete = [@"C:\wt\outer\inner", @"C:\wt\outer", @"C:\wt\other"];

        (List<string> removed, List<string> failures) = RemoveWorktrees(
            toDelete,
            [.. toDelete.Select(Worktree)],
            path => path == @"C:\wt\outer\inner" ? throw new InvalidOperationException("git failed") : null);

        removed.Should().Equal(@"C:\wt\other");
        failures.Should().Equal(Failure(@"C:\wt\outer\inner", "git failed"), Contains(@"C:\wt\outer", @"C:\wt\outer\inner"));
    }

    [Test]
    public void RemoveWorktrees_should_remove_nothing_if_the_worktrees_cannot_be_read()
    {
        List<string> failures = GitUICommands.TestAccessor.RemoveWorktrees(
            [@"C:\wt\one"],
            () => throw new InvalidOperationException("git failed"),
            path => throw new AssertionException($"Must not remove {path}"),
            path => true);

        failures.Should().Equal(Failure(@"C:\wt\one", "git failed"));
    }

    [Test]
    public void RemoveWorktrees_should_ignore_case_when_protecting_a_nested_worktree()
    {
        // Worktrees added from different shells can be listed with a different drive letter case.
        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [@"C:\wt\outer"],
            [Worktree(@"C:\wt\outer"), Worktree(@"c:\wt\outer\inner") with { IsLocked = true }]);

        removed.Should().BeEmpty();
        failures.Should().Equal(Contains(@"C:\wt\outer", @"c:\wt\outer\inner"));
    }

    [Test]
    public void RemoveWorktrees_should_refuse_a_worktree_git_no_longer_lists_or_lists_as_main()
    {
        // E.g. the worktree was pruned and its directory reused.
        // The directory of one which is no longer listed must not be deleted with the worktree around it either.
        (List<string> removed, List<string> failures) = RemoveWorktrees(
            [@"C:\wt\gone", @"C:\wt\main", @"C:\wt\outer\unlisted", @"C:\wt\outer"],
            [Worktree(@"C:\wt\main") with { IsMain = true }, Worktree(@"C:\wt\outer")]);

        removed.Should().BeEmpty();
        failures.Should().BeEquivalentTo(
            Failure(@"C:\wt\gone", TranslatedStrings.WorktreeNotListed),
            Failure(@"C:\wt\main", string.Format(TranslatedStrings.WorktreeKeptMain, @"C:\wt\main")),
            Failure(@"C:\wt\outer\unlisted", TranslatedStrings.WorktreeNotListed),
            Contains(@"C:\wt\outer", @"C:\wt\outer\unlisted"));
    }

    /// <summary>
    ///  Removes the worktrees from the given list as git does, where a failed one is no longer listed either.
    /// </summary>
    /// <param name="gone">Paths whose directory does not exist afterwards, besides those of the missing worktrees.</param>
    private static (List<string> Removed, List<string> Failures) RemoveWorktrees(string[] toDelete, List<GitWorktree> worktrees, Func<string, string?>? tryRemove = null, string[]? gone = null)
    {
        List<string> removed = [];
        List<string> failures = GitUICommands.TestAccessor.RemoveWorktrees(
            toDelete,
            () => [.. worktrees],
            path =>
            {
                worktrees.RemoveAll(worktree => worktree.Path == path);
                string? errorMessage = tryRemove?.Invoke(path);
                if (errorMessage is null)
                {
                    removed.Add(path);
                }

                return errorMessage;
            },
            path => gone?.Contains(path) is not true && !worktrees.Any(worktree => worktree.Path == path && worktree.IsDeleted));

        return (removed, failures);
    }

    private static string Failure(string worktree, string reason)
        => $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, worktree)}\n{reason}";

    private static string Contains(string worktree, string inner)
        => Failure(worktree, string.Format(TranslatedStrings.WorktreeContainsNotDeleted, inner));

    private string CreateLinkedWorktree(string name, string gitDir, string? gitFileContent = null)
    {
        string path = Path.Combine(_tempDir, "project.worktrees", name);
        Directory.CreateDirectory(path);
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(path, ".git"), $"gitdir: {gitFileContent ?? gitDir.Replace('\\', '/')}\n");
        return path;
    }

    private static GitWorktree Worktree(string path)
        => new(path, GitWorktreeHeadType.Branch, Sha1: null, "branch", IsDeleted: false);
}
