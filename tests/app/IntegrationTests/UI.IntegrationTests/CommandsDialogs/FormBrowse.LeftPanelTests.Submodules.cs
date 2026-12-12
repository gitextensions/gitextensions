using System.ComponentModel.Design;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.Submodules;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using SubmoduleResources = ResourceManager.SubmoduleResources;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public class FormBrowse_LeftPanel_SubmodulesTests
{
    // Created once for each test
    private GitUICommands _commands = null!;

    // Track the original setting value
    private bool _originalShowAuthorAvatarColumn;
    private bool _showAvailableDiffTools;

    private GitModuleTestHelper _repo1 = null!;
    private GitModuleTestHelper _repo2 = null!;
    private GitModuleTestHelper _repo3 = null!;

    // Note that _repo2Module and _repo3Module point to the submodules under _repo1Module,
    // not _repo2.Module and _repo3.Module respectively. In general, the tests should here
    // should interact with these modules, not with _repo2 and _repo3.
    private IGitModule _repo1Module = null!;
    private IGitModule _repo2Module = null!;
    private IGitModule _repo3Module = null!;

    private ISubmoduleStatusProvider _provider = null!;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        // Remember the current settings...
        _originalShowAuthorAvatarColumn = AppSettings.ShowAuthorAvatarColumn;
        _showAvailableDiffTools = AppSettings.ShowAvailableDiffTools;

        // Stop loading custom diff tools
        AppSettings.ShowAvailableDiffTools.Value = false;

        // We don't want avatars during tests, otherwise we will be attempting to download them from gravatar....
        AppSettings.ShowAuthorAvatarColumn.Value = false;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        AppSettings.ShowAuthorAvatarColumn.Value = _originalShowAuthorAvatarColumn;
        AppSettings.ShowAvailableDiffTools.Value = _showAvailableDiffTools;
    }

    [SetUp]
    public void SetUp()
    {
        _repo1 = new GitModuleTestHelper("repo1");
        _repo2 = new GitModuleTestHelper("repo2");
        _repo3 = new GitModuleTestHelper("repo3");

        _repo2.AddSubmodule(_repo3, "repo3");
        _repo1.AddSubmodule(_repo2, "repo2");
        IEnumerable<IGitModule> submodules = _repo1.GetSubmodulesRecursive();

        _repo1Module = _repo1.Module;
        _repo2Module = submodules.ElementAt(0);
        _repo3Module = submodules.ElementAt(1);

        _provider = new SubmoduleStatusProvider(new GitExecutorProvider(new GitDirectoryResolver()));

        IServiceContainer serviceContainer = GlobalServiceContainer.CreateDefaultMockServiceContainer();
        serviceContainer.RemoveService<ISubmoduleStatusProvider>();
        serviceContainer.AddService(_provider);

        _commands = new GitUICommands(serviceContainer, _repo1Module);
    }

    [TearDown]
    public void TearDown()
    {
        _provider.Dispose();
        _repo1.Dispose();
        _repo2.Dispose();
        _repo3.Dispose();
    }

    [Test]
    public void RepoObjectTree_should_show_all_submodules()
    {
        RunFormTest(
            async form =>
            {
                TreeNode submodulesNode = GetSubmoduleNode(form);

                // act: wait until loaded by left panel
                // Do not use UITest.ProcessUntil: the tree view is filled on Application.Idle, which Application.DoEvents does not raise
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

                // assert
                submodulesNode.Nodes.Count.Should().Be(1);

                TreeNode repo1Node = submodulesNode.Nodes[0];
                repo1Node.Name.Should().StartWith("repo1");
                repo1Node.Nodes.Count.Should().Be(1);

                TreeNode repo2Node = repo1Node.Nodes[0];
                repo2Node.Name.Should().StartWith("repo2");
                repo2Node.Nodes.Count.Should().Be(1);

                TreeNode repo3Node = repo2Node.Nodes[0];
                repo3Node.Name.Should().StartWith("repo3");
                repo3Node.Nodes.Count.Should().Be(0);
            });
    }

    [Test]
    public void SetWorkingDir_should_retarget_the_existing_file_list_path_resolver_but_not_a_pinned_one()
    {
        const string fileName = ".gitmodules";
        string parentPath = Path.Combine(_repo1Module.WorkingDir, fileName);
        string childPath = Path.Combine(_repo2Module.WorkingDir, fileName);

        RunFormTest(form =>
        {
            FileStatusList files = form.GetTestAccessor().RevisionDiffControl.GetTestAccessor().DiffFiles;
            IFullPathResolver live = files.GetTestAccessor().FullPathResolver;
            FullPathResolver pinned = new(PinnedGitModuleProvider.Capture(form.UICommands.GetRequiredService<ICurrentGitModuleProvider>()));
            live.Resolve(fileName).Should().Be(parentPath);

            form.SetWorkingDir(_repo2Module.WorkingDir);
            live.Resolve(fileName).Should().Be(childPath);
            pinned.Resolve(fileName).Should().Be(parentPath);

            form.SetWorkingDir(_repo1Module.WorkingDir);
            live.Resolve(fileName).Should().Be(parentPath);
            return Task.CompletedTask;
        });
    }

    [Test]
    public void SetWorkingDir_should_keep_explicit_submodule_reads_independent_of_navigation()
    {
        const string revision = "HEAD";
        ObjectId parentHead = _repo1Module.GetCurrentCheckout();
        ObjectId childHead = _repo2Module.GetCurrentCheckout();
        childHead.Should().NotBe(parentHead);

        RunFormTest(form =>
        {
            ICommitDataManager manager = form.GetTestAccessor().CommitDataManager;
            (manager.GetCommitData(revision)?.ObjectId).Should().Be(parentHead);

            IGitUICommands childCommands = form.UICommands.WithGitModule(_repo2Module);
            childCommands.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(_repo2Module);
            form.UICommands.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(form.Module);
            string childText = SubmoduleResources.GetSubmoduleText(form.Module, "repo2", revision);
            childText.Should().Contain(childHead.ToString());
            (manager.GetCommitData(revision)?.ObjectId).Should().Be(parentHead);

            form.SetWorkingDir(_repo2Module.WorkingDir);
            (manager.GetCommitData(revision)?.ObjectId).Should().Be(childHead);
            form.SetWorkingDir(_repo1Module.WorkingDir);
            (manager.GetCommitData(revision)?.ObjectId).Should().Be(parentHead);
            return Task.CompletedTask;
        });
    }

    private static TreeNode GetSubmoduleNode(FormBrowse form)
    {
        GitUI.UserControls.NativeTreeView treeView = form.GetTestAccessor().RepoObjectsTree.GetTestAccessor().TreeView;
        TreeNode? remotesNode = treeView.Nodes.OfType<TreeNode>().FirstOrDefault(n => n.Text == TranslatedStrings.Submodules);
        remotesNode.Should().NotBeNull();
        return remotesNode;
    }

    private void RunFormTest(Func<FormBrowse, Task> testDriverAsync)
    {
        UITest.RunForm(
            showForm: () => _commands.StartBrowseDialog(owner: null).Should().BeTrue(),
            testDriverAsync);
    }
}
