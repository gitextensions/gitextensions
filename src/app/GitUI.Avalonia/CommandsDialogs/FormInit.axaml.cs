using Avalonia.Controls;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// Directory history items are repository path strings rather than Repository objects; folder
// selection uses FolderBrowserButton.
public sealed partial class FormInit : GitExtensionsDialog
{
    private readonly TranslationString _chooseDirectory =
        new("Please choose a directory.");

    private readonly TranslationString _chooseDirectoryCaption =
        new("Choose directory");

    private readonly TranslationString _chooseDirectoryNotFile =
        new("Cannot initialize a new repository on a file.\nPlease choose a directory.");

    private readonly TranslationString _initMsgBoxCaption =
        new("Create new repository");

    private readonly EventHandler<GitModuleEventArgs>? _gitModuleChanged;

    // The native chooser and message boxes dispatch while a directory choice or initialization is active.
    private long _directoryPickerVersion;
    private bool _initializingRepository;

    public FormInit()
    {
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "create-new-repository";
        ManualSectionSubfolder = "getting_started";
        WireControls();
        InitializeComplete();
    }

    /// <summary>
    ///  Initializes a new instance of the <see cref="FormInit"/> class.
    /// </summary>
    /// <param name="commands">The <see cref="IGitUICommands"/> instance, mainly in its role as <see cref="IServiceProvider"/>.</param>
    /// <param name="dir">The initial directory path.</param>
    /// <param name="gitModuleChanged">The event handler for Git module changes.</param>
    public FormInit(IGitUICommands commands, string dir, EventHandler<GitModuleEventArgs>? gitModuleChanged)
        : base(commands, enablePositionRestore: true)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _gitModuleChanged = gitModuleChanged;
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "create-new-repository";
        ManualSectionSubfolder = "getting_started";
        WireControls();
        AcceptButton = Init;

        InitializeComplete();

        IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Locals.LoadRecentHistoryAsync);
        _NO_TRANSLATE_Directory.ItemsSource = repositoryHistory.Select(repository => repository.Path).ToArray();
        _NO_TRANSLATE_Directory.SelectedIndex = -1;
        _NO_TRANSLATE_Directory.Text = string.IsNullOrEmpty(dir) ? AppSettings.DefaultCloneDestinationPath : dir;
    }

    private void WireControls()
    {
        Browse.Click += BrowseClick;
        Init.Click += InitClick;

        // Native property notifications are synchronous even when the editable text event is posted.
        _NO_TRANSLATE_Directory.PropertyChanged += (_, args) =>
        {
            if (args.Property == ComboBox.TextProperty || args.Property == ComboBox.SelectedItemProperty)
            {
                _directoryPickerVersion++;
            }
        };

        EventHandler? focusInitialControl = null;
        focusInitialControl = (_, _) =>
        {
            Activated -= focusInitialControl;
            Init.Focus();
        };
        Activated += focusInitialControl;
    }

    private void InitClick(object sender, EventArgs e)
    {
        if (!IsVisible || _initializingRepository)
        {
            return;
        }

        _initializingRepository = true;
        _directoryPickerVersion++;
        try
        {
            string directoryPath = (_NO_TRANSLATE_Directory.SelectedItem as string ?? _NO_TRANSLATE_Directory.Text ?? string.Empty).TrimStart();

            if (!IsRootedDirectoryPath(directoryPath))
            {
                MessageBoxes.Show(this, _chooseDirectory.Text, _chooseDirectoryCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            if (File.Exists(directoryPath))
            {
                MessageBoxes.Show(this, _chooseDirectoryNotFile.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            GitModule module;
            string output;
            try
            {
                // Keep literal terminal spaces when the shared executor normalizes this directory as a URI.
                string workingDirectory = Path.GetFullPath(directoryPath).EnsureTrailingPathSeparator();
                module = new(UICommands.GetRequiredService<IGitExecutorProvider>(), workingDirectory);
                if (!System.IO.Directory.Exists(module.WorkingDir))
                {
                    System.IO.Directory.CreateDirectory(module.WorkingDir);
                }

                output = module.Init(Central.IsChecked == true, Central.IsChecked == true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalOperationException)
            {
                // Keep the selected destination available when creating the folder or running Git fails.
                MessageBoxes.Show(this, $"{directoryPath}{Environment.NewLine}{ex.Message}", _initMsgBoxCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                if (IsVisible)
                {
                    _NO_TRANSLATE_Directory.Focus();
                }

                return;
            }

            MessageBoxes.Show(this, output, _initMsgBoxCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Information);

            // A completed initialization still enters history if its native window was dismissed.
            if (IsVisible)
            {
                _gitModuleChanged?.Invoke(this, new GitModuleEventArgs(module));
            }

            ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.Manager.AddAsMostRecentAsync(module.WorkingDir));
            if (IsVisible)
            {
                Close();
            }
        }
        finally
        {
            _initializingRepository = false;
        }
    }

    private static bool IsRootedDirectoryPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            // this is going to throw if it's an invalid path (e.g. contains special chars)
            DirectoryInfo info = new(path);

            // A drive-relative Windows path has a root designator but depends on a current directory.
            return Path.IsPathFullyQualified(path);
        }
        catch (Exception)
        {
            // The code in the try block is expected to throw when the input is not a valid directory path
            // OR when the user does not have the required permission.
            // In both cases we return "false" since the path is not representing a valid "usable" directory.
            // This is also the reason why we are catching all kind of exception here and not IO-related ones.
            return false;
        }
    }

    private void BrowseClick(object sender, EventArgs e)
    {
        if (!IsVisible || _initializingRepository)
        {
            return;
        }

        long version = ++_directoryPickerVersion;
        string? userSelectedPath = OsShellUtil.PickFolder(this);

        if (userSelectedPath is not null && IsVisible && version == _directoryPickerVersion)
        {
            _NO_TRANSLATE_Directory.SelectedIndex = -1;
            _NO_TRANSLATE_Directory.Text = userSelectedPath;
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormInit _form;

        public TestAccessor(FormInit form)
        {
            _form = form;
        }

        public ComboBox DirectoryCombo => _form._NO_TRANSLATE_Directory;

        public bool IsRootedDirectoryPath(string path)
        {
            return FormInit.IsRootedDirectoryPath(path);
        }
    }
}
