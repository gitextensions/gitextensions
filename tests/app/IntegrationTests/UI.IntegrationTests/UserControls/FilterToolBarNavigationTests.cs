using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.UITests;
using GitUI;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;

namespace UITests.UserControls;

[Apartment(ApartmentState.STA)]
public sealed class FilterToolBarNavigationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void UpdateBranchFilterItems_should_discard_an_obsolete_ref_list(bool switchRepository)
    {
        const string oldBranch = "only-in-old-list";
        const string newBranch = "only-in-new-list";
        IGitModule first = Substitute.For<IGitModule>();
        IGitModule second = Substitute.For<IGitModule>();
        first.IsValidGitWorkingDir().Returns(true);
        second.IsValidGitWorkingDir().Returns(true);
        ICurrentGitModuleProvider provider = Substitute.For<ICurrentGitModuleProvider>();
        provider.Get().Returns(first);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();

        UITest.RunControl(form =>
        {
            FilterToolBar toolbar = new();
            toolbar.Bind(provider, Substitute.For<IRevisionGridFilter>());
            form.Controls.Add(toolbar);
            return toolbar;
        }, async toolbar =>
        {
            ToolStripComboBox dropdown = toolbar.GetTestAccessor().tscboBranchFilter;
            toolbar.RefreshRevisionFunction(_ =>
            {
                started.TrySetResult();
                if (!release.Wait(AsyncTestHelper.UnexpectedTimeout))
                {
                    throw new TimeoutException("The obsolete branch lookup was not released.");
                }

                return [new GitRef(first, ObjectId.Random(), GitRefName.GetFullBranchName(oldBranch))];
            });

            try
            {
                dropdown.DroppedDown = true;
                await started.Task.WaitAsync(AsyncTestHelper.UnexpectedTimeout);
                if (switchRepository)
                {
                    provider.Get().Returns(second);
                }
                else
                {
                    toolbar.RefreshRevisionFunction(GetNewRefs);
                }
            }
            finally
            {
                release.Set();
            }

            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            dropdown.Items.Cast<string>().Should().BeEmpty();
            dropdown.AutoCompleteCustomSource.Cast<string>().Should().BeEmpty();

            dropdown.DroppedDown = false;
            toolbar.RefreshRevisionFunction(GetNewRefs);
            dropdown.DroppedDown = true;
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            dropdown.Items.Cast<string>().Should().Equal(newBranch);
            dropdown.AutoCompleteCustomSource.Cast<string>().Should().Equal(newBranch);
        });

        return;

        IReadOnlyList<IGitRef> GetNewRefs(RefsFilter filter) =>
            [new GitRef(switchRepository ? second : first, ObjectId.Random(), GitRefName.GetFullBranchName(newBranch))];
    }
}
