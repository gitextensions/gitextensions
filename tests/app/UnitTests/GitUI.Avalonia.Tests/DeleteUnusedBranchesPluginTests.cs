using System.ComponentModel.Design;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.DeleteUnusedBranches;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class DeleteUnusedBranchesPluginTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.DeleteUnusedBranchesTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void Delete_unused_branches_form_should_construct_with_original_layout_and_translation_keys()
    {
        using DeleteUnusedBranchesForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.Width.Should().Be(760);
        form.Height.Should().Be(500);
        form.MinWidth.Should().Be(600);
        form.MinHeight.Should().Be(400);
        form.FindControl<ListBox>("BranchesGrid").Should().NotBeNull();
        Border deleteColumn = form.FindControl<Border>("_NO_TRANSLATE_deleteDataGridViewCheckBoxColumn")!;
        deleteColumn.Child.Should().BeSameAs(form.FindControl<CheckBox>("checkBoxHeaderCell"));
        form.FindControl<Grid>("tableLayoutPanel1").Should().NotBeNull();
        form.FindControl<Button>("RefreshBtn")!.Height.Should().Be(25);
        form.FindControl<Button>("Delete")!.Width.Should().Be(75);
        form.FindControl<Button>("Cancel")!.Width.Should().Be(75);

        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "nameDataGridViewTextBoxColumn", "HeaderText", "Name");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "dateDataGridViewTextBoxColumn", "HeaderText", "Last activity");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "Author", "HeaderText", "Last author");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "Message", "HeaderText", "Last message");
        translation.DidNotReceive().AddTranslationItem(
            nameof(DeleteUnusedBranchesForm),
            "_NO_TRANSLATE_deleteDataGridViewCheckBoxColumn",
            Arg.Any<string>(),
            Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(
            nameof(DeleteUnusedBranchesForm),
            "_NO_TRANSLATE_Remote",
            Arg.Any<string>(),
            Arg.Any<string>());
    }

    [AvaloniaTest]
    public void Delete_unused_branches_plugin_should_expose_its_embedded_icon()
    {
        DeleteUnusedBranchesPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("DC3CA904-B9A5-4FE8-BF63-5B8EE9C2DDAC"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public async Task Delete_unused_branches_form_should_find_sort_and_delete_selected_local_branches()
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(zeta|alpha)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false);
        StubMessageBoxHost messageBoxHost = new();
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;

        try
        {
            using DeleteUnusedBranchesForm form = new(settings, module, commands, plugin);
            ListBox branchesGrid = form.FindControl<ListBox>("BranchesGrid")!;
            TextBlock status = form.FindControl<TextBlock>("lblStatus")!;
            LoadSettings(form);

            await RefreshObsoleteBranchesAsync(form);

            branchesGrid.Items.Cast<Branch>().Select(branch => branch.Name).Should().BeEquivalentTo("alpha", "zeta");
            branchesGrid.Items.Cast<Branch>().Should().OnlyContain(branch => branch.Delete);
            status.Text.Should().Be("2/2 branches selected.");

            SortBy(form, nameof(Branch.Name));
            branchesGrid.Items.Cast<Branch>().Select(branch => branch.Name)
                .Should().ContainInOrder("alpha", "zeta");
            SortBy(form, nameof(Branch.Name));
            branchesGrid.Items.Cast<Branch>().Select(branch => branch.Name)
                .Should().ContainInOrder("zeta", "alpha");

            await DeleteSelectedBranchesAsync(form);

            module.GitExecutable.GetOutput(new GitArgumentBuilder("branch") { "--list", "alpha", "zeta" })
                .Should().BeNullOrWhiteSpace();
            form.HasDeletedBranch.Should().BeTrue();
            commands.RepoChangedNotifier.Received(1).Notify();
            messageBoxHost.Messages.Should().ContainSingle(message => message.Contains("2 selected branches"));
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }
    }

    [AvaloniaTest]
    public async Task Changing_the_branch_filter_should_clear_results_and_show_the_original_search_prompt()
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(zeta|alpha)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        form.Show();
        try
        {
            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            await WaitForResultsAsync(grid);

            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control row = grid.ContainerFromIndex(0) ?? throw new AssertionException("The first branch row was not realized.");
            CheckBox delete = row.GetVisualDescendants().OfType<CheckBox>().Single();
            CheckBox header = form.FindControl<CheckBox>("checkBoxHeaderCell")!;
            delete.IsChecked = false;
            header.IsChecked.Should().BeFalse();
            form.FindControl<TextBlock>("lblStatus")!.Text.Should().Be("1/2 branches selected.");
            header.IsChecked = true;
            grid.Items.Cast<Branch>().Should().OnlyContain(branch => branch.Delete);

            form.FindControl<CheckBox>("useRegexCaseInsensitive")!.IsChecked = true;

            grid.Items.Should().BeEmpty();
            form.FindControl<TextBlock>("lblStatus")!.Text.Should().Be("Press 'Search branches' to search for branches to delete.");
        }
        finally
        {
            form.Close();
        }

        static async Task WaitForResultsAsync(ListBox grid)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (grid.Items.Count != 2)
            {
                await Task.Delay(20, timeout.Token);
            }
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadSettings")]
    private static extern void LoadSettings(DeleteUnusedBranchesForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RefreshObsoleteBranchesAsync")]
    private static extern Task RefreshObsoleteBranchesAsync(DeleteUnusedBranchesForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SortBy")]
    private static extern void SortBy(DeleteUnusedBranchesForm form, string column);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DeleteSelectedBranchesAsync")]
    private static extern Task DeleteSelectedBranchesAsync(DeleteUnusedBranchesForm form);

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "readme.txt"), "hello\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "zeta" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "alpha" }).Should().BeTrue();
        return module;
    }

    private static WinFormsShims.IMessageBoxHost? TryGetMessageBoxHost()
    {
        try
        {
            return WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return buttons == WinFormsShims.MessageBoxButtons.YesNo
                ? WinFormsShims.DialogResult.Yes
                : WinFormsShims.DialogResult.OK;
        }
    }
}
