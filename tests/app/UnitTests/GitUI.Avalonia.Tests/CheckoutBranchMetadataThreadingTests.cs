using Avalonia.Controls;
using Avalonia.Threading;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class CheckoutBranchMetadataThreadingTests
{
    [Test]
    public async Task Checkout_branch_status_should_follow_the_latest_selection()
        => await DedicatedHeadlessTestSession.RunAsync(() => VerifyCheckoutBranchStatusAsync(closeDuringLookup: false));

    [Test]
    public async Task Checkout_branch_status_should_ignore_a_result_after_closing()
        => await DedicatedHeadlessTestSession.RunAsync(() => VerifyCheckoutBranchStatusAsync(closeDuringLookup: true));

    private static async Task VerifyCheckoutBranchStatusAsync(bool closeDuringLookup)
    {
        using JoinableTaskContextTestScope threading = new();
        (IGitUICommands commands, IGitModule module) = CheckoutBranchTests.CreateCommands("main", "feature");
        ObjectId firstCheckout = ObjectId.Parse(new string('a', 40));
        ObjectId currentCheckout = ObjectId.Parse(new string('b', 40));
        module.GetCurrentCheckout().Returns(firstCheckout);
        TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim finishLookup = new();
        bool lookupReleased = false;
        module.GetCommitCountString(firstCheckout, "feature").Returns(_ =>
        {
            started.TrySetResult(Dispatcher.UIThread.CheckAccess());
            lookupReleased = finishLookup.Wait(TestTimeouts.Operation);
            return "Previous branch count";
        });
        module.GetCommitCountString(currentCheckout, "feature").Returns("Current branch count");
        using FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
        ComboBox branches = form.FindControl<ComboBox>("Branches")!;
        TextBlock changes = form.FindControl<TextBlock>("lbChanges")!;
        using CancellationTokenSource deadline = new(TestTimeouts.Operation);
        form.Show();
        try
        {
            branches.SelectedItem = "feature";
            (await started.Task.WaitAsync(deadline.Token)).Should().BeFalse();

            if (closeDuringLookup)
            {
                form.Close();
            }
            else
            {
                module.GetCurrentCheckout().Returns(currentCheckout);
                branches.SelectedItem = "main";
                Dispatcher.UIThread.RunJobs();
                branches.SelectedItem = "feature";
                while (changes.Text != "Current branch count")
                {
                    await Task.Delay(10, deadline.Token);
                }
            }

            finishLookup.Set();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            lookupReleased.Should().BeTrue();
            changes.Text.Should().Be(closeDuringLookup ? string.Empty : "Current branch count");
        }
        finally
        {
            finishLookup.Set();
            form.Close();
        }
    }
}
