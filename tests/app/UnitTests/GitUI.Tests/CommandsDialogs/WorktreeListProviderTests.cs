using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using NSubstitute;

namespace GitUITests.CommandsDialogs;
public sealed class WorktreeListProviderTests
{
    [Test]
    public async Task GetWorktreesAsync_should_reuse_the_current_fetch_for_the_same_module()
    {
        int callCount = 0;
        IGitModule module = Substitute.For<IGitModule>();
        module.GetWorktrees().Returns(_ =>
        {
            callCount++;
            return new[] { Worktree("a") };
        });

        WorktreeListProvider provider = new(() => module);

        Task<IReadOnlyList<GitWorktree>> first = provider.GetWorktreesAsync();
        Task<IReadOnlyList<GitWorktree>> second = provider.GetWorktreesAsync();

        ReferenceEquals(first, second).Should().BeTrue();

        IReadOnlyList<GitWorktree> result = await first;

        result.Should().ContainSingle();
        callCount.Should().Be(1);
    }

    [Test]
    public async Task StartFetch_should_publish_the_newest_list_when_the_older_fetch_is_slower()
    {
        ManualResetEventSlim firstCallGate = new(false);
        int call = 0;
        IGitModule module = Substitute.For<IGitModule>();
        module.GetWorktrees().Returns(_ =>
        {
            int n = Interlocked.Increment(ref call);
            if (n == 1)
            {
                // Hold the first (older) fetch so the second (newer) one supersedes it.
                firstCallGate.Wait();
            }

            return new[] { Worktree($"worktree-{n}") };
        });

        WorktreeListProvider provider = new(() => module);

        provider.StartFetch();
        await Task.Delay(300);
        provider.StartFetch();
        firstCallGate.Set();
        await Task.Delay(1000);

        // The newer (second) fetch's list is what is published, not the older one's.
        provider.Worktrees.Should().ContainSingle(w => w.Path == "worktree-2");
    }

    [Test]
    public async Task StartFetch_should_skip_a_fetch_superseded_while_still_queued()
    {
        ManualResetEventSlim firstCallGate = new(false);
        int call = 0;
        IGitModule module = Substitute.For<IGitModule>();
        module.GetWorktrees().Returns(_ =>
        {
            int n = Interlocked.Increment(ref call);
            if (n == 1)
            {
                // Hold the first fetch so the second and third queue behind it.
                firstCallGate.Wait();
            }

            return new[] { Worktree($"worktree-{n}") };
        });

        WorktreeListProvider provider = new(() => module);

        provider.StartFetch();
        await Task.Delay(300);
        provider.StartFetch();
        provider.StartFetch();
        firstCallGate.Set();
        await Task.Delay(1000);

        // Only the first and the last fetch run; the middle one is skipped.
        call.Should().Be(2);
        provider.Worktrees.Should().ContainSingle(w => w.Path == "worktree-2");
    }

    [Test]
    public async Task Reset_should_clear_the_cached_list()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetWorktrees().Returns(new[] { Worktree("a"), Worktree("b") });

        WorktreeListProvider provider = new(() => module);

        await provider.GetWorktreesAsync();
        provider.Worktrees.Should().HaveCount(2);

        provider.Reset();

        provider.Worktrees.Should().BeEmpty();
    }

    [Test]
    public async Task StartFetch_should_not_publish_a_stale_list_after_the_module_changes()
    {
        IGitModule module1 = Substitute.For<IGitModule>();
        IGitModule module2 = Substitute.For<IGitModule>();
        IGitModule current = module1;
        ManualResetEventSlim gate = new(false);
        module1.GetWorktrees().Returns(_ =>
        {
            gate.Wait();
            return new[] { Worktree("repo1") };
        });
        module2.GetWorktrees().Returns(new[] { Worktree("repo2") });

        WorktreeListProvider provider = new(() => current);

        provider.StartFetch();
        await Task.Delay(300);
        current = module2;
        provider.Reset();
        gate.Set();
        await Task.Delay(1000);

        // The previous repository's list must not be published after the switch.
        provider.Worktrees.Should().BeEmpty();
    }

    private static GitWorktree Worktree(string path)
        => new(path, GitWorktreeHeadType.Branch, null, "master", IsDeleted: false);
}
