using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs.WorktreeDialog;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public class FormManageWorktreeTests
{
    // Created once for each test
    private ReferenceRepository _referenceRepository = null!;
    private string _worktreePath = null!;

    [SetUp]
    public void SetUp()
    {
        _referenceRepository = new ReferenceRepository();

        // A sibling of the repository, inside the temporary folder that is removed after the test
        string repositoryPath = _referenceRepository.Module.WorkingDir.TrimEnd(Path.DirectorySeparatorChar);
        _worktreePath = Path.Combine(Path.GetDirectoryName(repositoryPath)!, "linked");
        _referenceRepository.Module.GitExecutable.GetOutput($@"worktree add ""{_worktreePath}"" -b linked");
    }

    [TearDown]
    public void TearDown()
    {
        _referenceRepository.Dispose();
    }

    [Test]
    public void Should_select_the_main_worktree_when_it_is_open()
    {
        RunFormTest(_referenceRepository.Module, form => SelectedRowIndex(form).Should().Be(0));
    }

    [Test]
    public void Should_select_the_linked_worktree_when_it_is_open()
    {
        GitModule worktreeModule = new(new GitExecutorProvider(new GitDirectoryResolver()), _worktreePath);

        RunFormTest(worktreeModule, form => SelectedRowIndex(form).Should().Be(1));
    }

    [Test]
    public void Should_select_the_linked_worktree_when_it_is_open_by_a_path_in_other_casing()
    {
        GitModule worktreeModule = new(new GitExecutorProvider(new GitDirectoryResolver()), _worktreePath.ToUpperInvariant());

        RunFormTest(worktreeModule, form => SelectedRowIndex(form).Should().Be(1));
    }

    [Test]
    public void Filter_should_have_the_focus_when_the_dialog_opens()
    {
        RunFormTest(_referenceRepository.Module, form =>
        {
            FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();

            form.ActiveControl.Should().BeSameAs(accessor.WorktreeFilter);
            accessor.WorktreeFilter.AccessibilityObject.Name.Should().Be(accessor.WorktreeFilterLabel.Text.Replace("&", string.Empty));
        });
    }

    [Test]
    public void Filter_should_show_and_select_the_worktrees_whose_path_or_branch_matches()
    {
        RunFormTest(_referenceRepository.Module, form =>
        {
            FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
            IEnumerable<DataGridViewRow> rows = accessor.Worktrees.Rows.Cast<DataGridViewRow>();

            accessor.WorktreeFilter.Text = "LINK";
            rows.Should().ContainSingle().Which.Selected.Should().BeTrue();
            rows.Single().DataBoundItem.Should().BeOfType<GitWorktree>().Which.Branch.Should().Be("linked");

            accessor.WorktreeFilter.Text = "no such worktree";
            rows.Should().BeEmpty();

            accessor.WorktreeFilter.Clear();
            rows.Should().HaveCount(2);
            SelectedRowIndex(form).Should().Be(0, "the open worktree is selected again");
        });
    }

    private static int SelectedRowIndex(FormManageWorktree form)
        => form.GetTestAccessor().Worktrees.SelectedRows.Cast<DataGridViewRow>().Single().Index;

    private static void RunFormTest(GitModule module, Action<FormManageWorktree> testDriver)
    {
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), module);

        UITest.RunForm<FormManageWorktree>(
            () =>
            {
                using FormManageWorktree form = new(commands);
                form.ShowDialog();
            },
            form =>
            {
                testDriver(form);
                form.Close();
                return Task.CompletedTask;
            });
    }
}
