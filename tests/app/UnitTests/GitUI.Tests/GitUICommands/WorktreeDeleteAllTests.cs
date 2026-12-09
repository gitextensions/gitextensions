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
    public void GetWorktreesToRemove_should_refuse_a_worktree_locked_after_the_tree_was_loaded()
    {
        GitWorktree[] worktrees =
        [
            Worktree(@"C:\repos\project.worktrees\agent\one"),
            Worktree(@"C:\repos\project.worktrees\agent\locked") with { IsLocked = true },
            Worktree(@"C:\repos\project.worktrees\agent\reason") with { IsLocked = true, LockReason = "in use" },
        ];

        (List<string> toRemove, List<string> failures) = GitUICommands.TestAccessor.GetWorktreesToRemove(
            [@"C:\repos\project.worktrees\agent\one", @"C:\repos\project.worktrees\agent\locked", @"C:\repos\project.worktrees\agent\reason"],
            worktrees);

        toRemove.Should().Equal(@"C:\repos\project.worktrees\agent\one");
        failures.Should().BeEquivalentTo(
            $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, @"C:\repos\project.worktrees\agent\locked")}\n{TranslatedStrings.WorktreeLocked}",
            $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, @"C:\repos\project.worktrees\agent\reason")}\n{string.Format(TranslatedStrings.WorktreeLockedWithReason, "in use")}");
    }

    [Test]
    public void GetWorktreesToRemove_should_remove_nested_worktrees_first()
    {
        string[] toDelete = [@"C:\wt\outer", @"C:\wt\outer\inner", @"C:\wt\other", @"C:\wt\outer\inner\deepest"];

        (List<string> toRemove, List<string> failures) = GitUICommands.TestAccessor.GetWorktreesToRemove(toDelete, [.. toDelete.Select(Worktree)]);

        toRemove.Should().Equal(@"C:\wt\outer\inner\deepest", @"C:\wt\outer\inner", @"C:\wt\outer", @"C:\wt\other");
        failures.Should().BeEmpty();
    }

    [Test]
    public void GetWorktreesToRemove_should_refuse_a_worktree_containing_one_which_is_not_removed()
    {
        // "locked" was locked after the tree was loaded, "current" is the current worktree
        // and "added" was added outside the app since.
        GitWorktree[] worktrees =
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
        ];

        (List<string> toRemove, List<string> failures) = GitUICommands.TestAccessor.GetWorktreesToRemove(
            [@"C:\wt\a", @"C:\wt\a\locked", @"C:\wt\b", @"C:\wt\c", @"C:\wt\d", @"C:\wt\e", @"C:\wt\e\removed"],
            worktrees);

        toRemove.Should().BeEquivalentTo(@"C:\wt\d", @"C:\wt\e\removed", @"C:\wt\e");
        failures.Should().BeEquivalentTo(
            $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, @"C:\wt\a\locked")}\n{TranslatedStrings.WorktreeLocked}",
            Contains(@"C:\wt\a", @"C:\wt\a\locked"),
            Contains(@"C:\wt\b", @"C:\wt\b\current"),
            Contains(@"C:\wt\c", @"C:\wt\c\added"));
    }

    [Test]
    public void GetWorktreesToRemove_should_ignore_case_when_protecting_a_nested_worktree()
    {
        // Worktrees added from different shells can be listed with a different drive letter case.
        GitWorktree[] worktrees = [Worktree(@"C:\wt\outer"), Worktree(@"c:\wt\outer\inner") with { IsLocked = true }];

        (List<string> toRemove, List<string> failures) = GitUICommands.TestAccessor.GetWorktreesToRemove([@"C:\wt\outer"], worktrees);

        toRemove.Should().BeEmpty();
        failures.Should().Equal(Contains(@"C:\wt\outer", @"c:\wt\outer\inner"));
    }

    [Test]
    public void GetWorktreesToRemove_should_refuse_a_worktree_git_no_longer_lists_or_lists_as_main()
    {
        // E.g. git failed and listed nothing, or the worktree was pruned and its directory reused.
        (List<string> toRemove, List<string> failures) = GitUICommands.TestAccessor.GetWorktreesToRemove(
            [@"C:\wt\gone", @"C:\wt\main"],
            [Worktree(@"C:\wt\main") with { IsMain = true }]);

        toRemove.Should().BeEmpty();
        failures.Should().BeEquivalentTo(
            $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, @"C:\wt\gone")}\n{TranslatedStrings.WorktreeNotListed}",
            $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, @"C:\wt\main")}\n{string.Format(TranslatedStrings.WorktreeKeptMain, @"C:\wt\main")}");
    }

    private static string Contains(string worktree, string inner)
        => $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, worktree)}\n{string.Format(TranslatedStrings.WorktreeKeptContains, worktree, inner)}";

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
