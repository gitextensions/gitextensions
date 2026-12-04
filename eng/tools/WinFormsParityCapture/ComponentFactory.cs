using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Gpg;
using GitCommands.Logging;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.ParityCapture;
using GitExtensions.Plugins.Gource;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.AboutBoxDialog;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.CommitDialog;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.CommitInfo;
using GitUI.HelperDialogs;
using GitUI.LeftPanel;
using GitUI.SettingControlBindings;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.Settings;
using GitUIPluginInterfaces;

namespace WinFormsParityCapture;

internal static class ComponentFactory
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, RepositoryHostCaptureFixture> RepositoryHostFixtures = new();

    // parity-scaffolding: Identical pure-patch input to the candidate capture helper.
    internal static string StandalonePatch =>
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

        """.ReplaceLineEndings("\n");

    // parity-scaffolding: This is display input, not a claim that the fixture was GPG-signed.
    internal static GpgInfo StandaloneGpgInfo => new(
        CommitStatus.GoodSignature,
        "Good signature from Visual Parity <visual@example.com>\nPrimary key fingerprint: 0123 4567 89AB CDEF",
        TagStatus.OneGood,
        "Good signature on tag v1.0.0\nTagger: Visual Parity <visual@example.com>");

    public static Control Create(CaptureComponentPlan component, GitUICommands commands, CaptureStatePlan state)
    {
        // parity-scaffolding: The real application initialises this before constructing About/EnvironmentInfo.
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);
        Control control = component.TypeName switch
        {
            "GitUI.CommandsDialogs.FormBrowse" => new FormBrowse(commands, new BrowseArguments()),
            "GitUI.CommandsDialogs.FormCommit" => CreateFormCommit(commands),
            "GitUI.CommandsDialogs.FormFileHistory" => new FormFileHistory(commands, "src/App.cs", CreateRevision(commands)),
            "GitUI.CommandsDialogs.FormStash" => new FormStash(commands),
            "GitUI.CommandsDialogs.FormVerify" => CreateFormVerify(commands),
            "GitUI.CommandsDialogs.WorktreeDialog.FormCreateWorktree" =>
                new FormCreateWorktree(commands, Path.TrimEndingDirectorySeparator(commands.Module.WorkingDir)),
            "GitUI.CommandsDialogs.FormResolveConflicts" => new FormResolveConflicts(commands),
            "GitUI.UserControls.RevisionGrid.FormRevisionFilter" => new FormRevisionFilter(commands, new FilterInfo()),
            "GitUI.CommandsDialogs.FormPull" => new FormPull(commands, "main", "origin", GitPullAction.Merge),
            "GitUI.CommandsDialogs.FormPush" => new FormPush(commands, "main"),
            "GitUI.CommandsDialogs.FormRemotes" => new FormRemotes(commands) { PreselectRemoteOnLoad = "origin" },
            "GitUI.CommandsDialogs.FormSettings" => new FormSettings(commands),
            "GitUI.CommandsDialogs.FormDiff" => CreateFormDiff(commands),
            "GitUI.CommandsDialogs.FormCompareToBranch" => new FormCompareToBranch(commands, commands.Module.RevParse("HEAD")),
            "GitUI.CommandsDialogs.FormFormatPatch" => new FormFormatPatch(commands),
            "GitUI.CommandsDialogs.FormAddFiles" => new FormAddFiles(commands),
            "GitUI.CommandsDialogs.FormApplyPatch" => new FormApplyPatch(commands),
            "GitUI.CommandsDialogs.FormArchive" => CreateFormArchive(commands),
            "GitUI.CommandsDialogs.FormCherryPick" => new FormCherryPick(commands, CreateRevision(commands)),
            "GitUI.CommandsDialogs.FormClone" =>
                new FormClone(commands, "https://github.com/gitextensions/gitextensions.git", false, null),
            "GitUI.CommandsDialogs.FormInit" => new FormInit(commands, commands.Module.WorkingDir, null),
            "GitUI.CommandsDialogs.FormMergeBranch" => new FormMergeBranch(commands, "feature/visual-parity"),
            "GitUI.CommandsDialogs.FormRebase" => new FormRebase(commands, "feature/visual-parity"),
            "GitUI.CommandsDialogs.FormBlame" => CreateFormBlame(commands),
            "GitUI.CommandsDialogs.FormLog" => new FormLog(commands),
            "GitUI.CommandsDialogs.FormAddToGitIgnore" => new FormAddToGitIgnore(commands, localExclude: false, "src/*.cs"),
            "GitUI.CommandsDialogs.FormGitIgnore" => new FormGitIgnore(commands, localExclude: false),
            "GitUI.CommandsDialogs.FormGitAttributes" => new FormGitAttributes(commands),
            "GitUI.CommandsDialogs.FormMailMap" => new FormMailMap(commands),
            "GitUI.CommandsDialogs.FormCleanupRepository" => new FormCleanupRepository(commands),
            "GitUI.CommandsDialogs.BrowseDialog.FormBisect" => CreateFormBisect(commands),
            "GitUI.CommandsDialogs.FormSparseWorkingCopy" => new FormSparseWorkingCopy(commands),
            "GitUI.CommandsDialogs.FormCreateBranch" =>
                new FormCreateBranch(commands, CreateRevision(commands).ObjectId, "feature/"),
            "GitUI.CommandsDialogs.FormCheckoutBranch" =>
                new FormCheckoutBranch(commands, "feature/visual-parity", remote: false),
            "GitUI.CommandsDialogs.FormDeleteBranch" => new FormDeleteBranch(commands, ["feature/visual-parity"]),
            "GitUI.CommandsDialogs.FormRenameBranch" => new FormRenameBranch(commands, "feature/visual-parity"),
            "GitUI.CommandsDialogs.FormDeleteRemoteBranch" => new FormDeleteRemoteBranch(commands, "origin/feature/delete-me"),
            "GitUI.HelperDialogs.FormResetAnotherBranch" => FormResetAnotherBranch.Create(commands, CreateRevision(commands)),
            "GitUI.CommandsDialogs.CommitDialog.FormCommitTemplateSettings" => new FormCommitTemplateSettings(commands),
            "GitUI.CommandsDialogs.FormAbout" => new FormAbout(),
            "GitUI.CommandsDialogs.EnvironmentInfo" => new EnvironmentInfo(),
            "GitUI.CommandsDialogs.FormCommandlineHelp" => new FormCommandlineHelp(),
            "GitUI.CommandsDialogs.BrowseDialog.FormDonate" => new FormDonate(),
            "GitUI.CommandsDialogs.BrowseDialog.FormChangeLog" => new FormChangeLog(),
            "GitUI.CommandsDialogs.BrowseDialog.FormOpenDirectory" =>
                new FormOpenDirectory(commands.GetRequiredService<IGitExecutorProvider>(), commands.Module),
            "GitUI.CommandsDialogs.AboutBoxDialog.FormContributors" => new FormContributors(),
            "GitUI.CommandsDialogs.BrowseDialog.FormGitCommandLog" => CreateGitCommandLog(commands),
            "GitUI.CommandsDialogs.BrowseDialog.FormGoToCommit" => new FormGoToCommit(commands),
            "GitUI.CommandsDialogs.FormCheckoutRevision" => CreateCheckoutRevision(commands),
            "GitUI.CommandsDialogs.RepoHosting.CreatePullRequestForm" =>
                CreateCreatePullRequestForm(component.TypeName, state.Id, commands),
            "GitUI.CommandsDialogs.RepoHosting.ForkAndCloneForm" =>
                CreateForkAndCloneForm(component.TypeName, state.Id, commands),
            "GitUI.CommandsDialogs.RepoHosting.ViewPullRequestsForm" =>
                CreateViewPullRequestsForm(component.TypeName, state.Id, commands),
            "GitUI.CommandsDialogs.SearchControl" => CreateSearchControl(),
            "GitUI.CommandsDialogs.SearchWindow" => CreateSearchWindow(),
            "GitUI.CommitInfo.CommitInfo" => CreateCommitInfo(),
            "GitUI.CommitInfo.CommitInfoHeader" => CreateCommitInfoHeader(),
            "GitUI.LeftPanel.RepoObjectsTree" => CreateRepoObjectsTree(commands),
            "GitUI.UserControls.RevisionGrid.EmptyRepoControl" => new EmptyRepoControl(),

            // parity-scaffolding: Hosts the internal modeless editor-search dialog without changing GitUI visibility.
            "GitUI.FormFindInCommitFilesGitGrep" => CreateWithCommands(component.TypeName, commands),
            "GitUI.CommandsDialogs.SettingsDialog.Pages.ColorsSettingsPage" =>
                CreateSettingsPage(new ColorsSettingsPage(GitUICommands.EmptyServiceProvider)),
            "GitUI.CommandsDialogs.SettingsDialog.Pages.BlameViewerSettingsPage" =>
                CreateSettingsPage(new BlameViewerSettingsPage(commands)),
            "GitUI.CommandsDialogs.SettingsDialog.Pages.CommitDialogSettingsPage" =>
                CreateSettingsPage(new CommitDialogSettingsPage(commands)),
            "GitUI.CommandsDialogs.SettingsDialog.Pages.FormBrowseRepoSettingsPage" =>
                CreateSettingsPage(new FormBrowseRepoSettingsPage(commands)),
            "GitUI.CommandsDialogs.SettingsDialog.Pages.ShellExtensionSettingsPage" =>
                CreateSettingsPage(new ShellExtensionSettingsPage(commands)),
            "GitUI.SettingControlBindings.SettingControlBindingsCaptureSurface" =>
                new SettingControlBindingsCaptureSurface(),
            "GitUI.SettingControlBindings.SettingControlBindingsNullCaptureSurface" =>
                new SettingControlBindingsNullCaptureSurface(),
            "GitExtensions.Plugins.Gource.GourceStart" => new GourceStart(string.Empty, null!, string.Empty),
            "GitExtensions.Plugins.GitStatistics.PieChart.PieChart3D" => new StatisticsChartCaptureSurface(),
            _ => CreateParameterless(component.TypeName)
        };
        PrepareInitialSize(control);
        ApplyTextValues(control, component);

        return control;
    }

    // parity-scaffolding: FormCommit persists its draft when each isolated capture closes.
    // The shared throwaway repository is deterministic input, so every state starts without
    // a draft or amend flag just like the Avalonia capture host.
    private static FormCommit CreateFormCommit(GitUICommands commands)
    {
        string gitDirectory = commands.Module.WorkingDirGitDir;
        DeleteCaptureStateFile(Path.Combine(gitDirectory, "COMMITMESSAGE"));
        DeleteCaptureStateFile(Path.Combine(gitDirectory, "GitExtensions.amend"));
        return new FormCommit(commands);
    }

    // parity-scaffolding: Seeds both revision selectors through the original public archive API.
    private static FormArchive CreateFormArchive(GitUICommands commands)
    {
        GitRevision revision = CreateRevision(commands);
        FormArchive form = new(commands) { SelectedRevision = revision };
        form.SetDiffSelectedRevision(revision);
        return form;
    }

    // parity-scaffolding: FormVerify normally starts a modal fsck process from Shown. The
    // isolated worker instead hosts the same representative lost-object model as the Avalonia
    // capture side, avoiding a second UI process while leaving the original form untouched.
    private static FormVerify CreateFormVerify(GitUICommands commands)
    {
        FormVerify form = new(commands);
        System.Reflection.MethodInfo shownMethod = typeof(FormVerify).GetMethod(
            "FormVerifyShown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("FormVerify did not expose its Shown handler.");
        form.Shown -= (EventHandler)shownMethod.CreateDelegate(typeof(EventHandler), form);

        Type lostObjectType = typeof(FormVerify).GetNestedType(
            "LostObject",
            System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("FormVerify did not expose its lost-object model.");
        Type lostObjectKind = typeof(FormVerify).GetNestedType(
            "LostObjectType",
            System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("FormVerify did not expose its lost-object kind.");
        System.Collections.IList lostObjects = (System.Collections.IList?)FindFieldValue(form, "_lostObjects")
            ?? throw new InvalidOperationException("FormVerify did not create its lost-object collection.");
        lostObjects.Add(CreateLostObject(
            lostObjectType,
            lostObjectKind,
            "Commit",
            "dangling commit",
            "1111111111111111111111111111111111111111",
            new DateTime(2026, 7, 21, 10, 30, 0),
            "Recover the lost feature work",
            "Ada Developer",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
        lostObjects.Add(CreateLostObject(
            lostObjectType,
            lostObjectKind,
            "Commit",
            "unreachable commit",
            "2222222222222222222222222222222222222222",
            new DateTime(2026, 7, 19, 9, 15, 0),
            "Temporary experiment",
            "Grace Contributor"));
        lostObjects.Add(CreateLostObject(
            lostObjectType,
            lostObjectKind,
            "Blob",
            "dangling blob (seemingly: cs)",
            "3333333333333333333333333333333333333333",
            new DateTime(2026, 7, 18, 8, 0, 0),
            subject: null,
            author: null));

        DataGridView warnings = (DataGridView?)FindFieldValue(form, "Warnings")
            ?? throw new InvalidOperationException("FormVerify did not create Warnings.");
        System.Reflection.MethodInfo selectionChangedMethod = typeof(FormVerify).GetMethod(
            "Warnings_SelectionChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("FormVerify did not expose its selection handler.");
        warnings.SelectionChanged -= (EventHandler)selectionChangedMethod.CreateDelegate(typeof(EventHandler), form);

        // Option changes normally rerun fsck through a modal FormProcess. Isolated state captures
        // retain the real checkbox state but must not start another UI process.
        DetachCheckedChanged(form, "Unreachable", "UnreachableCheckedChanged");
        DetachCheckedChanged(form, "FullCheck", "FullCheckCheckedChanged");
        DetachCheckedChanged(form, "NoReflogs", "NoReflogsCheckedChanged");

        // The fixture already supplies the display type for its blob. Mark type detection complete so
        // UpdateFilteredLostObjects does not invoke Git against the intentionally synthetic object IDs.
        SetNonPublicField(form, "_typeDetected", true);
        CheckBox showOther = (CheckBox?)FindFieldValue(form, "ShowOtherObjects")
            ?? throw new InvalidOperationException("FormVerify did not create ShowOtherObjects.");
        showOther.Checked = true;
        InvokeNonPublic(form, "UpdateFilteredLostObjects");
        object filteredLostObjects = FindFieldValue(form, "_filteredLostObjects")
            ?? throw new InvalidOperationException("FormVerify did not create its filtered lost-object collection.");
        warnings.DataSource = filteredLostObjects;
        DataGridViewColumn dateColumn = (DataGridViewColumn?)FindFieldValue(form, "columnDate")
            ?? throw new InvalidOperationException("FormVerify did not create columnDate.");
        warnings.Sort(dateColumn, System.ComponentModel.ListSortDirection.Descending);

        GitUI.Editor.FileViewer fileViewer = (GitUI.Editor.FileViewer?)FindFieldValue(form, "fileViewer")
            ?? throw new InvalidOperationException("FormVerify did not create fileViewer.");
        fileViewer.ViewFixedPatch(
            "commit.patch",
            "commit 1111111111111111111111111111111111111111\nAuthor: Ada Developer\n\n"
            + "    Recover the lost feature work\n\ndiff --git a/recovered.cs b/recovered.cs\n"
            + "--- a/recovered.cs\n+++ b/recovered.cs\n@@ -1 +1 @@\n-old content\n+recovered content\n");
        return form;

        static void DetachCheckedChanged(FormVerify form, string fieldName, string methodName)
        {
            CheckBox checkBox = (CheckBox?)FindFieldValue(form, fieldName)
                ?? throw new InvalidOperationException($"FormVerify did not create {fieldName}.");
            System.Reflection.MethodInfo method = typeof(FormVerify).GetMethod(
                methodName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"FormVerify did not expose {methodName}.");
            checkBox.CheckedChanged -= (EventHandler)method.CreateDelegate(typeof(EventHandler), form);
        }

        static object CreateLostObject(
            Type lostObjectType,
            Type lostObjectKind,
            string kind,
            string rawType,
            string objectId,
            DateTime date,
            string? subject,
            string? author,
            string? parent = null)
        {
            object instance = Activator.CreateInstance(
                lostObjectType,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                binder: null,
                args: [Enum.Parse(lostObjectKind, kind), rawType, ObjectId.Parse(objectId)],
                culture: null)
                ?? throw new InvalidOperationException("FormVerify lost-object model could not be constructed.");
            SetProperty("Date", date);
            SetProperty("Subject", subject);
            SetProperty("Author", author);
            if (parent is not null)
            {
                SetProperty("Parent", ObjectId.Parse(parent));
            }

            return instance;

            void SetProperty(string name, object? value)
            {
                System.Reflection.PropertyInfo property = lostObjectType.GetProperty(name)
                    ?? throw new InvalidOperationException($"FormVerify lost-object model did not expose {name}.");
                property.SetValue(instance, value);
            }
        }
    }

    private static void DeleteCaptureStateFile(string path)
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

    private static CreatePullRequestForm CreateCreatePullRequestForm(
        string componentType,
        string stateId,
        GitUICommands commands)
    {
        RepositoryHostCaptureFixture fixture = RepositoryHostCaptureFixture.Create(commands, componentType, stateId);
        CreatePullRequestForm form = new(commands, fixture.Host, null, null);
        RepositoryHostFixtures.Add(form, fixture);
        return form;
    }

    private static ForkAndCloneForm CreateForkAndCloneForm(
        string componentType,
        string stateId,
        GitUICommands commands)
    {
        RepositoryHostCaptureFixture fixture = RepositoryHostCaptureFixture.Create(commands, componentType, stateId);
        ForkAndCloneForm form = new(commands, fixture.Host, null);
        RepositoryHostFixtures.Add(form, fixture);
        return form;
    }

    private static ViewPullRequestsForm CreateViewPullRequestsForm(
        string componentType,
        string stateId,
        GitUICommands commands)
    {
        string currentRemote = commands.Module.GetCurrentRemote();
        string[] remoteNames = ThreadHelper.JoinableTaskFactory.Run(commands.Module.GetRemotesAsync)
            .Select(remote => remote.Name)
            .ToArray();
        if (!HasRemoteForCurrentSelection(currentRemote, remoteNames))
        {
            // The unchanged WinForms form uses First(...) during asynchronous Load and would
            // otherwise show a modal error popup outside the capture worker's result channel.
            throw new CaptureStateUnsupportedException(
                "ViewPullRequestsForm requires a Git remote matching the current remote.");
        }

        RepositoryHostCaptureFixture fixture = RepositoryHostCaptureFixture.Create(commands, componentType, stateId);
        ViewPullRequestsForm form = new(commands, fixture.Host);
        RepositoryHostFixtures.Add(form, fixture);
        return form;
    }

    internal static bool HasRemoteForCurrentSelection(string? currentRemote, IEnumerable<string> remoteNames)
        => remoteNames.Any(name => string.IsNullOrEmpty(currentRemote)
                                   || string.Equals(name, currentRemote, StringComparison.Ordinal));

    // parity-scaffolding: Standalone settings pages are normally loaded by FormSettings.
    private static T CreateSettingsPage<T>(T page) where T : SettingsPageBase
    {
        page.LoadSettings();
        return page;
    }

    // parity-scaffolding: Code-only controls have no Designer-owned size when hosted standalone.
    private static void PrepareInitialSize(Control control)
    {
        control.Size = control switch
        {
            WaitSpinner => new Size(48, 48),
            WatermarkComboBox or CaseSensitiveComboBox => new Size(250, 23),
            RepoObjectsTree => new Size(360, 560),
            _ => control.Size
        };
    }

    // parity-scaffolding: Populates the same commit-details state used by the Avalonia capture host.
    private static CommitInfo CreateCommitInfo()
    {
        return new CommitInfo { ShowBranchesAsLinks = true };
    }

    // parity-scaffolding: Populates the standalone header with the tranche's representative revision.
    private static CommitInfoHeader CreateCommitInfoHeader()
    {
        return new CommitInfoHeader();
    }

    // parity-scaffolding: Gives the checkout dialog a deterministic initial revision.
    private static FormCheckoutRevision CreateCheckoutRevision(GitUICommands commands)
    {
        FormCheckoutRevision form = new(commands);
        form.SetRevision("HEAD");
        return form;
    }

    // parity-scaffolding: Supplies FormBisect's original RevisionGridControl ownership contract.
    private static FormBisect CreateFormBisect(GitUICommands commands)
    {
        RevisionGridControl revisionGrid = new()
        {
            UICommandsSource = new CaptureCommandsSource(commands),
        };
        return new FormBisect(revisionGrid);
    }

    // parity-scaffolding: Closes the open generic capture boundary with representative paths.
    private static SearchControl<string> CreateSearchControl()
        => new(SearchCandidates, _ => { });

    // parity-scaffolding: Closes the open generic capture boundary with representative paths.
    private static SearchWindow<string> CreateSearchWindow()
        => new(SearchCandidates);

    private static IEnumerable<string> SearchCandidates(string value)
        => new[] { "src/App.cs", "src/Commands/Checkout.cs", "tests/SearchTests.cs" }
            .Where(candidate => candidate.Contains(value, StringComparison.OrdinalIgnoreCase));

    // parity-scaffolding: Hosts the original tree under a commands source while its model is initialised.
    private static RepoObjectsTree CreateRepoObjectsTree(GitUICommands commands)
    {
        RepoObjectsTree tree = new();
        CaptureCommandsHost host = new(commands);
        host.Controls.Add(tree);
        CaptureRevisionGridInfo revisionGridInfo = new(commands.Module);
        tree.Initialize(
            aheadBehindDataProvider: null,
            filterRevisionGridBySpaceSeparatedRefs: _ => { },
            refsSource: revisionGridInfo,
            revisionGridInfo);
        tree.RefreshRevisionsLoading(
            commands.Module.GetRefs,
            new Lazy<IReadOnlyCollection<GitRevision>>(() => []),
            forceRefresh: true);
        tree.RefreshRevisionsLoaded();
        TreeView treeMain = (TreeView?)FindFieldValue(tree, "treeMain")
            ?? throw new InvalidOperationException("RepoObjectsTree did not create treeMain.");
        TreeNode selectedNode = treeMain.Nodes[0];
        treeMain.Nodes[0].Expand();
        treeMain.SelectedNode = selectedNode;
        InvokeNonPublic(tree, "SelectNode", selectedNode.Tag!, false, false);
        host.Controls.Remove(tree);
        host.Dispose();
        return tree;
    }

    // parity-scaffolding: Runs control logic only after WinForms has created the capture host handle.
    public static void PrepareAfterHandle(Control control, IGitUICommands commands, CaptureComponentPlan component)
    {
        CaptureCommandsSource source = new(commands);
        foreach (GitUI.Editor.FileViewer fileViewer in EnumerateSelfAndDescendants(control).OfType<GitUI.Editor.FileViewer>())
        {
            // A hosted FileViewer can receive its command source after its runtime-load
            // callback. Settle the original's public hotkey projection after both are ready,
            // matching the Avalonia host's command-source callback deterministically.
            if (FindFieldValue(fileViewer, "_uiCommandsSource") is null)
            {
                fileViewer.UICommandsSource = source;
            }

            fileViewer.ReloadHotkeys();
        }

        switch (control)
        {
            case RevisionGpgInfoControl revisionGpgInfo:
                revisionGpgInfo.DisplayGpgInfo(StandaloneGpgInfo);
                break;
            case GitUI.Editor.FileViewer standaloneFileViewer:
                // parity-scaffolding: The candidate's pure-patch overload supplies no item,
                // filename, or Git ANSI coloring. Drive the same original rendering path
                // with those exact inputs, not its settings-dependent public overload.
                System.Reflection.MethodInfo viewPatch = typeof(GitUI.Editor.FileViewer).GetMethod(
                    "ViewPrivateAsync",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new MissingMethodException(typeof(GitUI.Editor.FileViewer).FullName, "ViewPrivateAsync");
                ThreadHelper.JoinableTaskFactory.Run(() =>
                    (Task?)viewPatch.Invoke(standaloneFileViewer,
                        [null, null, StandalonePatch, null, null, GitUI.Editor.ViewMode.Diff, false, CancellationToken.None])
                    ?? throw new InvalidOperationException("The original patch renderer did not return its readiness task."));
                if (!standaloneFileViewer.GetText().ReplaceLineEndings("\n").Equals(StandalonePatch, StringComparison.Ordinal))
                {
                    throw new CaptureStateNotReadyException("The original standalone patch renderer did not retain the paired fixture text.");
                }

                break;
            case FormAbout formAbout:
                ((System.Windows.Forms.Timer?)FindFieldValue(formAbout, "thanksTimer"))?.Stop();
                break;
            case FormRemotes formRemotes:
                // parity-scaffolding: The original form defers its first repository-backed
                // initialization to Application.Idle. The isolated worker pumps messages
                // deterministically, so drive that same original callback before any focus
                // state can enter a remote URL control.
                InvokeNonPublic(formRemotes, "application_Idle", null!, EventArgs.Empty);
                break;
            case FormVerify formVerify:
                DataGridView warnings = (DataGridView?)FindFieldValue(formVerify, "Warnings")
                    ?? throw new InvalidOperationException("FormVerify did not create Warnings.");
                warnings.ClearSelection();
                warnings.CurrentCell = null;
                break;
            case CommitInfo commitInfo:
                commitInfo.UICommandsSource = source;
                commitInfo.Revision = CreateRevision(commands);
                break;
            case CommitInfoHeader commitInfoHeader:
                commitInfoHeader.UICommandsSource = source;
                commitInfoHeader.ShowCommitInfo(CreateRevision(commands), [commands.Module.RevParse("HEAD~1")]);
                break;
            case RevisionGridControl revisionGrid:
                revisionGrid.PerformRefreshRevisions(forceRefreshRefs: true);
                break;
            case BranchSelector branchSelector:
                branchSelector.UICommandsSource = source;
                branchSelector.Initialize(remote: false, containObjectIds: null);
                break;
            case InteractiveGitActionControl interactiveGitActionControl:
                interactiveGitActionControl.UICommandsSource = source;
                InvokeNonPublic(
                    interactiveGitActionControl,
                    "SetGitAction",
                    InteractiveGitActionControl.GitAction.Rebase,
                    false);
                break;
            case SettingsCheckBox settingsCheckBox:
                settingsCheckBox.Text = "Enable representative setting";
                settingsCheckBox.ToolTipText = "Representative setting information";
                break;
            case WaitSpinner waitSpinner:
                waitSpinner.IsAnimating = false;
                SetNonPublicField(waitSpinner, "_progress", 7);
                waitSpinner.Invalidate();
                break;
            case LoadingControl loadingControl:
                loadingControl.IsAnimating = false;
                WaitSpinner loadingSpinner = (WaitSpinner?)FindFieldValue(loadingControl, "_waitSpinner")
                    ?? throw new InvalidOperationException("LoadingControl did not create its WaitSpinner.");
                SetNonPublicField(loadingSpinner, "_progress", 7);
                loadingSpinner.Invalidate();
                break;
            case WatermarkComboBox watermarkComboBox:
                watermarkComboBox.Watermark = "Filter files using a regular expression...";
                break;
            case CaseSensitiveComboBox caseSensitiveComboBox:
                caseSensitiveComboBox.Items.AddRange(["Main", "main", "release/1.0"]);
                caseSensitiveComboBox.Text = "main";
                break;
            case FileStatusList fileStatusList:
                SeedFileStatusList(fileStatusList, commands);
                break;

            // parity-scaffolding: Each host owns the same explicit history seed, independently
            // of any settings persisted by an earlier Dashboard/theme worker.
            case FormBrowse:
            case Dashboard:
                Repository repository = new(commands.Module.WorkingDir);
                ThreadHelper.JoinableTaskFactory.Run(() => RepositoryHistoryManager.Locals.AddAsMostRecentAsync(repository.Path));
                ThreadHelper.JoinableTaskFactory.Run(() => RepositoryHistoryManager.Locals.AssignCategoryAsync(repository, "Development"));
                if (control is Dashboard dashboard)
                {
                    dashboard.UICommandsSource = source;
                    dashboard.RefreshContent();
                }

                break;
        }

        ApplyTextValues(control, component);
    }

    // parity-scaffolding: Load and asynchronous handlers may replace plan seeds; the shared plan remains authoritative.
    internal static void ApplyTextValues(Control control, CaptureComponentPlan component)
    {
        foreach ((string fieldName, string text) in component.TextValues)
        {
            if (FindFieldValue(control, fieldName) is not Control target)
            {
                throw new InvalidDataException($"Text seed field '{fieldName}' was not found on {component.TypeName}.");
            }

            // parity-scaffolding: Capture plans use platform-neutral LF; WinForms multiline
            // controls require the Windows newline sequence to preserve line boundaries.
            target.Text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
        }
    }

    // parity-scaffolding: Async revision loading can settle on a stash or artificial row at
    // different times in isolated workers; every paired state must start from repository HEAD.
    public static void PrepareCaptureState(
        Control control,
        IGitUICommands commands,
        CaptureStatePlan state)
    {
        PrepareRepositoryHostCaptureState(control, state);

        ChecklistSettingsPage? checklist = EnumerateSelfAndDescendants(control)
            .OfType<ChecklistSettingsPage>()
            .SingleOrDefault();
        if (checklist is not null)
        {
            SeedChecklist(checklist);
        }

        if (control is FormBlame)
        {
            WaitForBlameContent(control);
        }

        if (control is FormAddToGitIgnore)
        {
            WaitForIgnorePreview(control);
        }

        if (control is FormGitIgnore)
        {
            WaitForEditorContent(control, "_NO_TRANSLATE_GitIgnoreEdit", ".gitignore");
        }

        if (control is FormGitAttributes)
        {
            WaitForEditorContent(control, "_NO_TRANSLATE_GitAttributesText", ".gitattributes");
        }

        if (control is FormMailMap)
        {
            WaitForEditorContent(control, "_NO_TRANSLATE_MailMapText", ".mailmap");
        }

        if (control is FormSparseWorkingCopy)
        {
            GitUI.Editor.FileViewer editor = EnumerateSelfAndDescendants(control)
                .OfType<GitUI.Editor.FileViewer>()
                .Single();
            WaitForEditorContent(editor, ".git/info/sparse-checkout");
        }

        if (control is FormCreateWorktree)
        {
            ComboBox branches = (ComboBox?)FindFieldValue(control, "cbxBranches")
                ?? throw new InvalidOperationException("FormCreateWorktree did not create its branch selector.");
            string selectedBranch = commands.Module.GetSelectedBranch();
            int expectedCount = commands.Module.GetRefs(RefsFilter.Heads).Count(branch => branch.Name != selectedBranch);
            string loadingData = (string?)typeof(FormBrowse).Assembly.GetType("GitUI.TranslatedStrings", throwOnError: true)!
                .GetProperty("LoadingData", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)?
                .GetValue(null) ?? throw new MissingMemberException("GitUI.TranslatedStrings", "LoadingData");
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while ((branches.Items.Count != expectedCount || branches.Text == loadingData)
                   && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(25);
            }

            if (branches.Items.Count != expectedCount || branches.Text == loadingData)
            {
                throw new CaptureStateNotReadyException("The original worktree branch loader did not complete before capture.");
            }
        }

        RevisionGridControl? revisionGrid = control as RevisionGridControl;
        if (revisionGrid is null && control is FormLog or FormBrowse)
        {
            revisionGrid = (RevisionGridControl?)FindFieldValue(control, "RevisionGrid");
        }

        if (revisionGrid is null)
        {
            return;
        }

        DataGridView grid = (DataGridView?)FindFieldValue(revisionGrid, "_gridView")
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its real DataGridView.");
        System.Reflection.PropertyInfo loadCompleteProperty = grid.GetType().GetProperty(
            "IsDataLoadComplete",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its load-complete state.");
        System.Reflection.FieldInfo refreshingField = typeof(RevisionGridControl).GetField(
            "_isRefreshingRevisions",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its refresh state.");

        if (revisionGrid.FindForm() is Form form)
        {
            form.Activate();
        }

        System.Reflection.MethodInfo getRevision = typeof(RevisionGridControl).GetMethod(
            "GetRevision",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            types: [typeof(int)],
            modifiers: null)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its row lookup.");
        System.Reflection.FieldInfo latestRowField = typeof(RevisionGridControl).GetField(
            "_latestSelectedRowIndex",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its selected-row state.");
        ObjectId head = commands.Module.RevParse("HEAD");
        WaitForStableHeadSelection();

        if (control is FormLog)
        {
            WaitForLogDiffContent(control);
        }

        // parity-scaffolding: Data loading and visible-row graph rendering settle independently;
        // capture only after the product's background renderer publishes its measured width.
        WaitForRevisionGridRender(revisionGrid, grid);
        WaitForStableHeadSelection();

        GitRevision? GetRevision(int index)
            => (GitRevision?)getRevision.Invoke(revisionGrid, [index]);

        void WaitForStableHeadSelection()
        {
            DateTime selectionDeadline = DateTime.UtcNow.AddSeconds(30);
            int stableObservationCount = 0;
            while (stableObservationCount < 10 && DateTime.UtcNow < selectionDeadline)
            {
                Application.DoEvents();
                bool isRefreshing = (bool)refreshingField.GetValue(revisionGrid)!;
                bool isDataLoadComplete = (bool)loadCompleteProperty.GetValue(grid)!;
                int selectedIndex = Enumerable.Range(0, grid.RowCount)
                    .FirstOrDefault(index => GetRevision(index)?.ObjectId == head, -1);
                if (selectedIndex >= 0 && !isRefreshing && isDataLoadComplete)
                {
                    if (!grid.Rows[selectedIndex].Selected || grid.CurrentCell?.RowIndex != selectedIndex)
                    {
                        grid.Focus();
                        grid.ClearSelection();
                        grid.Rows[selectedIndex].Selected = true;
                        grid.CurrentCell = grid.Rows[selectedIndex].Cells[Math.Min(1, grid.ColumnCount - 1)];
                    }

                    latestRowField.SetValue(revisionGrid, selectedIndex);
                    Application.DoEvents();
                    stableObservationCount = IsRevisionGridSelectionReady(
                        (bool)refreshingField.GetValue(revisionGrid)!,
                        (bool)loadCompleteProperty.GetValue(grid)!,
                        GetRevision(selectedIndex)?.ObjectId == head,
                        grid.Rows[selectedIndex].Selected,
                        (int)latestRowField.GetValue(revisionGrid)! == selectedIndex)
                        ? stableObservationCount + 1
                        : 0;
                }
                else
                {
                    stableObservationCount = 0;
                }

                Thread.Sleep(25);
            }

            if (stableObservationCount < 10)
            {
                throw new CaptureStateUnsupportedException(
                    "The original revision grid did not retain a stable repository HEAD selection before capture.");
            }
        }
    }

    private static void PrepareRepositoryHostCaptureState(Control control, CaptureStatePlan state)
    {
        if (control is CreatePullRequestForm)
        {
            ComboBox targetRepositories = RequireField<ComboBox>("_pullReqTargetsCB");
            ComboBox sourceBranches = RequireField<ComboBox>("_yourBranchesCB");
            ComboBox targetBranches = RequireField<ComboBox>("_remoteBranchesCB");
            Button create = RequireField<Button>("_createBtn");
            if (state.Id == "initial.loading")
            {
                WaitUntil(
                    () => control.Controls.OfType<LoadingControl>().Count() == 1
                          && targetRepositories.Items.Count == 0
                          && !create.Enabled,
                    "The Create Pull Request initial provider mask did not become stable.");
                return;
            }

            if (state.Id == "branches.loading")
            {
                WaitUntil(
                    () => !control.Controls.OfType<LoadingControl>().Any()
                          && targetRepositories.Items.Count > 0
                          && sourceBranches.Items.Count == 0
                          && targetBranches.Items.Count == 0
                          && !create.Enabled,
                    "The Create Pull Request branch-loading state did not become stable.");
                return;
            }

            WaitUntil(
                () => targetRepositories.Items.Count > 0
                      && sourceBranches.Items.Count > 0
                      && targetBranches.Items.Count > 0
                      && create.Enabled,
                "The Create Pull Request provider state did not settle.");
            return;
        }

        if (control is ForkAndCloneForm)
        {
            ListView repositories = RequireField<ListView>("myReposLV");
            Label help = RequireField<Label>("helpTextLbl");
            if (state.Id == "initial.loading")
            {
                WaitUntil(
                    () => repositories.Items.Count == 1
                          && repositories.Items[0].Text.Contains("LOADING", StringComparison.Ordinal),
                    "The Fork and Clone owned-repository loading row did not become stable.");
                return;
            }

            if (state.Id == "owned.error")
            {
                WaitUntil(
                    () => repositories.Items.Count == 0
                          && help.Text.Contains("Deterministic owned repository failure", StringComparison.Ordinal),
                    "The Fork and Clone owned-repository error did not become stable.");
                return;
            }

            WaitUntil(
                () => repositories.Items.Count > 0
                      && !repositories.Items[0].Text.Contains("LOADING", StringComparison.Ordinal),
                "The Fork and Clone owned-repository list did not settle.");
            if (state.Id is "protocol.open" or "clone.hover" or "clone.pressed")
            {
                repositories.Items[0].Selected = true;
                repositories.Select();
                Application.DoEvents();
                if (state.Id == "protocol.open")
                {
                    WaitUntil(
                        () => RequireField<ComboBox>("ProtocolDropdownList").Items.Count > 0,
                        "The selected repository did not publish its clone protocols.");
                }
            }

            return;
        }

        if (control is ViewPullRequestsForm)
        {
            ComboBox providers = RequireField<ComboBox>("_selectHostedRepoCB");
            ListView pullRequests = RequireField<ListView>("_pullRequestsList");
            FileStatusList files = RequireField<FileStatusList>("_fileStatusList");
            GitUI.Editor.FileViewer viewer = RequireField<GitUI.Editor.FileViewer>("_diffViewer");
            if (state.Id == "initial.loading")
            {
                WaitUntil(
                    () => control.Controls.OfType<LoadingControl>().Count() == 1
                          && providers.Items.Count == 0,
                    "The View Pull Requests initial provider mask did not become stable.");
                return;
            }

            if (state.Id == "provider.empty")
            {
                WaitUntil(
                    () => !control.Controls.OfType<LoadingControl>().Any()
                          && providers.Items.Count == 0
                          && pullRequests.Items.Count == 0,
                    "The View Pull Requests empty-provider state did not settle.");
                return;
            }

            if (state.Id == "pull-requests.loading")
            {
                WaitUntil(
                    () => !control.Controls.OfType<LoadingControl>().Any()
                          && providers.Items.Count > 0
                          && !providers.Enabled
                          && pullRequests.Items.Count == 1
                          && pullRequests.Items[0].Tag is null,
                    "The View Pull Requests provider list did not enter its loading state.",
                    () => $"mask={control.Controls.OfType<LoadingControl>().Count()}, "
                          + $"providers={providers.Items.Count}/{providers.Enabled}, "
                          + $"pullRequests={pullRequests.Items.Count}/"
                          + $"{(pullRequests.Items.Count > 0 ? pullRequests.Items[0].Text : "<empty>")}");
                return;
            }

            WaitUntil(
                () => providers.Items.Count > 0
                      && providers.Enabled
                      && pullRequests.Items.Count > 0
                      && pullRequests.Items[0].Tag is not null
                      && files.GitItemStatuses.Count > 0
                      && !string.IsNullOrWhiteSpace(viewer.GetText()),
                "The View Pull Requests provider and visible diff state did not settle.",
                () => $"providers={providers.Items.Count}/{providers.Enabled}, "
                      + $"pullRequests={pullRequests.Items.Count}, files={files.GitItemStatuses.Count}, "
                      + $"viewerText={viewer.GetText().Length}");
        }

        T RequireField<T>(string fieldName) where T : class
            => FindFieldValue(control, fieldName) as T
               ?? throw new CaptureStateUnsupportedException(
                   $"The original {control.GetType().Name} did not expose '{fieldName}'.");

        static void WaitUntil(Func<bool> condition, string message, Func<string>? details = null)
        {
            System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            if (!condition())
            {
                string suffix = details is null ? string.Empty : $" ({details()})";
                throw new CaptureStateNotReadyException(message + suffix);
            }
        }
    }

    // parity-scaffolding: The settings shell must not inherit machine-specific registry, shell-tool, or Git configuration.
    private static void SeedChecklist(ChecklistSettingsPage checklist)
    {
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
            Button status = EnumerateSelfAndDescendants(checklist).OfType<Button>().Single(button => button.Name == name);
            Button repair = EnumerateSelfAndDescendants(checklist).OfType<Button>().Single(
                button => button.Name == $"{name}_Fix");
            status.Text = message;
            status.Visible = true;
            status.BackColor = valid ? OtherColors.BrightGreen : OtherColors.BrightRed;
            status.ForeColor = ColorHelper.GetTextColor(status.BackColor);
            repair.Visible = !valid;
        }

        Button gcm = EnumerateSelfAndDescendants(checklist).OfType<Button>().Single(button => button.Name == "GcmDetected");
        Button gcmFix = EnumerateSelfAndDescendants(checklist).OfType<Button>().Single(button => button.Name == "GcmDetectedFix");
        gcm.Visible = false;
        gcmFix.Visible = false;
        CheckBox checkAtStartup = EnumerateSelfAndDescendants(checklist).OfType<CheckBox>().Single(checkBox => checkBox.Name == "CheckAtStartup");
        checkAtStartup.Checked = true;
        checklist.PerformLayout();
    }

    internal static bool IsRevisionGridSelectionReady(
        bool isRefreshing,
        bool isDataLoadComplete,
        bool selectedRevisionIsHead,
        bool selectedRowIsSelected,
        bool latestRowMatches)
        => !isRefreshing
            && isDataLoadComplete
            && selectedRevisionIsHead
            && selectedRowIsSelected
            && latestRowMatches;

    // parity-scaffolding: Never accept a menu capture if the original's asynchronous grid
    // replaced HEAD after preparation or if the real opening handlers did not finish.
    public static void VerifyCaptureState(Control control, IGitUICommands commands, CaptureStatePlan state)
    {
        if (control is FormBrowse
            && state.Id is "file-tree.focused" or "diff-files.focused" or "diff-text.focused")
        {
            string paneField = state.Id == "file-tree.focused" ? "fileTree" : "revisionDiff";
            RevisionDiffControl pane = (RevisionDiffControl?)FindFieldValue(control, paneField)
                ?? throw new CaptureStateUnsupportedException($"The original Browse form did not expose '{paneField}'.");
            GitUI.Editor.FileViewer viewer = (GitUI.Editor.FileViewer?)FindFieldValue(pane, "DiffText")
                ?? throw new CaptureStateUnsupportedException($"The original Browse {paneField} pane did not expose its file viewer.");
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (string.IsNullOrEmpty(viewer.GetText()) && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(25);
            }

            if (string.IsNullOrEmpty(viewer.GetText()))
            {
                throw new CaptureStateNotReadyException($"The original Browse {paneField} pane did not publish selected-file content before capture.");
            }
        }

        if (control is ViewPullRequestsForm && state.Id == "discussion.focused")
        {
            WebBrowser discussion = (WebBrowser?)FindFieldValue(control, "_discussionWB")
                ?? throw new CaptureStateUnsupportedException(
                    "The original View Pull Requests form did not expose its discussion browser.");
            ListView pullRequests = (ListView?)FindFieldValue(control, "_pullRequestsList")
                ?? throw new CaptureStateUnsupportedException(
                    "The original View Pull Requests form did not expose its pull-request list.");

            // parity-scaffolding: The native WebBrowser does not create its child window until
            // the Comments tab is displayed. Re-drive the form's real selection event after that
            // point so the product assigns its discussion HTML to the live browser handle.
            if (!IsDiscussionBrowserReady(discussion) && pullRequests.Items.Count > 0)
            {
                pullRequests.Items[0].Selected = false;
                Application.DoEvents();
                pullRequests.Items[0].Selected = true;
                Application.DoEvents();
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (!IsDiscussionBrowserReady(discussion) && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            if (!IsDiscussionBrowserReady(discussion))
            {
                string bodyText = discussion.Document?.Body?.InnerText ?? string.Empty;
                throw new CaptureStateNotReadyException(
                    "The original discussion browser did not render its expected native content "
                    + $"(visible={discussion.Visible}, readyState={discussion.ReadyState}, "
                    + $"documentTextLength={discussion.DocumentText?.Length ?? 0}, "
                    + $"bodyTextLength={bodyText.Length}, bodyText='{Abbreviate(bodyText, 160)}').");
            }

            discussion.Select();
            Application.DoEvents();
        }

        if (state.Id == "viewer-toolbar.hover"
            && FindFieldValue(control, "fileviewerToolbar") is not ToolStrip { Visible: true })
        {
            throw new CaptureStateNotReadyException("The original file-viewer toolbar did not become visible through its mouse-move route.");
        }

        RevisionGridControl? revisionGrid = control as RevisionGridControl;
        if (revisionGrid is null && control is FormLog)
        {
            revisionGrid = (RevisionGridControl?)FindFieldValue(control, "RevisionGrid");
        }

        if (revisionGrid is null)
        {
            return;
        }

        System.Reflection.PropertyInfo latestRevisionProperty = typeof(RevisionGridControl).GetProperty(
            "LatestSelectedRevision",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its latest selected revision.");
        GitRevision? latestRevision = (GitRevision?)latestRevisionProperty.GetValue(revisionGrid);
        if (latestRevision?.ObjectId != commands.Module.RevParse("HEAD"))
        {
            throw new CaptureStateNotReadyException("The original revision grid replaced repository HEAD before capture.");
        }

        if (state.TargetField == "mainContextMenu")
        {
            ToolStripMenuItem rebase = RequireMenuItem("rebaseOnToolStripMenuItem");
            ToolStripMenuItem applyStash = RequireMenuItem("applyStashToolStripMenuItem");
            ToolStripMenuItem popStash = RequireMenuItem("popStashToolStripMenuItem");
            ToolStripMenuItem dropStash = RequireMenuItem("dropStashToolStripMenuItem");
            ToolStripMenuItem resetChanges = RequireMenuItem("resetChangesToolStripMenuItem");
            ToolStripMenuItem commit = RequireMenuItem("commitToolStripMenuItem");
            if (!IsRevisionGridHeadContextMenuReady(
                    rebase.Visible,
                    rebase.Enabled,
                    applyStash.Visible,
                    popStash.Visible,
                    dropStash.Visible,
                    resetChanges.Visible,
                    commit.Visible))
            {
                throw new CaptureStateNotReadyException(
                    "The original revision-grid context menu did not finish applying its repository HEAD state "
                    + $"(rebase={rebase.Visible}/{rebase.Enabled}, applyStash={applyStash.Visible}, "
                    + $"popStash={popStash.Visible}, dropStash={dropStash.Visible}, "
                    + $"resetChanges={resetChanges.Visible}, commit={commit.Visible}).");
            }
        }
        else if (state.TargetField == "copyToClipboardToolStripMenuItem")
        {
            ToolStripMenuItem copy = RequireMenuItem("copyToClipboardToolStripMenuItem");
            string[] requiredLabels =
            [
                ResourceManager.TranslatedStrings.GetCommitHash(1),
                ResourceManager.TranslatedStrings.GetMessage(1),
                ResourceManager.TranslatedStrings.GetAuthor(1)
            ];
            string[] dateLabels =
            [
                ResourceManager.TranslatedStrings.Date,
                ResourceManager.TranslatedStrings.GetAuthorDate(1),
                ResourceManager.TranslatedStrings.GetCommitDate(1)
            ];
            string[] itemTexts = copy.DropDownItems.Cast<ToolStripItem>()
                .Select(item => item.Text ?? string.Empty)
                .ToArray();
            if (!IsRevisionGridCopyMenuReady(itemTexts, requiredLabels, dateLabels))
            {
                string itemText = string.Join(", ", itemTexts);
                throw new CaptureStateNotReadyException(
                    "The original revision-grid copy menu did not finish loading the selected commit metadata "
                    + $"(items: {itemText}).");
            }
        }

        ToolStripMenuItem RequireMenuItem(string fieldName)
            => (ToolStripMenuItem?)FindFieldValue(revisionGrid, fieldName)
               ?? throw new CaptureStateUnsupportedException(
                   $"The original revision grid did not expose menu item '{fieldName}'.");
    }

    internal static bool IsDiscussionBrowserReady(WebBrowser browser)
        => browser.Visible
           && browser.ReadyState == WebBrowserReadyState.Complete
           && browser.Document?.Body?.InnerText?.Contains(
               "The native discussion surface preserves multiline text.",
               StringComparison.Ordinal) is true;

    private static string Abbreviate(string value, int maximumLength)
    {
        string singleLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= maximumLength
            ? singleLine
            : $"{singleLine[..maximumLength]}...";
    }

    internal static bool IsRevisionGridHeadContextMenuReady(
        bool rebaseVisible,
        bool rebaseEnabled,
        bool applyStashVisible,
        bool popStashVisible,
        bool dropStashVisible,
        bool resetChangesVisible,
        bool commitVisible)
        => rebaseVisible
            && rebaseEnabled
            && !applyStashVisible
            && !popStashVisible
            && !dropStashVisible
            && !resetChangesVisible
            && !commitVisible;

    internal static bool IsRevisionGridCopyMenuReady(
        IReadOnlyList<string> itemTexts,
        IReadOnlyList<string> requiredLabels,
        IReadOnlyList<string> dateLabels)
    {
        string[] normalized = itemTexts
            .Select(text => text.Replace("&", string.Empty, StringComparison.Ordinal))
            .ToArray();
        return requiredLabels.All(label => normalized.Any(
                   text => text.StartsWith(label, StringComparison.OrdinalIgnoreCase)))
            && normalized.Any(text => dateLabels.Any(label => text.StartsWith(label, StringComparison.OrdinalIgnoreCase)));
    }

    private static void WaitForRevisionGridRender(RevisionGridControl revisionGrid, DataGridView grid)
    {
        System.Reflection.PropertyInfo updatingVisibleRowsProperty = grid.GetType().GetProperty(
            "UpdatingVisibleRows",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its visible-row update state.");
        System.Reflection.FieldInfo graphProviderField = typeof(RevisionGridControl).GetField(
            "_revisionGraphColumnProvider",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its graph renderer.");
        object graphProvider = graphProviderField.GetValue(revisionGrid)
            ?? throw new CaptureStateUnsupportedException("The original revision grid graph renderer was unavailable.");
        System.Reflection.FieldInfo renderedWidthField = graphProvider.GetType().GetField(
            "_columnWidth",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid graph renderer did not expose its measured width.");
        System.Reflection.FieldInfo visibleRowRangeField = grid.GetType().GetField(
            "_visibleRowRange",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid did not expose its visible-row range.");
        System.Reflection.MethodInfo calculateWidthMethod = graphProvider.GetType().GetMethod(
            "CalculateGraphColumnWidth",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new CaptureStateUnsupportedException("The original revision grid graph renderer did not expose its width calculation.");

        grid.Refresh();
        DateTime renderDeadline = DateTime.UtcNow.AddSeconds(30);
        int stableObservationCount = 0;
        int renderedWidth = 0;
        int expectedWidth = 0;
        (int Rendered, int Expected)? refreshedMismatch = null;
        while (stableObservationCount < 3 && DateTime.UtcNow < renderDeadline)
        {
            Application.DoEvents();
            if (grid.Columns[0].Visible && renderedWidth == 0)
            {
                grid.InvalidateColumn(0);
                grid.Update();
            }

            renderedWidth = (int)renderedWidthField.GetValue(graphProvider)!;
            object visibleRowRange = visibleRowRangeField.GetValue(grid)!;
            expectedWidth = (int)calculateWidthMethod.Invoke(graphProvider, [visibleRowRange])!;
            bool updatingVisibleRows = (bool)updatingVisibleRowsProperty.GetValue(grid)!;
            if (ShouldRefreshRevisionGridRender(
                    grid.Columns[0].Visible,
                    updatingVisibleRows,
                    renderedWidth,
                    expectedWidth,
                    refreshedMismatch == (renderedWidth, expectedWidth)))
            {
                // parity-scaffolding: A late graph-data update can change the width required by the
                // unchanged visible range; use the product's public refresh boundary to render it.
                refreshedMismatch = (renderedWidth, expectedWidth);
                grid.Refresh();
            }

            bool rendered = IsRevisionGridRenderReady(
                grid.Columns[0].Visible,
                updatingVisibleRows,
                renderedWidth,
                expectedWidth,
                grid.Columns[0].Width);
            stableObservationCount = rendered
                ? stableObservationCount + 1
                : 0;
            Thread.Sleep(25);
        }

        if (stableObservationCount < 3)
        {
            throw new CaptureStateUnsupportedException(
                $"The original revision grid did not complete visible-row graph rendering before capture "
                + $"(updating={updatingVisibleRowsProperty.GetValue(grid)}, renderedWidth={renderedWidth}, "
                + $"expectedWidth={expectedWidth}, columnWidth={grid.Columns[0].Width}).");
        }
    }

    internal static bool IsRevisionGridRenderReady(
        bool graphVisible,
        bool updatingVisibleRows,
        int renderedWidth,
        int expectedWidth,
        int columnWidth)
        => !updatingVisibleRows
            && (!graphVisible || (renderedWidth > 0 && renderedWidth == expectedWidth && columnWidth == renderedWidth));

    internal static bool ShouldRefreshRevisionGridRender(
        bool graphVisible,
        bool updatingVisibleRows,
        int renderedWidth,
        int expectedWidth,
        bool mismatchAlreadyRefreshed)
        => graphVisible
            && !updatingVisibleRows
            && expectedWidth > 0
            && renderedWidth != expectedWidth
            && !mismatchAlreadyRefreshed;

    // parity-scaffolding: Cancel the original grid's asynchronous refresh before WinForms disposal joins it.
    public static void CleanupBeforeDispose(Control control)
    {
        if (RepositoryHostFixtures.TryGetValue(control, out RepositoryHostCaptureFixture? fixture))
        {
            fixture.Dispose();
            RepositoryHostFixtures.Remove(control);
        }

        RevisionGridControl? revisionGrid = control as RevisionGridControl;
        if (revisionGrid is null
            && control is FormFormatPatch
            && FindFieldValue(control, "RevisionGrid") is RevisionGridControl nestedRevisionGrid)
        {
            revisionGrid = nestedRevisionGrid;
        }

        if (revisionGrid is null
            && control is FormLog
            && FindFieldValue(control, "RevisionGrid") is RevisionGridControl logRevisionGrid)
        {
            revisionGrid = logRevisionGrid;
        }

        if (revisionGrid is not null)
        {
            InvokeNonPublic(revisionGrid, "CancelBackgroundTasks");
        }
    }

    // parity-scaffolding: Gives the original standalone list the same repository-backed groups as the twin capture host.
    private static void SeedFileStatusList(FileStatusList fileStatusList, IGitUICommands commands)
    {
        IReadOnlyList<GitItemStatus> changedFiles = commands.Module.GetAllChangedFilesWithSubmodulesStatus(
            excludeIgnoredFiles: true,
            excludeAssumeUnchangedFiles: true,
            excludeSkipWorktreeFiles: true,
            untrackedFiles: UntrackedFilesMode.Default,
            cancellationToken: default);
        int splitIndex = Math.Max(1, changedFiles.Count / 2);
        fileStatusList.GroupByRevision = true;
        fileStatusList.SetStashDiffs(
            CreateRevision(commands),
            new GitRevision(ObjectId.IndexId),
            "Working directory",
            [.. changedFiles.Skip(splitIndex)],
            new GitRevision(ObjectId.WorkTreeId),
            "Diff with parent",
            [.. changedFiles.Take(splitIndex)]);
        fileStatusList.SetFilter("src|CHANGELOG");
    }

    // parity-scaffolding: Gives both diff surfaces the same adjacent representative revisions.
    private static FormDiff CreateFormDiff(GitUICommands commands)
    {
        ObjectId head = commands.Module.RevParse("HEAD");
        ObjectId parent = commands.Module.RevParse("HEAD~1");
        return new FormDiff(commands, parent, head, "HEAD~1", "HEAD");
    }

    // parity-scaffolding: Loads the original blame form against the shared deterministic file.
    private static FormBlame CreateFormBlame(GitUICommands commands)
        => new(
            commands,
            "src/App.cs",
            commands.Module.GetRevision(commands.Module.GetCurrentCheckout(), loadRefs: true),
            initialLine: 2);

    // parity-scaffolding: The original single-instance form has a private constructor.
    private static FormGitCommandLog CreateGitCommandLog(IGitUICommands commands)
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
            commands.Module.WorkingDir);
        operation.LogProcessEnd(0);
        return (FormGitCommandLog)CreateNonPublicParameterless(typeof(FormGitCommandLog));
    }

    private static void WaitForBlameContent(Control control)
    {
        GitUI.Editor.FileViewer blameFile = (GitUI.Editor.FileViewer?)FindFieldValue(control, "BlameFile")
            ?? throw new CaptureStateUnsupportedException("The original blame form did not expose its file viewer.");
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (string.IsNullOrEmpty(blameFile.GetText()) && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }

        if (string.IsNullOrEmpty(blameFile.GetText()))
        {
            throw new CaptureStateUnsupportedException("The original blame loader did not publish file content before capture.");
        }
    }

    private static void WaitForLogDiffContent(Control control)
    {
        FileStatusList diffFiles = (FileStatusList?)FindFieldValue(control, "DiffFiles")
            ?? throw new CaptureStateUnsupportedException("The original log form did not expose its file list.");
        GitUI.Editor.FileViewer diffViewer = (GitUI.Editor.FileViewer?)FindFieldValue(control, "diffViewer")
            ?? throw new CaptureStateUnsupportedException("The original log form did not expose its diff viewer.");
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while ((diffFiles.AllItemsCount == 0 || string.IsNullOrEmpty(diffViewer.GetText()))
               && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }

        if (diffFiles.AllItemsCount == 0 || string.IsNullOrEmpty(diffViewer.GetText()))
        {
            throw new CaptureStateUnsupportedException("The original log form did not publish its selected revision diff before capture.");
        }
    }

    private static void WaitForIgnorePreview(Control control)
    {
        ListBox preview = (ListBox?)FindFieldValue(control, "_NO_TRANSLATE_Preview")
            ?? throw new CaptureStateUnsupportedException("The original ignore-pattern form did not expose its preview list.");
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while ((!preview.Enabled || preview.Items.Count == 0) && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }

        if (!preview.Enabled || preview.Items.Count == 0)
        {
            throw new CaptureStateUnsupportedException("The original ignored-files loader did not publish its preview before capture.");
        }
    }

    private static void WaitForEditorContent(Control control, string fieldName, string fileName)
    {
        GitUI.Editor.FileViewer editor = (GitUI.Editor.FileViewer?)FindFieldValue(control, fieldName)
            ?? throw new CaptureStateUnsupportedException($"The original {fileName} form did not expose its editor.");
        WaitForEditorContent(editor, fileName);
    }

    private static void WaitForEditorContent(GitUI.Editor.FileViewer editor, string fileName)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (string.IsNullOrEmpty(editor.GetText()) && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }

        if (string.IsNullOrEmpty(editor.GetText()))
        {
            throw new CaptureStateUnsupportedException($"The original {fileName} loader did not publish file content before capture.");
        }
    }

    private static IEnumerable<Control> EnumerateSelfAndDescendants(Control control)
    {
        yield return control;
        foreach (Control child in control.Controls)
        {
            foreach (Control descendant in EnumerateSelfAndDescendants(child))
            {
                yield return descendant;
            }
        }
    }

    // parity-scaffolding: Seeds private original state without adding product-facing capture hooks.
    private static void SetNonPublicField(object target, string fieldName, object value)
    {
        System.Reflection.FieldInfo field = target.GetType().GetField(
            fieldName,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Field '{fieldName}' was not found on {target.GetType().FullName}.");
        field.SetValue(target, value);
    }

    // parity-scaffolding: Drives an original private state transition through its own implementation.
    private static void InvokeNonPublic(object target, string methodName, params object[] arguments)
    {
        System.Reflection.MethodInfo method = target.GetType().GetMethod(
            methodName,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Method '{methodName}' was not found on {target.GetType().FullName}.");
        method.Invoke(target, arguments);
    }

    // parity-scaffolding: Keeps both commit-details capture surfaces on one deterministic model.
    private static GitRevision CreateRevision(IGitUICommands commands)
    {
        IGitModule module = commands.Module;
        ObjectId objectId = module.GetCurrentCheckout();
        IReadOnlyList<IGitRef> refs = module.GetRefs(RefsFilter.NoFilter);
        long unixTime = new DateTimeOffset(2026, 7, 17, 10, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        return new GitRevision(objectId)
        {
            Author = "Avalonia Contributor",
            AuthorEmail = "avalonia@example.com",
            AuthorUnixTime = unixTime,
            Committer = "Git Extensions Team",
            CommitterEmail = "team@gitextensions.org",
            CommitUnixTime = unixTime,
            Subject = "Establish the Avalonia application shell",
            Body = "Establish the Avalonia application shell\n\nRepresentative content used by the visual parity screenshot harness.",
            ParentIds = [module.RevParse("HEAD~1")],
            Refs = refs.Where(gitRef => gitRef.ObjectId == objectId).ToArray(),
        };
    }

    private static object? FindFieldValue(object owner, string fieldName)
    {
        for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
        {
            System.Reflection.FieldInfo? field = type.GetField(
                fieldName,
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.DeclaredOnly);
            if (field is not null)
            {
                return field.GetValue(owner);
            }
        }

        if (owner is Control control)
        {
            return FindNamedControl(control, fieldName);
        }

        return null;

        static Control? FindNamedControl(Control control, string fieldName)
        {
            if (control.Name == fieldName)
            {
                return control;
            }

            foreach (Control child in control.Controls)
            {
                if (FindNamedControl(child, fieldName) is Control match)
                {
                    return match;
                }
            }

            return null;
        }
    }

    private static Control CreateParameterless(string typeName)
    {
        Type type = Type.GetType($"{typeName}, GitUI", throwOnError: true)!;
        if (!typeof(Control).IsAssignableFrom(type))
        {
            throw new InvalidOperationException($"{typeName} is not a Windows Forms control.");
        }

        return (Control?)Activator.CreateInstance(type)
            ?? throw new InvalidOperationException($"{typeName} could not be constructed.");
    }

    private static Control CreateNonPublicParameterless(Type type)
    {
        if (!typeof(Control).IsAssignableFrom(type))
        {
            throw new InvalidOperationException($"{type.FullName} is not a Windows Forms control.");
        }

        return (Control?)Activator.CreateInstance(type, nonPublic: true)
            ?? throw new InvalidOperationException($"{type.FullName} could not be constructed.");
    }

    private static Control CreateWithCommands(string typeName, GitUICommands commands)
    {
        Type type = Type.GetType($"{typeName}, GitUI", throwOnError: true)!;
        return (Control?)Activator.CreateInstance(
            type,
            System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            args: [commands],
            culture: null)
            ?? throw new InvalidOperationException($"{typeName} could not be constructed.");
    }

    // parity-scaffolding: Adapts the capture worker's commands to GitModuleControl ownership.
    private sealed class CaptureCommandsSource(IGitUICommands commands) : IGitUICommandsSource
    {
        public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged
        {
            add { }
            remove { }
        }

        public IGitUICommands UICommands { get; } = commands;
    }

    // parity-scaffolding: Supplies the ancestor contract expected by standalone GitModuleControls.
    private sealed class CaptureCommandsHost(IGitUICommands commands) : Panel, IGitUICommandsSource
    {
        public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged
        {
            add { }
            remove { }
        }

        public IGitUICommands UICommands { get; } = commands;
    }

    // parity-scaffolding: Supplies deterministic revision-grid state without constructing FormBrowse.
    private sealed class CaptureRevisionGridInfo(IGitModule module) : ICheckRefs, IRevisionGridInfo
    {
        private readonly IReadOnlyList<IGitRef> _refs = module.GetRefs(RefsFilter.NoFilter);

        public ObjectId CurrentCheckout { get; } = module.GetCurrentCheckout();

        public bool Contains(ObjectId objectId) => _refs.Any(gitRef => gitRef.ObjectId == objectId);

        public GitRevision GetRevision(ObjectId objectId) => new(objectId);

        public GitRevision? GetActualRevision(ObjectId objectId) => GetRevision(objectId);

        public GitRevision GetActualRevision(GitRevision revision) => revision;

        public IReadOnlyList<GitRevision> GetSelectedRevisions() => [GetRevision(CurrentCheckout)];

        public string DescribeRevision(GitRevision revision, int maxLength = 0) => revision.ObjectId.ToString();

        public string GetCurrentBranch() => module.GetSelectedBranch(emptyIfDetached: true);
    }
}
