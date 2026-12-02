using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Compat;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.BrowseDialog;

public partial class FormOpenDirectory : GitExtensionsForm
{
#pragma warning disable SX1309 // Keep the original Designer component name.
    private readonly ToolTip toolTip1 = new(automaticDelay: 100) { ToolTipTitle = "Help" };
#pragma warning restore SX1309

    private readonly TranslationString _warningOpenFailed = new("The selected directory is not a valid git repository.");

    private readonly IGitExecutorProvider _executorProvider = null!;
    private IGitModule? _chosenModule;
    private Func<bool>? _ownsOpenRequest;
    private bool _choosingFolder;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormOpenDirectory()
    {
        InitializeComponent();
        InitializeToolTips();
        InitializeComplete();
    }

    public FormOpenDirectory(IGitExecutorProvider executorProvider, IGitModule? currentModule)
    {
        _executorProvider = executorProvider;

        ThreadHelper.ThrowIfNotOnUIThread();

        InitializeComponent();
        Load.Click += LoadClick;
        folderBrowserButton.Click += folderBrowserButton_Click;
        folderGoUpButton.Click += folderGoUpButton_Click;
        _NO_TRANSLATE_Directory.KeyDown += DirectoryKeyPress;
        _NO_TRANSLATE_Directory.PropertyChanged += _NO_TRANSLATE_Directory_TextChanged;
        InitializeToolTips();
        InitializeComplete();

        IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(LocalRepositoryHistory.Manager.LoadRecentHistoryAsync);
        _NO_TRANSLATE_Directory.ItemsSource = GetDirectories(currentModule, repositoryHistory);

        // The WinForms data source selects its first item. Avalonia leaves the collection unselected.
        if (_NO_TRANSLATE_Directory.ItemCount > 0)
        {
            _NO_TRANSLATE_Directory.SelectedIndex = 0;
        }
    }

    // Framework constraint: native XAML leaves component setup to the two constructors.
    private void InitializeToolTips() => toolTip1.SetToolTip(folderGoUpButton, "Go to parent directory...");

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        // scale up for hi DPI
        // WinForms records whole-window minimum/maximum sizes. Avalonia sizes the client area,
        // so the AXAML bounds retain the corresponding 434..784 by 77 logical-DIP range.
        MinWidth = 434;
        MaxWidth = 784;
        MinHeight = 77;
        MaxHeight = 77;
        _NO_TRANSLATE_Directory.Focus();
    }

    private static IReadOnlyList<string> GetDirectories(IGitModule? currentModule, IEnumerable<Repository> repositoryHistory)
    {
        List<string> directories = [];

        if (!string.IsNullOrWhiteSpace(AppSettings.DefaultCloneDestinationPath))
        {
            directories.Add(AppSettings.DefaultCloneDestinationPath.EnsureTrailingPathSeparator());
        }

        if (!string.IsNullOrWhiteSpace(currentModule?.WorkingDir))
        {
            DirectoryInfo di = new(currentModule.WorkingDir);
            if (di.Parent is not null)
            {
                directories.Add(di.Parent.FullName.EnsureTrailingPathSeparator());
            }
        }

        directories.AddRange(repositoryHistory.Select(r => r.Path));

        if (directories.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(AppSettings.RecentWorkingDir))
            {
                directories.Add(AppSettings.RecentWorkingDir.EnsureTrailingPathSeparator());
            }

            string homeDir = EnvironmentConfiguration.GetHomeDir();
            if (!string.IsNullOrWhiteSpace(homeDir))
            {
                directories.Add(homeDir.EnsureTrailingPathSeparator());
            }
        }

        return directories.Distinct().ToList();
    }

    public static IGitModule? OpenModule(WinFormsShims.IWin32Window owner, IGitExecutorProvider executorProvider, IGitModule? currentModule)
    {
        // The native modal pump may close the owner or let Browse replace its repository.
        Visual? ownerVisual = owner as Visual;
        TopLevel? ownerTopLevel = GetOwnerTopLevel();
        bool wasVisible = ownerVisual?.IsEffectivelyVisible is true;
        GitExtensionsForm? ownerForm = ownerTopLevel as GitExtensionsForm;
        IGitUICommands? ownerCommands = ownerForm is not null && ownerForm.TryGetUICommands(out IGitUICommands? commands) ? commands : null;
        IGitModule? ownerModule = ownerCommands?.Module;
        using FormOpenDirectory open = new(executorProvider, currentModule) { _ownsOpenRequest = IsCurrentOwner };
        open.ShowDialog(owner);
        return IsCurrentOwner() ? open._chosenModule : null;

        TopLevel? GetOwnerTopLevel() => owner as TopLevel
            ?? (ownerVisual is null ? null : TopLevel.GetTopLevel(ownerVisual));

        bool IsCurrentOwner() => (!wasVisible || ownerVisual?.IsEffectivelyVisible is true)
            && ReferenceEquals(ownerTopLevel, GetOwnerTopLevel())
            && (ownerCommands is null || (ownerForm!.TryGetUICommands(out IGitUICommands? current)
                && ReferenceEquals(ownerCommands, current) && ReferenceEquals(ownerModule, current.Module)));
    }

    private void LoadClick(object? sender, EventArgs e)
    {
        if (_ownsOpenRequest?.Invoke() is false)
        {
            Close();
            return;
        }

        string path = _NO_TRANSLATE_Directory.Text ?? string.Empty;
        string trimmedPath = path.Trim();

        // Directory names can include spaces at the start or end of the entered path.
        if (path != trimmedPath && !Directory.Exists(path))
        {
            path = trimmedPath;
        }

        _NO_TRANSLATE_Directory.Text = path;
        _chosenModule = OpenGitRepository(_executorProvider, path, LocalRepositoryHistory.Manager);
        if (_chosenModule is not null)
        {
            Close();
            return;
        }

        MessageBoxes.Show(this, _warningOpenFailed.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
    }

    private void DirectoryKeyPress(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // Avalonia also forwards an unhandled Enter to the default Open button.
            e.Handled = true;
            LoadClick(this, EventArgs.Empty);
        }
    }

    private void folderBrowserButton_Click(object? sender, EventArgs e)
    {
        if (_choosingFolder)
        {
            return;
        }

        _choosingFolder = true;
        try
        {
            // The native picker can return after a new directory edit or after its window closes.
            string? previousPath = _NO_TRANSLATE_Directory.Text;
            bool wasVisible = IsVisible;
            string? userSelectedPath = OsShellUtil.PickFolder(this, previousPath);
            if (!string.IsNullOrEmpty(userSelectedPath) && (!wasVisible || IsVisible)
                && _NO_TRANSLATE_Directory.Text == previousPath && _ownsOpenRequest?.Invoke() is not false)
            {
                _NO_TRANSLATE_Directory.Text = userSelectedPath;
                LoadClick(this, EventArgs.Empty);
            }
        }
        finally
        {
            _choosingFolder = false;
        }
    }

    private void folderGoUpButton_Click(object? sender, EventArgs e)
    {
        try
        {
            DirectoryInfo currentDirectory = new(_NO_TRANSLATE_Directory.Text ?? string.Empty);
            if (currentDirectory.Parent is null)
            {
                return;
            }

            // The native editor requests the filesystem suggestions after setting the parent path.
            _NO_TRANSLATE_Directory.Text = currentDirectory.Parent.FullName.EnsureTrailingPathSeparator();
            _NO_TRANSLATE_Directory.SuggestDirectories();
        }
        catch
        {
            // no-op
        }
    }

    private void _NO_TRANSLATE_Directory_TextChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ComboBox.TextProperty)
        {
            return;
        }

        try
        {
            DirectoryInfo currentDirectory = new(_NO_TRANSLATE_Directory.Text ?? string.Empty);
            folderGoUpButton.IsEnabled = currentDirectory.Exists && currentDirectory.Parent is not null;
        }
        catch
        {
            folderGoUpButton.IsEnabled = false;
        }
    }

    private static IGitModule? OpenGitRepository(IGitExecutorProvider executorProvider, string path, ILocalRepositoryManager localRepositoryManager)
    {
        if (!Directory.Exists(path))
        {
            return null;
        }

        // The shared executor normalizes working directories as absolute URIs.
        GitModule chosenModule = new(executorProvider, Path.GetFullPath(path).EnsureTrailingPathSeparator());
        if (!chosenModule.IsValidGitWorkingDir())
        {
            return null;
        }

        ThreadHelper.JoinableTaskFactory.Run(() => localRepositoryManager.AddAsMostRecentAsync(chosenModule.WorkingDir));
        return chosenModule;
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormOpenDirectory _form;

        public TestAccessor(FormOpenDirectory form)
        {
            _form = form;
        }

        public static IGitModule? OpenGitRepository(IGitExecutorProvider executorProvider, string path, ILocalRepositoryManager localRepositoryManager)
            => FormOpenDirectory.OpenGitRepository(executorProvider, path, localRepositoryManager);
    }
}
