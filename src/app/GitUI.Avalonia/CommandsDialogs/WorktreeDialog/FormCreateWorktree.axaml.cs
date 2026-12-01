using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.WorktreeDialog;

public sealed partial class FormCreateWorktree : GitExtensionsDialog
{
    private bool _createInProgress;

    private readonly AsyncLoader _branchesLoader = new();
    private readonly char[] _invalidCharsInPath = Path.GetInvalidFileNameChars();
    private readonly GitBranchNameOptions _gitBranchNameOptions = new(AppSettings.AutoNormaliseSymbol);
    private readonly IGitBranchNameNormaliser _branchNameNormaliser = null!;

    private readonly string? _initialDirectoryPath;

    public string WorktreeDirectory => txtWorktreeDirectory.Text ?? string.Empty;
    public IReadOnlyList<IGitRef>? ExistingBranches { get; set; }

    public FormCreateWorktree()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormCreateWorktree(IGitUICommands commands, string? path)
        : base(commands, enablePositionRestore: false)
    {
        _initialDirectoryPath = path;
        _branchNameNormaliser = commands.GetRequiredService<IGitBranchNameNormaliser>();
        InitializeComponent();
        WireControls();
        AcceptButton = btnCreateWorktree;
        InitializeComplete();
    }

    private void WireControls()
    {
        cbxBranches.ItemTemplate = new FuncDataTemplate<IGitRef>(
            (branch, _) => new TextBlock { Text = branch?.LocalName ?? string.Empty },
            supportsRecycling: false);
        btnBrowseWorktreeDir.PathShowingControl = txtWorktreeDirectory;
        btnCreateWorktree.Click += btnCreateWorktree_Click;
        cbxBranches.SelectionChanged += UpdateWorktreePathAndValidateWorktreeOptions;
        cbxBranches.KeyUp += cbxBranches_KeyUp;
        rbCheckoutExistingBranch.IsCheckedChanged += UpdateWorktreePathAndValidateWorktreeOptions;
        rbCreateNewBranch.IsCheckedChanged += UpdateWorktreePathAndValidateWorktreeOptions;

        // Avalonia defers TextChanged. Update the automatic path before Create reads the normalized name.
        txtNewBranchName.TextChanging += UpdateWorktreePathAndValidateWorktreeOptions;
        txtNewBranchName.LostFocus += txtNewBranchName_Leave;
        txtWorktreeDirectory.TextChanged += txtWorktreeDirectory_TextChanged;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        if (!TryGetUICommands(out _))
        {
            return;
        }

        FormCreateWorktree_Load(this, e);
    }

    private void FormCreateWorktree_Load(object sender, EventArgs e)
    {
        LoadBranchesAsync().FileAndForget();

        UpdateWorktreePathAndValidateWorktreeOptions();

        Task LoadBranchesAsync()
        {
            string selectedBranch = UICommands.Module.GetSelectedBranch();
            IReadOnlyList<IGitRef> existingBranches = Module.GetRefs(RefsFilter.Heads);
            ExistingBranches = existingBranches;

            // The native ComboBox displays status as a placeholder while its items are loading.
            cbxBranches.PlaceholderText = TranslatedStrings.LoadingData;

            // Start the loader before close can dispose it. Its data load still runs off the UI thread.
            return _branchesLoader.LoadAsync(
                () => existingBranches.Where(branch => branch.Name != selectedBranch).ToList(),
                ApplyBranches);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        // Avalonia windows release their native lifetime resources when closed.
        _branchesLoader.Dispose();
        base.OnClosed(e);
    }

    private void ApplyBranches(IReadOnlyList<IGitRef> branches)
    {
        cbxBranches.PlaceholderText = string.Empty;
        cbxBranches.ItemsSource = branches;
        cbxBranches.SelectedIndex = branches.Count > 0 ? 0 : -1;

        if (branches.Count == 0)
        {
            rbCreateNewBranch.IsChecked = true;
            rbCheckoutExistingBranch.IsEnabled = false;
        }
        else
        {
            rbCheckoutExistingBranch.IsChecked = true;
        }

        ValidateWorktreeOptions();
    }

    private void cbxBranches_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && btnCreateWorktree.IsEnabled)
        {
            CreateWorktree();
        }
    }

    private void txtNewBranchName_Leave(object? sender, EventArgs e)
    {
        NormaliseNewBranchName();
    }

    private void NormaliseNewBranchName()
    {
        string branchName = txtNewBranchName.Text ?? string.Empty;
        if (!AppSettings.AutoNormaliseBranchName || !branchName.Any(PathUtil.IsValidPathChar))
        {
            return;
        }

        int caretPosition = txtNewBranchName.CaretIndex;
        txtNewBranchName.Text = _branchNameNormaliser.Normalise(branchName, _gitBranchNameOptions);
        txtNewBranchName.CaretIndex = caretPosition;
    }

    private void btnCreateWorktree_Click(object? sender, EventArgs e)
    {
        CreateWorktree();
    }

    private void CreateWorktree()
    {
        if (_createInProgress)
        {
            return;
        }

        // The branch name may not have lost focus yet (e.g. when triggered via the accept button),
        // so normalise it here to avoid passing an invalid name (e.g. containing spaces) to git.
        if (rbCreateNewBranch.IsChecked == true)
        {
            NormaliseNewBranchName();
        }

        string relativePath = Path.GetRelativePath(Module.WorkingDir, WorktreeDirectory).ToPosixPath();

        // A valid relative directory can start with a dash, which Git treats as an option.
        if (relativePath.StartsWith('-'))
        {
            relativePath = $"./{relativePath}";
        }

        // Git must validate the whole branch name when automatic normalization is disabled.
        bool createNewBranch = rbCreateNewBranch.IsChecked == true;
        IGitRef? selectedBranch = cbxBranches.SelectedItem as IGitRef;
        string? newBranchOption = createNewBranch
            ? $"-b {(txtNewBranchName.Text ?? string.Empty).Quote()}"
            : selectedBranch?.Name;

        if (string.IsNullOrWhiteSpace(newBranchOption))
        {
            return;
        }

        // Git needs the short operand to attach HEAD, so verify the exact listed ref before dispatch.
        if (!createNewBranch && selectedBranch is not null)
        {
            GitArgumentBuilder branchQuery = new("for-each-ref") { "--format=%(refname)", selectedBranch.CompleteName.Quote() };
            ExecutionResult result = Module.GitExecutable.Execute(branchQuery, throwOnErrorExit: false);
            if (!result.ExitedSuccessfully || !result.StandardOutput.Split('\n', StringSplitOptions.TrimEntries)
                    .Contains(selectedBranch.CompleteName, StringComparer.Ordinal))
            {
                string message = $"Could not verify the selected local branch '{selectedBranch.CompleteName}'.";
                string error = result.StandardError.Trim();
                MessageBoxes.ShowError(this, error.Length == 0 ? message : $"{message}{Environment.NewLine}{error}", TranslatedStrings.Error);
                return;
            }
        }

        // The native process window pumps dispatcher events for the same confirm button and keyboard route.
        bool wasVisible = IsVisible;
        IGitUICommands commands = UICommands;
        _createInProgress = true;
        try
        {
            bool created = commands.StartGitCommandProcessDialog(
                this, CreateWorktreeCommand(commands.Module, relativePath.Quote(), newBranchOption));
            if ((!wasVisible || IsVisible) && ReferenceEquals(commands, UICommands))
            {
                DialogResult = created ? WinFormsShims.DialogResult.OK : WinFormsShims.DialogResult.None;
            }
        }
        finally
        {
            _createInProgress = false;
        }
    }

    private GitArgumentBuilder CreateWorktreeCommand(IGitModule module, string relativePath, string newBranchOption)
    {
        // https://git-scm.com/docs/git-worktree
        // Get the default value, set if unset in config.
        // Similar in DiffHighlightService.
        const string command = "worktree";
        GitCommandConfiguration commandConfiguration = new();
        IReadOnlyList<GitConfigItem> items = GitCommandConfiguration.Default.Get(command);
        foreach (GitConfigItem cfg in items)
        {
            commandConfiguration.Add(cfg, command);
        }

        SetIfUnsetInGit("worktree.useRelativePaths", "true");
        GitArgumentBuilder args = new(command, commandConfiguration)
        {
            "add",
            relativePath,
            newBranchOption,
        };

        return args;

        void SetIfUnsetInGit(string key, string value)
        {
            if (string.IsNullOrEmpty(module.GetEffectiveSetting(key)))
            {
                commandConfiguration.Add(new GitConfigItem(key, value), command);
            }
        }
    }

    private void ValidateWorktreeOptions()
    {
        cbxBranches.IsEnabled = rbCheckoutExistingBranch.IsChecked == true;
        txtNewBranchName.IsEnabled = rbCreateNewBranch.IsChecked == true;
        if (rbCheckoutExistingBranch.IsChecked == true)
        {
            btnCreateWorktree.IsEnabled = cbxBranches.SelectedItem is not null;
        }
        else
        {
            btnCreateWorktree.IsEnabled = !(string.IsNullOrWhiteSpace(txtNewBranchName.Text)
                                             || (ExistingBranches ?? []).Any(branch => branch.Name == txtNewBranchName.Text));
        }

        if (btnCreateWorktree.IsEnabled)
        {
            btnCreateWorktree.IsEnabled = IsTargetFolderValid();
        }

        return;

        bool IsTargetFolderValid()
        {
            if (string.IsNullOrWhiteSpace(txtWorktreeDirectory.Text))
            {
                return false;
            }

            try
            {
                DirectoryInfo directoryInfo = new(txtWorktreeDirectory.Text);
                return !directoryInfo.Exists || (!directoryInfo.EnumerateFiles().Any() && !directoryInfo.EnumerateDirectories().Any());
            }
            catch
            {
                return false;
            }
        }
    }

    private void txtWorktreeDirectory_TextChanged(object? sender, EventArgs e)
    {
        ValidateWorktreeOptions();
    }

    private void UpdateWorktreePathAndValidateWorktreeOptions(object sender, EventArgs e)
        => UpdateWorktreePathAndValidateWorktreeOptions();

    private void UpdateWorktreePathAndValidateWorktreeOptions()
    {
        UpdateWorktreePath();
        ValidateWorktreeOptions();

        return;

        void UpdateWorktreePath()
        {
            string branchNameNormalized = NormalizeBranchName(rbCheckoutExistingBranch.IsChecked == true
                ? (cbxBranches.SelectedItem as IGitRef)?.Name ?? string.Empty
                : txtNewBranchName.Text ?? string.Empty);
            txtWorktreeDirectory.Text = $"{_initialDirectoryPath}_{branchNameNormalized}";
        }

        string NormalizeBranchName(string branchName)
            => string.Join("_", branchName.Split(_invalidCharsInPath, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');
    }
}
