using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using GitCommands;
using GitCommands.ExternalLinks;
using GitCommands.Git;
using GitCommands.Git.Gpg;
using GitCommands.Logging;
using GitCommands.Settings;
using GitCommands.Submodules;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.ParityCapture;
using GitExtensions.Plugins.Gource;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Avatars;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.AboutBoxDialog;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.CommitDialog;
using GitUI.CommandsDialogs.Menus;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.SubmodulesDialog;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.CommitInfo;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Help;
using GitUI.HelperDialogs;
using GitUI.LeftPanel;
using GitUI.ScriptsEngine;
using GitUI.SettingControlBindings;
using GitUI.SpellChecker;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.Settings;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

/// <summary>
///  Discovers every ported AXAML view and, on request, captures a declared parity matrix
///  with headless Skia. PNG and control-tree output are local review artifacts rather than
///  golden test inputs, so normal test runs validate the inventory without rewriting it.
/// </summary>
[TestFixture]
public sealed partial class ParityScreenshotTests
{
    private static readonly ConditionalWeakTable<Control, CaptureRepositoryHostFixture> RepositoryHostCaptureFixtures = new();
    private const string CaptureCategory = "VisualParityCapture";
    private const string CaptureEnvironmentVariable = "GITEXT_CAPTURE_PARITY_SHOTS";
    private const string CaptureViewEnvironmentVariable = "GITEXT_CAPTURE_PARITY_VIEW";
    private const string CaptureRepoTreeContextEnvironmentVariable = "GITEXT_CAPTURE_REPO_TREE_CONTEXT";
    private const string CaptureFileStatusTreeEnvironmentVariable = "GITEXT_CAPTURE_FILE_STATUS_TREE";
    private const string CaptureWorkingDirectoryMenuEnvironmentVariable = "GITEXT_CAPTURE_WORKING_DIRECTORY_MENU";
    // parity-scaffolding: Gives before/after extraction captures identical rendered repository text.
    private const string CaptureDeterministicRepositoryEnvironmentVariable = "GITEXT_CAPTURE_PARITY_DETERMINISTIC_REPOSITORY";
    // parity-scaffolding: Lets paired WinForms/Avalonia captures consume one externally-owned repository fixture.
    private const string CaptureRepositoryEnvironmentVariable = "GITEXT_CAPTURE_PARITY_REPOSITORY";
    // parity-scaffolding: retain each requested comparison in a distinct evidence directory.
    private const string CaptureOutputEnvironmentVariable = "GITEXT_CAPTURE_PARITY_OUTPUT";
    private const string AxamlExtension = ".axaml";
    private const string AppSourcePath = "src/App.cs";
    private const string FeatureBranchName = "feature/visual-parity";
    private const string MainBranchName = "main";
    private const string RemoteName = "origin";
    private const string InitialCommitSubject = "Add representative repository content";
    private const string HeadCommitSubject = "Establish the Avalonia application shell";

    [GeneratedRegex("x:Class=\"(?<className>[^\"]+)\"")]
    private static partial Regex ClassNameRegex { get; }

    [Test]
    public void Ported_view_inventory_should_resolve_every_AXAML_class()
    {
        IReadOnlyList<ViewDescriptor> views = GetViewDescriptors();

        views.Should().NotBeEmpty();
        views.Select(view => view.ViewType).Should().OnlyHaveUniqueItems();
        views.Should().OnlyContain(view => typeof(Control).IsAssignableFrom(view.ViewType));
        views.Where(view => view.ViewType.GetConstructor(Type.EmptyTypes) is null).Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    [NonParallelizable]
    public void Capture_output_should_preserve_existing_evidence(bool targetAlreadyExists)
    {
        string? previousOutput = Environment.GetEnvironmentVariable(CaptureOutputEnvironmentVariable);
        string root = Path.Combine(Path.GetTempPath(), $"GitExtensions.CaptureOutput-{Guid.NewGuid():N}");
        string target = Path.Combine(root, "avalonia");
        string retained = Path.Combine(targetAlreadyExists ? target : root, "accepted.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(retained)!);
        File.WriteAllText(retained, "retained capture evidence");
        try
        {
            Environment.SetEnvironmentVariable(CaptureOutputEnvironmentVariable, root);
            if (targetAlreadyExists)
            {
                Action capture = () => PrepareCaptureOutputDirectory();
                capture.Should().Throw<IOException>().WithMessage("Capture evidence already exists*");
            }
            else
            {
                PrepareCaptureOutputDirectory().Should().Be(target);
                Directory.Exists(target).Should().BeTrue();
            }

            File.ReadAllText(retained).Should().Be("retained capture evidence");
            Directory.EnumerateFiles(root, "accepted.txt", SearchOption.AllDirectories).Should().ContainSingle();
        }
        finally
        {
            Environment.SetEnvironmentVariable(CaptureOutputEnvironmentVariable, previousOutput);
            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    [Category(CaptureCategory)]
    public async Task Capture_declared_parity_matrix()
    {
        if (Environment.GetEnvironmentVariable(CaptureEnvironmentVariable) != "1")
        {
            return;
        }

        await CaptureParityPlanAsync();
    }

    [AvaloniaTest]
    [TestCase(typeof(FormCreateWorktree))]
    [TestCase(typeof(FormResolveConflicts))]
    [TestCase(typeof(FormRevisionFilter))]
    public void Capture_factory_should_use_runtime_commands_for_repository_dialogs(Type viewType)
    {
        ThreadHelper.JoinableTaskContext = new Microsoft.VisualStudio.Threading.JoinableTaskContext();
        using CaptureContext context = new();
        Control view = CreateView(context, viewType);
        try
        {
            view.GetType().Should().Be(viewType);
            ((GitModuleForm)view).UICommands.Should().BeSameAs(context.Commands);
        }
        finally
        {
            ((Window)view).Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    [NonParallelizable]
    public async Task External_stash_capture_should_wait_for_runtime_readiness_without_deterministic_mode(bool hasChanges)
    {
        string? originalDeterministic = Environment.GetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable);
        string? originalRepository = Environment.GetEnvironmentVariable(CaptureRepositoryEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable, null);
            Environment.SetEnvironmentVariable(CaptureRepositoryEnvironmentVariable, null);
            AvaloniaSynchronizationContext.InstallIfNeeded();
            ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
            using CaptureContext repositoryOwner = new();
            if (!hasChanges)
            {
                repositoryOwner.Module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" });
                repositoryOwner.Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit")
                {
                    "--quiet", "--no-gpg-sign", "-m", "\"Clean external stash capture fixture\""
                });
            }

            Environment.SetEnvironmentVariable(CaptureRepositoryEnvironmentVariable, repositoryOwner.WorkingDirectory);
            using CaptureContext externalContext = new();
            FormStash form = (FormStash)CreateView(externalContext, typeof(FormStash));
            try
            {
                await PrepareViewAsync(form, externalContext);
                form.Show();
                form.Loading.IsVisible.Should().BeTrue("the real worktree loader has started before capture readiness is awaited");

                Task readiness = WaitForAsyncViewsAsync(form, externalContext);
                readiness.IsCompleted.Should().BeFalse("external capture must await the loader even without deterministic mode");
                await readiness.WaitAsync(TimeSpan.FromSeconds(35));

                form.Loading.IsVisible.Should().BeFalse();
                form.Stashes.IsEnabled.Should().BeTrue();
                form.Stashed.HasSelection.Should().BeTrue("the original selects a file or the first revision summary");
                if (hasChanges)
                {
                    form.Stashed.GitItemStatuses.Should().NotBeEmpty();
                    form.Stashed.SelectedItem.Should().NotBeNull();
                    form.View.GetText().Should().NotBeEmpty();
                }
                else
                {
                    form.Stashed.GitItemStatuses.Should().BeEmpty();
                    form.Stashed.SelectedItem.Should().BeNull();
                    form.View.GetText().Should().BeNullOrEmpty();
                }
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable, originalDeterministic);
            Environment.SetEnvironmentVariable(CaptureRepositoryEnvironmentVariable, originalRepository);
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Standalone_tree_capture_should_match_reference_repository_and_root_selection()
    {
        ThreadHelper.JoinableTaskContext = new Microsoft.VisualStudio.Threading.JoinableTaskContext();
        using CaptureContext context = new();
        using RepoObjectsTree tree = new() { UICommandsSource = context };
        await SeedStandaloneControlAsync(tree, context);
        TreeView nativeTree = tree.GetTestAccessor().TreeView;
        TreeViewItem branches = nativeTree.Items.Cast<TreeViewItem>().First();
        branches.Tag.Should().BeOfType<LocalBranchTree>();
        branches.IsExpanded.Should().BeTrue();
        nativeTree.SelectedItem.Should().BeSameAs(branches);
        nativeTree.SelectedItems!.Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(branches);
        foreach (TreeViewItem root in nativeTree.Items.Cast<TreeViewItem>().Skip(1))
        {
            root.IsExpanded.Should().Be(root.Tag is RemoteBranchTree);
            if (root.Tag is WorktreeTree or SubmoduleTree or StashTree)
            {
                root.ItemCount.Should().Be(0);
            }
        }

        Window window = new() { Width = 360, Height = 560, Content = tree };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        using (AvaloniaControlStateDriver.Apply(tree, new CaptureStatePlan { Id = "normal", Kind = CaptureStateKind.Normal }))
        {
            nativeTree.IsFocused.Should().BeTrue();
        }

        window.Close();
    }

    private static async Task<ManifestEntry> CaptureViewAsync(
        CaptureContext context,
        ViewDescriptor descriptor,
        string themeName,
        ThemeVariant themeVariant,
        string scaleName,
        double scaleFactor,
        string outputDirectory)
    {
        bool originalAlwaysShowAdvancedOptions = AppSettings.AlwaysShowAdvOpt;
        bool originalRevisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;
        Control view = CreateView(context, descriptor.ViewType);
        (double width, double height) = GetCaptureSize(descriptor.ViewType);
        Window window;
        bool isWindow = view is Window;
        if (view is Window viewWindow)
        {
            window = viewWindow;
            window.Width = width;
            window.Height = height;
            window.SizeToContent = SizeToContent.Manual;
        }
        else
        {
            window = new Window
            {
                Title = descriptor.ClassName,
                Width = width,
                Height = height,
                SizeToContent = SizeToContent.Manual,
                Content = view,
            };
        }

        window.RequestedThemeVariant = themeVariant;
        if (descriptor.ViewType == typeof(FormRemotes))
        {
            AppSettings.AlwaysShowAdvOpt.Value = true;
        }
        else if (descriptor.ViewType == typeof(FormChooseCommit))
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        }

        try
        {
            await PrepareViewAsync(view, context);
            window.Show();
            window.SetRenderScaling(scaleFactor);
            if (!isWindow)
            {
                await SeedStandaloneControlAsync(view, context);
            }

            await WaitForAsyncViewsAsync(view, context);
            Dispatcher.UIThread.RunJobs();
            if (view is FormBrowse formBrowse)
            {
                if (Environment.GetEnvironmentVariable(CaptureWorkingDirectoryMenuEnvironmentVariable) == "1")
                {
                    WorkingDirectoryToolStripSplitButton selector =
                        formBrowse.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")!;
                    selector.GetTestAccessor().ShowDropDown(
                        [
                            new Repository(context.WorkingDirectory)
                            {
                                Anchor = Repository.RepositoryAnchor.AnchoredInTop,
                                Category = "Development",
                            },
                        ],
                        [
                            new Repository(context.WorkingDirectory)
                            {
                                Anchor = Repository.RepositoryAnchor.AnchoredInTop,
                            },
                            new Repository(Path.GetDirectoryName(context.WorkingDirectory)!),
                        ]);
                }
                else
                {
                    formBrowse.commandsToolStripMenuItem.IsSubMenuOpen = true;
                }

                Dispatcher.UIThread.RunJobs();
            }
            else if (view is FileStatusList fileStatusList)
            {
                ListBox fileList = fileStatusList.FindControl<ListBox>("lstFiles")!;
                TreeView fileTree = fileStatusList.FindControl<TreeView>("tvFiles")!;
                if (fileList.IsVisible)
                {
                    fileStatusList.UpdateContextMenu();
                    fileStatusList.FindControl<ContextMenu>("ItemContextMenu")!.Open(fileList);
                    Dispatcher.UIThread.RunJobs();
                }
                else if (fileTree.IsVisible)
                {
                    for (int pass = 0; pass < 3; pass++)
                    {
                        foreach (TreeViewItem item in fileTree.GetVisualDescendants().OfType<TreeViewItem>())
                        {
                            item.IsExpanded = true;
                        }

                        Dispatcher.UIThread.RunJobs();
                    }
                }
            }
            else if (view is RepoObjectsTree repoObjectsTree)
            {
                RepoObjectsTree.TestAccessor accessor = repoObjectsTree.GetTestAccessor();
                if (Environment.GetEnvironmentVariable(CaptureRepoTreeContextEnvironmentVariable) == "submodule")
                {
                    SubmoduleTree submoduleTree = accessor.TreeView.Items.Cast<TreeViewItem>()
                        .Select(item => item.Tag)
                        .OfType<SubmoduleTree>()
                        .Single();
                    SubmoduleNode submodule = submoduleTree.DescendantsAndSelf()
                        .OfType<SubmoduleNode>()
                        .First(node => !node.IsCurrent);
                    accessor.TreeView.SelectedItem = submodule.TreeViewNode;
                }
                else if (Environment.GetEnvironmentVariable(CaptureRepoTreeContextEnvironmentVariable) == "worktree")
                {
                    WorktreeTree worktreeTree = accessor.TreeView.Items.Cast<TreeViewItem>()
                        .Select(item => item.Tag)
                        .OfType<WorktreeTree>()
                        .Single();
                    WorktreeNode worktree = worktreeTree.DescendantsAndSelf()
                        .OfType<WorktreeNode>()
                        .First(node => !node.IsCurrent && !node.Worktree.IsDeleted);
                    accessor.TreeView.SelectedItem = worktree.TreeViewNode;
                }
                else
                {
                    TreeViewItem stashRoot = accessor.TreeView.Items.Cast<TreeViewItem>().Last();
                    stashRoot.IsExpanded = true;
                    TreeViewItem stashItem = stashRoot.Items.Cast<TreeViewItem>().Single();
                    accessor.TreeView.SelectedItem = stashItem;
                }

                accessor.OpenContextMenu();
                accessor.ContextMenu.Open(accessor.TreeView);
                Dispatcher.UIThread.RunJobs();
            }

            WriteableBitmap? frame = window.CaptureRenderedFrame();
            frame.Should().NotBeNull($"{descriptor.ClassName} should render with headless Skia");

            string relativeFile = Path.Combine(themeName, scaleName, descriptor.RelativePathWithoutExtension + ".png");
            string outputPath = Path.Combine(outputDirectory, relativeFile);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            using FileStream stream = File.Create(outputPath);
            frame!.Save(stream, PngBitmapEncoderOptions.Default);

            return new ManifestEntry(
                descriptor.RelativePath,
                descriptor.ClassName,
                themeName,
                scaleName,
                isWindow ? "Window" : "UserControl",
                (int)frame.PixelSize.Width,
                (int)frame.PixelSize.Height,
                relativeFile.Replace(Path.DirectorySeparatorChar, '/'));
        }
        finally
        {
            ReleaseRepositoryHostCaptureFixture(view);
            await DrainRepositoryHostCaptureAsync(view);
            window.Close();
            if (!ReferenceEquals(window, view) && view is IDisposable disposableView)
            {
                disposableView.Dispose();
            }

            if (window is IDisposable disposableWindow)
            {
                disposableWindow.Dispose();
            }

            AppSettings.AlwaysShowAdvOpt.Value = originalAlwaysShowAdvancedOptions;
            AppSettings.RevisionGraphShowArtificialCommits.Value = originalRevisionGraphShowArtificialCommits;
        }
    }

    private static IEnumerable<string> SearchCandidates(string value)
        => new[] { AppSourcePath, "src/Commands/Checkout.cs", "tests/SearchTests.cs" }
            .Where(candidate => candidate.Contains(value, StringComparison.OrdinalIgnoreCase));

    // parity-scaffolding: Gives all three repository-host dialogs the WinForms capture model.
    private static CaptureRepositoryHostFixture CreateRepositoryHostCaptureFixture(
        CaptureContext context,
        Type viewType,
        string stateId)
    {
        ManualResetEventSlim providerGate = new(initialState: false);
        IHostedBranch mainBranch = Substitute.For<IHostedBranch>();
        mainBranch.Name.Returns(MainBranchName);
        mainBranch.Sha.Returns(context.ParentRevision.ObjectId);
        IHostedBranch featureBranch = Substitute.For<IHostedBranch>();
        featureBranch.Name.Returns(FeatureBranchName);
        featureBranch.Sha.Returns(context.HeadRevision.ObjectId);

        IHostedRepository mine = CreateHostedRepository(
            "contributor",
            "repository",
            isMine: true,
            [mainBranch, featureBranch]);
        IHostedRepository target = CreateHostedRepository(
            "gitextensions",
            "gitextensions",
            isMine: false,
            [mainBranch, featureBranch]);

        IDiscussionEntry comment = Substitute.For<IDiscussionEntry>();
        comment.Author.Returns("Contributor");
        comment.Created.Returns(new DateTime(2026, 8, 8, 12, 30, 0, DateTimeKind.Utc));
        comment.Body.Returns("The native discussion surface preserves multiline text.\nReady for review.");
        ICommitDiscussionEntry commit = Substitute.For<ICommitDiscussionEntry>();
        commit.Author.Returns("Git Extensions Team");
        commit.Created.Returns(new DateTime(2026, 8, 8, 13, 0, 0, DateTimeKind.Utc));
        commit.Body.Returns("Updated the repository-host integration.");
        commit.Sha.Returns("2222222");
        IPullRequestDiscussion discussion = Substitute.For<IPullRequestDiscussion>();
        discussion.Entries.Returns([comment, commit]);

        IPullRequestInformation pullRequest = Substitute.For<IPullRequestInformation>();
        pullRequest.Title.Returns("Complete repository-host parity");
        pullRequest.Body.Returns("Keep provider workflows aligned across desktop platforms.");
        pullRequest.Owner.Returns("contributor");
        pullRequest.Created.Returns(new DateTime(2026, 8, 8, 12, 0, 0, DateTimeKind.Utc));
        pullRequest.BaseRepo.Returns(target);
        pullRequest.HeadRepo.Returns(mine);
        pullRequest.BaseSha.Returns(context.ParentRevision.ObjectId.ToString());
        pullRequest.HeadSha.Returns(context.HeadRevision.ObjectId.ToString());
        pullRequest.BaseRef.Returns(MainBranchName);
        pullRequest.HeadRef.Returns(FeatureBranchName);
        pullRequest.Id.Returns("42");
        pullRequest.DetailedInfo.Returns("#42 Complete repository-host parity");
        pullRequest.FetchBranch.Returns("pr/42");
        pullRequest.GetDiscussion().Returns(discussion);
        pullRequest.GetDiffDataAsync().Returns(Task.FromResult(
            "diff --git a/src/App.cs b/src/App.cs\n"
            + "index 1111111..2222222 100644\n"
            + "--- a/src/App.cs\n"
            + "+++ b/src/App.cs\n"
            + "@@ -1 +1 @@\n"
            + "-old\n"
            + "+new\n"));
        target.GetPullRequests().Returns(_ =>
        {
            if (stateId == "pull-requests.loading")
            {
                providerGate.Wait();
            }

            return new[] { pullRequest };
        });
        mine.GetPullRequests().Returns(_ =>
        {
            if (stateId == "pull-requests.loading")
            {
                providerGate.Wait();
            }

            return Array.Empty<IPullRequestInformation>();
        });

        if (stateId == "branches.loading")
        {
            mine.GetBranches().Returns(_ =>
            {
                providerGate.Wait();
                return new[] { mainBranch, featureBranch };
            });
            target.GetBranches().Returns(_ =>
            {
                providerGate.Wait();
                return new[] { mainBranch, featureBranch };
            });
        }

        IHostedRemote targetRemote = CreateHostedRemote("origin", target, isOwnedByMe: false);
        IHostedRemote mineRemote = CreateHostedRemote("contributor", mine, isOwnedByMe: true);
        IRepositoryHostPlugin host = Substitute.For<IRepositoryHostPlugin>();
        host.Name.Returns("Parity Host");
        host.ConfigurationOk.Returns(true);
        host.OwnerLogin.Returns("contributor");
        host.GetMyRepos().Returns(_ =>
        {
            if (viewType == typeof(ForkAndCloneForm) && stateId == "initial.loading")
            {
                providerGate.Wait();
            }

            if (stateId == "owned.error")
            {
                throw new InvalidOperationException("Deterministic owned repository failure.");
            }

            return new[] { mine };
        });
        host.SearchForRepository(Arg.Any<string>()).Returns([target]);
        IReadOnlyList<IHostedRemote> remotes = [targetRemote, mineRemote];
        host.GetHostedRemotesForModule().Returns(_ =>
        {
            if (stateId == "provider.empty")
            {
                return [];
            }

            if (viewType == typeof(ViewPullRequestsForm) && stateId == "initial.loading")
            {
                providerGate.Wait();
            }

            if (viewType == typeof(CreatePullRequestForm) && stateId == "initial.loading")
            {
                return new BlockingReadOnlyList<IHostedRemote>(remotes, providerGate);
            }

            return remotes;
        });
        return new CaptureRepositoryHostFixture(host, providerGate);
    }

    private static IHostedRepository CreateHostedRepository(
        string owner,
        string name,
        bool isMine,
        IReadOnlyList<IHostedBranch> branches)
    {
        IHostedRepository repository = Substitute.For<IHostedRepository>();
        repository.Owner.Returns(owner);
        repository.Name.Returns(name);
        repository.Description.Returns("Representative repository used by the parity capture harness.");
        repository.IsAFork.Returns(isMine);
        repository.IsMine.Returns(isMine);
        repository.IsPrivate.Returns(false);
        repository.Forks.Returns(42);
        repository.Homepage.Returns($"https://example.test/{owner}/{name}");
        repository.ParentUrl.Returns(isMine ? "https://example.test/gitextensions/gitextensions" : null);
        repository.ParentOwner.Returns(isMine ? "gitextensions" : null);
        repository.CloneUrl.Returns($"https://example.test/{owner}/{name}.git");
        repository.CloneProtocol.Returns(GitProtocol.Https);
        repository.SupportedCloneProtocols.Returns([GitProtocol.Https, GitProtocol.Ssh]);
        repository.GetBranches().Returns(branches);
        repository.GetDefaultBranch().Returns(MainBranchName);
        return repository;
    }

    private static IHostedRemote CreateHostedRemote(
        string name,
        IHostedRepository repository,
        bool isOwnedByMe)
    {
        // parity-scaffolding: Read nested substitutes before configuring the remote; interpolating
        // substitute calls inside Returns can accidentally configure the repository's last call.
        string owner = repository.Owner ?? string.Empty;
        string repositoryName = repository.Name;
        string cloneUrl = repository.CloneUrl;
        IHostedRemote remote = Substitute.For<IHostedRemote>();
        remote.Name.Returns(name);
        remote.Data.Returns($"{owner}/{repositoryName}");
        remote.DisplayData.Returns($"{owner}/{repositoryName} ({name})");
        remote.IsOwnedByMe.Returns(isOwnedByMe);
        remote.Owner.Returns(owner);
        remote.RemoteRepositoryName.Returns(repositoryName);
        remote.RemoteUrl.Returns(cloneUrl);
        remote.CloneProtocol.Returns(GitProtocol.Https);
        remote.GetHostedRepository().Returns(repository);
        return remote;
    }

    private static Control CreateView(CaptureContext context, Type viewType, CaptureStatePlan? captureState = null)
    {
        // parity-scaffolding: The real application initialises this before constructing About/EnvironmentInfo.
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);

        if (viewType == typeof(SimplePrompt))
        {
            return new SimplePrompt("Script input", "Branch name", FeatureBranchName);
        }

        if (viewType == typeof(SettingControlBindingsCaptureSurface))
        {
            return new SettingControlBindingsCaptureSurface();
        }

        if (viewType == typeof(SettingControlBindingsNullCaptureSurface))
        {
            return new SettingControlBindingsNullCaptureSurface();
        }

        if (viewType == typeof(FormFilePrompt))
        {
            FormFilePrompt prompt = new();
            prompt.FindControl<TextBox>("txtFilePath")!.Text = @"C:\source\first.txt C:\source\second.txt";
            return prompt;
        }

        if (viewType == typeof(FormQuickItemSelector))
        {
            FormQuickStringSelector selector = new();
            selector.Init([MainBranchName, FeatureBranchName, "release/5.0", "support/legacy"]);
            return selector;
        }

        if (viewType == typeof(FormSettings))
        {
            return new FormSettings(context.Commands);
        }

        if (viewType == typeof(CreatePullRequestForm))
        {
            CaptureRepositoryHostFixture fixture = CreateRepositoryHostCaptureFixture(
                context,
                viewType,
                captureState?.Id ?? "normal");
            CreatePullRequestForm form = new(
                context.Commands,
                fixture.Host,
                chooseRemote: null,
                chooseBranch: null);
            RepositoryHostCaptureFixtures.Add(form, fixture);
            return form;
        }

        if (viewType == typeof(ForkAndCloneForm))
        {
            CaptureRepositoryHostFixture fixture = CreateRepositoryHostCaptureFixture(
                context,
                viewType,
                captureState?.Id ?? "normal");
            ForkAndCloneForm form = new(
                context.Commands,
                fixture.Host,
                gitModuleChanged: null);
            RepositoryHostCaptureFixtures.Add(form, fixture);
            return form;
        }

        if (viewType == typeof(ViewPullRequestsForm))
        {
            CaptureRepositoryHostFixture fixture = CreateRepositoryHostCaptureFixture(
                context,
                viewType,
                captureState?.Id ?? "normal");
            ViewPullRequestsForm form = new(context.Commands, fixture.Host);
            RepositoryHostCaptureFixtures.Add(form, fixture);
            return form;
        }

        if (viewType == typeof(HotkeysSettingsPage))
        {
            return new HotkeysSettingsPage(context.Commands);
        }

        if (viewType == typeof(BlameViewerSettingsPage))
        {
            return new BlameViewerSettingsPage(context.Commands);
        }

        if (viewType == typeof(CommitDialogSettingsPage))
        {
            return new CommitDialogSettingsPage(context.Commands);
        }

        if (viewType == typeof(FormBrowseRepoSettingsPage))
        {
            return new FormBrowseRepoSettingsPage(context.Commands);
        }

        if (viewType == typeof(ShellExtensionSettingsPage))
        {
            return new ShellExtensionSettingsPage(context.Commands);
        }

        if (viewType == typeof(SimpleHelpDisplayDialog))
        {
            return new SimpleHelpDisplayDialog
            {
                DialogTitle = "Arguments help",
                ContentText = "Use {option} for normal replacement.\n\nWorking directory:\n{WorkingDir}\n\nSelected revision:\n{sHash}",
            };
        }

        if (viewType == typeof(FormBrowse))
        {
            FormBrowse form = new(context.Commands, new BrowseArguments());
            GetFieldValue<GitUI.CommitInfo.CommitInfo>(form, "RevisionInfo").ShowBranchesAsLinks = true;
            return form;
        }

        if (viewType == typeof(FormCleanupRepository))
        {
            return new FormCleanupRepository(context.Commands);
        }

        if (viewType == typeof(FormBisect))
        {
            RevisionGridControl revisionGrid = new() { UICommandsSource = context };
            return new FormBisect(revisionGrid);
        }

        if (viewType == typeof(FormSparseWorkingCopy))
        {
            return new FormSparseWorkingCopy(context.Commands);
        }

        if (viewType == typeof(FormDeleteRemoteBranch))
        {
            return new FormDeleteRemoteBranch(context.Commands, "origin/feature/delete-me");
        }

        if (viewType == typeof(FormResetAnotherBranch))
        {
            return FormResetAnotherBranch.Create(context.Commands, context.HeadRevision);
        }

        if (viewType == typeof(FormCommitTemplateSettings))
        {
            return new FormCommitTemplateSettings(context.Commands);
        }

        if (viewType == typeof(FormOpenDirectory))
        {
            return new FormOpenDirectory(
                context.Commands.GetRequiredService<IGitExecutorProvider>(),
                context.Commands.Module);
        }

        if (viewType == typeof(FormAddToGitIgnore))
        {
            return new FormAddToGitIgnore(context.Commands, localExclude: false, "src/*.cs");
        }

        if (viewType == typeof(FormGitIgnore))
        {
            return new FormGitIgnore(context.Commands, localExclude: false);
        }

        if (viewType == typeof(FormGitAttributes))
        {
            return new FormGitAttributes(context.Commands);
        }

        if (viewType == typeof(FormMailMap))
        {
            return new FormMailMap(context.Commands);
        }

        if (viewType == typeof(FormBlame))
        {
            return new FormBlame(context.Commands, AppSourcePath, context.HeadRevision, initialLine: 2);
        }

        if (viewType == typeof(FormLog))
        {
            return new FormLog(context.Commands);
        }

        if (viewType == typeof(FormGitCommandLog))
        {
            CommandLog.Clear();
            GitModule.GitCommandCache.Clear();
            GitModule.GitCommandCache.Add(
                "status --porcelain=v2",
                "1 .M N... 100644 100644 src/App.cs",
                string.Empty);
            ProcessOperation operation = CommandLog.LogProcessStart(
                "git",
                "-c core.quotepath=false log --oneline --decorate",
                context.WorkingDirectory);
            operation.LogProcessEnd(0);
            return new FormGitCommandLog();
        }

        if (viewType == typeof(FormRecentReposSettings))
        {
            ILocalRepositoryManager history = RepositoryHistoryManager.Locals;
            IList<Repository> previous = ThreadHelper.JoinableTaskFactory.Run(history.LoadRecentHistoryAsync);
            try
            {
                ThreadHelper.JoinableTaskFactory.Run(() => history.SaveRecentHistoryAsync(
                [
                    new Repository(context.WorkingDirectory)
                    {
                        Anchor = Repository.RepositoryAnchor.AnchoredInTop,
                    },
                    new Repository(Path.GetDirectoryName(context.WorkingDirectory)!),
                ]));
                return new FormRecentReposSettings();
            }
            finally
            {
                ThreadHelper.JoinableTaskFactory.Run(() => history.SaveRecentHistoryAsync(previous));
            }
        }

        if (viewType == typeof(FormUpdates))
        {
            FormUpdates form = new(new Version(98, 0));
            typeof(FormUpdates).GetMethod("CheckForNewerVersion", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(form, [
                """
                [Version "99.1"]
                    ReleaseType = Major
                    DownloadPage = https://github.com/gitextensions/gitextensions/releases/download/v99.1/GitExtensions-x64-99.1.msi
                    NetRuntimeVersion = 99.0.2
                """]);
            typeof(FormUpdates).GetMethod("Done", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(form, null);
            return form;
        }

        if (viewType == typeof(FormAddFiles))
        {
            return new FormAddFiles(context.Commands);
        }

        if (viewType == typeof(FormCheckoutBranch))
        {
            return new FormCheckoutBranch(context.Commands, FeatureBranchName, remote: false);
        }

        if (viewType == typeof(FormGoToCommit))
        {
            return new FormGoToCommit(context.Commands);
        }

        if (viewType == typeof(FormCreateWorktree))
        {
            return new FormCreateWorktree(context.Commands, Path.TrimEndingDirectorySeparator(context.WorkingDirectory));
        }

        if (viewType == typeof(FormRevisionFilter))
        {
            return new FormRevisionFilter(context.Commands, new FilterInfo());
        }

        if (viewType == typeof(FormCheckoutRevision))
        {
            FormCheckoutRevision form = new(context.Commands);
            form.SetRevision("HEAD");
            return form;
        }

        if (viewType == typeof(FormDiff))
        {
            return new FormDiff(
                context.Commands,
                context.ParentRevision.ObjectId,
                context.HeadRevision.ObjectId,
                "HEAD~1",
                "HEAD");
        }

        if (viewType == typeof(FormCompareToBranch))
        {
            return new FormCompareToBranch(context.Commands, context.HeadRevision.ObjectId);
        }

        if (viewType == typeof(FormFormatPatch))
        {
            return new FormFormatPatch(context.Commands);
        }

        if (viewType == typeof(SearchControl))
        {
            return new SearchControl<string>(SearchCandidates, _ => { });
        }

        if (viewType == typeof(SearchWindow))
        {
            return new SearchWindow<string>(SearchCandidates);
        }

        if (viewType == typeof(FormCherryPick))
        {
            return new FormCherryPick(context.Commands, context.HeadRevision);
        }

        if (viewType == typeof(FormRevertCommit))
        {
            IGitModule module = Substitute.For<IGitModule>();
            module.WorkingDir.Returns(context.WorkingDirectory);
            module.IsMerge(context.HeadRevision.ObjectId).Returns(true);
            GitRevision secondParent = context.ParentRevision.Clone();
            secondParent.Author = "Second Parent Author";
            secondParent.Subject = "Preserve the second side of the representative merge";
            module.GetParentRevisions(context.HeadRevision.ObjectId).Returns([context.ParentRevision, secondParent]);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(Arg.Any<Type>()).Returns(call => context.Commands.GetService(call.Arg<Type>()));
            return new FormRevertCommit(commands, context.HeadRevision);
        }

        if (viewType == typeof(FormResetCurrentBranch))
        {
            return FormResetCurrentBranch.Create(
                context.Commands,
                context.ParentRevision,
                FormResetCurrentBranch.ResetType.Hard);
        }

        if (viewType == typeof(FormEdit))
        {
            FormEdit form = new(
                context.Commands,
                "namespace Recovered;\n\npublic static class LostObject\n{\n    public static string Restore() => \"Recovered content\";\n}\n",
                "recovered.cs");
            form.IsReadOnly = true;
            return form;
        }

        if (viewType == typeof(FormEditor))
        {
            FormEditor form = new();
            form.GetEditorTestAccessor().LoadText(
                "COMMIT_EDITMSG",
                "Port the file editor command\n\nPreserve the original encoding and preamble.\n",
                hasChanges: true);
            form.FindControl<Border>("panelMessage")!.IsVisible = true;
            return form;
        }

        if (viewType == typeof(FormVerify))
        {
            FormVerify form = new();
            FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.SetPreviewRows();
            accessor.ShowOther.IsChecked = true;
            return form;
        }

        if (viewType == typeof(FormClone))
        {
            return new FormClone(
                context.Commands,
                "https://github.com/gitextensions/gitextensions.git",
                openedFromProtocolHandler: false,
                gitModuleChanged: null);
        }

        if (viewType == typeof(FormCommit))
        {
            context.ResetCommitMessageForCapture();
            return new FormCommit(context.Commands);
        }

        if (viewType == typeof(FormCreateBranch))
        {
            return new FormCreateBranch(context.Commands, context.HeadRevision.ObjectId, "feature/");
        }

        if (viewType == typeof(FormCreateTag))
        {
            return new FormCreateTag(context.Commands, context.HeadRevision.ObjectId);
        }

        if (viewType == typeof(FormDeleteBranch))
        {
            return new FormDeleteBranch(context.Commands, [FeatureBranchName]);
        }

        if (viewType == typeof(FormDeleteTag))
        {
            return new FormDeleteTag(context.Commands, "v1.0");
        }

        if (viewType == typeof(FormFileHistory))
        {
            return new FormFileHistory(context.Commands, AppSourcePath, context.HeadRevision);
        }

        if (viewType == typeof(FormCommitDiff))
        {
            return new FormCommitDiff(context.Commands, context.HeadRevision.ObjectId);
        }

        if (viewType == typeof(FormViewPatch))
        {
            FormViewPatch form = new(context.Commands);
            form.GetTestAccessor().LoadPatchText(context.SamplePatch);
            return form;
        }

        if (viewType == typeof(FormInit))
        {
            return new FormInit(context.Commands, context.Module.WorkingDir, gitModuleChanged: null);
        }

        if (viewType == typeof(FormMergeBranch))
        {
            return new FormMergeBranch(context.Commands, FeatureBranchName);
        }

        if (viewType == typeof(FormPull))
        {
            return new FormPull(context.Commands, MainBranchName, RemoteName, GitPullAction.Merge);
        }

        if (viewType == typeof(FormPush))
        {
            return new FormPush(context.Commands, MainBranchName);
        }

        if (viewType == typeof(FormRebase))
        {
            return new FormRebase(context.Commands, FeatureBranchName);
        }

        if (viewType == typeof(FormApplyPatch))
        {
            return new FormApplyPatch(context.Commands);
        }

        if (viewType == typeof(FormArchive))
        {
            FormArchive form = new(context.Commands) { SelectedRevision = context.HeadRevision };
            form.SetDiffSelectedRevision(context.HeadRevision);
            return form;
        }

        if (viewType == typeof(FormRemotes))
        {
            return new FormRemotes(context.Commands) { PreselectRemoteOnLoad = RemoteName };
        }

        if (viewType == typeof(FormReflog))
        {
            return new FormReflog();
        }

        if (viewType == typeof(FormRenameBranch))
        {
            return new FormRenameBranch(context.Commands, FeatureBranchName);
        }

        if (viewType == typeof(FormResolveConflicts))
        {
            return new FormResolveConflicts(context.Commands);
        }

        if (viewType == typeof(FormMergeSubmodule))
        {
            const string filename = "submodule";
            ObjectId remoteId = ObjectId.Parse("3333333333333333333333333333333333333333");
            IGitModule module = Substitute.For<IGitModule>();
            IGitModule submodule = Substitute.For<IGitModule>();
            module.GetConflictAsync(filename).Returns(new ConflictData(
                new ConflictedFileData(context.ParentRevision.ObjectId, filename),
                new ConflictedFileData(context.HeadRevision.ObjectId, filename),
                new ConflictedFileData(remoteId, filename)));
            module.GetSubmodule(filename).Returns(submodule);
            submodule.GetCurrentCheckout().Returns(context.HeadRevision.ObjectId);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            return new FormMergeSubmodule(commands, filename);
        }

        if (viewType == typeof(FormStash))
        {
            return new FormStash(context.Commands);
        }

        if (viewType == typeof(FormChooseCommit))
        {
            return new FormChooseCommit(
                context.Commands,
                ObjectId.WorkTreeId.ToString(),
                showArtificial: true);
        }

        if (viewType == typeof(FormSelectMultipleBranches))
        {
            return new FormSelectMultipleBranches(context.Refs.Where(gitRef => gitRef.IsHead).ToArray());
        }

        if (viewType == typeof(FormResetChanges))
        {
            return new FormResetChanges(
                hasExistingFiles: true,
                hasNewFiles: true,
                "Reset the representative staged and unstaged changes?");
        }

        if (viewType == typeof(FindAndReplaceForm))
        {
            FindAndReplaceForm form = new();
            TextEditor editor = new() { Text = "Find representative text in the diff viewer." };
            FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
            accessor.SetEditor(editor);
            accessor.TxtLookFor.Text = "representative";
            form.ReplaceMode = false;
            return form;
        }

        // parity-scaffolding: Seeds the internal editor surface for paired capture.
        if (viewType == typeof(FileViewerInternal))
        {
            FileViewerInternal viewer = new();
            viewer.GetTestAccessor().TextEditor.Text = context.SamplePatch;
            return viewer;
        }

        // parity-scaffolding: Seeds the modeless git-grep dialog without opening it from a consumer.
        if (viewType == typeof(FormFindInCommitFilesGitGrep))
        {
            FormFindInCommitFilesGitGrep form = new(context.Commands)
            {
                GitGrepExpressionText = "representative|editor",
            };
            form.SetSearchItems(["representative|editor", "TODO|FIXME"]);
            form.SetShowFindInCommitFilesGitGrep(visible: true);
            return form;
        }

        if (viewType == typeof(FormGoToLine))
        {
            FormGoToLine form = new();
            form.SetMaxLineNumber(120);
            return form;
        }

        return (Control)(Activator.CreateInstance(viewType)
            ?? throw new InvalidOperationException($"Could not construct {viewType.FullName}."));
    }

    private static T GetFieldValue<T>(object owner, string fieldName) where T : class
    {
        for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
        {
            FieldInfo? field = type.GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field?.GetValue(owner) is T value)
            {
                return value;
            }
        }

        throw new InvalidOperationException($"Field '{fieldName}' was not found on {owner.GetType().FullName}.");
    }

    private static async Task PrepareViewAsync(Control root, CaptureContext context)
    {
        if (root is Dashboard or FormBrowse)
        {
            // parity-scaffolding: Both hosts use the same categorized history. Seed every cell
            // explicitly rather than depending on a preceding Dashboard capture's settings.
            Repository repository = new(context.Module.WorkingDir);
            await RepositoryHistoryManager.Locals.AddAsMostRecentAsync(repository.Path);
            await RepositoryHistoryManager.Locals.AssignCategoryAsync(repository, "Development");
            context.Commands.GetRequiredService<IUserRepositoriesListController>().ClearCache();
            context.Commands.GetRequiredService<IRepositoryHistoryUIService>().Invalidate();
        }

        PrepareView(root, context);
    }

    private static void PrepareView(Control root, CaptureContext context)
    {
        if (root is FormAbout formAbout)
        {
            FieldInfo thanksTimer = typeof(FormAbout).GetField("_thanksTimer", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("FormAbout._thanksTimer could not be found.");
            ((DispatcherTimer)thanksTimer.GetValue(formAbout)!).Stop();
        }

        if (root is EditNetSpell editNetSpell)
        {
            editNetSpell.Text = $"Describe the Avalonia spell-checking changes.{Environment.NewLine}{Environment.NewLine}This sentnce contains a deliberate misspeling and an overlong commit-message body line for visual verification.";
            editNetSpell.CheckSpelling();
        }

        if (root is ColorsSettingsPage colorsSettingsPage)
        {
            colorsSettingsPage.LoadSettings();
        }

        if (root is GitSettingsPage gitSettingsPage)
        {
            gitSettingsPage.LoadSettings();
        }

        if (root is AppearanceSettingsPage appearanceSettingsPage)
        {
            appearanceSettingsPage.LoadSettings();
        }

        if (root is SortingSettingsPage sortingSettingsPage)
        {
            sortingSettingsPage.LoadSettings();
        }

        if (root is AppearanceFontsSettingsPage appearanceFontsSettingsPage)
        {
            appearanceFontsSettingsPage.LoadSettings();
        }

        if (root is ConsoleStyleSettingsPage consoleStyleSettingsPage)
        {
            consoleStyleSettingsPage.LoadSettings();
        }

        if (root is RevisionLinksSettingsPage revisionLinksSettingsPage)
        {
            DistributedSettings settings = new(
                lowerPriority: null,
                new GitExtSettingsCache(
                    Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.settings"),
                    autoSave: false),
                GitExtensions.Extensibility.Settings.SettingLevel.Global);
            new ExternalLinksStorage().Save(
                settings,
                [
                    new ExternalLinkDefinition
                    {
                        Name = "GitHub - Issues",
                        Enabled = true,
                        SearchInParts =
                        {
                            ExternalLinkDefinition.RevisionPart.Message,
                            ExternalLinkDefinition.RevisionPart.LocalBranches,
                        },
                        SearchPattern = @"(?i)#\d+",
                        NestedSearchPattern = @"\d+",
                        UseRemotesPattern = "upstream|origin",
                        UseOnlyFirstRemote = true,
                        RemoteSearchInParts = { ExternalLinkDefinition.RemotePart.URL },
                        LinkFormats =
                        {
                            new ExternalLinkFormat
                            {
                                Caption = "Issue #{0}",
                                Format = "https://github.com/gitextensions/gitextensions/issues/{0}",
                            },
                        },
                    },
                ]);
            revisionLinksSettingsPage.GetTestAccessor().LoadFromSettings(settings);
        }

        if (root is HotkeysSettingsPage hotkeysSettingsPage)
        {
            hotkeysSettingsPage.LoadSettings();
            ControlHotkeys hotkeys = hotkeysSettingsPage.FindControl<ControlHotkeys>("controlHotkeys")!;
            hotkeys.FindControl<ListBox>("cmbSettings")!.SelectedIndex = 0;
        }

        if (root is AdvancedSettingsPage advancedSettingsPage)
        {
            advancedSettingsPage.LoadSettings();
        }

        if (root is ConfirmationsSettingsPage confirmationsSettingsPage)
        {
            confirmationsSettingsPage.LoadSettings();
        }

        if (root is BlameViewerSettingsPage blameViewerSettingsPage)
        {
            blameViewerSettingsPage.LoadSettings();
        }

        if (root is CommitDialogSettingsPage commitDialogSettingsPage)
        {
            commitDialogSettingsPage.LoadSettings();
        }

        if (root is FormBrowseRepoSettingsPage formBrowseRepoSettingsPage)
        {
            formBrowseRepoSettingsPage.LoadSettings();
        }

        if (root is ShellExtensionSettingsPage shellExtensionSettingsPage)
        {
            shellExtensionSettingsPage.LoadSettings();
        }

        if (root is ScriptsSettingsPage scriptsSettingsPage)
        {
            scriptsSettingsPage.LoadSettings();
        }

        if (root is OutputHistoryControl outputHistory)
        {
            outputHistory.TextBox.Text =
                $"12:34 git fetch --all{Environment.NewLine}" +
                $"See https://gitextensions.github.io/ for details.{Environment.NewLine}{Environment.NewLine}" +
                $"12:35 git push origin main{Environment.NewLine}" +
                $"Remote: https://github.com/gitextensions/gitextensions{Environment.NewLine}{Environment.NewLine}" +
                $"###{Environment.NewLine}";
        }

        if (root is FormStatus formStatus)
        {
            FieldInfo processCallback = typeof(FormStatus)
                .GetField("ProcessCallback", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("FormStatus.ProcessCallback could not be found.");
            processCallback.SetValue(formStatus, (Action<FormStatus>)(_ => { }));
        }

        if (root is FormSubmodules formSubmodules)
        {
            formSubmodules.GetTestAccessor().SetModules(
            [
                new GitSubmoduleInfo(
                    "avalonia",
                    "externals/avalonia",
                    "https://github.com/AvaloniaUI/Avalonia.git",
                    context.HeadRevision.ObjectId,
                    MainBranchName,
                    isInitialized: true,
                    isUpToDate: true),
                new GitSubmoduleInfo(
                    "documentation",
                    "docs",
                    "https://github.com/gitextensions/gitextensionsdoc.git",
                    context.ParentRevision.ObjectId,
                    "stable",
                    isInitialized: true,
                    isUpToDate: false),
            ]);
        }

        if (root is FormAddSubmodule formAddSubmodule)
        {
            formAddSubmodule.FindControl<ComboBox>("Directory")!.Text = "https://github.com/AvaloniaUI/Avalonia.git";
            formAddSubmodule.FindControl<ComboBox>("Branch")!.Text = "master";
        }

        if (root is FormManageWorktree formManageWorktree)
        {
            string rootPath = OperatingSystem.IsWindows() ? @"C:\Repos" : "/home/user/repos";
            GitWorktree main = new(Path.Combine(rootPath, "gitextensions"), GitWorktreeHeadType.Branch, context.HeadRevision.ObjectId.ToShortString(), MainBranchName, IsDeleted: false);
            GitWorktree feature = new(Path.Combine(rootPath, "gitextensions-feature"), GitWorktreeHeadType.Branch, context.ParentRevision.ObjectId.ToShortString(), FeatureBranchName, IsDeleted: false);
            GitWorktree deleted = new(Path.Combine(rootPath, "gitextensions-old"), GitWorktreeHeadType.Detached, context.ParentRevision.ObjectId.ToShortString(), null, IsDeleted: true);
            formManageWorktree.GetTestAccessor().SetWorktrees([main, feature, deleted], feature.Path);
        }

        if (root is FormReflog formReflog)
        {
            FormReflogTestSupport.Accessor accessor = formReflog.GetTestAccessor();
            accessor.Branches.ItemsSource = new[] { "HEAD", MainBranchName, $"{RemoteName}/{MainBranchName}" };
            accessor.Branches.SelectedIndex = 0;
            accessor.CurrentBranch.Content = $"current branch ({MainBranchName})";
            accessor.SetRefLines(
            [
                new RefLine(context.HeadRevision.ObjectId, "HEAD@{0}", "commit: Add Avalonia reflog dialog"),
                new RefLine(context.ParentRevision.ObjectId, "HEAD@{1}", "checkout: moving from feature/visual-parity to main"),
                new RefLine(ObjectId.Parse("3333333333333333333333333333333333333333"), "HEAD@{2}", "commit: Prepare representative repository"),
            ]);
        }

        if (root is SettingsLinkLabel settingsLinkLabel)
        {
            // parity-scaffolding: Give the standalone settings link visible representative content.
            GetRequiredControl<HyperlinkButton>(settingsLinkLabel, "linkLabel").Content = "Review this setting";
            GetRequiredControl<Button>(settingsLinkLabel, "pictureBox").IsVisible = true;
        }

        if (root is Window)
        {
            return;
        }

        SetCaptureUICommandsSource(root, context);
    }

    // parity-scaffolding: Preserve product-owned command propagation in standalone composites.
    internal static void SetCaptureUICommandsSource(Control root, IGitUICommandsSource source)
    {
        foreach (GitModuleControl moduleControl in new[] { root }
                     .Concat(root.GetLogicalDescendants().OfType<Control>())
                     .OfType<GitModuleControl>())
        {
            if (!moduleControl.TryGetUICommandsDirect(out _))
            {
                moduleControl.UICommandsSource = source;
            }
        }
    }

    private static async Task SeedStandaloneControlAsync(Control root, CaptureContext context)
    {
        if (root is BranchSelector branchSelector)
        {
            branchSelector.Initialize(remote: false, containObjectIds: null);
            return;
        }

        if (root is InteractiveGitActionControl interactiveGitActionControl)
        {
            interactiveGitActionControl.GetTestAccessor().SetGitAction(
                InteractiveGitActionControl.GitAction.Rebase,
                conflicts: false);
            return;
        }

        if (root is GitUI.UserControls.Settings.SettingsCheckBox settingsCheckBox)
        {
            settingsCheckBox.Text = "Enable representative setting";
            settingsCheckBox.ToolTipText = "Representative setting information";
            return;
        }

        if (root is WaitSpinner waitSpinner)
        {
            waitSpinner.IsAnimating = false;
            waitSpinner.SetProgressForCapture(7);
            return;
        }

        if (root is LoadingControl loadingControl)
        {
            loadingControl.IsAnimating = false;
            WaitSpinner loadingSpinner = loadingControl.GetLogicalDescendants().OfType<WaitSpinner>().Single();
            loadingSpinner.SetProgressForCapture(7);
            return;
        }

        if (root is WatermarkComboBox watermarkComboBox)
        {
            watermarkComboBox.Watermark = "Filter files using a regular expression...";
            return;
        }

        if (root is CaseSensitiveComboBox caseSensitiveComboBox)
        {
            caseSensitiveComboBox.ItemsSource = new[] { "Main", "main", "release/1.0" };
            caseSensitiveComboBox.Text = "main";
            caseSensitiveComboBox.RaiseEvent(new Avalonia.Input.FocusChangedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
            return;
        }

        if (root is Dashboard dashboard)
        {
            // parity-scaffolding: Use the same isolated repository-history seed and product
            // controller as the reference worker, not differently named synthetic repositories.
            typeof(UserRepositoriesList).GetField("<Controller>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(dashboard.userRepositoriesList, context.Commands.GetRequiredService<IUserRepositoriesListController>());
            dashboard.userRepositoriesList.Initialize(context.Commands.GetRequiredService<IRepositoryHistoryUIService>());
            dashboard.RefreshContent();
            return;
        }

        if (root is RepoObjectsTree repositoryTree
            && Environment.GetEnvironmentVariable(CaptureRepoTreeContextEnvironmentVariable) is not ("worktree" or "submodule"))
        {
            // parity-scaffolding: Match the reference consumer's actual refs, empty stash
            // snapshot, root selection and expansion. Synthetic worktree/submodule states
            // remain separate opt-in cases below, never inputs to the normal paired matrix.
            ICheckRefs refsSource = Substitute.For<ICheckRefs>();
            refsSource.Contains(Arg.Any<ObjectId>()).Returns(call => context.Refs.Any(gitRef => gitRef.ObjectId == call.Arg<ObjectId>()));
            IRevisionGridInfo revisionGridInfo = Substitute.For<IRevisionGridInfo>();
            revisionGridInfo.CurrentCheckout.Returns(context.HeadRevision.ObjectId);
            revisionGridInfo.GetCurrentBranch().Returns(context.Module.GetSelectedBranch(emptyIfDetached: true));
            repositoryTree.Initialize(aheadBehindDataProvider: null, _ => { }, refsSource, revisionGridInfo);
            repositoryTree.RefreshRevisionsLoading(context.Module.GetRefs, new Lazy<IReadOnlyCollection<GitRevision>>(() => []), Task.Run(context.Module.GetWorktrees), forceRefresh: true);
            repositoryTree.RefreshRevisionsLoaded();
            TreeView tree = repositoryTree.GetTestAccessor().TreeView;
            foreach (TreeViewItem rootNode in tree.Items.Cast<TreeViewItem>())
            {
                rootNode.IsExpanded = rootNode.Tag is RemoteBranchTree;
            }

            TreeViewItem branches = tree.Items.Cast<TreeViewItem>().First();
            branches.IsExpanded = true;
            tree.SelectedItems?.Clear();
            tree.SelectedItem = branches;
            return;
        }

        if (root is RevisionGpgInfoControl revisionGpgInfo)
        {
            revisionGpgInfo.DisplayGpgInfo(new GpgInfo(
                CommitStatus.GoodSignature,
                "Good signature from Visual Parity <visual@example.com>\nPrimary key fingerprint: 0123 4567 89AB CDEF",
                TagStatus.OneGood,
                "Good signature on tag v1.0.0\nTagger: Visual Parity <visual@example.com>"));
            return;
        }

        if (root is RevisionDiffControl revisionFileTree)
        {
            IReadOnlyList<GitItemStatus> treeItems = context.Module.GetTreeFiles(context.HeadRevision.ObjectId, full: true);
            revisionFileTree.FileStatusList.SetDiffs(
                [new FileStatusWithDescription(null, context.HeadRevision, "File tree", treeItems)],
                isFileTreeMode: true);
            revisionFileTree.FileStatusList.SelectFileOrFolder(RelativePath.From(AppSourcePath));
            FileStatusItem fileStatusItem = revisionFileTree.FileStatusList.SelectedFileStatusItem!;
            await revisionFileTree.FileViewer.ViewGitItemAsync(fileStatusItem, line: null, openWithDifftool: null);
            return;
        }

        if (root is CommitDiff commitDiff)
        {
            commitDiff.SetRevision(context.HeadRevision.ObjectId, AppSourcePath);
            await WaitForCommitDiffAsync(commitDiff);
            return;
        }

        if (root is BlameControl blame)
        {
            await SeedBlameControlAsync(blame, context);
            return;
        }

        Control[] controls =
        [
            root,
            .. root.GetLogicalDescendants().OfType<Control>(),
        ];

        foreach (Control control in controls)
        {
            switch (control)
            {
                case RepoObjectsTree repoObjectsTree:
                    repoObjectsTree.SetRefs(context.Refs, context.Stashes, MainBranchName);
                    string worktreeRoot = OperatingSystem.IsWindows() ? @"C:\Repos" : "/home/user/repos";
                    repoObjectsTree.GetTestAccessor().SetWorktrees(
                    [
                        new GitWorktree(Path.Combine(worktreeRoot, "gitextensions"), GitWorktreeHeadType.Branch, context.HeadRevision.ObjectId.ToString(), MainBranchName, IsDeleted: false),
                        new GitWorktree(Path.Combine(worktreeRoot, "gitextensions.worktrees", "feature-ui"), GitWorktreeHeadType.Branch, context.ParentRevision.ObjectId.ToString(), FeatureBranchName, IsDeleted: false),
                        new GitWorktree(Path.Combine(worktreeRoot, "gitextensions.worktrees", "old-review"), GitWorktreeHeadType.Detached, context.ParentRevision.ObjectId.ToString(), null, IsDeleted: true),
                    ], Path.Combine(worktreeRoot, "gitextensions"));
                    repoObjectsTree.GetTestAccessor().SetSubmodules(new SubmoduleInfoResult
                    {
                        TopProject = new SubmoduleInfo("gitextensions (main)", context.WorkingDirectory, bold: true),
                        AllSubmodules =
                        {
                            new SubmoduleInfo("externals/AvaloniaEdit (main)", Path.Combine(context.WorkingDirectory, "externals", "AvaloniaEdit"), bold: false),
                            new SubmoduleInfo("externals/NetSpell.SpellChecker (release)", Path.Combine(context.WorkingDirectory, "externals", "NetSpell.SpellChecker"), bold: false),
                            new SubmoduleInfo("samples/ThemePreview (feature/colors)", Path.Combine(context.WorkingDirectory, "externals", "AvaloniaEdit", "samples", "ThemePreview"), bold: false),
                        },
                    });
                    break;

                case CommitInfo commitInfo:
                    commitInfo.Revision = context.HeadRevision;
                    break;

                case CommitInfoHeader commitInfoHeader:
                    commitInfoHeader.ShowCommitInfo(context.HeadRevision, [context.ParentRevision.ObjectId]);
                    break;

                case CommitSummaryUserControl summary:
                    summary.Revision = context.HeadRevision;
                    break;

                case BranchComboBox branchComboBox:
                    branchComboBox.BranchesToSelect = context.Refs.Where(gitRef => gitRef.IsHead).ToArray();
                    branchComboBox.SetSelectedText(MainBranchName);
                    break;

                case FileViewer fileViewer:
                    fileViewer.ViewPatch(context.SamplePatch);
                    break;

                case FileStatusList fileStatusList:
                    int splitIndex = Math.Max(1, context.ChangedFiles.Count / 2);
                    fileStatusList.GroupByRevision = true;
                    if (Environment.GetEnvironmentVariable(CaptureFileStatusTreeEnvironmentVariable) == "1")
                    {
                        fileStatusList.SetDiffs(
                        [
                            new FileStatusWithDescription(
                                null,
                                context.HeadRevision,
                                "Diff with parent",
                                [.. context.ChangedFiles.Take(splitIndex)]),
                            new FileStatusWithDescription(
                                null,
                                context.HeadRevision,
                                "Working directory",
                                [.. context.ChangedFiles.Skip(splitIndex)]),
                        ],
                        isFileTreeMode: true);
                    }
                    else
                    {
                        // parity-scaffolding: Match the original standalone list's revision pairs and group order.
                        fileStatusList.SetStashDiffs(
                            context.HeadRevision,
                            new GitRevision(ObjectId.IndexId),
                            "Working directory",
                            [.. context.ChangedFiles.Skip(splitIndex)],
                            new GitRevision(ObjectId.WorkTreeId),
                            "Diff with parent",
                            [.. context.ChangedFiles.Take(splitIndex)]);
                    }

                    if (ReferenceEquals(fileStatusList, root)
                        && Environment.GetEnvironmentVariable(CaptureFileStatusTreeEnvironmentVariable) != "1")
                    {
                        fileStatusList.SetFilter("src|CHANGELOG");
                        // parity-scaffolding: Keep the paired context-menu capture on the same fixture path as WinForms.
                        fileStatusList.ClearSelected();
                        fileStatusList.SelectFileOrFolder(RelativePath.From("CHANGELOG.md")).Should().BeTrue();
                        fileStatusList.SelectedGitItems.Should().ContainSingle(item => item.Name == "CHANGELOG.md" && !item.IsSubmodule);
                    }

                    break;

                case ChecklistSettingsPage checklist:
                    SeedChecklist(checklist);
                    break;

                case RevisionGridControl revisionGrid:
                    revisionGrid.ReloadRevisions(context.Module);
                    break;

                case PatchGrid patchGrid:
                    SeedPatchGrid(patchGrid, context);
                    break;

                case CommitPickerSmallControl commitPicker:
                    SeedCommitPicker(commitPicker, context);
                    break;

                case PasswordInput passwordInput:
                    GetRequiredControl<TextBox>(passwordInput, "Password").Text = "representative-secret";
                    break;

                case RemotesComboboxControl remotes:
                    ComboBox comboBox = GetRequiredControl<ComboBox>(remotes, "comboBoxRemotes");
                    comboBox.ItemsSource = new[] { RemoteName, "upstream" };
                    comboBox.SelectedIndex = 0;
                    break;
            }
        }
    }

    private static async Task SeedBlameControlAsync(BlameControl blame, CaptureContext context)
    {
        string[] lines = context.SampleBlame
            .ReplaceLineEndings("\n")
            .TrimEnd('\n')
            .Split('\n');
        BlameControlTestSupport.Accessor accessor = blame.GetBlameTestAccessor();
        IReadOnlyList<System.Drawing.Color> colors = accessor.GetAgeBucketGradientColors();
        byte[] avatar = (await new InitialsAvatarProvider().GetAvatarAsync(
            "avalonia.contributor@example.com",
            "Avalonia Contributor",
            Math.Max(1, (int)Math.Ceiling(blame.BlameAuthor.TextEditor.FontSize) + 1)))!;
        GitBlameEntry[] entries = lines
            .Select((_, index) => new GitBlameEntry
            {
                Avatar = index % 4 == 0 ? avatar : null,
                AgeBucketIndex = index % colors.Count,
                AgeBucketColor = colors[index % colors.Count],
            })
            .ToArray();
        string gutter = string.Join(
            '\n',
            lines.Select((_, index) => index % 4 == 0 ? $"2026-07-{20 - (index % 7):00} - Avalonia Contributor" : string.Empty));

        await Task.WhenAll(
            accessor.BlameFile.ViewTextAsync(AppSourcePath, context.SampleBlame),
            blame.BlameAuthor.ViewTextAsync("committer.txt", gutter));
        blame.BlameAuthor.SetGitBlameGutter(entries);
    }

    private static void SeedChecklist(ChecklistSettingsPage checklist)
    {
        // parity-scaffolding: Keep registry, shell-tool, and Git configuration identical across paired hosts.
        (string Name, string Message, bool Valid)[] rows =
        [
            ("GitFound", "Git 2.52.0 is found on your computer.", true),
            ("UserNameSet", "A username and an email address are configured.", true),
            ("MergeTool", "You need to configure merge tool in order to solve merge conflicts.", false),
            ("DiffTool", "You should configure a diff tool to show file diff in external program.", false),
            ("ShellExtensionsRegistered", "Shell extensions registered properly.", true),
            ("GitBinFound", "Linux tools (sh) not found. To solve this problem you can set the correct path in settings.", false),
            ("GitExtensionsInstall", "Git Extensions is properly registered.", true),
            ("SshConfig", "Default SSH client, OpenSSH, will be used.", true),
            ("translationConfig", "There is no language configured for Git Extensions.", false),
        ];
        foreach ((string name, string message, bool valid) in rows)
        {
            Button status = GetRequiredControl<Button>(checklist, name);
            Button fix = GetRequiredControl<Button>(
                checklist,
                $"{name}_Fix");
            System.Drawing.Color background = GetChecklistColor(valid);
            status.Content = message;
            status.IsVisible = true;
            status.Background = new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(background));
            System.Drawing.Color controlText = status.ActualThemeVariant == ThemeVariant.Dark
                ? System.Drawing.Color.FromArgb(240, 240, 240)
                : System.Drawing.Color.Black;
            status.Foreground = new SolidColorBrush(
                AvaloniaThemeResources.ToMediaColor(controlText.AdaptForeColor(background)));
            fix.IsVisible = !valid;
        }

        GetRequiredControl<Button>(checklist, "GcmDetected").IsVisible = false;
        GetRequiredControl<Button>(checklist, "GcmDetectedFix").IsVisible = false;
        GetRequiredControl<CheckBox>(checklist, "CheckAtStartup").IsChecked = true;

        static System.Drawing.Color GetChecklistColor(bool valid)
        {
            System.Drawing.Color color = valid
                ? System.Drawing.Color.FromArgb(128, 255, 128)
                : System.Drawing.Color.FromArgb(255, 128, 128);
            return WinFormsShims.Application.SystemColorMode == WinFormsShims.SystemColorMode.Dark
                ? color.DimColor()
                : color;
        }
    }

    private static void SeedPatchGrid(PatchGrid patchGrid, CaptureContext context)
    {
        patchGrid.IsManagingRebase = true;
        PatchFile[] patches =
        [
            new PatchFile
            {
                Action = "pick",
                Name = "0001",
                ObjectId = context.HeadRevision.ObjectId,
                Subject = HeadCommitSubject,
                Author = "Avalonia Contributor",
                Date = "2026-07-17",
                IsNext = true,
            },
            new PatchFile
            {
                Action = "reword",
                Name = "0002",
                ObjectId = context.ParentRevision.ObjectId,
                Subject = InitialCommitSubject,
                Author = "Git Extensions Team",
                Date = "2026-07-16",
            },
        ];
        GetRequiredControl<ListBox>(patchGrid, "Patches").ItemsSource = patches;
    }

    private static void SeedCommitPicker(CommitPickerSmallControl commitPicker, CaptureContext context)
    {
        GetRequiredControl<TextBox>(commitPicker, "textBoxCommitHash").Text = context.HeadRevision.ObjectId.ToShortString();
        GetRequiredControl<TextBlock>(commitPicker, "lbCommits").Text = "(+2-0)";
    }

    private static T GetRequiredControl<T>(Control root, string name)
        where T : Control
        => root.FindControl<T>(name)
            ?? throw new InvalidOperationException($"{root.GetType().Name}.{name} could not be found.");

    private static async Task WaitForAsyncViewsAsync(
        Control root,
        CaptureContext context,
        CaptureStatePlan? state = null)
    {
        if (root is FormCreateWorktree formCreateWorktree)
        {
            ComboBox branches = formCreateWorktree.GetTestAccessor().Branches;
            string selectedBranch = context.Module.GetSelectedBranch();
            int expectedCount = context.Module.GetRefs(RefsFilter.Heads).Count(branch => branch.Name != selectedBranch);
            Stopwatch branchStopwatch = Stopwatch.StartNew();
            while ((branches.ItemCount != expectedCount || branches.PlaceholderText == GitUI.TranslatedStrings.LoadingData)
                   && branchStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            branches.ItemCount.Should().Be(expectedCount, "the runtime worktree branch loader must finish before capture");
            branches.PlaceholderText.Should().NotBe(GitUI.TranslatedStrings.LoadingData);
        }

        if (root is CreatePullRequestForm createPullRequestForm)
        {
            CreatePullRequestFormTestSupport.Accessor accessor = createPullRequestForm.GetTestAccessor();
            if (state?.Id == "initial.loading")
            {
                Stopwatch loadingStopwatch = Stopwatch.StartNew();
                while (!root.GetVisualDescendants().OfType<LoadingControl>().Any()
                       && loadingStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                root.GetVisualDescendants().OfType<LoadingControl>().Should().ContainSingle();
                accessor.CreateEnabled.Should().BeFalse();
                return;
            }

            if (state?.Id == "branches.loading")
            {
                Stopwatch branchesStopwatch = Stopwatch.StartNew();
                while ((root.GetVisualDescendants().OfType<LoadingControl>().Any()
                        || accessor.TargetRepositories.ItemCount == 0)
                       && branchesStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                root.GetVisualDescendants().OfType<LoadingControl>().Should().BeEmpty();
                accessor.TargetRepositories.ItemCount.Should().BeGreaterThan(0);
                accessor.SourceBranches.ItemCount.Should().Be(0);
                accessor.TargetBranches.ItemCount.Should().Be(0);
                accessor.CreateEnabled.Should().BeFalse();
                return;
            }

            // parity-scaffolding: Wait for both provider branch loaders before capturing the settled form.
            Button create = GetRequiredControl<Button>(root, "_createBtn");
            Stopwatch createStopwatch = Stopwatch.StartNew();
            while (!create.IsEnabled && createStopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            create.IsEnabled.Should().BeTrue();
        }

        if (root is ForkAndCloneForm forkAndCloneForm)
        {
            ForkAndCloneFormTestSupport.Accessor accessor = forkAndCloneForm.GetTestAccessor();
            if (state?.Id == "initial.loading")
            {
                Stopwatch loadingStopwatch = Stopwatch.StartNew();
                while (accessor.MyRepositories.ItemCount == 0
                       && loadingStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                accessor.MyRepositoryNames.Should().ContainSingle().Which.Should().Contain("LOADING");
                accessor.CloneEnabled.Should().BeFalse();
                return;
            }

            if (state?.Id == "owned.error")
            {
                Stopwatch errorStopwatch = Stopwatch.StartNew();
                while (!accessor.HelpText.Contains("Deterministic owned repository failure", StringComparison.Ordinal)
                       && errorStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                accessor.MyRepositories.ItemCount.Should().Be(0);
                accessor.HelpText.Should().Contain("Failed to get repositories");
                accessor.HelpText.Should().Contain("Deterministic owned repository failure");
                return;
            }

            // parity-scaffolding: Wait for the provider-owned repository list to replace its loading row.
            ListBox repositories = GetRequiredControl<ListBox>(root, "myReposLV");
            Stopwatch repositoryStopwatch = Stopwatch.StartNew();
            while ((repositories.ItemCount == 0
                    || accessor.MyRepositoryNames.Any(name => name.Contains("LOADING", StringComparison.Ordinal)))
                   && repositoryStopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            repositories.ItemCount.Should().BeGreaterThan(0);
        }

        if (root is ViewPullRequestsForm viewPullRequestsForm)
        {
            // parity-scaffolding: Wait for the selected provider's pull request, diff, selected-file,
            // and discussion loaders so the capture cannot record a settled row over an empty viewer.
            ViewPullRequestsFormTestSupport.Accessor accessor = viewPullRequestsForm.GetTestAccessor();
            ListBox pullRequests = GetRequiredControl<ListBox>(root, "_pullRequestsList");
            ListBox discussion = GetRequiredControl<ListBox>(root, "_discussionWB");
            if (state?.Id == "initial.loading")
            {
                Stopwatch loadingStopwatch = Stopwatch.StartNew();
                while (!root.GetVisualDescendants().OfType<LoadingControl>().Any()
                       && loadingStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                root.GetVisualDescendants().OfType<LoadingControl>().Should().ContainSingle();
                accessor.HostedRepositories.ItemCount.Should().Be(0);
                return;
            }

            if (state?.Id == "provider.empty")
            {
                Stopwatch emptyStopwatch = Stopwatch.StartNew();
                while (root.GetVisualDescendants().OfType<LoadingControl>().Any()
                       && emptyStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                root.GetVisualDescendants().OfType<LoadingControl>().Should().BeEmpty();
                accessor.HostedRepositories.ItemCount.Should().Be(0);
                pullRequests.ItemCount.Should().Be(0);
                return;
            }

            if (state?.Id == "pull-requests.loading")
            {
                Stopwatch pullRequestLoadingStopwatch = Stopwatch.StartNew();
                while ((root.GetVisualDescendants().OfType<LoadingControl>().Any()
                        || accessor.HostedRepositories.ItemCount == 0
                        || pullRequests.ItemCount == 0)
                       && pullRequestLoadingStopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                root.GetVisualDescendants().OfType<LoadingControl>().Should().BeEmpty();
                accessor.HostedRepositories.ItemCount.Should().BeGreaterThan(0);
                accessor.PullRequestTitles.Should().BeEmpty();
                pullRequests.ItemCount.Should().Be(1);
                accessor.HostedRepositories.IsEnabled.Should().BeFalse();
                return;
            }

            Stopwatch pullRequestStopwatch = Stopwatch.StartNew();
            while ((pullRequests.ItemCount == 0
                    || accessor.DiffItems.Count == 0
                    || string.IsNullOrEmpty(accessor.DiffText)
                    || discussion.ItemCount == 0)
                   && pullRequestStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            pullRequests.ItemCount.Should().BeGreaterThan(0);
            accessor.DiffItems.Should().NotBeEmpty();
            accessor.DiffText.Should().NotBeNullOrEmpty();
            discussion.ItemCount.Should().BeGreaterThan(0);
        }

        if (root is FormGoToCommit)
        {
            // parity-scaffolding: Wait for the reference/tag loaders so the capture records the settled dialog.
            ComboBox tags = GetRequiredControl<ComboBox>(root, "comboBoxTags");
            ComboBox branches = GetRequiredControl<ComboBox>(root, "comboBoxBranches");
            Stopwatch refsStopwatch = Stopwatch.StartNew();
            while ((tags.Text == GitUI.TranslatedStrings.LoadingData || branches.Text == GitUI.TranslatedStrings.LoadingData)
                   && refsStopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            tags.Text.Should().NotBe(GitUI.TranslatedStrings.LoadingData);
            branches.Text.Should().NotBe(GitUI.TranslatedStrings.LoadingData);
        }

        if (root is FormDiff formDiff)
        {
            // parity-scaffolding: Wait for the diff list and selected-file viewer to settle.
            WorkflowViewTestSupport.DiffAccessor accessor = formDiff.GetDiffTestAccessor();
            Stopwatch diffStopwatch = Stopwatch.StartNew();
            while ((accessor.DiffFiles.AllItemsCount == 0 || string.IsNullOrEmpty(accessor.DiffText.TextEditor.Text))
                   && diffStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            accessor.DiffFiles.AllItems.Should().NotBeEmpty();
            accessor.DiffText.TextEditor.Text.Should().NotBeEmpty();
        }

        if (root is FormBlame formBlame)
        {
            // parity-scaffolding: Wait for repository-backed blame text before capturing the editor surface.
            BlameControl.TestAccessor accessor = formBlame.FindControl<BlameControl>("blameControl1")!.GetTestAccessor();
            Stopwatch blameStopwatch = Stopwatch.StartNew();
            while (string.IsNullOrEmpty(accessor.BlameFile.TextEditor.Text)
                   && blameStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            accessor.BlameFile.TextEditor.Text.Should().NotBeEmpty();
        }

        if (root is FormLog formLog)
        {
            // parity-scaffolding: Wait for the selected revision's file list and viewer to settle together.
            DialogTestSupport.LogAccessor accessor = formLog.GetTestAccessor();
            TextBlock loadingStatus = GetRequiredControl<TextBlock>(accessor.RevisionGrid, "lblLoadingStatus");
            Stopwatch revisionStopwatch = Stopwatch.StartNew();
            while (!IsLoadingComplete(loadingStatus.Text)
                   && revisionStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            IsLoadingComplete(loadingStatus.Text).Should().BeTrue();
            ObjectId head = accessor.RevisionGrid.CurrentCheckout;
            head.IsZero.Should().BeFalse();
            accessor.RevisionGrid.SetSelectedRevision(head).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            Stopwatch logStopwatch = Stopwatch.StartNew();
            while ((accessor.DiffFiles.AllItemsCount == 0
                    || string.IsNullOrEmpty(accessor.DiffViewer.TextEditor.Text))
                   && logStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            accessor.DiffFiles.AllItems.Should().NotBeEmpty();
            accessor.DiffViewer.TextEditor.Text.Should().NotBeEmpty();
        }

        if (root is FormAddToGitIgnore formAddToGitIgnore)
        {
            // parity-scaffolding: The headless dispatcher does not complete AsyncLoader's delayed
            // main-thread continuation; publish the same repository query through the product boundary.
            ListBox preview = formAddToGitIgnore.FindControl<ListBox>("_NO_TRANSLATE_Preview")!;
            await Task.Delay(350);
            Dispatcher.UIThread.RunJobs();
            formAddToGitIgnore.UpdateIgnorePreview(context.Module.GetIgnoredFiles(["src/*.cs"]));

            preview.IsEnabled.Should().BeTrue();
            preview.ItemCount.Should().BeGreaterThan(0);
        }

        if (root is FormGitIgnore formGitIgnore)
        {
            await WaitForEditorContentAsync(formGitIgnore.GetTestAccessor().Editor, ".gitignore");
        }

        if (root is FormGitAttributes formGitAttributes)
        {
            await WaitForEditorContentAsync(formGitAttributes.GetTestAccessor().Editor, ".gitattributes");
        }

        if (root is FormMailMap formMailMap)
        {
            await WaitForEditorContentAsync(formMailMap.GetTestAccessor().Editor, ".mailmap");
        }

        if (root is FormSparseWorkingCopy formSparseWorkingCopy)
        {
            await WaitForEditorContentAsync(formSparseWorkingCopy.GetTestAccessor().Editor, ".git/info/sparse-checkout");
        }

        if (FindNamedControl(root, "listBoxSearchResult") is ListBox searchResults
            && FindNamedControl(root, "txtSearchBox") is TextBox searchText
            && !string.IsNullOrEmpty(searchText.Text))
        {
            // parity-scaffolding: Wait for SearchControl's AsyncLoader before driving result-list states.
            Stopwatch searchStopwatch = Stopwatch.StartNew();
            while (searchResults.ItemCount == 0 && searchStopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            searchResults.ItemCount.Should().BeGreaterThan(0);
        }

        if ((Environment.GetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable) == "1"
             || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(CaptureRepositoryEnvironmentVariable)))
            && root is FormBrowse formBrowse)
        {
            // Both internally seeded and caller-supplied paired repositories must settle HEAD
            // in the Commit tab before a lower tab is opened; WinForms retains that hidden
            // commit content, and opening menus must not race selection-dependent state.
            TextBlock loadingStatus = GetRequiredControl<TextBlock>(formBrowse.RevisionGrid, "lblLoadingStatus");
            Stopwatch revisionStopwatch = Stopwatch.StartNew();
            while (!IsLoadingComplete(loadingStatus.Text)
                   && revisionStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            IsLoadingComplete(loadingStatus.Text).Should().BeTrue();
            await formBrowse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(15));
            await SelectAndWaitForFormBrowseRevisionAsync(formBrowse, context.HeadRevision);

            // Selection can refresh repository state again; retain the completed push counter,
            // not ResetBeforeUpdate's transient empty text and preserved old button width.
            await formBrowse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(15));

            // Wait for this fixture's status count so captures cannot race the monitor.
            // An externally supplied paired repository may be clean; the internally seeded
            // repository has three changes, but that count is not a universal capture fact.
            Button commitButton = GetRequiredControl<Button>(formBrowse, "toolStripButtonCommit");
            string expectedStatusSuffix = $"({context.ChangedFiles.Count})";
            Stopwatch statusStopwatch = Stopwatch.StartNew();
            while (!(commitButton.Content?.ToString()?.EndsWith(expectedStatusSuffix, StringComparison.Ordinal) ?? false)
                   && statusStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            commitButton.Content?.ToString().Should().EndWith(expectedStatusSuffix);

            IReadOnlyList<string> submodulePaths = context.Module.GetSubmodulesLocalPaths(recursive: false);
            if (submodulePaths.Count > 0)
            {
                RepoObjectsTree.TestAccessor repoTree = formBrowse.repoObjectsTree.GetTestAccessor();
                SubmoduleTree submoduleTree = repoTree.TreeView.Items.Cast<TreeViewItem>()
                    .Select(item => item.Tag)
                    .OfType<SubmoduleTree>()
                    .Single();
                int expectedSubmoduleNodeCount = submodulePaths.Count + 1;
                Stopwatch submoduleStopwatch = Stopwatch.StartNew();
                while (submoduleTree.DescendantsAndSelf().OfType<SubmoduleNode>().Count() < expectedSubmoduleNodeCount
                       && submoduleStopwatch.Elapsed < TimeSpan.FromSeconds(15))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                submoduleTree.DescendantsAndSelf().OfType<SubmoduleNode>().Should().HaveCount(expectedSubmoduleNodeCount,
                    "the paired Browse capture must wait for the repository's real submodule provider");
            }
        }

        if (Environment.GetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable) == "1"
            && root is FormVerify)
        {
            // parity-scaffolding: Let Fluent scrollbars finish their fade before exact pixel comparison.
            await Task.Delay(1200);
            Dispatcher.UIThread.RunJobs();
        }

        if (Environment.GetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable) == "1"
            && root is FormCommit formCommit)
        {
            // parity-scaffolding: Wait for the selected-file diff so the control tree cannot race its loader.
            FileViewer selectedDiff = GetRequiredControl<FileViewer>(formCommit, "SelectedDiff");
            Stopwatch diffStopwatch = Stopwatch.StartNew();
            while (string.IsNullOrEmpty(selectedDiff.TextEditor.Text)
                   && diffStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            selectedDiff.TextEditor.Text.Should().NotBeEmpty();
        }

        if (root is EditNetSpell)
        {
            await Task.Delay(300);
            Dispatcher.UIThread.RunJobs();
        }

        if (root is FormFileHistory fileHistory)
        {
            FileViewer diff = GetRequiredControl<FileViewer>(fileHistory, "Diff");
            Stopwatch diffStopwatch = Stopwatch.StartNew();
            while (string.IsNullOrEmpty(diff.TextEditor.Text)
                   && diffStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            diff.TextEditor.Text.Should().NotBeEmpty();
        }

        if (root is FormStash formStash)
        {
            // The source capture waits for the asynchronous worktree refresh before rendering.
            // Do the same here so a transient loading overlay is never treated as dialog state.
            Control loading = GetRequiredControl<Control>(formStash, "Loading");
            ComboBox stashes = GetRequiredControl<ComboBox>(formStash, "Stashes");
            Stopwatch stashStopwatch = Stopwatch.StartNew();
            while ((loading.IsVisible || !stashes.IsEnabled)
                   && stashStopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            loading.IsVisible.Should().BeFalse();
            stashes.IsEnabled.Should().BeTrue();

            // FormStash starts a file preview from the selected file.
            if (formStash.Stashed.SelectedItem is not null)
            {
                FileViewer view = GetRequiredControl<FileViewer>(formStash, "View");
                Stopwatch diffStopwatch = Stopwatch.StartNew();
                while (string.IsNullOrEmpty(view.TextEditor.Text)
                       && diffStopwatch.Elapsed < TimeSpan.FromSeconds(15))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                view.TextEditor.Text.Should().NotBeEmpty();
            }
        }

        CommitDiff? commitDiff = root as CommitDiff
            ?? root.GetLogicalDescendants()
                .OfType<CommitDiff>()
                .FirstOrDefault(control => TopLevel.GetTopLevel(control) is not null);
        if (commitDiff is not null)
        {
            await WaitForCommitDiffAsync(commitDiff);
        }

        TextBlock[] loadingStatuses =
        [
            .. new[] { root }
                .Concat(root.GetLogicalDescendants().OfType<Control>())
                .OfType<RevisionGridControl>()
                .Select(revisionGrid => revisionGrid.FindControl<TextBlock>("lblLoadingStatus"))
                .OfType<TextBlock>(),
        ];
        if (loadingStatuses.Length == 0)
        {
            Dispatcher.UIThread.RunJobs();
            return;
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        while (loadingStatuses.Any(status => !IsLoadingComplete(status.Text))
               && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        loadingStatuses.Should().OnlyContain(status => IsLoadingComplete(status.Text));
    }

    private static async Task SelectAndWaitForFormBrowseRevisionAsync(FormBrowse formBrowse, GitRevision revision)
    {
        Stopwatch selectionStopwatch = Stopwatch.StartNew();
        int stableObservationCount = 0;
        while (stableObservationCount < 10 && selectionStopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            if (formBrowse.RevisionGrid.SelectedRevision?.ObjectId != revision.ObjectId)
            {
                formBrowse.RevisionGrid.SetSelectedRevision(revision.ObjectId).Should().BeTrue();
            }

            Dispatcher.UIThread.RunJobs();
            stableObservationCount = formBrowse.RevisionGrid.GetSelectedRevisions() is [{ ObjectId: var selectedId }]
                                     && selectedId == revision.ObjectId
                ? stableObservationCount + 1
                : 0;
            await Task.Delay(25);
        }

        stableObservationCount.Should().Be(10,
            "the paired Browse capture must retain repository HEAD after queued selection work settles");
        formBrowse.RevisionGrid.GetSelectedRevisions().Should().ContainSingle()
            .Which.ObjectId.Should().Be(revision.ObjectId);

        // Commit details are lazy when another lower tab is selected. The revision is
        // still selected, but its hidden header is not a valid readiness signal.
        if (formBrowse.CommitInfoTabControl.SelectedItem != formBrowse.CommitInfoTabPage)
        {
            return;
        }

        // The revision list and primary commit-details loaders complete independently.
        // Wait for the selected revision's header and message before recording it.
        CommitInfoTestSupport.Accessor commitInfo = formBrowse.RevisionInfo.GetNativeTestSupport();
        Stopwatch commitInfoStopwatch = Stopwatch.StartNew();
        while ((!commitInfo.Header.GetRevisionHeader().GetPlainText()
            .Contains(revision.ObjectId.ToString(), StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(commitInfo.CommitMessage.GetPlainText())
                || string.IsNullOrWhiteSpace(commitInfo.RevisionInfo.GetPlainText()))
               && commitInfoStopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        commitInfo.Header.GetRevisionHeader().GetPlainText()
            .Should().Contain(revision.ObjectId.ToString());
        commitInfo.CommitMessage.GetPlainText().Should().NotBeNullOrWhiteSpace();
        commitInfo.RevisionInfo.GetPlainText().Should().NotBeNullOrWhiteSpace();
    }

    // parity-scaffolding: File-backed editor dialogs must be compared only after their real loader settles.
    private static async Task WaitForEditorContentAsync(FileViewer editor, string fileName)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (string.IsNullOrEmpty(editor.TextEditor.Text) && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        editor.TextEditor.Text.Should().NotBeEmpty($"the {fileName} loader must publish file content before capture");
    }

    private static async Task WaitForCommitDiffAsync(CommitDiff commitDiff)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (string.IsNullOrEmpty(commitDiff.FileViewer.TextEditor.Text)
               && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        commitDiff.FileStatusList.AllItems.Should().NotBeEmpty();
        commitDiff.FileViewer.TextEditor.Text.Should().NotBeEmpty();
    }

    private static bool IsLoadingComplete(string? status)
        => status?.EndsWith(" revisions", StringComparison.Ordinal) == true;

    private static (double Width, double Height) GetCaptureSize(Type viewType)
    {
        if (viewType == typeof(FilterToolBar))
        {
            // parity-scaffolding: The native AutoSize strip resolves to this standalone
            // viewport at the shared reference font; do not compare it to the generic host.
            return (551, 25);
        }

        if (viewType == typeof(SettingControlBindingsCaptureSurface)
            || viewType == typeof(SettingControlBindingsNullCaptureSurface))
        {
            return (800, 320);
        }

        if (viewType == typeof(BranchSelector))
        {
            // The source AutoSize layout contracts the blank change label and grows the second row.
            return (322, 58);
        }

        if (viewType == typeof(InteractiveGitActionControl))
        {
            return (424, 34);
        }

        if (viewType == typeof(GitUI.UserControls.Settings.SettingsCheckBox))
        {
            return (200, 19);
        }

        if (viewType == typeof(WaitSpinner))
        {
            return (48, 48);
        }

        if (viewType == typeof(EmptyRepoControl))
        {
            return (827, 189);
        }

        if (viewType == typeof(RevisionGridControl))
        {
            return (682, 235);
        }

        if (viewType == typeof(FileStatusList))
        {
            return (682, 485);
        }

        if (viewType == typeof(FileViewer))
        {
            return (757, 518);
        }

        if (viewType == typeof(ErrorControl))
        {
            return (2080, 1447);
        }

        if (viewType == typeof(LoadingControl))
        {
            return (32, 32);
        }

        if (viewType == typeof(WatermarkComboBox) || viewType == typeof(CaseSensitiveComboBox))
        {
            return (250, 23);
        }

        if (viewType == typeof(SimplePrompt))
        {
            return (334, 104);
        }

        if (viewType == typeof(FormFilePrompt))
        {
            return (549, 78);
        }

        if (viewType == typeof(FormGoToCommit))
        {
            return (604, 302);
        }

        if (viewType == typeof(FormCheckoutRevision))
        {
            return (481, 131);
        }

        if (viewType == typeof(FormDiff))
        {
            return (1042, 685);
        }

        if (viewType == typeof(FormCompareToBranch))
        {
            // parity-scaffolding: WinForms AutoSize contracts the 110-pixel Designer client
            // to the measured 106-pixel runtime client before capture.
            return (434, 106);
        }

        if (viewType == typeof(FormFormatPatch))
        {
            // parity-scaffolding: The source Designer is authored at 120 DPI; capture uses normalized 96-DPI DIPs.
            return (824, 532);
        }

        if (viewType == typeof(FormAddFiles))
        {
            // parity-scaffolding: The 120-DPI Designer normalizes to the source's native-96 runtime client.
            return (443, 65);
        }

        if (viewType == typeof(FormApplyPatch))
        {
            return (711, 436);
        }

        if (viewType == typeof(FormClone))
        {
            // parity-scaffolding: The Designer client now includes the partial clone options group.
            return (647, 441);
        }

        if (viewType == typeof(FormInit))
        {
            // parity-scaffolding: Source AutoSize grows the client to the deterministic runtime content.
            return (542, 190);
        }

        if (viewType == typeof(FormMergeBranch))
        {
            // parity-scaffolding: Source AutoSize resolves the translated help and options content at runtime.
            return (783, 424);
        }

        if (viewType == typeof(FormRebase))
        {
            return (1034, 461);
        }

        if (viewType == typeof(FormBlame))
        {
            return (784, 762);
        }

        if (viewType == typeof(FormLog))
        {
            return (750, 529);
        }

        if (viewType == typeof(FormGitCommandLog))
        {
            return (659, 470);
        }

        if (viewType == typeof(FormFileHistory))
        {
            return (748, 444);
        }

        if (viewType == typeof(FormStash))
        {
            // The source Designer is authored at 192 DPI; use its native-96 client size.
            return (708, 520);
        }

        if (viewType == typeof(FormCleanupRepository))
        {
            // parity-scaffolding: The source Designer is authored at 120 DPI; WinForms' native
            // 96-DPI AutoScale result is the authoritative Avalonia client size.
            return (434, 582);
        }

        if (viewType == typeof(FormBisect))
        {
            // parity-scaffolding: WinForms AutoSize contracts the 171-pixel Designer client to 169.
            return (248, 169);
        }

        if (viewType == typeof(FormSparseWorkingCopy))
        {
            // parity-scaffolding: WinForms declares an 800x600 minimum outer window.
            return (784, 561);
        }

        if (viewType == typeof(FormCreateBranch))
        {
            return (570, 386);
        }

        if (viewType == typeof(FormCheckoutBranch))
        {
            // The shared dirty fixture keeps the local-changes row visible; use the source
            // runtime client height rather than clipping its branch row and footer.
            return (724, 185);
        }

        if (viewType == typeof(FormDeleteBranch))
        {
            return (412, 91);
        }

        if (viewType == typeof(FormRenameBranch))
        {
            return (484, 42);
        }

        if (viewType == typeof(FormDeleteRemoteBranch))
        {
            // WinForms AutoSize expands the 139-pixel Designer client to 152 pixels when the
            // deterministic fixture has no local tracking-branch candidates.
            return (403, 152);
        }

        if (viewType == typeof(FormResetAnotherBranch))
        {
            return (545, 347);
        }

        if (viewType == typeof(FormCommitTemplateSettings))
        {
            return (698, 361);
        }

        if (viewType == typeof(FormSettings))
        {
            // parity-scaffolding: WinForms' 966x785 minimum outer window yields this native-96 client.
            return (958, 746);
        }

        if (viewType == typeof(FormAbout))
        {
            return (601, 318);
        }

        if (viewType == typeof(EnvironmentInfo))
        {
            // WinForms AutoSize expands the Designer's 165x78 control for the deterministic runtime text.
            return (346, 123);
        }

        if (viewType == typeof(FormCommandlineHelp))
        {
            return (394, 662);
        }

        if (viewType == typeof(FormDonate))
        {
            return (508, 237);
        }

        if (viewType == typeof(FormChangeLog))
        {
            return (849, 411);
        }

        if (viewType == typeof(FormOpenDirectory))
        {
            return (615, 77);
        }

        if (viewType == typeof(FormContributors))
        {
            return (624, 442);
        }

        if (viewType == typeof(FormAddToGitIgnore))
        {
            return (599, 341);
        }

        if (viewType == typeof(FormGitIgnore))
        {
            return (634, 623);
        }

        if (viewType == typeof(FormGitAttributes) || viewType == typeof(FormMailMap))
        {
            return (634, 474);
        }

        if (viewType == typeof(SearchControl)
            || (viewType.IsGenericType && viewType.GetGenericTypeDefinition() == typeof(SearchControl<>)))
        {
            return (64, 23);
        }

        if (viewType == typeof(SearchWindow)
            || (viewType.IsGenericType && viewType.GetGenericTypeDefinition() == typeof(SearchWindow<>)))
        {
            return (325, 213);
        }

        if (viewType == typeof(FormDashboardCategoryTitle))
        {
            return (400, 92);
        }

        if (viewType == typeof(FormQuickItemSelector))
        {
            return (190, 134);
        }

        if (viewType == typeof(SimpleHelpDisplayDialog))
        {
            return (299, 439);
        }

        if (viewType == typeof(FormBrowse))
        {
            return (923, 573);
        }

        if (viewType == typeof(CreatePullRequestForm))
        {
            return (546, 323);
        }

        if (viewType == typeof(ForkAndCloneForm))
        {
            return (744, 552);
        }

        if (viewType == typeof(ViewPullRequestsForm))
        {
            return (754, 511);
        }

        if (viewType == typeof(Dashboard))
        {
            return (686, 358);
        }

        if (viewType == typeof(FormRecentReposSettings))
        {
            return (684, 361);
        }

        if (viewType == typeof(RepoObjectsTree))
        {
            return (360, 560);
        }

        if (viewType == typeof(CommitInfo) || viewType == typeof(CommitSummaryUserControl))
        {
            return (620, 320);
        }

        if (viewType == typeof(EditNetSpell))
        {
            return (386, 336);
        }

        if (viewType == typeof(BranchComboBox)
            || viewType == typeof(CommitPickerSmallControl)
            || viewType == typeof(FolderBrowserButton)
            || viewType == typeof(GotoUserManualControl)
            || viewType == typeof(PasswordInput)
            || viewType == typeof(RemotesComboboxControl))
        {
            return (620, 100);
        }

        if (viewType == typeof(HelpImageDisplayUserControl))
        {
            return (420, 360);
        }

        if (viewType == typeof(BlameControl))
        {
            return (1000, 650);
        }

        if (viewType == typeof(CommitDiff))
        {
            return (885, 578);
        }

        if (viewType == typeof(FormCommitDiff))
        {
            return (717, 529);
        }

        if (viewType == typeof(FormViewPatch))
        {
            return (689, 501);
        }

        if (viewType == typeof(FormMergeSubmodule))
        {
            return (595, 254);
        }

        if (viewType == typeof(FormSubmodules))
        {
            return (782, 372);
        }

        if (viewType == typeof(FormAddSubmodule))
        {
            return (492, 150);
        }

        if (viewType == typeof(FormCreateWorktree))
        {
            return (608, 208);
        }

        if (viewType == typeof(FormManageWorktree))
        {
            return (697, 361);
        }

        if (viewType == typeof(FormReflog))
        {
            return (782, 555);
        }

        if (viewType == typeof(FormArchive))
        {
            return (594, 571);
        }

        if (viewType == typeof(FormCherryPick))
        {
            // parity-scaffolding: Source AutoSize contracts the single-parent state to its runtime client.
            return (614, 332);
        }

        if (viewType == typeof(FormRevertCommit))
        {
            return (630, 410);
        }

        if (viewType == typeof(FormResetCurrentBranch))
        {
            return (479, 469);
        }

        if (viewType == typeof(FormRevisionFilter))
        {
            return (430, 580);
        }

        if (viewType == typeof(FormEdit))
        {
            return (733, 571);
        }

        if (viewType == typeof(FormEditor))
        {
            return (659, 543);
        }

        if (viewType == typeof(FormVerify))
        {
            return (859, 575);
        }

        if (viewType == typeof(FormPull))
        {
            return (941, 525);
        }

        if (viewType == typeof(FormPush))
        {
            return (584, 290);
        }

        if (viewType == typeof(FormRemotes))
        {
            return (934, 306);
        }

        if (viewType == typeof(FormUpdates))
        {
            return (462, 157);
        }

        if (viewType == typeof(FindAndReplaceForm))
        {
            return (419, 169);
        }

        if (viewType == typeof(FormGoToLine))
        {
            return (237, 100);
        }

        if (viewType == typeof(FontDialogWindow))
        {
            return (520, 300);
        }

        if (viewType == typeof(HotkeysSettingsPage))
        {
            return (791, 525);
        }

        if (viewType == typeof(AdvancedSettingsPage))
        {
            return (791, 525);
        }

        if (viewType == typeof(ConfirmationsSettingsPage))
        {
            return (791, 760);
        }

        if (viewType == typeof(BlameViewerSettingsPage))
        {
            return (341, 272);
        }

        if (viewType == typeof(CommitDialogSettingsPage))
        {
            return (1014, 950);
        }

        if (viewType == typeof(FormBrowseRepoSettingsPage))
        {
            return (738, 438);
        }

        if (viewType == typeof(ShellExtensionSettingsPage))
        {
            return (1502, 331);
        }

        if (viewType == typeof(FormChooseTranslation))
        {
            // The Avalonia surface is client-only; the reference tree retains its native
            // non-client pixels separately and declares the 800x539 client crop.
            return (800, 539);
        }

        if (viewType == typeof(FormCommit))
        {
            return (918, 644);
        }

        if (viewType == typeof(ColorsSettingsPage))
        {
            return (1527, 599);
        }

        if (viewType == typeof(GourceStart))
        {
            return (574, 132);
        }

        if (typeof(Window).IsAssignableFrom(viewType))
        {
            return (900, 620);
        }

        return (900, 560);
    }

    private static IReadOnlyList<ViewDescriptor> GetViewDescriptors([CallerFilePath] string thisFilePath = "")
    {
        string repositoryRoot = FindRepositoryRoot(thisFilePath);
        string viewRoot = Path.Combine(repositoryRoot, "src", "app", "GitUI.Avalonia");
        Assembly viewAssembly = typeof(FormBrowse).Assembly;

        ViewDescriptor[] axamlViews = Directory.EnumerateFiles(viewRoot, "*" + AxamlExtension, SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(viewRoot, path).StartsWith("Styles" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => CreateDescriptor(viewRoot, path, viewAssembly))
            .OfType<ViewDescriptor>()
            .ToArray();

        // parity-scaffolding: Code-only controls need descriptors so the shared capture plan can render them without product wrappers.
        return
        [
            .. axamlViews,
            new("UserControls/RevisionGrid/ErrorControl.cs", "UserControls/RevisionGrid/ErrorControl", typeof(ErrorControl).FullName!, typeof(ErrorControl)),
            new("UserControls/RevisionGrid/LoadingControl.cs", "UserControls/RevisionGrid/LoadingControl", typeof(LoadingControl).FullName!, typeof(LoadingControl)),
            new("UserControls/WaitSpinner.cs", "UserControls/WaitSpinner", typeof(WaitSpinner).FullName!, typeof(WaitSpinner)),
            new("UserControls/WatermarkComboBox.cs", "UserControls/WatermarkComboBox", typeof(WatermarkComboBox).FullName!, typeof(WatermarkComboBox)),
            new("UserControls/CaseSensitiveComboBox.cs", "UserControls/CaseSensitiveComboBox", typeof(CaseSensitiveComboBox).FullName!, typeof(CaseSensitiveComboBox)),
            new("CommandsDialogs/FormSparseWorkingCopy.cs", "CommandsDialogs/FormSparseWorkingCopy", typeof(FormSparseWorkingCopy).FullName!, typeof(FormSparseWorkingCopy)),
            new("CommandsDialogs/AboutBoxDialog/FormContributors.cs", "CommandsDialogs/AboutBoxDialog/FormContributors", typeof(FormContributors).FullName!, typeof(FormContributors)),
            new("SettingControlBindings/SettingControlBindingsCaptureSurface.cs", "SettingControlBindings/SettingControlBindingsCaptureSurface", typeof(SettingControlBindingsCaptureSurface).FullName!, typeof(SettingControlBindingsCaptureSurface)),
            new("SettingControlBindings/SettingControlBindingsNullCaptureSurface.cs", "SettingControlBindings/SettingControlBindingsNullCaptureSurface", typeof(SettingControlBindingsNullCaptureSurface).FullName!, typeof(SettingControlBindingsNullCaptureSurface)),
            // parity-scaffolding: Plugin-owned AXAML lives outside GitUI.Avalonia but shares the capture schema and state driver.
            new("../../plugins/Gource/GourceStart.axaml", "../../plugins/Gource/GourceStart", typeof(GourceStart).FullName!, typeof(GourceStart)),
        ];
    }

    private static ViewDescriptor? CreateDescriptor(string viewRoot, string path, Assembly viewAssembly)
    {
        string axaml = File.ReadAllText(path);
        Match classMatch = ClassNameRegex.Match(axaml);
        if (!classMatch.Success)
        {
            // parity-scaffolding: structural Designer twins excluded from AvaloniaXaml have no runtime class to capture.
            return null;
        }

        string className = classMatch.Groups["className"].Value;
        Type viewType = viewAssembly.GetType(className)
            ?? throw new InvalidOperationException($"The AXAML class {className} could not be resolved.");
        string relativePath = Path.GetRelativePath(viewRoot, path).Replace(Path.DirectorySeparatorChar, '/');
        return new ViewDescriptor(
            relativePath,
            relativePath[..^AxamlExtension.Length],
            className,
            viewType);
    }

    private static string GetOutputDirectory([CallerFilePath] string thisFilePath = "")
    {
        string? configuredPath = Environment.GetEnvironmentVariable(CaptureOutputEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(FindRepositoryRoot(thisFilePath), "eng", "avalonia", "parity-shots")
            : Path.GetFullPath(configuredPath);
    }

    // parity-scaffolding: explicit evidence roots refuse replacement; the default remains disposable staging.
    private static string PrepareCaptureOutputDirectory()
    {
        string outputDirectory = Path.Combine(GetOutputDirectory(), "avalonia");
        if (Directory.Exists(outputDirectory))
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(CaptureOutputEnvironmentVariable)))
            {
                throw new IOException($"Capture evidence already exists at {outputDirectory}; choose a fresh output directory.");
            }

            TestDirectory.Delete(outputDirectory);
        }

        Directory.CreateDirectory(outputDirectory);
        return outputDirectory;
    }

    private static string FindRepositoryRoot(string startPath)
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(startPath)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GitExtensions.Avalonia.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find the repository root from {startPath}.");
    }

    private sealed record ViewDescriptor(
        string RelativePath,
        string RelativePathWithoutExtension,
        string ClassName,
        Type ViewType);

    private sealed record ManifestEntry(
        string View,
        string ClassName,
        string Theme,
        string ScalePercent,
        string Kind,
        int Width,
        int Height,
        string File);

    private static void ReleaseRepositoryHostCaptureFixture(Control control)
    {
        if (RepositoryHostCaptureFixtures.TryGetValue(control, out CaptureRepositoryHostFixture? fixture))
        {
            fixture.Dispose();
            RepositoryHostCaptureFixtures.Remove(control);
        }
    }

    private static void PrepareRepositoryHostCaptureState(Control control, CaptureStatePlan state)
    {
        if (control is ForkAndCloneForm forkAndCloneForm
            && state.Id is "protocol.open" or "clone.hover" or "clone.pressed")
        {
            ForkAndCloneFormTestSupport.Accessor accessor = forkAndCloneForm.GetTestAccessor();
            accessor.SelectMyRepository(0);
            Dispatcher.UIThread.RunJobs();
            forkAndCloneForm.FindControl<ListBox>("myReposLV")!.Focus();
            Dispatcher.UIThread.RunJobs();
            accessor.CloneEnabled.Should().BeTrue();
            if (state.Id == "protocol.open")
            {
                accessor.SelectedProtocol.Should().NotBeNull();
            }
        }
    }

    private static Task DrainRepositoryHostCaptureAsync(Control control)
        => control switch
        {
            CreatePullRequestForm form => form.GetTestAccessor().JoinOperationsAsync(),
            ForkAndCloneForm form => form.GetTestAccessor().JoinOperationsAsync(),
            ViewPullRequestsForm form => form.GetTestAccessor().JoinOperationsAsync(),
            _ => Task.CompletedTask,
        };

    private sealed class CaptureRepositoryHostFixture(
        IRepositoryHostPlugin host,
        ManualResetEventSlim providerGate) : IDisposable
    {
        public IRepositoryHostPlugin Host { get; } = host;

        public void Dispose()
        {
            // parity-scaffolding: The released provider worker owns the final Wait return; disposing
            // the gate before the form's operation observes it would turn a truthful loading state into a race.
            providerGate.Set();
        }
    }

    private sealed class BlockingReadOnlyList<T>(
        IReadOnlyList<T> items,
        ManualResetEventSlim providerGate) : IReadOnlyList<T>
    {
        public int Count => items.Count;

        public T this[int index] => items[index];

        public IEnumerator<T> GetEnumerator()
        {
            providerGate.Wait();
            return items.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
            => buttons switch
            {
                WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel => WinFormsShims.DialogResult.Yes,
                _ => WinFormsShims.DialogResult.OK,
            };
    }

    private sealed class CaptureClipboard : WinFormsShims.IClipboard
    {
        public bool ContainsText() => false;

        public string GetText() => string.Empty;

        public void SetText(string value)
        {
        }
    }

    private sealed class CaptureContext : IDisposable, IGitUICommandsSource
    {
        private readonly bool _ownsWorkingDirectory;
        private readonly ServiceContainer _serviceContainer;
        private readonly string _workingDirectory;

        public CaptureContext()
        {
            _serviceContainer = new ServiceContainer();
            GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

            System.IO.Abstractions.FileSystem fileSystem = new();
            GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
            RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
            _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
            _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
            _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
            _serviceContainer.AddService<IAppTitleGenerator>(new AppTitleGenerator(repositoryDescriptionProvider));
            _serviceContainer.AddService<ILinkFactory>(new LinkFactory());
            GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
            GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

            string? captureRepository = Environment.GetEnvironmentVariable(CaptureRepositoryEnvironmentVariable);
            _ownsWorkingDirectory = string.IsNullOrWhiteSpace(captureRepository);
            if (_ownsWorkingDirectory)
            {
                string repositoryDirectoryName = Environment.GetEnvironmentVariable(CaptureDeterministicRepositoryEnvironmentVariable) == "1"
                    ? "GitExtensions.Parity-Deterministic"
                    : $"GitExtensions.Parity-{Guid.NewGuid():N}";
                _workingDirectory = Path.Combine(Path.GetTempPath(), repositoryDirectoryName);
                if (Directory.Exists(_workingDirectory))
                {
                    TestDirectory.Delete(_workingDirectory);
                }

                Directory.CreateDirectory(_workingDirectory);
            }
            else
            {
                _workingDirectory = Path.GetFullPath(captureRepository!);
                if (!Directory.Exists(Path.Combine(_workingDirectory, ".git")))
                {
                    throw new InvalidDataException(
                        $"Capture repository '{_workingDirectory}' is not an existing non-bare Git repository.");
                }
            }

            Module = new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
            if (_ownsWorkingDirectory)
            {
                CreateRepository();
            }

            Commands = new GitUICommands(_serviceContainer, Module);

            Refs = Module.GetRefs(RefsFilter.NoFilter);
            ObjectId headId = Module.GetCurrentCheckout();
            ObjectId parentId = Module.RevParse("HEAD~1");
            ObjectId baseId = parentId.IsZero ? headId : parentId;
            long headTime = new DateTimeOffset(2026, 7, 17, 10, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            long parentTime = new DateTimeOffset(2026, 7, 16, 16, 45, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            // parity-scaffolding: Paired captures use the same deterministic revision metadata;
            // the externally-owned repository supplies object ids, refs, and branch topology only.
            // A one-commit fixture has no parent, so reuse its nonzero HEAD as the representative
            // base without inventing a self-parent relationship.
            ParentRevision = CreateRevision(baseId, InitialCommitSubject, parentTime, []);
            HeadRevision = CreateRevision(
                headId,
                HeadCommitSubject,
                headTime,
                parentId.IsZero ? [] : [parentId]);

            Stashes =
            [
                new GitRevision(ObjectId.Parse("4444444444444444444444444444444444444444"))
                {
                    ReflogSelector = "refs/stash@{0}",
                    Subject = "On main: compact toolbar refinements",
                    ParentIds = [headId],
                },
            ];
            ChangedFiles = Module.GetAllChangedFilesWithSubmodulesStatus();
        }

        public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged
        {
            add { }
            remove { }
        }

        public GitModule Module { get; }

        public string WorkingDirectory => _workingDirectory;

        public GitUICommands Commands { get; }

        IGitUICommands IGitUICommandsSource.UICommands => Commands;

        public IReadOnlyList<IGitRef> Refs { get; }

        public GitRevision HeadRevision { get; }

        public GitRevision ParentRevision { get; }

        public IReadOnlyCollection<GitRevision> Stashes { get; }

        public IReadOnlyList<GitItemStatus> ChangedFiles { get; }

        public string SamplePatch =>
            """
            diff --git a/src/App.cs b/src/App.cs
            index 8c1d2ab..b437e55 100644
            --- a/src/App.cs
            +++ b/src/App.cs
            @@ -1,3 +1,4 @@
             using Avalonia;
            +using GitUI;
             namespace GitExtensions;
            -// Windows-only application shell
            +// Cross-platform application shell

            """;

        public string SampleBlame =>
            """
            1  Avalonia Contributor  public partial class App
            2  Git Extensions Team  {
            3  Avalonia Contributor      public void Initialize()
            4  Git Extensions Team      {
            5  Avalonia Contributor          AvaloniaXamlLoader.Load(this);
            6  Git Extensions Team      }
            7  Avalonia Contributor  }

            """;

        public void ResetCommitMessageForCapture()
        {
            // The paired WinForms capture can persist its draft while disposing the form.
            // A deterministic capture repository is throwaway input, so every host must
            // begin FormCommit from the same empty persisted-message state.
            string gitDirectory = Module.WorkingDirGitDir;
            DeleteCaptureStateFile(Path.Combine(gitDirectory, "COMMITMESSAGE"));
            DeleteCaptureStateFile(Path.Combine(gitDirectory, "GitExtensions.amend"));

            static void DeleteCaptureStateFile(string path)
            {
                const int RetryCount = 20;
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Delete(path);
                        return;
                    }
                    catch (IOException) when (attempt < RetryCount)
                    {
                        Thread.Sleep(50);
                    }
                }
            }
        }

        public void Dispose()
        {
            _serviceContainer.Dispose();
            if (_ownsWorkingDirectory)
            {
                TestDirectory.Delete(_workingDirectory);
            }
        }

        private void CreateRepository()
        {
            string? originalAuthorDate = Environment.GetEnvironmentVariable("GIT_AUTHOR_DATE");
            string? originalCommitterDate = Environment.GetEnvironmentVariable("GIT_COMMITTER_DATE");
            try
            {
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", MainBranchName });
                Module.SetSetting("user.name", "Avalonia Contributor");
                Module.SetSetting("user.email", "avalonia@example.com");

                string sourceDirectory = Path.Combine(_workingDirectory, "src");
                Directory.CreateDirectory(sourceDirectory);
                File.WriteAllText(Path.Combine(_workingDirectory, "README.md"), "# Visual parity sample\n");
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "README.md" });
                Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", "2026-07-16T16:45:00+00:00");
                Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", "2026-07-16T16:45:00+00:00");
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", '"' + InitialCommitSubject + '"' });

                File.WriteAllText(Path.Combine(sourceDirectory, "App.cs"), "namespace GitExtensions;\n\npublic partial class App;\n");
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", AppSourcePath });
                Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", "2026-07-17T10:30:00+00:00");
                Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", "2026-07-17T10:30:00+00:00");
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", '"' + HeadCommitSubject + '"' });
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { FeatureBranchName, "HEAD~1" });
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "v1.0", "HEAD~1" });
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", RemoteName, "https://example.com/gitextensions/parity.git" });
                Module.SetSetting($"remote.{RemoteName}.color", "#7B3FB2");
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { $"refs/remotes/{RemoteName}/{MainBranchName}", "HEAD" });

                // FormSparseWorkingCopy loads the actual repository metadata file asynchronously.
                // Seed representative content without enabling sparse checkout so every capture host
                // observes the same editor state while the repository topology remains unchanged.
                File.WriteAllText(Path.Combine(_workingDirectory, ".git", "info", "sparse-checkout"), "/src/\n/README.md\n");

                File.AppendAllText(Path.Combine(sourceDirectory, "App.cs"), "// Unstaged visual parity adjustment\n");
                File.WriteAllText(Path.Combine(_workingDirectory, "CHANGELOG.md"), "Avalonia visual parity harness\n");
                Module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "CHANGELOG.md" });
                File.WriteAllText(Path.Combine(_workingDirectory, "notes.txt"), "untracked review notes\n");
            }
            finally
            {
                Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", originalAuthorDate);
                Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", originalCommitterDate);
            }
        }

        private GitRevision CreateRevision(ObjectId objectId, string subject, long unixTime, IReadOnlyList<ObjectId> parentIds)
            => new(objectId)
            {
                Author = "Avalonia Contributor",
                AuthorEmail = "avalonia@example.com",
                AuthorUnixTime = unixTime,
                Committer = "Git Extensions Team",
                CommitterEmail = "team@gitextensions.org",
                CommitUnixTime = unixTime,
                Subject = subject,
                Body = subject + "\n\nRepresentative content used by the visual parity screenshot harness.",
                ParentIds = parentIds,
                Refs = Refs.Where(gitRef => gitRef.ObjectId == objectId).ToArray(),
            };
    }
}
