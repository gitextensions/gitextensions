using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SubmodulesDialog;

// Editable combo items are repository path strings so Avalonia retains their display text.
public sealed partial class FormAddSubmodule : GitModuleForm
{
    private readonly TranslationString _remoteAndLocalPathRequired
        = new("A remote path and local path are required");

    // Native folder selection and progress dispatch events within the active input and Git operation.
    private long _directoryPickerVersion;
    private bool _addInProgress;
    private readonly CancellationTokenSequence _branchLoads = new();

    public FormAddSubmodule()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormAddSubmodule(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        InitializeComponent();
        WireControls();
        AcceptButton = Add;
        InitializeComplete();

        IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Remotes.LoadRecentHistoryAsync);
        Directory.ItemsSource = repositoryHistory.Select(repository => repository.Path).ToArray();
        Directory.SelectedIndex = -1;
        Directory.Text = string.Empty;
        LocalPath.Text = string.Empty;
    }

    private void WireControls()
    {
        Browse.Click += BrowseClick;
        Add.Click += AddClick;
        Directory.SelectionChanged += DirectorySelectedIndexChanged;

        // The native ComboBox raises a property change when the editable text changes.
        Directory.PropertyChanged += (sender, args) =>
        {
            if (args.Property == ComboBox.TextProperty)
            {
                DirectoryTextUpdate(sender!, EventArgs.Empty);
            }
        };

        // Avalonia's TextChanged may run after the native picker has delivered its response.
        LocalPath.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                _directoryPickerVersion++;
            }
        };
        Branch.DropDownOpened += BranchDropDown;
    }

    private string GetDirectoryText()
        => Directory.SelectedItem as string ?? Directory.Text ?? string.Empty;

    private string GetBranchText()
        => Branch.SelectedItem as string ?? Branch.Text ?? string.Empty;

    protected override void OnClosed(EventArgs e)
    {
        _branchLoads.Dispose();
        base.OnClosed(e);
    }

    private void BrowseClick(object? sender, EventArgs e)
    {
        if (!IsVisible || _addInProgress)
        {
            return;
        }

        long version = ++_directoryPickerVersion;
        IGitModule module = Module;
        IXdgDesktopPortal portal = UICommands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        string selection = GetDirectoryText();

        // The native storage provider belongs to this dialog. Linux uses the desktop portal.
        string? userSelectedPath = DispatcherPump.Wait(async () =>
        {
            if (!await PortalPickerGuard.IsAvailableAsync(portal) || !OwnsPicker())
            {
                return null;
            }

            IStorageProvider storage = StorageProvider;
            IStorageFolder? startLocation = await storage.TryGetFolderFromPathAsync(selection);
            if (!OwnsPicker())
            {
                return null;
            }

            FolderPickerOpenOptions options = new() { AllowMultiple = false, SuggestedStartLocation = startLocation };
            IReadOnlyList<IStorageFolder> folders = await PortalPickerGuard.OpenFolderPickerAsync(storage, options, portal, OperatingSystem.IsLinux);
            return folders.FirstOrDefault()?.TryGetLocalPath();
        });
        if (userSelectedPath is not null && OwnsPicker())
        {
            Directory.SelectedIndex = -1;
            Directory.Text = userSelectedPath;
        }

        bool OwnsPicker() => IsVisible && version == _directoryPickerVersion && ReferenceEquals(Module, module);
    }

    private void AddClick(object? sender, EventArgs e)
    {
        if (!IsVisible || _addInProgress)
        {
            return;
        }

        _addInProgress = true;
        _directoryPickerVersion++;
        _branchLoads.CancelCurrent();
        try
        {
            IGitModule module = Module;
            string directory = GetDirectoryText();
            string localPath = LocalPath.Text ?? string.Empty;
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(localPath))
            {
                MessageBoxes.Show(
                    this,
                    _remoteAndLocalPathRequired.Text,
                    Text ?? string.Empty,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            using (WaitCursorScope.Enter())
            {
                ArgumentString command = Commands.AddSubmodule(directory, localPath, GetBranchText(), chkForce.IsChecked == true);

                // A rejected Git command leaves both entered paths available to retry.
                if (FormProcess.ShowDialog(this, UICommands, arguments: command, module.WorkingDir, input: null, useDialogSettings: true)
                    && IsVisible && ReferenceEquals(Module, module))
                {
                    Close();
                }
            }
        }
        finally
        {
            _addInProgress = false;
        }
    }

    private void DirectorySelectedIndexChanged(object? sender, EventArgs e)
    {
        DirectoryTextUpdate(this, EventArgs.Empty);
    }

    private void BranchDropDown(object? sender, EventArgs e)
    {
        if (!IsVisible || _addInProgress || !TryGetUICommands(out IGitUICommands? commands))
        {
            return;
        }

        // Start Git off the native popup dispatcher and keep its reply with the same remote and window.
        IGitModule module = commands.Module;
        string url = GetDirectoryText();
        CancellationToken cancellationToken = _branchLoads.Next();
        this.InvokeAndForget(async () =>
        {
            try
            {
                await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                string[] branches = LoadRemoteRepoBranches(module.GitExecutable, url, cancellationToken).ToArray();
                await this.SwitchToMainThreadAsync(cancellationToken);
                if (IsVisible && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current)
                    && ReferenceEquals(module, current.Module) && GetDirectoryText() == url)
                {
                    string draft = GetBranchText();
                    Branch.ItemsSource = branches;
                    Branch.Text = draft;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        });
    }

    private void DirectoryTextUpdate(object? sender, EventArgs e)
    {
        // Both source selection and source text invalidate a native picker reply.
        _directoryPickerVersion++;
        _branchLoads.CancelCurrent();
        if (Branch.ItemsSource is not null)
        {
            string draft = GetBranchText();
            Branch.ItemsSource = null;
            Branch.Text = draft;
        }

        string path = PathUtil.GetRepositoryName(GetDirectoryText());

        if (path != string.Empty)
        {
            LocalPath.Text = path;
        }
    }

    /// <summary>
    /// Returns the branches of a remote repository as strings; ignores git errors and warnings.
    /// </summary>
    /// 'git ls-remotes --heads "URL"' is completely independent from a local repo clone.
    /// Hence there is no need for a GitModule.
    /// <param name="gitExecutable">the git executable.</param>
    /// <param name="url">the repo URL; can also be a local path.</param>
    /// <param name="cancellationToken">Cancels a native branch lookup after its remote changes or its dialog closes.</param>
    private static IEnumerable<string> LoadRemoteRepoBranches(IExecutable gitExecutable, string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return [];
        }

        string normalizedUrl = url.Replace('\\', '/');
        GitArgumentBuilder gitArguments = new("ls-remote") { "--heads", normalizedUrl.Quote() };
        string heads = gitExecutable.Execute(gitArguments, throwOnErrorExit: false, cancellationToken: cancellationToken).StandardOutput;
        return heads.LazySplit('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(head =>
                    {
                        int branchIndex = head.IndexOf(GitRefName.RefsHeadsPrefix);
                        return branchIndex == -1 ? null : head[(branchIndex + GitRefName.RefsHeadsPrefix.Length)..];
                    })
                    .WhereNotNull()
                    .ToImmutableList();
    }

    internal readonly struct TestAccessor
    {
        public static IEnumerable<string> LoadRemoteRepoBranches(IExecutable gitExecutable, string url)
            => FormAddSubmodule.LoadRemoteRepoBranches(gitExecutable, url);
    }
}
