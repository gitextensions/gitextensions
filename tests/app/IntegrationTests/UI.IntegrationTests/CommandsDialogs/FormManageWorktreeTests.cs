using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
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
    public void Quick_search_should_select_the_worktree_whose_path_or_branch_matches()
    {
        RunFormTest(_referenceRepository.Module, form =>
        {
            form.GetTestAccessor().TypeInWorktreeList("LINK");

            SelectedRowIndex(form).Should().Be(1);
        });
    }

    [Test]
    public void Quick_search_should_keep_the_selection_when_nothing_matches()
    {
        GitModule worktreeModule = new(new GitExecutorProvider(new GitDirectoryResolver()), _worktreePath);

        RunFormTest(worktreeModule, form =>
        {
            form.GetTestAccessor().TypeInWorktreeList("no such worktree");

            SelectedRowIndex(form).Should().Be(1);
        });
    }

    private static int SelectedRowIndex(Form form)
        => ((DataGridView)form.Controls.Find("Worktrees", searchAllChildren: true).Single())
            .SelectedRows.Cast<DataGridViewRow>().Single().Index;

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
