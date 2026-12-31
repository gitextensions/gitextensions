using System.ComponentModel.Design;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class BrowseStashCountTests
{
    [Test]
    public Task FormBrowse_stash_button_should_keep_the_latest_count_request()
        => DedicatedHeadlessTestSession.RunAsync(() => VerifyStashCountAsync(hideCount: false));

    [Test]
    public Task FormBrowse_stash_button_should_ignore_a_pending_count_when_hidden()
        => DedicatedHeadlessTestSession.RunAsync(() => VerifyStashCountAsync(hideCount: true));

    private static async Task VerifyStashCountAsync(bool hideCount)
    {
        // The ordinary headless dispatcher runs on a pool thread, where switching to the pool can complete inline.
        using JoinableTaskContextTestScope context = new();
        using AppSettingsTestScope settings = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        AppSettings.ShowStashCount.Value = true;
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetDirectoryName(settings.WindowPositionPath)!);
        bool repositoryIsValid = false;
        module.IsValidGitWorkingDir().Returns(_ => repositoryIsValid);
        using CancellationTokenSource deadline = new(TestTimeouts.Operation);
        using ManualResetEventSlim releaseFirstCount = new();
        TaskCompletionSource<bool> firstCountStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requestCount = 0;
        bool firstCountReturned = false;
        module.GetStashes(noLocks: true).Returns(_ =>
        {
            if (Interlocked.Increment(ref requestCount) == 1)
            {
                bool onUiThread = Dispatcher.UIThread.CheckAccess();
                firstCountStarted.TrySetResult(onUiThread);
                if (!onUiThread)
                {
                    releaseFirstCount.Wait(deadline.Token);
                }

                firstCountReturned = true;
                return new[] { new GitStash(0, "old") };
            }

            return new[] { new GitStash(0, "current"), new GitStash(1, "previous") };
        });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
        commands.GetService(Arg.Any<Type>()).Returns(call => services.GetService(call.Arg<Type>()));
        using FormBrowse form = new(commands, new BrowseArguments());
        IconSplitButton stash = form.FindControl<IconSplitButton>("toolStripSplitStash")!;
        repositoryIsValid = true;

        try
        {
            form.stashToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            (await firstCountStarted.Task.WaitAsync(deadline.Token)).Should().BeFalse();
            AppSettings.ShowStashCount.Value = !hideCount;
            form.stashToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!hideCount)
            {
                while (!Equals(stash.Content, "(2)"))
                {
                    await Task.Delay(10, deadline.Token);
                }

                stash.Content.Should().Be("(2)");
            }
        }
        finally
        {
            releaseFirstCount.Set();
        }

        await form.JoinLoadOperationsForTestAsync(deadline.Token);
        firstCountReturned.Should().BeTrue();
        stash.Content.Should().Be(hideCount ? string.Empty : "(2)");
        stash.Classes.Contains("gitextensions-icon-only").Should().Be(hideCount);
    }
}
