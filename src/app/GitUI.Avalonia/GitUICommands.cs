using System.Collections.Immutable;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls.ApplicationLifetimes;
using GitCommands;
using GitCommands.Git;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Shims.WinForms;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using JetBrains.Annotations;
using Microsoft.VisualStudio.Threading;
using AvaloniaApplication = Avalonia.Application;
using ShutdownMode = Avalonia.Controls.ShutdownMode;
using Window = Avalonia.Controls.Window;

namespace GitUI;

/// <summary>Contains methods to invoke GitEx forms, dialogs, etc.</summary>
public sealed class GitUICommands : IGitUICommands
{
    private const string BlameHistoryCommand = "blamehistory";
    private const string FileHistoryCommand = "filehistory";

    private const string FilterByRevisionArg = "--filter-by-revision";
    private const string PathFilterArg = "--pathFilter";

    private readonly IServiceProvider _serviceProvider;
    private readonly ICommitTemplateManager _commitTemplateManager;
    private readonly IFullPathResolver _fullPathResolver;
    private readonly IFindFilePredicateProvider _findFilePredicateProvider;

    public static IServiceProvider EmptyServiceProvider = new ServiceContainer();

    public IGitModule Module { get; private set; }
    public ILockableNotifier RepoChangedNotifier { get; }
    public IBrowseRepo? BrowseRepo { get; set; }

    public GitUICommands(IServiceProvider serviceProvider, IGitModule module)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(module);

        _serviceProvider = serviceProvider;
        Module = module;

        _commitTemplateManager = new CommitTemplateManager(() => module);
        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);
        _findFilePredicateProvider = new FindFilePredicateProvider();
        RepoChangedNotifier = new ActionNotifier(
            () => InvokeEvent(null, PostRepositoryChanged));
    }

    #region Events

    // Raised like WinForms as the corresponding actions get ported.
#pragma warning disable CS0067 // The event is never used
    public event EventHandler<GitUIEventArgs>? PreCheckoutRevision;
    public event EventHandler<GitUIPostActionEventArgs>? PostCheckoutRevision;

    public event EventHandler<GitUIEventArgs>? PreCheckoutBranch;
    public event EventHandler<GitUIPostActionEventArgs>? PostCheckoutBranch;

    public event EventHandler<GitUIEventArgs>? PreCommit;
    public event EventHandler<GitUIPostActionEventArgs>? PostCommit;

    public event EventHandler<GitUIPostActionEventArgs>? PostEditGitIgnore;

    public event EventHandler<GitUIPostActionEventArgs>? PostSettings;

    public event EventHandler<GitUIPostActionEventArgs>? PostUpdateSubmodules;

    public event EventHandler<GitUIEventArgs>? PostBrowseInitialize;

    /// <summary>
    /// listeners for changes being made to repository
    /// </summary>
    public event EventHandler<GitUIEventArgs>? PostRepositoryChanged;

    public event EventHandler<GitUIEventArgs>? PostRegisterPlugin;
#pragma warning restore CS0067

    #endregion

    public object? GetService(Type serviceType) => _serviceProvider.GetService(serviceType);

    private bool RequiresValidWorkingDir(object? owner)
    {
        if (!Module.IsValidGitWorkingDir())
        {
            MessageBoxes.NotValidGitDirectory(owner as IWin32Window);
            return false;
        }

        return true;
    }

    public void StartBatchFileProcessDialog(string batchFile)
    {
        bool useWindowsBatch = OperatingSystem.IsWindows();
        string extension = useWindowsBatch ? ".cmd" : ".sh";
        string tempFile = Path.Join(Path.GetTempPath(), $"GitExtensions-{Guid.NewGuid():N}{extension}");

        try
        {
            FileStreamOptions streamOptions = new()
            {
                Access = FileAccess.Write,
                Mode = FileMode.CreateNew,
                Options = FileOptions.SequentialScan,
                Share = FileShare.None,
            };
            if (!useWindowsBatch)
            {
                streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (FileStream stream = new(tempFile, streamOptions))
            using (StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                if (useWindowsBatch)
                {
                    writer.WriteLine("@prompt $G");
                }

                writer.Write(batchFile);
            }

            string process = useWindowsBatch
                ? Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe"
                : "/bin/sh";
            ArgumentString arguments = useWindowsBatch
                ? $"/D /C {tempFile.Quote()}"
                : tempFile.Quote();
            IWin32Window? owner = null;
            if (AvaloniaApplication.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                owner = desktop.Windows.FirstOrDefault(window => window.IsActive) as IWin32Window
                    ?? desktop.MainWindow as IWin32Window;
            }

            FormProcess.ShowDialog(
                owner,
                this,
                arguments,
                Module.WorkingDir,
                input: null,
                useDialogSettings: true,
                process: process);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    public bool StartCommandLineProcessDialog(IWin32Window? owner, IGitCommand command)
    {
        bool success = command.AccessesRemote
            ? FormRemoteProcess.ShowDialog(owner, this, command.Arguments)
            : FormProcess.ShowDialog(owner, this, arguments: command.Arguments, Module.WorkingDir, input: null, useDialogSettings: true);

        if (success && command.ChangesRepoState)
        {
            RepoChangedNotifier.Notify();
        }

        return success;
    }

    public bool StartCommandLineProcessDialog(IWin32Window? owner, string? command, ArgumentString arguments)
    {
        return FormProcess.ShowDialog(owner, this, arguments, Module.WorkingDir, input: null, useDialogSettings: true, process: command);
    }

    public bool StartGitCommandProcessDialog(IWin32Window? owner, ArgumentString arguments)
    {
        return FormProcess.ShowDialog(owner, this, arguments, Module.WorkingDir, input: null, useDialogSettings: true);
    }

    public bool StartDeleteBranchDialog(IWin32Window? owner, string branch)
    {
        return StartDeleteBranchDialog(owner, new[] { branch });
    }

    public bool StartDeleteBranchDialog(IWin32Window? owner, IEnumerable<string> branches)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormDeleteBranch form = new(this, branches);
            form.ShowDialog(owner);
            return true;
        }, changesRepo: false);
    }

    public bool StartDeleteRemoteBranchDialog(IWin32Window? owner, string remoteBranch)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormDeleteRemoteBranch form = new(this, remoteBranch);
            form.ShowDialog(owner);
            return true;
        }, changesRepo: false);
    }

    public bool StartCheckoutRevisionDialog(IWin32Window? owner, string? revision = null)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using FormCheckoutRevision form = new(this);
            form.SetRevision(revision);
            return form.ShowDialog(owner) == DialogResult.OK;
        }, preEvent: PreCheckoutRevision, postEvent: PostCheckoutRevision);
    }

    public bool StartResetCurrentBranchDialog(IWin32Window? owner, string branch)
    {
        ObjectId objectId = Module.RevParse(branch);
        if (objectId.IsZero)
        {
            MessageBoxes.Show($"Branch \"{branch}\" could not be resolved.", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        using FormResetCurrentBranch form = FormResetCurrentBranch.Create(this, Module.GetRevision(objectId));
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public bool StashSave(IWin32Window? owner, bool includeUntrackedFiles, bool keepIndex = false, string message = "", IReadOnlyList<string>? selectedFiles = null)
    {
        bool Action()
        {
            // Git treats selected status names as pathspecs unless each operand is explicitly literal.
            string[]? literalFiles = selectedFiles?.Select(file => $":(literal){file}").ToArray();
            ArgumentString arguments = Commands.StashSave(includeUntrackedFiles, keepIndex, message, literalFiles);
            FormProcess.ShowDialog(owner, this, arguments, Module.WorkingDir, input: null, useDialogSettings: true);

            // git-stash may have changed commits also if aborted, the grid must be refreshed
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StashStaged(IWin32Window? owner)
    {
        bool Action()
        {
            FormProcess.ShowDialog(owner, this, arguments: "stash --staged", Module.WorkingDir, input: null, useDialogSettings: true);

            // git-stash may have changed commits also if aborted, the grid must be refreshed
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StashPop(IWin32Window? owner, string stashName = "")
    {
        bool Action()
        {
            FormProcess.ShowDialog(owner, this, arguments: $"stash pop {stashName.QuoteNE()}", Module.WorkingDir, input: null, useDialogSettings: true);
            MergeConflictHandler.HandleMergeConflicts(this, owner, false, false);

            // git-stash may have changed commits also if aborted, the grid must be refreshed
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StashDrop(IWin32Window? owner, string stashName)
    {
        bool Action()
        {
            FormProcess.ShowDialog(owner, this, arguments: $"stash drop {stashName.Quote()}", Module.WorkingDir, input: null, useDialogSettings: true);

            // git-stash may have changed commits also if aborted, the grid must be refreshed
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StashApply(IWin32Window? owner, string stashName)
    {
        bool Action()
        {
            FormProcess.ShowDialog(owner, this, arguments: $"stash apply {stashName.Quote()}", Module.WorkingDir, input: null, useDialogSettings: true);
            MergeConflictHandler.HandleMergeConflicts(this, owner, false, false);

            // git-stash may have changed commits also if aborted, the grid must be refreshed
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool WorktreeDelete(IWin32Window? owner, string worktreePath)
    {
        // The main worktree holds the repository in a ".git" directory, while a linked worktree only
        // has a ".git" file pointing into it, so deleting the former destroys the repository - which
        // is why git refuses to remove it even with --force. Where git refuses, the directory is
        // deleted directly instead (e.g. for a locked worktree), so that refusal has to be repeated here.
        // This does not compare paths and therefore also holds where the current worktree is not
        // recognised, e.g. when the repository is opened through a junction or a mount point.
        if (Directory.Exists(Path.Combine(worktreePath, ".git")))
        {
            TaskDialog.ShowDialog(owner!, new TaskDialogPage
            {
                Text = string.Format(TranslatedStrings.DeleteMainWorktreeRefused, worktreePath),
                Caption = TranslatedStrings.DeleteWorktreeCaption,
                Icon = TaskDialogIcon.Error,
                SizeToContent = true
            });

            return false;
        }

        if (WorktreePath.IsCurrent(Module, worktreePath))
        {
            return false;
        }

        return DoActionOnRepo(owner, action: () =>
        {
            // The native confirmation pumps the dispatcher while the requesting window is open.
            Window? visibleOwner = owner is Window { IsVisible: true } window ? window : null;
            string? gitDirectory = WorktreePath.GetLinkedGitDirectory(worktreePath);
            TaskDialogButton result = TaskDialog.ShowDialog(owner!, new TaskDialogPage
            {
                Text = string.Format(TranslatedStrings.DeleteWorktreeConfirmation, worktreePath),
                Caption = TranslatedStrings.DeleteWorktreeCaption,
                Heading = TranslatedStrings.CannotBeUndone,
                Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
                Icon = TaskDialogIcon.Warning,
                SizeToContent = true,
            });

            if (result != TaskDialogButton.Yes || visibleOwner is { IsVisible: false })
            {
                return false;
            }

            // The shared fallback deletes the directory directly. Recheck its registered Git directory after confirmation.
            bool isRegisteredCheckout = gitDirectory is not null
                && WorktreePath.AreEqual(gitDirectory, WorktreePath.GetLinkedGitDirectory(worktreePath))
                && WorktreePath.AreEqual(
                    Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(gitDirectory)),
                    Path.Combine(Module.GitCommonDirectory, "worktrees"));
            string? errorMessage = null;
            if (!isRegisteredCheckout || !Module.TryRemoveWorktree(worktreePath, out errorMessage))
            {
                TaskDialog.ShowDialog(owner!, new TaskDialogPage
                {
                    Text = $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, worktreePath)}\n{errorMessage}",
                    Caption = TranslatedStrings.Error,
                    Icon = TaskDialogIcon.Error,
                    SizeToContent = true,
                });

                return false;
            }

            return true;
        });
    }

    public bool WorktreeSwitch(IWin32Window? owner, string worktreePath)
    {
        // The native confirmation can outlive the window that requested the switch.
        Window? visibleOwner = owner is Window { IsVisible: true } window ? window : null;
        if (!MessageBoxes.ConfirmSuppressible(owner, string.Format(TranslatedStrings.SwitchWorktreeConfirmation, worktreePath), TranslatedStrings.SwitchWorktreeCaption, AppSettings.DontConfirmSwitchWorktree))
        {
            return false;
        }

        if (visibleOwner is { IsVisible: false } || !Directory.Exists(worktreePath))
        {
            return false;
        }

        if (FindFormBrowse(owner) is FormBrowse browse)
        {
            browse.SetWorkingDir(Path.GetFullPath(worktreePath));
        }

        return true;
    }

    private static void ShowRepositoryHostingError(string name, Exception exception)
    {
        MessageBoxes.Show(
            string.Format(
                "ERROR: {0} failed. Message: {1}\r\n\r\n{2}",
                name,
                exception.Message,
                exception.StackTrace),
            "Error! :(",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    public bool WorktreeCreate(IWin32Window? owner, string mainWorktreePath)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using FormCreateWorktree form = new(this, mainWorktreePath);
            if (form.ShowDialog(owner) != DialogResult.OK)
            {
                return false;
            }

            // Offer to switch to the freshly created worktree, mirroring the clone flow.
            WorktreeSwitch(owner, form.WorktreeDirectory);

            return true;
        });
    }

    private static FormBrowse? FindFormBrowse(IWin32Window? window)
    {
        // The owner may be a child control (e.g. the repository objects tree), so resolve its containing form first.
        if (window is Avalonia.Controls.Control control and not Window)
        {
            window = Avalonia.Controls.TopLevel.GetTopLevel(control) as IWin32Window;
        }

        if (window is FormBrowse browse)
        {
            return browse;
        }

        if (window is Avalonia.Controls.WindowBase avaloniaWindow)
        {
            while (avaloniaWindow.Owner is not null)
            {
                if (avaloniaWindow.Owner is FormBrowse ownerBrowse)
                {
                    return ownerBrowse;
                }

                avaloniaWindow = avaloniaWindow.Owner;
            }
        }

        return null;
    }

    public void ShowModelessForm(IWin32Window? owner, bool requiresValidWorkingDir,
        EventHandler<GitUIEventArgs>? preEvent, EventHandler<GitUIPostActionEventArgs>? postEvent, Func<Form> provideForm)
    {
        if (requiresValidWorkingDir && !RequiresValidWorkingDir(owner))
        {
            return;
        }

        if (!InvokeEvent(owner, preEvent))
        {
            return;
        }

        // The shared plugin interface still returns a shim Form on the portable target.
        Window form = provideForm() is ModelessForm native
            ? native.Window
            : throw new ArgumentException("The form factory must supply a ModelessForm.", nameof(provideForm));

        void FormClosed(object? sender, EventArgs e)
        {
            form.Closed -= FormClosed;
            InvokePostEvent(owner, true, postEvent);
        }

        form.Closed += FormClosed;
        form.ShowInTaskbar = true;

        // The first native window adopts the desktop lifetime instead of blocking the startup dispatcher.
        ShowModelessWindow(form, owner: null);
    }

    private async Task AddUpstreamRemoteAsync(
        IWin32Window? owner,
        IRepositoryHostPlugin gitHoster,
        JoinableTaskFactory mainThreadFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? remoteName = await gitHoster.AddUpstreamRemoteAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(remoteName))
            {
                return;
            }

            await mainThreadFactory.SwitchToMainThreadAsync(cancellationToken);
            StartPullDialogAndPullImmediately(
                owner,
                remoteBranch: null,
                remoteName,
                GitPullAction.Fetch);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await mainThreadFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                ShowRepositoryHostingError(TranslatedStrings.AddUpstreamRemote, ex);
            }
        }
    }

    /// <param name="requiresValidWorkingDir">If action requires valid working directory.</param>
    /// <param name="owner">Owner window.</param>
    /// <param name="changesRepo">if successfully done action changes repo state.</param>
    /// <param name="preEvent">Event invoked before performing action.</param>
    /// <param name="postEvent">Event invoked after performing action.</param>
    /// <param name="action">Action to do. Return true to indicate that the action was successfully done.</param>
    /// <returns>true if action was successfully done, false otherwise.</returns>
    private bool DoActionOnRepo(
        IWin32Window? owner,
        [InstantHandle] Func<bool> action,
        bool requiresValidWorkingDir = true,
        bool changesRepo = true,
        EventHandler<GitUIEventArgs>? preEvent = null,
        EventHandler<GitUIPostActionEventArgs>? postEvent = null)
    {
        bool actionDone = false;
        RepoChangedNotifier.Lock();
        try
        {
            if (requiresValidWorkingDir && !RequiresValidWorkingDir(owner))
            {
                return false;
            }

            if (!InvokeEvent(owner, preEvent))
            {
                return false;
            }

            try
            {
                actionDone = action();
            }
            finally
            {
                InvokePostEvent(owner, actionDone, postEvent);
            }
        }
        finally
        {
            // The action may not have required a valid working directory to run, but if there isn't one,
            // we shouldn't send a "repo changed" notify.
            bool requestNotify = actionDone && changesRepo && Module.IsValidGitWorkingDir();
            RepoChangedNotifier.UnLock(requestNotify);
        }

        return actionDone;
    }

    public bool DoActionOnRepo(Func<bool> action)
        => DoActionOnRepo(owner: null, action, requiresValidWorkingDir: false);

    public bool StartCheckoutBranch(IWin32Window? owner, string branch = "", bool remote = false, IReadOnlyList<ObjectId>? containObjectIds = null)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormCheckoutBranch form = new(this, branch, remote, containObjectIds);
            return form.DoDefaultActionOrShow(owner) == DialogResult.OK;
        }, preEvent: PreCheckoutBranch, postEvent: PostCheckoutBranch);
    }

    public bool StartCheckoutBranch(IWin32Window? owner, IReadOnlyList<ObjectId>? containObjectIds)
        => StartCheckoutBranch(owner, string.Empty, remote: false, containObjectIds);

    public bool StartCheckoutRemoteBranch(IWin32Window? owner, string branch)
    {
        return StartCheckoutBranch(owner, branch, true);
    }

    /// <summary>
    /// Launches a new GE instance.
    /// </summary>
    /// <param name="arguments">The command line arguments.</param>
    /// <param name="workingDir">The working directory for the new process.</param>
    /// <returns>The <see cref="IProcess"/> object for controlling the launched instance.</returns>
    public static IProcess Launch(string arguments, string workingDir = "")
        => GitExtensionsProcess.Start(arguments, workingDir);

    /// <summary>
    /// Launch FormBrowse in a new GE instance.
    /// </summary>
    /// <param name="workingDir">The working directory for the new process.</param>
    /// <param name="selectedId">The optional commit to be selected.</param>
    /// <param name="firstId">The first commit to be selected, the first commit in a diff.</param>
    internal static void LaunchBrowse(string workingDir = "", ObjectId selectedId = default, ObjectId firstId = default)
    {
        if (!Directory.Exists(workingDir))
        {
            MessageBoxes.GitExtensionsDirectoryDoesNotExist(owner: null, workingDir);
            return;
        }

        StringBuilder arguments = new("browse");
        if (selectedId.IsZero)
        {
            selectedId = firstId;
            firstId = default;
        }

        if (!selectedId.IsZero)
        {
            arguments.Append(" -commit=").Append(selectedId);
            if (!firstId.IsZero)
            {
                arguments.Append(',').Append(firstId);
            }
        }

        Launch(arguments.ToString(), workingDir);
    }

    private static bool ShowCommandlineHelp()
    {
        using CommandsDialogs.FormCommandlineHelp form = new();
        form.ShowDialog(owner: null);
        return true;
    }

    public bool StartCompareRevisionsDialog(IWin32Window? owner = null)
    {
        bool Action()
        {
            using CommandsDialogs.FormLog form = new(this);
            return form.ShowDialog(owner) == DialogResult.OK;
        }

        return DoActionOnRepo(owner, Action);
    }

    /// <summary>
    ///  Shows the dialog that compares <paramref name="firstId"/> (BASE) to <paramref name="secondId"/> (Compare).
    /// </summary>
    /// <param name="owner">The owner of the dialog.</param>
    /// <param name="firstId">The revision shown as BASE.</param>
    /// <param name="secondId">The revision shown as Compare.</param>
    /// <param name="firstDisplayStr">The text shown for the BASE revision.</param>
    /// <param name="secondDisplayStr">The text shown for the Compare revision.</param>
    /// <returns><see langword="true"/> if the dialog was shown; otherwise <see langword="false"/>.</returns>
    public bool StartCompareRevisionsDialog(IWin32Window? owner, ObjectId firstId, ObjectId secondId, string firstDisplayStr, string secondDisplayStr)
    {
        bool Action()
        {
            using FormDiff form = new(this, firstId, secondId, firstDisplayStr, secondDisplayStr);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartAddFilesDialog(IWin32Window? owner, string? addFiles = null)
    {
        bool Action()
        {
            using FormAddFiles form = new(this, addFiles);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartCreateBranchDialog(IWin32Window? owner, string? branch)
    {
        ObjectId objectId = Module.RevParse(branch!);
        if (objectId.IsZero)
        {
            MessageBoxes.Show($"Branch \"{branch}\" could not be resolved.", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        return StartCreateBranchDialog(owner, objectId);
    }

    public bool StartCreateBranchDialog(IWin32Window? owner = null, ObjectId objectId = default, string? newBranchNamePrefix = null)
    {
        if (Module.IsBareRepository() || objectId.IsArtificial)
        {
            return false;
        }

        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormCreateBranch form = new(this, objectId, newBranchNamePrefix);
            return form.ShowDialog(owner) == DialogResult.OK;
        });
    }

    public bool StartCloneDialog(IWin32Window? owner, string? url = null, bool openedFromProtocolHandler = false, EventHandler<GitModuleEventArgs>? gitModuleChanged = null)
    {
        bool Action()
        {
            CommandsDialogs.FormClone form = new(this, url, openedFromProtocolHandler, gitModuleChanged);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, requiresValidWorkingDir: false, changesRepo: false);
    }

    public bool StartCloneDialog(IWin32Window? owner, string url, EventHandler<GitModuleEventArgs> gitModuleChanged)
    {
        return StartCloneDialog(owner, url, false, gitModuleChanged);
    }

    public bool StartCleanupRepositoryDialog(IWin32Window? owner = null, string? path = null)
    {
        using CommandsDialogs.FormCleanupRepository form = new(this);
        form.SetPathArgument(path);
        form.ShowDialog(owner);

        return true;
    }

    public bool StartSquashCommitDialog(IWin32Window? owner, GitRevision revision)
    {
        bool Action()
        {
            using CommandsDialogs.FormCommit form = new(this, CommandsDialogs.CommitKind.Squash, revision);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartFixupCommitDialog(IWin32Window? owner, GitRevision revision)
    {
        bool Action()
        {
            using CommandsDialogs.FormCommit form = new(this, CommandsDialogs.CommitKind.Fixup, revision);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartAmendCommitDialog(IWin32Window? owner, GitRevision revision)
    {
        bool Action()
        {
            using CommandsDialogs.FormCommit form = new(this, CommandsDialogs.CommitKind.Amend, revision);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartCommitDialog(IWin32Window? owner, string? commitMessage = null, bool showOnlyWhenChanges = false)
    {
        if (Module.IsBareRepository())
        {
            return false;
        }

        // Commit dialog can be opened on its own without the main form
        // If it is opened by itself, we need to ensure plugins are loaded because some of them
        // may have hooks into the commit flow
        bool werePluginsRegistered = PluginRegistry.PluginsRegistered;

        try
        {
            // Load plugins synchronously
            // if the commit dialog is opened from the main form, all plugins are already loaded and we return instantly,
            // if the dialog is loaded on its own, plugins need to be loaded before we load the form
            if (!werePluginsRegistered)
            {
                PluginRegistry.InitializeForCommitForm();
                PluginRegistry.Register(this);
            }
        }
        catch (Exception exception)
        {
            // Nothing: we don't want plugin loading to crash the application here
            Trace.WriteLine(exception);
        }

        bool Action()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            using CommandsDialogs.FormCommit form = new(this, commitMessage: commitMessage);
            if (showOnlyWhenChanges)
            {
                form.ShowDialogWhenChanges(owner);
            }
            else
            {
                form.ShowDialog(owner);
            }

            return true;
        }

        try
        {
            return DoActionOnRepo(owner, Action, changesRepo: false, preEvent: PreCommit, postEvent: PostCommit);
        }
        finally
        {
            try
            {
                if (!werePluginsRegistered)
                {
                    PluginRegistry.Unregister(this);
                }
            }
            catch (Exception exception)
            {
                // Nothing: we don't want plugin loading to crash the application here
                Trace.WriteLine(exception);
            }
        }
    }

    public bool StartInitializeDialog(IWin32Window? owner = null, string? dir = null, EventHandler<GitModuleEventArgs>? gitModuleChanged = null)
    {
        bool Action()
        {
            dir ??= Module.IsValidGitWorkingDir() ? Module.WorkingDir : string.Empty;

            CommandsDialogs.FormInit frm = new(this, dir, gitModuleChanged);
            frm.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, requiresValidWorkingDir: false, changesRepo: false);
    }

    public bool StartPullDialogAndPullImmediately(IWin32Window? owner = null, string? remoteBranch = null, string? remote = null, GitPullAction pullAction = GitPullAction.None)
        => StartPullDialogAndPullImmediately(out _, owner, remoteBranch, remote, pullAction);

    /// <param name="pullCompleted">true if pull completed with no errors.</param>
    /// <returns>if revision grid should be refreshed.</returns>
    public bool StartPullDialogAndPullImmediately(out bool pullCompleted, IWin32Window? owner = null, string? remoteBranch = null, string? remote = null, GitPullAction pullAction = GitPullAction.None)
        => StartPullDialogInternal(owner, pullOnShow: true, out pullCompleted, remoteBranch, remote, pullAction);

    public bool StartPullDialog(IWin32Window? owner = null, string? remoteBranch = null, string? remote = null, GitPullAction pullAction = GitPullAction.None)
        => StartPullDialogInternal(owner, pullOnShow: false, out _, remoteBranch, remote, pullAction);

    private bool StartPullDialogInternal(
        IWin32Window? owner,
        bool pullOnShow,
        out bool pullCompleted,
        string? remoteBranch,
        string? remote,
        GitPullAction pullAction)
    {
        bool pulled = false;
        bool done = DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormPull form = new(this, remoteBranch, remote, pullAction);
            DialogResult result = pullOnShow
                ? form.PullAndShowDialogWhenFailed(owner, remote, pullAction)
                : form.ShowDialog(owner);
            pulled = result == DialogResult.OK && !form.ErrorOccurred;
            return result == DialogResult.OK;
        });

        pullCompleted = pulled;
        return done;
    }

    public bool StartViewPatchDialog(IWin32Window? owner, string? patchFile = null)
    {
        bool Action()
        {
            using FormViewPatch viewPatch = new(this);
            if (!string.IsNullOrEmpty(patchFile))
            {
                viewPatch.LoadPatch(patchFile);
            }

            viewPatch.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, requiresValidWorkingDir: false, changesRepo: false);
    }

    public bool StartFormCommitDiff(ObjectId objectId)
    {
        bool Action()
        {
            using FormCommitDiff viewPatch = new(this, objectId);
            viewPatch.ShowDialog(null);
            return true;
        }

        return DoActionOnRepo(null, Action, requiresValidWorkingDir: false, changesRepo: false);
    }

    public bool StartViewPatchDialog(string patchFile)
    {
        return StartViewPatchDialog(null, patchFile);
    }

    public bool StartSparseWorkingCopyDialog(IWin32Window? owner)
    {
        bool Action()
        {
            using CommandsDialogs.FormSparseWorkingCopy form = new(this);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false);
    }

    public void AddCommitTemplate(string key, Func<string> addingText, Image? icon, bool isRegex)
    {
        _commitTemplateManager.Register(key, addingText, icon, isRegex);
    }

    public void RemoveCommitTemplate(string key)
    {
        _commitTemplateManager.Unregister(key);
    }

    public bool StartFormatPatchDialog(IWin32Window? owner = null)
    {
        bool Action()
        {
            using CommandsDialogs.FormFormatPatch form = new(this);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false);
    }

    public bool StartStashDialog(IWin32Window? owner = null, bool manageStashes = true, string? initialStash = null)
    {
        bool Action()
        {
            using FormStash form = new(this, initialStash) { ManageStashes = manageStashes };
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false);
    }

    /// <summary>
    /// Reset all changes to HEAD.
    /// </summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="workTreeFiles">Worktree files, to determine the status for the popup dialog.</param>
    /// <param name="onlyWorkTree">Only reset worktree files.</param>
    /// <returns><see langword="true"/> if executed.</returns>
    public bool StartResetChangesDialog(IWin32Window? owner, IReadOnlyCollection<GitItemStatus> workTreeFiles, bool onlyWorkTree)
    {
        // Show a form asking the user if they want to reset the changes.
        FormResetChanges.ActionEnum resetType = FormResetChanges.ShowResetDialog(owner, hasExistingFiles: workTreeFiles.Any(item => !item.IsNew), hasNewFiles: workTreeFiles.Any(item => item.IsNew));

        if (resetType == FormResetChanges.ActionEnum.Cancel)
        {
            return false;
        }

        return DoActionOnRepo(owner, Action);

        bool Action()
        {
            return Module.ResetAllChanges(clean: resetType == FormResetChanges.ActionEnum.ResetAndDelete, onlyWorkTree);
        }
    }

    /// <summary>
    ///  Resets changes of passed files or folders (with absolute or relative paths).<br/>
    ///  If no <paramref name="names"/> are passed all changes are reset.
    /// </summary>
    /// <returns><see langword="false"/> if cancelled or if no items match.</returns>
    private bool StartResetChangesDialog(string[] names)
    {
        ImmutableHashSet<string> relativeFilePaths = [.. names.Select(fileName =>
            Path.TrimEndingDirectorySeparator(Path.GetRelativePath(Module.WorkingDir, fileName)).ToPosixPath())];
        ImmutableHashSet<string> relativeFolderPaths = [.. relativeFilePaths.Where(name => Directory.Exists(Path.Join(Module.WorkingDir, name)))];
        bool allItems = relativeFolderPaths.Contains(".");

        // A selected directory is either the item's directory or a complete Git path segment.
        GitItemStatus[] selectedItems = [.. Module.GetAllChangedFilesWithSubmodulesStatus(cancellationToken: default)
            .Where(item => allItems || relativeFilePaths.Contains(item.Name)
                || relativeFolderPaths.Any(folder => item.Path.Value.StartsWith(folder, StringComparison.Ordinal)
                    && (item.Path.Value.Length == folder.Length || item.Path.Value[folder.Length] == '/')))];

        // Show a form asking the user if they want to reset the changes.
        FormResetChanges.ActionEnum resetType = FormResetChanges.ShowResetDialog(
            owner: null,
            hasExistingFiles: selectedItems.Any(item => item.IsTracked),
            hasNewFiles: selectedItems.Any(item => item.IsNew));

        if (resetType == FormResetChanges.ActionEnum.Cancel)
        {
            return false;
        }

        using (WaitCursorScope.Enter())
        {
            // Reset all changes.
            if (names.Length == 0)
            {
                return Module.ResetAllChanges(
                    clean: resetType == FormResetChanges.ActionEnum.ResetAndDelete,
                    onlyWorkTree: false);
            }

            if (selectedItems.Length == 0)
            {
                return false;
            }

            // A scoped reset passes the exact Git status names through the portable reset operation.
            GitResetChanges.ResetChanges(
                Module,
                resetId: default,
                selectedItems,
                resetAndDelete: resetType == FormResetChanges.ActionEnum.ResetAndDelete,
                _fullPathResolver,
                out StringBuilder output,
                progressAction: null);
            if (output.Length > 0)
            {
                MessageBoxes.Show(
                    owner: null,
                    output.ToString(),
                    TranslatedStrings.ResetChangesCaption,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        return true;
    }

    public bool StartRevertCommitDialog(IWin32Window? owner, GitRevision revision)
    {
        bool Action()
        {
            using CommandsDialogs.FormRevertCommit form = new(this, revision);
            return form.ShowDialog(owner) == DialogResult.OK;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartResolveConflictsDialog(IWin32Window? owner = null, bool offerCommit = true)
    {
        bool Action()
        {
            using CommandsDialogs.FormResolveConflicts form = new(this, offerCommit);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartCherryPickDialog(IWin32Window? owner = null, GitRevision? revision = null)
    {
        bool Action()
        {
            using CommandsDialogs.FormCherryPick form = new(this, revision);
            return form.ShowDialog(owner) == DialogResult.OK;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartCherryPickDialog(IWin32Window? owner, IEnumerable<GitRevision> revisions)
    {
        ArgumentNullException.ThrowIfNull(revisions);

        bool Action()
        {
            CommandsDialogs.FormCherryPick? previousForm = null;
            try
            {
                bool repoChanged = false;
                foreach (GitRevision revision in revisions)
                {
                    CommandsDialogs.FormCherryPick form = new(this, revision);
                    if (previousForm is not null)
                    {
                        form.CopyOptions(previousForm);
                        ((IDisposable)previousForm).Dispose();
                    }

                    previousForm = form;

                    // ReSharper disable once PossibleMultipleEnumeration
                    if (form.ShowDialog(owner) == DialogResult.OK)
                    {
                        repoChanged = true;
                    }
                    else
                    {
                        return repoChanged;
                    }
                }

                return repoChanged;
            }
            finally
            {
                if (previousForm is not null)
                {
                    ((IDisposable)previousForm).Dispose();
                }
            }
        }

        return DoActionOnRepo(owner, Action);
    }

    /// <summary>Start Merge dialog, using the specified branch.</summary>
    /// <param name="owner">Owner of the dialog.</param>
    /// <param name="branch">Branch to merge into the current branch.</param>
    public bool StartMergeBranchDialog(IWin32Window? owner, string? branch)
    {
        bool Action()
        {
            using FormMergeBranch form = new(this, branch);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false);
    }

    public bool StartCreateTagDialog(IWin32Window? owner = null, GitRevision? revision = null)
    {
        if (revision?.IsArtificial is true)
        {
            return false;
        }

        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormCreateTag form = new(this, revision?.ObjectId ?? default);
            return form.ShowDialog(owner) == DialogResult.OK;
        });
    }

    public bool StartDeleteTagDialog(IWin32Window? owner, string? tag)
    {
        bool Action()
        {
            using CommandsDialogs.FormDeleteTag form = new(this, tag);
            return form.ShowDialog(owner) == DialogResult.OK;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartEditGitIgnoreDialog(IWin32Window? owner, bool localExcludes)
    {
        bool Action()
        {
            using CommandsDialogs.FormGitIgnore form = new(this, localExcludes);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false, postEvent: PostEditGitIgnore);
    }

    public bool StartAddToGitIgnoreDialog(IWin32Window? owner, bool localExclude, params string[] filePattern)
    {
        bool Action()
        {
            using CommandsDialogs.FormAddToGitIgnore frm = new(this, localExclude, filePattern);
            frm.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false, postEvent: PostEditGitIgnore);
    }

    public bool StartSettingsDialog(IWin32Window? owner, SettingsPageReference? initialPage = null)
    {
        bool Action()
            => FormSettings.ShowSettingsDialog(this, owner, initialPage) is DialogResult.OK;

        return DoActionOnRepo(owner, Action, requiresValidWorkingDir: false, postEvent: PostSettings);
    }

    public bool StartSettingsDialog(IGitPlugin gitPlugin)
    {
        // TODO: how to pass the main dialog as owner of the SettingsDialog (first parameter):
        return StartSettingsDialog(null, new SettingsPageReferenceByPlugin(gitPlugin));
    }

    public bool StartSettingsDialog(Type pageType)
        => StartSettingsDialog(owner: null, new SettingsPageReferenceByType(pageType));

    /// <summary>
    /// Open the archive dialog.
    /// </summary>
    /// <param name="revision">Revision to create an archive from.</param>
    /// <param name="revision2">Revision for differential archive.</param>
    /// <param name="path">Files path for archive.</param>
    public bool StartArchiveDialog(IWin32Window? owner = null, GitRevision? revision = null, GitRevision? revision2 = null, string? path = null)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormArchive form = new(this)
            {
                SelectedRevision = revision,
            };
            form.SetDiffSelectedRevision(revision2);
            form.SetPathArgument(path);
            form.ShowDialog(owner);
            return true;
        }, changesRepo: false);
    }

    public bool StartMailMapDialog(IWin32Window? owner = null)
    {
        bool Action()
        {
            using CommandsDialogs.FormMailMap form = new(this);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false);
    }

    public bool StartVerifyDatabaseDialog(IWin32Window? owner = null)
    {
        bool Action()
        {
            using FormVerify form = new(this);
            form.ShowDialog(owner);
            return true;
        }

        // TODO: move Notify to FormVerify and friends
        return DoActionOnRepo(owner, Action);
    }

    /// <inheritdoc/>
    public bool StartRemotesDialog(IWin32Window? owner, string? preselectRemote = null, string? preselectLocal = null)
    {
        bool Action()
        {
            CommandsDialogs.FormRemotes form = new(this)
            {
                PreselectRemoteOnLoad = preselectRemote,
                PreselectLocalOnLoad = preselectLocal
            };
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartRebase(IWin32Window? owner, string onto)
    {
        return StartRebaseDialog(
            owner,
            from: string.Empty,
            to: null,
            onto,
            interactive: false,
            startRebaseImmediately: true);
    }

    public bool StartTheContinueRebaseDialog(IWin32Window? owner)
    {
        return StartRebaseDialog(
            owner,
            from: string.Empty,
            to: null,
            onto: null,
            interactive: false,
            startRebaseImmediately: false);
    }

    public bool StartInteractiveRebase(IWin32Window? owner, string onto)
    {
        return StartRebaseDialog(
            owner,
            from: string.Empty,
            to: null,
            onto,
            interactive: true,
            startRebaseImmediately: true);
    }

    public bool StartRebaseDialogWithAdvOptions(IWin32Window? owner, string onto, string from = "")
    {
        return StartRebaseDialog(
            owner,
            from,
            to: null,
            onto,
            interactive: false,
            startRebaseImmediately: false);
    }

    public bool StartRebaseDialog(IWin32Window? owner, string? onto)
    {
        return StartRebaseDialog(
            owner,
            from: string.Empty,
            to: null,
            onto,
            interactive: false,
            startRebaseImmediately: false);
    }

    public bool StartRebaseDialog(
        IWin32Window? owner,
        string? from,
        string? to,
        string? onto,
        bool interactive = false,
        bool startRebaseImmediately = true)
    {
        bool Action()
        {
            using FormRebase form = new(this, from, to, onto, interactive, startRebaseImmediately);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartRenameDialog(IWin32Window? owner, string branch)
    {
        bool Action()
        {
            using CommandsDialogs.FormRenameBranch form = new(this, branch);
            return form.ShowDialog(owner) == DialogResult.OK;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartSubmodulesDialog(IWin32Window? owner)
    {
        bool Action()
        {
            using FormSubmodules form = new(this);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action);
    }

    public bool StartUpdateSubmodulesDialog(IWin32Window? owner, string submoduleLocalPath = "")
    {
        bool Action()
        {
            return FormProcess.ShowDialog(owner, this, arguments: Commands.SubmoduleUpdate(submoduleLocalPath), Module.WorkingDir, input: null, useDialogSettings: true);
        }

        return DoActionOnRepo(owner, Action, postEvent: PostUpdateSubmodules);
    }

    public bool StartUpdateSubmoduleDialog(IWin32Window? owner, string submoduleLocalPath, string submoduleParentPath)
    {
        bool Action()
        {
            // Execute the submodule update comment from the submodule's parent directory
            return FormProcess.ShowDialog(owner, this, arguments: Commands.SubmoduleUpdate(submoduleLocalPath), submoduleParentPath, null, true);
        }

        return DoActionOnRepo(owner, Action, postEvent: PostUpdateSubmodules);
    }

    public bool StartSyncSubmodulesDialog(IWin32Window? owner)
    {
        bool Action()
        {
            return FormProcess.ShowDialog(owner, this, arguments: Commands.SubmoduleSync(""), Module.WorkingDir, input: null, useDialogSettings: true);
        }

        return DoActionOnRepo(owner, Action);
    }

    public void UpdateSubmodules(IWin32Window? owner)
    {
        if (!Module.HasSubmodules())
        {
            return;
        }

        bool updateSubmodules = AppSettings.UpdateSubmodulesOnCheckout ?? (AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value ?? MessageBoxes.ConfirmUpdateSubmodules(owner));

        if (updateSubmodules)
        {
            StartUpdateSubmodulesDialog(owner);
        }
    }

    private static void ShowModelessWindow(Window form, IWin32Window? owner)
    {
        if (AvaloniaApplication.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && desktop.MainWindow is null)
        {
            desktop.MainWindow = form;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            form.Show();
            return;
        }

        if (owner is Window ownerWindow && ownerWindow.IsVisible)
        {
            form.Show(ownerWindow);
        }
        else
        {
            form.Show();
        }
    }

    public bool StartGeneralSettingsDialog(IWin32Window? owner)
        => StartSettingsDialog(owner, CommandsDialogs.SettingsDialog.Pages.GeneralSettingsPage.GetPageReference());

    public bool StartPluginSettingsDialog(IWin32Window? owner)
        => StartSettingsDialog(owner, CommandsDialogs.SettingsDialog.PluginsSettingsGroup.GetPageReference());

    public bool StartRepoSettingsDialog(IWin32Window? owner) => StartSettingsDialog(owner);

    /// <summary>
    /// Open Browse - main GUI including dashboard.
    /// </summary>
    /// <param name="owner">current window owner.</param>
    /// <param name="args">The start up arguments.</param>
    public bool StartBrowseDialog(IWin32Window? owner, BrowseArguments? args = null)
    {
        FormBrowse form = new(this, args ?? new BrowseArguments());
        ShowModelessWindow(form, owner);
        return true;
    }

    public void StartFileHistoryDialog(IWin32Window? owner, string fileName, GitRevision? revision = null, bool filterByRevision = false, bool showBlame = false)
    {
        DoActionOnRepo(owner, action: () =>
        {
            if (AppSettings.UseBrowseForFileHistory)
            {
                return StartBrowseDialog(owner, new BrowseArguments
                {
                    RevFilter = filterByRevision ? revision?.ObjectId.ToString() : null,
                    PathFilter = fileName,
                    SelectedId = revision?.ObjectId ?? default,
                    IsFileHistoryMode = true
                });
            }

            // Avoid a race condition in FormFileHistory selecting an artificial commit.
            // Without a hash passed, it automatically selects the first real revision.
            GitRevision? selectedRevision = revision?.IsArtificial == true ? null : revision;
            CommandsDialogs.FormFileHistory form = new(this, fileName, selectedRevision, filterByRevision, showBlame);
            ShowModelessWindow(form, owner);
            return true;
        }, changesRepo: false);
    }

    public void OpenWithDifftool(IWin32Window? owner, IReadOnlyList<GitRevision?> revisions, string fileName, string? oldFileName, RevisionDiffKind diffKind, bool isTracked, string? customTool = null)
    {
        // Note: Order in revisions is that first clicked is last in array
        if (!RevisionDiffInfoProvider.TryGet(revisions, diffKind, out string? firstRevision, out string? secondRevision, out string? error))
        {
            MessageBoxes.Show(owner, error, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        else
        {
            Module.OpenWithDifftool(fileName, oldFileName, firstRevision, secondRevision, isTracked: isTracked, customTool: customTool);
        }
    }

    public bool StartPushDialog(IWin32Window? owner, bool pushOnShow, bool forceWithLease, out bool pushCompleted, string? branchName = null)
    {
        bool pushed = false;
        bool done = DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormPush form = new(this, branchName);
            if (forceWithLease)
            {
                form.CheckForceWithLease();
            }

            DialogResult result = pushOnShow
                ? form.PushAndShowDialogWhenFailed(owner)
                : form.ShowDialog(owner);
            pushed = result == DialogResult.OK && !form.ErrorOccurred;
            return result == DialogResult.OK;
        });

        pushCompleted = pushed;
        return done;
    }

    public bool StartPushDialog(IWin32Window? owner, bool pushOnShow)
        => StartPushDialog(owner, pushOnShow, forceWithLease: false, out _);

    public bool StartApplyPatchDialog(IWin32Window? owner, string? patchFile = null)
    {
        return DoActionOnRepo(owner, action: () =>
        {
            using CommandsDialogs.FormApplyPatch form = new(this);
            if (Directory.Exists(patchFile!))
            {
                form.SetPatchDir(patchFile!);
            }
            else
            {
                form.SetPatchFile(patchFile ?? string.Empty);
            }

            form.ShowDialog(owner);
            return true;
        }, changesRepo: false);
    }

    public bool StartEditGitAttributesDialog(IWin32Window? owner = null)
    {
        bool Action()
        {
            using CommandsDialogs.FormGitAttributes form = new(this);
            form.ShowDialog(owner);
            return true;
        }

        return DoActionOnRepo(owner, Action, changesRepo: false);
    }

    private bool InvokeEvent(IWin32Window? ownerForm, EventHandler<GitUIEventArgs>? gitUIEventHandler)
    {
        try
        {
            GitUIEventArgs eventArgs = new(ownerForm, this);
            gitUIEventHandler?.Invoke(this, eventArgs);
            return !eventArgs.Cancel;
        }
        catch (Exception ex)
        {
            MessageBoxes.ShowError(ownerForm, $"{ex.Message}{Environment.NewLine}{ex.StackTrace}", "Error");
            return false;
        }
    }

    private void InvokePostEvent(IWin32Window? ownerForm, bool actionDone, EventHandler<GitUIPostActionEventArgs>? gitUIEventHandler)
    {
        gitUIEventHandler?.Invoke(this, new GitUIPostActionEventArgs(ownerForm, this, actionDone));
    }

    private void WrapRepoHostingCall(string name, IRepositoryHostPlugin gitHoster, Action<IRepositoryHostPlugin> call)
    {
        if (!gitHoster.ConfigurationOk)
        {
            GitUIEventArgs eventArgs = new(null, this);
            gitHoster.Execute(eventArgs);
        }

        if (gitHoster.ConfigurationOk)
        {
            try
            {
                call(gitHoster);
            }
            catch (Exception ex)
            {
                ShowRepositoryHostingError(name, ex);
            }
        }
    }

    public void StartCloneForkFromHoster(IWin32Window? owner, IRepositoryHostPlugin gitHoster, EventHandler<GitModuleEventArgs>? gitModuleChanged)
    {
        WrapRepoHostingCall(TranslatedStrings.ForkCloneRepo, gitHoster, gh =>
        {
            using ForkAndCloneForm frm = new(this, gh, gitModuleChanged);
            frm.ShowDialog(owner);
        });
    }

    public void StartPullRequestsDialog(IWin32Window? owner, IRepositoryHostPlugin gitHoster)
    {
        WrapRepoHostingCall(
            TranslatedStrings.ViewPullRequest,
            gitHoster,
            hoster =>
            {
                ViewPullRequestsForm form = new(this, hoster);
                if (owner is Window { IsVisible: true } ownerWindow)
                {
                    form.Show(ownerWindow);
                }
                else
                {
                    form.Show();
                }
            });
    }

    public void AddUpstreamRemote(IWin32Window? owner, IRepositoryHostPlugin gitHoster)
    {
        WrapRepoHostingCall(
            TranslatedStrings.AddUpstreamRemote,
            gitHoster,
            hoster =>
            {
                if (owner is FormBrowse formBrowse)
                {
                    formBrowse.QueueRepositoryHostOperation(
                        (mainThreadFactory, cancellationToken) =>
                            AddUpstreamRemoteAsync(
                                owner,
                                hoster,
                                mainThreadFactory,
                                cancellationToken));
                }
                else
                {
                    ThreadHelper.FileAndForget(
                        () => AddUpstreamRemoteAsync(
                            owner,
                            hoster,
                            ThreadHelper.JoinableTaskFactory,
                            CancellationToken.None));
                }
            });
    }

    public void StartCreatePullRequest(IWin32Window? owner)
    {
        List<IRepositoryHostPlugin> relevantHosts =
            [.. PluginRegistry.GitHosters.Where(hoster => hoster.GitModuleIsRelevantToMe())];

        if (relevantHosts.Count == 0)
        {
            MessageBoxes.Show(
                owner,
                "Could not find any repo hosts for current working directory",
                TranslatedStrings.Error,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        else if (relevantHosts.Count == 1)
        {
            StartCreatePullRequest(owner, relevantHosts[0]);
        }
        else
        {
            MessageBoxes.Show(
                owner,
                "StartCreatePullRequest:Selection not implemented!",
                TranslatedStrings.Error,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    public void StartCreatePullRequest(
        IWin32Window? owner,
        IRepositoryHostPlugin gitHoster,
        string? chooseRemote = null,
        string? chooseBranch = null)
    {
        WrapRepoHostingCall(
            TranslatedStrings.CreatePullRequest,
            gitHoster,
            hoster =>
            {
                CreatePullRequestForm form = new(this, hoster, chooseRemote, chooseBranch);
                if (owner is Window { IsVisible: true } ownerWindow)
                {
                    form.Show(ownerWindow);
                }
                else
                {
                    form.Show();
                }
            });
    }

    public bool RunCommand(IReadOnlyList<string> args)
    {
        IReadOnlyDictionary<string, string?> arguments = InitializeArguments(args);

        if (args.Count <= 1)
        {
            return false;
        }

        string command = args[1];
        if (command == "difftool" && args.Count <= 2)
        {
            MessageBoxes.Show("Cannot open difftool, there is no file selected.", "Difftool", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (command is BlameHistoryCommand or FileHistoryCommand && args.Count <= 2)
        {
            MessageBoxes.Show("Cannot open blame / file history, there is no file selected.", "Blame / file history", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (command == "blame" && args.Count <= 2)
        {
            MessageBoxes.Show("Cannot open blame, there is no file selected.", "Blame", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (command == "fileeditor" && args.Count <= 2)
        {
            MessageBoxes.Show("Cannot open file editor, there is no file selected.", "File editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        return RunCommandBasedOnArgument(args, arguments);
    }

    // Please update FormCommandlineHelp if you add or change commands
    private bool RunCommandBasedOnArgument(IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> arguments)
    {
#pragma warning disable SA1025 // Code should not contain multiple whitespace in a row
        string command = args[1];
        switch (command)
        {
            case "about":
                using (CommandsDialogs.FormAbout aboutForm = new())
                {
                    aboutForm.ShowDialog(owner: null);
                }

                return true;
            case "add":
            case "addfiles":
                // If filenames have been specified, quote them and pass them to the dialog, else pass '.' for current dir.
                // If names of files or folders have been specified, pass them
                return StartAddFilesDialog(owner: null, addFiles: args.Count < 3 ? "." : string.Join(' ', args.Skip(2).Select(file => file.Quote())));
            case "apply":       // [filename]
            case "applypatch":
                return StartApplyPatchDialog(null, args.Count == 3 ? args[2] : string.Empty);
            case "blame":       // filename
                return RunBlameCommand(args);
            case "branch":
                return StartCreateBranchDialog();
            case "browse":      // [path] [--pathFilter=filname] [-filter] [-commit=selected[,first]]
                return RunBrowseCommand(args);
            case "checkout":
            case "checkoutbranch":
                return StartCheckoutBranch(null);
            case "checkoutrevision":
                return StartCheckoutRevisionDialog(null);
            case "cherry":
                return StartCherryPickDialog();
            case "cleanup":
                return StartCleanupRepositoryDialog();
            case "clone":       // [path]
                return RunCloneCommand(args);
            case "commit":      // [--quiet]
                return Commit(arguments);
            case "compare":     // first second
                return RunCompareCommand(args);
            case "difftool":    // filename
                if (args.Count <= 2)
                {
                    return false;
                }

                try
                {
                    Module.OpenWithDifftool(args[2]);
                    return true;
                }
                catch
                {
                    return false;
                }

            case BlameHistoryCommand:
            case FileHistoryCommand:
                // filename [revision [--filter-by-revision]]
                // A portable module without a repository has an empty path that Path.GetFullPath rejects.
                if (!string.IsNullOrWhiteSpace(args[2]) && Module.SuperprojectModule is IGitModule superproject)
                {
                    string modulePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Module.WorkingDir));
                    string requestedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2]));
                    StringComparison pathComparison = OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal;
                    if (string.Equals(modulePath, requestedPath, pathComparison))
                    {
                        Module = superproject;
                    }
                }

                return RunFileHistoryCommand(args, showBlame: command == BlameHistoryCommand);
            case "fileeditor":  // filename
                return StartFileEditorDialog(args[2]);
            case "formatpatch":
                return StartFormatPatchDialog();
            case "gitignore":
                return StartEditGitIgnoreDialog(null, localExcludes: false);
            case "init":        // [path]
                return RunInitCommand(args);
            case "merge":       // [--branch name]
                return RunMergeCommand(arguments);
            case "mergeconflicts":
            case "mergetool":   // [--quiet]
                return RunMergeToolOrConflictCommand(arguments);
            case "openrepo":    // [path]
                return RunOpenRepoCommand(args);
            case "pull":        // [--rebase] [--merge] [--fetch] [--quiet] [--remotebranch name]
                return Pull(arguments);
            case "push":        // [--quiet]
                return Push(arguments);
            case "rebase":      // [--branch name]
                return RunRebaseCommand(arguments);
            case "remotes":
                return StartRemotesDialog(owner: null);
            case "revert":
            case "reset":
                // If names of files or folders have been specified, pass them
                return StartResetChangesDialog(names: [.. args.Skip(2)]);
            case "settings":
                return StartSettingsDialog(owner: null);
            case "searchfile":
                return RunSearchFileCommand();
            case "stash":
                return StartStashDialog();
            case "synchronize": // [--rebase] [--merge] [--fetch] [--quiet]
                return RunSynchronizeCommand(arguments);
            case "tag":
                return StartCreateTagDialog();
            case "viewdiff":
                return StartCompareRevisionsDialog();
            case "viewpatch":   // [filename]
                return StartViewPatchDialog(args.Count == 3 ? args[2] : string.Empty);
            case "uninstall":
                return UninstallEditor();
            default:
                if (command.StartsWith("git://") || command.StartsWith("http://") || command.StartsWith("https://"))
                {
                    return StartCloneDialog(null, command, openedFromProtocolHandler: true);
                }

                const string GitHubWindowsPrefix = "github-windows://openRepo/";
                const string GitHubMacPrefix = "github-mac://openRepo/";
                if (command.StartsWith(GitHubWindowsPrefix))
                {
                    return StartCloneDialog(null, command.Replace(GitHubWindowsPrefix, string.Empty), openedFromProtocolHandler: true);
                }

                if (command.StartsWith(GitHubMacPrefix))
                {
                    return StartCloneDialog(null, command.Replace(GitHubMacPrefix, string.Empty), openedFromProtocolHandler: true);
                }

                // User supplied a path. Open the repository if its a valid path
                string? dir = !string.IsNullOrWhiteSpace(command) && File.Exists(command) ? Path.GetDirectoryName(command) : command;
                if (args.Count == 2 && Directory.Exists(dir))
                {
                    return WithWorkingDirectory(dir).StartBrowseDialog(owner: null);
                }

                break;
        }

#pragma warning restore SA1025 // Code should not contain multiple whitespace in a row
        return ShowCommandlineHelp();
    }

    private static bool UninstallEditor()
    {
        GitConfigSettings globalSettings = new(new Executable(AppSettings.GitCommand), GitSettingLevel.Global);
        string? coreEditor = globalSettings.GetValue("core.editor");
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        // The shared install directory can belong to WinForms. Match the portable command that configured this editor.
        string currentCommand = CommandsDialogs.SettingsDialog.EditorHelper.GetBuiltInEditorCommand();
        string? appHostCommand = FlatpakEnvironment.IsFlatpak()
            ? null
            : CommandsDialogs.SettingsDialog.EditorHelper.FormatBuiltInEditorCommand(processPath: null, entryAssembly: null);
        if (coreEditor is not null && (string.Equals(coreEditor, currentCommand, comparison)
            || string.Equals(coreEditor, appHostCommand, comparison)))
        {
            globalSettings.SetValue("core.editor", value: null);
            globalSettings.Save();
        }

        return true;
    }

    private bool RunMergeCommand(IReadOnlyDictionary<string, string?> arguments)
    {
        arguments.TryGetValue("branch", out string? branch);
        return StartMergeBranchDialog(null, branch);
    }

    private bool RunSearchFileCommand()
    {
        using SearchWindow<string> searchWindow = new(FindFileMatches);
        searchWindow.ShowDialog();
        if (searchWindow.SelectedItem is not null)
        {
            // We need to return the file that has been found, the visual studio plugin uses the return value
            // to open the selected file.
            Console.WriteLine(Path.Combine(Module.WorkingDir, searchWindow.SelectedItem));
            return true;
        }

        return false;
    }

    private bool RunBrowseCommand(IReadOnlyList<string> args)
    {
        string commit = GetParameterOrEmptyStringAsDefault(args, "-commit");
        BrowseArguments browseArguments = new()
        {
            RevFilter = GetParameterOrEmptyStringAsDefault(args, "-filter"),
            PathFilter = GetParameterOrEmptyStringAsDefault(args, PathFilterArg),
            IsFileHistoryMode = args.Any(arg => arg.StartsWith(PathFilterArg))
        };

        if (commit == string.Empty)
        {
            return StartBrowseDialog(owner: null, browseArguments);
        }

        if (!TryGetObjectIds(commit, Module, out ObjectId selectedId, out ObjectId firstId))
        {
            Console.Error.WriteLine($"No commit found matching: {commit}");
            return false;
        }

        return StartBrowseDialog(owner: null, browseArguments with
        {
            SelectedId = selectedId,
            FirstId = firstId
        });

        static bool TryGetObjectIds(string value, IGitModule module, out ObjectId selectedId, out ObjectId firstId)
        {
            selectedId = default;
            firstId = default;
            foreach (string part in value.LazySplit(','))
            {
                if (!module.TryResolvePartialCommitId(part, out ObjectId objectId))
                {
                    return false;
                }

                if (selectedId.IsZero)
                {
                    selectedId = objectId;
                }
                else if (firstId.IsZero)
                {
                    firstId = objectId;

                    // just ignore further commits
                    break;
                }
            }

            return true;
        }
    }

    private bool RunCompareCommand(IReadOnlyList<string> args)
    {
        // ge.exe compare <first> <second>
        const int expectedArgCount = 4;

        if (args.Count != expectedArgCount)
        {
            Console.Error.WriteLine("Usage: compare <first> <second>");
            return false;
        }

        string first = args[2];
        string second = args[3];

        // "^{commit}" makes git verify the revision, even a full hash (which RevParse would otherwise accept as is),
        // and rejects objects that are not commits.
        ObjectId firstId = Module.RevParse($"{first}^{{commit}}");
        ObjectId secondId = Module.RevParse($"{second}^{{commit}}");
        if (firstId.IsZero || secondId.IsZero)
        {
            Console.Error.WriteLine($"No commit found matching: {(firstId.IsZero ? first : second)}");
            return false;
        }

        return StartCompareRevisionsDialog(owner: null, firstId, secondId, GetDisplayString(first, firstId), GetDisplayString(second, secondId));

        // A hash typed on the command line is shown abbreviated, whereas a ref name or expression is more readable as typed.
        static string GetDisplayString(string revision, ObjectId objectId)
            => objectId.ToString().StartsWith(revision, StringComparison.OrdinalIgnoreCase) ? objectId.ToShortString() : revision;
    }

    private static string GetParameterOrEmptyStringAsDefault(IReadOnlyList<string> args, string paramName)
    {
        string withEquals = paramName + "=";
        for (int i = 2; i < args.Count; i++)
        {
            string arg = args[i];
            if (arg.StartsWith(withEquals))
            {
                return arg.Replace(withEquals, string.Empty);
            }
        }

        return string.Empty;
    }

    private bool RunOpenRepoCommand(IReadOnlyList<string> args)
    {
        IGitUICommands commands = this;
        if (args.Count > 2 && File.Exists(args[2]))
        {
            // A portable repository file can name an existing directory with literal whitespace.
            string? path = RecentRepositoryFile.ReadWorkingDirectory(args[2]);
            if (path is not null)
            {
                commands = WithWorkingDirectory(path);
            }
        }

        return commands.StartBrowseDialog(owner: null, new BrowseArguments
        {
            RevFilter = GetParameterOrEmptyStringAsDefault(args, "-filter"),
            PathFilter = GetParameterOrEmptyStringAsDefault(args, PathFilterArg)
        });
    }

    private bool RunSynchronizeCommand(IReadOnlyDictionary<string, string?> arguments)
    {
        bool successful = true;
        successful = Commit(arguments) && successful;
        successful = Pull(arguments) && successful;
        successful = Push(arguments) && successful;
        return successful;
    }

    private bool RunRebaseCommand(IReadOnlyDictionary<string, string?> arguments)
    {
        arguments.TryGetValue("branch", out string? branch);
        return StartRebaseDialog(owner: null, onto: branch);
    }

    public bool StartFileEditorDialog(string? filename, bool showWarning = false, int? lineNumber = null)
    {
        using FormEditor formEditor = new(this, filename, showWarning, lineNumber: lineNumber);
        return formEditor.ShowDialog() != DialogResult.Cancel;
    }

    /// <summary>
    /// Remove working directory from filename and convert to POSIX path.
    /// This is to prevent filenames that are too long while there is room left when the workingdir was not in the path.
    /// </summary>
    private string NormalizeFileName(string fileName)
    {
        fileName = fileName.ToPosixPath();
        string workingDirectory = Module.WorkingDir.ToPosixPath().EnsureTrailingPathSeparator(posix: true);
        if (workingDirectory.Length == 0 || !Path.IsPathFullyQualified(fileName))
        {
            return fileName;
        }

        // Compare the worktree prefix using platform path semantics and retain the Git filename verbatim.
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (fileName.StartsWith(workingDirectory, pathComparison))
        {
            return fileName[workingDirectory.Length..];
        }

        // Windows can expose the same worktree under an 8.3 alias. Resolve only the existing root.
        if (OperatingSystem.IsWindows() && new FormFileHistoryController().TryGetExactPath(
            Path.TrimEndingDirectorySeparator(Module.WorkingDir), out string? exactWorkingDirectory))
        {
            string exactPrefix = exactWorkingDirectory.ToPosixPath().EnsureTrailingPathSeparator(posix: true);
            if (fileName.StartsWith(exactPrefix, pathComparison))
            {
                return fileName[exactPrefix.Length..];
            }
        }

        return fileName;
    }

    /// <returns>false on error.</returns>
    private bool RunFileHistoryCommand(IReadOnlyList<string> args, bool showBlame)
    {
        // Use the capitalization of the filename as passed because filenames in Git may differ from Windows file system.
        string fileName = NormalizeFileName(args[2]);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        GitRevision? revision = null;
        if (args.Count > 3)
        {
            if (!ObjectId.TryParse(args[3], out ObjectId objectId))
            {
                return false;
            }

            revision = new GitRevision(objectId);
        }

        bool filterByRevision = false;
        if (args.Count > 4)
        {
            if (args[4] != FilterByRevisionArg)
            {
                return false;
            }

            filterByRevision = true;
        }

        // Similar to StartFileHistoryDialog()
        if (AppSettings.UseBrowseForFileHistory)
        {
            // NOTE: fileHistoryFileName doesn't need to be quoted, as it the filter will get quoted
            // when the filter gets set.

            ShowModelessForm(owner: null, requiresValidWorkingDir: true, preEvent: null, postEvent: null,
                () => new ModelessForm(new FormBrowse(commands: this, new BrowseArguments
                {
                    RevFilter = filterByRevision ? revision?.ObjectId.ToString() : null,
                    PathFilter = fileName,
                    SelectedId = revision?.ObjectId ?? default,
                    IsFileHistoryMode = true
                })));
        }
        else
        {
            // NOTE: fileHistoryFileName must be quoted.

            ShowModelessForm(owner: null, requiresValidWorkingDir: true, preEvent: null, postEvent: null,
                () => new ModelessForm(new FormFileHistory(this, fileName.QuoteNE(), revision, filterByRevision, showBlame)));
        }

        return true;
    }

    private bool RunCloneCommand(IReadOnlyList<string> args)
        => StartCloneDialog(null, args.Count > 2 ? args[2] : null);

    private bool RunInitCommand(IReadOnlyList<string> args)
        => StartInitializeDialog(null, args.Count > 2 ? args[2] : null);

    /// <returns>false on error.</returns>
    private bool RunBlameCommand(IReadOnlyList<string> args)
    {
        string blameFileName = NormalizeFileName(args[2]);

        int? initialLine = null;
        if (args.Count > 3)
        {
            if (int.TryParse(args[3], out int temp))
            {
                initialLine = temp;
            }
        }

        return DoActionOnRepo(owner: null, action: () =>
        {
            using CommandsDialogs.FormBlame frm = new(this, blameFileName, null, initialLine);
            frm.ShowDialog(null);
            return true;
        }, changesRepo: false);
    }

    private bool RunMergeToolOrConflictCommand(IReadOnlyDictionary<string, string?> arguments)
    {
        if (!arguments.ContainsKey("quiet") || Module.InTheMiddleOfConflictedMerge())
        {
            return StartResolveConflictsDialog();
        }

        return true;
    }

    private static IReadOnlyDictionary<string, string?> InitializeArguments(IReadOnlyList<string> args)
    {
        Dictionary<string, string?> arguments = [];
        for (int i = 2; i < args.Count; i++)
        {
            if (args[i].StartsWith("--") && i + 1 < args.Count && !args[i + 1].StartsWith("--"))
            {
                arguments.Add(args[i].TrimStart('-'), args[++i]);
            }
            else if (args[i].StartsWith("--"))
            {
                arguments.Add(args[i].TrimStart('-'), null);
            }
        }

        return arguments;
    }

    private IEnumerable<string> FindFileMatches(string name)
    {
        IReadOnlyList<string> candidates = Module.GetFullTree("HEAD");

        Func<string?, bool> predicate = _findFilePredicateProvider.Get(name, Module.WorkingDir);

        return candidates.Where(predicate);
    }

    private bool Commit(IReadOnlyDictionary<string, string?> arguments)
    {
        arguments.TryGetValue("message", out string? overridingMessage);
        return StartCommitDialog(null, overridingMessage, arguments.ContainsKey("quiet"));
    }

    private bool Push(IReadOnlyDictionary<string, string?> arguments)
        => StartPushDialog(null, arguments.ContainsKey("quiet"));

    private bool Pull(IReadOnlyDictionary<string, string?> arguments)
    {
        UpdateSettingsBasedOnArguments(arguments);
        arguments.TryGetValue("remotebranch", out string? remoteBranch);
        return arguments.ContainsKey("quiet")
            ? StartPullDialogAndPullImmediately(remoteBranch: remoteBranch)
            : StartPullDialog(remoteBranch: remoteBranch);
    }

    private static void UpdateSettingsBasedOnArguments(IReadOnlyDictionary<string, string?> arguments)
    {
        if (arguments.ContainsKey("merge"))
        {
            AppSettings.DefaultPullAction = GitPullAction.Merge;
        }

        if (arguments.ContainsKey("rebase"))
        {
            AppSettings.DefaultPullAction = GitPullAction.Rebase;
        }

        if (arguments.ContainsKey("fetch"))
        {
            AppSettings.DefaultPullAction = GitPullAction.Fetch;
        }

        if (arguments.ContainsKey("autostash"))
        {
            AppSettings.AutoStash = true;
        }
    }

    public void RaisePostBrowseInitialize(IWin32Window? owner) => InvokeEvent(owner, PostBrowseInitialize);
    public void RaisePostRegisterPlugin(IWin32Window? owner) => InvokeEvent(owner, PostRegisterPlugin);

    public IGitRemoteCommand CreateRemoteCommand()
    {
        return new GitRemoteCommand(this);
    }

    /// <summary>
    ///  Creates a new instance of <see cref="IGitUICommands"/> for a git repository specified by <paramref name="module"/>.
    /// </summary>
    /// <param name="module">The git repository.</param>
    /// <returns>A new instance of <see cref="IGitUICommands"/>.</returns>
    public IGitUICommands WithGitModule(IGitModule module) => new GitUICommands(_serviceProvider, module);

    /// <summary>
    ///  Creates a new instance of <see cref="IGitUICommands"/> for a git repository specified by <paramref name="workingDirectory"/>.
    /// </summary>
    /// <param name="workingDirectory">The git repository working directory.</param>
    /// <returns>A new instance of <see cref="IGitUICommands"/>.</returns>
    public IGitUICommands WithWorkingDirectory(string? workingDirectory)
    {
        // The shared path normalizer uses a URI, which trims terminal whitespace before decoding a Unix path.
        if (!OperatingSystem.IsWindows() && workingDirectory is { Length: > 0 }
            && char.IsWhiteSpace(workingDirectory[^1]) && Directory.Exists(workingDirectory))
        {
            workingDirectory = Path.GetFullPath(workingDirectory).EnsureTrailingPathSeparator();
        }

        return new GitUICommands(_serviceProvider, new GitModule(this.GetRequiredService<IGitExecutorProvider>(), workingDirectory));
    }

    #region Nested class: GitRemoteCommand

    private sealed class GitRemoteCommand : IGitRemoteCommand
    {
        public object? OwnerForm { get; set; }
        public string? Remote { get; set; }
        public string? Title { get; set; }
        public string? CommandText { get; set; }
        public bool ErrorOccurred { get; private set; }
        public string? CommandOutput { get; private set; }

        private readonly IGitUICommands _commands;

        public event EventHandler<GitRemoteCommandCompletedEventArgs>? Completed;

        internal GitRemoteCommand(IGitUICommands commands)
        {
            _commands = commands;
        }

        public void Execute()
        {
            if (CommandText is null)
            {
                throw new InvalidOperationException("CommandText is required");
            }

            using FormRemoteProcess form = new(_commands, CommandText);
            if (Title is not null)
            {
                form.Text = Title;
            }

            if (Remote is not null)
            {
                form.Remote = Remote;
            }

            form.HandleOnExitCallback = HandleOnExit;
            form.ShowDialog(OwnerForm as IWin32Window);

            ErrorOccurred = form.ErrorOccurred();
            CommandOutput = form.GetOutputString();
        }

        private bool HandleOnExit(ref bool isError, FormProcess form)
        {
            CommandOutput = form.GetOutputString();
            GitRemoteCommandCompletedEventArgs e = new(this, isError, false);
            Completed?.Invoke(form, e);
            isError = e.IsError;
            return e.Handled;
        }
    }

    #endregion

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly GitUICommands _commands;

        internal TestAccessor(GitUICommands commands)
        {
            _commands = commands;
        }

        internal string NormalizeFileName(string fileName) => _commands.NormalizeFileName(fileName);

        internal bool RunCommandBasedOnArgument(string[] args)
            => _commands.RunCommandBasedOnArgument(args, InitializeArguments(args));

        internal readonly void ShowFileHistoryDialog(string fileName)
            => _commands.RunFileHistoryCommand(args: ["", "", fileName], showBlame: false);
    }
}
