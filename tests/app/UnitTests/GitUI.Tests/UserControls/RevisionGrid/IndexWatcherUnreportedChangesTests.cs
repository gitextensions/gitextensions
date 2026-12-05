using GitUI.UserControls.RevisionGrid;

namespace GitUITests.UserControls.RevisionGrid;

[TestFixture]
public sealed class IndexWatcherUnreportedChangesTests
{
    private static readonly DateTime _past = DateTime.UtcNow.AddHours(-1);
    private string _gitDir = null!;

    [SetUp]
    public void SetUp()
    {
        _gitDir = Path.Join(Path.GetTempPath(), "GitExtensionsTests", Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Join(_gitDir, "refs", "heads", "feature"));
        Directory.CreateDirectory(Path.Join(_gitDir, "refs", "tags"));
        File.WriteAllText(Path.Join(_gitDir, "index"), "");
        File.WriteAllText(Path.Join(_gitDir, "HEAD"), "ref: refs/heads/master");
        File.WriteAllText(Path.Join(_gitDir, "packed-refs"), "");
        File.WriteAllText(Path.Join(_gitDir, "refs", "heads", "feature", "branch"), "");
        Directory.CreateDirectory(Path.Join(_gitDir, "worktrees", "wt1", "logs"));
        File.WriteAllText(Path.Join(_gitDir, "worktrees", "wt1", "HEAD"), "ref: refs/heads/other");
        File.WriteAllText(Path.Join(_gitDir, "worktrees", "wt1", "gitdir"), "");
        File.WriteAllText(Path.Join(_gitDir, "worktrees", "wt1", "locked"), "");
        File.WriteAllText(Path.Join(_gitDir, "worktrees", "wt1", "index"), "");
        File.WriteAllText(Path.Join(_gitDir, "worktrees", "wt1", "logs", "HEAD"), "");

        foreach (string file in Directory.EnumerateFiles(_gitDir, "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, _past);
        }

        foreach (string directory in Directory.EnumerateDirectories(_gitDir, "*", SearchOption.AllDirectories))
        {
            Directory.SetLastWriteTimeUtc(directory, _past);
        }
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_gitDir, recursive: true);
    }

    [Test]
    public void HasChangedSince_should_return_false_if_nothing_changed()
    {
        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeFalse();
    }

    [TestCase("index")]
    [TestCase("HEAD")]
    [TestCase("packed-refs")]
    public void HasChangedSince_should_return_true_if_file_changed(string fileName)
    {
        File.SetLastWriteTimeUtc(Path.Join(_gitDir, fileName), _past.AddMinutes(2));

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeTrue();
    }

    [TestCase("refs")]
    [TestCase("refs/tags")]
    [TestCase("refs/heads/feature")]
    public void HasChangedSince_should_return_true_if_refs_directory_changed(string directory)
    {
        Directory.SetLastWriteTimeUtc(Path.Join(_gitDir, directory), _past.AddMinutes(2));

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeTrue();
    }

    [TestCase("worktrees/wt1/HEAD")]
    [TestCase("worktrees/wt1/locked")]
    [TestCase("worktrees/wt1/gitdir")]
    public void HasChangedSince_should_return_true_if_worktree_file_changed(string fileName)
    {
        File.SetLastWriteTimeUtc(Path.Join(_gitDir, fileName), _past.AddMinutes(2));

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeTrue();
    }

    [Test]
    public void HasChangedSince_should_return_true_if_worktree_added_or_removed()
    {
        Directory.SetLastWriteTimeUtc(Path.Join(_gitDir, "worktrees"), _past.AddMinutes(2));

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeTrue();
    }

    [Test]
    public void HasChangedSince_should_return_false_if_worktree_used()
    {
        Directory.SetLastWriteTimeUtc(Path.Join(_gitDir, "worktrees", "wt1"), _past.AddMinutes(2));
        File.SetLastWriteTimeUtc(Path.Join(_gitDir, "worktrees", "wt1", "index"), _past.AddMinutes(2));
        File.SetLastWriteTimeUtc(Path.Join(_gitDir, "worktrees", "wt1", "logs", "HEAD"), _past.AddMinutes(2));
        Directory.SetLastWriteTimeUtc(Path.Join(_gitDir, "worktrees", "wt1", "logs"), _past.AddMinutes(2));

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeFalse();
    }

    [TestCase(false, false)]
    [TestCase(true, true)]
    public void HasChangedSince_should_return_whether_worktrees_directory_existed_if_missing(bool worktreesExisted, bool expected)
    {
        Directory.Delete(Path.Join(_gitDir, "worktrees"), recursive: true);
        Directory.SetLastWriteTimeUtc(_gitDir, _past);

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1), worktreesExisted).Should().Be(expected);
    }

    [Test]
    public void HasChangedSince_should_return_true_if_main_worktree_HEAD_changed_while_linked_worktree_is_open()
    {
        File.SetLastWriteTimeUtc(Path.Join(_gitDir, "HEAD"), _past.AddMinutes(2));

        IndexWatcher.TestAccessor.HasChangedSince(Path.Join(_gitDir, "worktrees", "wt1"), _gitDir, _past.AddMinutes(1)).Should().BeTrue();
    }

    [Test]
    public void HasChangedSince_should_return_true_if_loose_ref_updated_by_rename()
    {
        string refPath = Path.Join(_gitDir, "refs", "heads", "feature", "branch");
        File.WriteAllText($"{refPath}.lock", "");
        File.Move($"{refPath}.lock", refPath, overwrite: true);

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeTrue();
    }

    [Test]
    public void HasChangedSince_should_return_false_if_refs_directory_missing()
    {
        Directory.Delete(Path.Join(_gitDir, "refs"), recursive: true);

        IndexWatcher.TestAccessor.HasChangedSince(_gitDir, _gitDir, _past.AddMinutes(1)).Should().BeFalse();
    }
}
