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
        (IGitModule module, ManualResetEventSlim gate, ManualResetEventSlim firstFetchStarted, _) = CreateGatedWorktreeModule();
        WorktreeListProvider provider = new(() => module);

        try
        {
            _ = provider.StartFetch();
            // Wait until the first fetch has started (and is blocked on the gate) before
            // superseding it, so the second fetch queues behind it.
            await WaitForSignal(firstFetchStarted);
            Task<IReadOnlyList<GitWorktree>> latest = provider.StartFetch();
            gate.Set();
            await latest;
        }
        finally
        {
            gate.Set();
        }

        // The newer (second) fetch's list is what is published, not the older one's.
        provider.Worktrees.Should().ContainSingle(w => w.Path == "worktree-2");
    }

    [Test]
    public async Task StartFetch_should_skip_a_fetch_superseded_while_still_queued()
    {
        (IGitModule module, ManualResetEventSlim gate, ManualResetEventSlim firstFetchStarted, Func<int> callCount) = CreateGatedWorktreeModule();
        WorktreeListProvider provider = new(() => module);

        try
        {
            _ = provider.StartFetch();
            await WaitForSignal(firstFetchStarted);
            _ = provider.StartFetch();
            Task<IReadOnlyList<GitWorktree>> latest = provider.StartFetch();
            gate.Set();
            await latest;
        }
        finally
        {
            gate.Set();
        }

        // Only the first and the last fetch run; the middle one is skipped.
        callCount().Should().Be(2);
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
        ManualResetEventSlim fetchStarted = new(false);
        module1.GetWorktrees().Returns(_ =>
        {
            fetchStarted.Set();
            gate.Wait();
            return new[] { Worktree("repo1") };
        });
        module2.GetWorktrees().Returns(new[] { Worktree("repo2") });

        WorktreeListProvider provider = new(() => current);

        Task<IReadOnlyList<GitWorktree>> first = provider.StartFetch();
        try
        {
            await WaitForSignal(fetchStarted);
            current = module2;
            provider.Reset();
        }
        finally
        {
            gate.Set();
        }

        await first;

        // The previous repository's list must not be published after the switch.
        provider.Worktrees.Should().BeEmpty();
    }

    [Test]
    public async Task StartFetch_should_publish_a_completed_list_while_a_same_repo_refresh_is_pending()
    {
        using ManualResetEventSlim firstStarted = new(false);
        using ManualResetEventSlim firstGate = new(false);
        using ManualResetEventSlim secondGate = new(false);
        int callCount = 0;
        IGitModule module = Substitute.For<IGitModule>();
        module.GetWorktrees().Returns(_ =>
        {
            int n = Interlocked.Increment(ref callCount);
            if (n == 1)
            {
                firstStarted.Set();
                firstGate.Wait();
            }
            else
            {
                secondGate.Wait();
            }

            return new[] { Worktree($"worktree-{n}") };
        });

        using WorktreeListProvider provider = new(() => module);
        Task<IReadOnlyList<GitWorktree>> first = provider.StartFetch();
        Task<IReadOnlyList<GitWorktree>>? second = null;

        try
        {
            await WaitForSignal(firstStarted);
            second = provider.StartFetch();
            firstGate.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(5));

            // The first fetch's list is published even though the second one is still pending.
            provider.Worktrees.Should().ContainSingle(w => w.Path == "worktree-1");
        }
        finally
        {
            firstGate.Set();
            secondGate.Set();
            await first;
            if (second is not null)
            {
                await second;
            }
        }

        provider.Worktrees.Should().ContainSingle(w => w.Path == "worktree-2");
    }

    // A module whose first `GetWorktrees()` call blocks on `gate` until it is set, so a
    // started fetch can be held back while a newer fetch queues behind it; `firstFetchStarted`
    // is set when the first call enters (before it blocks), and `callCount` reports how many
    // fetches actually ran.
    private static (IGitModule Module, ManualResetEventSlim Gate, ManualResetEventSlim FirstFetchStarted, Func<int> CallCount) CreateGatedWorktreeModule()
    {
        ManualResetEventSlim gate = new(false);
        ManualResetEventSlim firstFetchStarted = new(false);
        int call = 0;
        IGitModule module = Substitute.For<IGitModule>();
        module.GetWorktrees().Returns(_ =>
        {
            int n = Interlocked.Increment(ref call);
            if (n == 1)
            {
                firstFetchStarted.Set();
                gate.Wait();
            }

            return new[] { Worktree($"worktree-{n}") };
        });

        return (module, gate, firstFetchStarted, () => Volatile.Read(ref call));
    }

    // Waits for the signal, failing the test instead of hanging if it never comes.
    private static async Task WaitForSignal(ManualResetEventSlim signal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.Run(() => signal.Wait(timeout.Token));
    }

    private static GitWorktree Worktree(string path)
        => new(path, GitWorktreeHeadType.Branch, null, "master", IsDeleted: false);
}
