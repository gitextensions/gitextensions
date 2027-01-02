using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs.WorktreeDialog;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public class FormCreateWorktreeTests
{
    [Test]
    public void Branches_should_be_displayed_without_refs_prefix()
    {
        using ReferenceRepository referenceRepository = new();
        referenceRepository.CreateBranch("local", referenceRepository.CommitHash!);
        referenceRepository.Module.GitExecutable.GetOutput("update-ref refs/remotes/origin/remote-only HEAD");
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), referenceRepository.Module);

        UITest.RunForm<FormCreateWorktree>(
            () =>
            {
                using FormCreateWorktree form = new(commands, referenceRepository.Module.WorkingDir);
                form.ShowDialog();
            },
            async form =>
            {
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

                ComboBox branches = form.Controls.Find("cbxBranches", searchAllChildren: true).OfType<ComboBox>().Single();
                branches.Items.Cast<IGitRef>().Select(branches.GetItemText).Should().Equal("local", "origin/remote-only");
            });
    }
}
