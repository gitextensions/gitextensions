using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

[TestFixture]
public sealed class WorktreeListProviderTests
{
    [Test]
    public async Task GetWorktreesAsync_should_cache_real_checkout_state_and_reset_for_another_repository()
    {
        const string branch = "topic";
        const string reason = "offline checkout";
        using GitModuleTestHelper repository = new("worktree-provider");
        GitModule current = repository.Module;
        current.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "initial" }).Should().BeTrue();
        using WorktreeListProvider provider = new(() => current);
        IReadOnlyList<GitWorktree> initial = await provider.StartFetch();
        initial.Should().ContainSingle().Subject.IsMain.Should().BeTrue();

        string linked = Path.Combine(repository.TemporaryPath, "linked checkout");
        current.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--quiet", "-b", branch, "--", linked.Quote() }).Should().BeTrue();
        current.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "lock", "--reason", reason.Quote(), "--", linked.Quote() }).Should().BeTrue();
        (await provider.GetWorktreesAsync()).Should().BeSameAs(initial);
        IReadOnlyList<GitWorktree> refreshed = await provider.RefreshWorktreesAsync();
        provider.Worktrees.Should().BeSameAs(refreshed);
        refreshed.Should().HaveCount(2);
        refreshed[0].Should().Be(initial[0]);
        GitWorktree checkout = refreshed[1];
        checkout.Path.Should().Be(linked);
        checkout.Branch.Should().Be(branch);
        checkout.IsMain.Should().BeFalse();
        checkout.IsDeleted.Should().BeFalse();
        checkout.IsLocked.Should().BeTrue();
        checkout.LockReason.Should().Be(reason);

        current.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "unlock", "--", linked.Quote() }).Should().BeTrue();
        TestDirectory.Delete(linked);
        GitWorktree missing = (await provider.RefreshWorktreesAsync()).Single(worktree => worktree.Path == linked);
        missing.IsDeleted.Should().BeTrue();
        missing.IsPrunable.Should().BeTrue();
        missing.IsLocked.Should().BeFalse();

        using GitModuleTestHelper replacement = new("other-repository");
        current = replacement.Module;
        provider.Reset();
        provider.Worktrees.Should().BeEmpty();
        GitWorktree other = (await provider.GetWorktreesAsync()).Should().ContainSingle().Subject;
        other.Path.Should().Be(Path.TrimEndingDirectorySeparator(current.WorkingDir));
        other.IsMain.Should().BeTrue();
        provider.Worktrees.Should().Equal(other);
    }
}
