using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using ResourceManager;

namespace GitUI.CommandsDialogs;

public partial class FormInit : GitExtensionsDialog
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
    private readonly IGitExecutorProvider _executorProvider;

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
        _executorProvider = ServiceProvider.GetRequiredService<IGitExecutorProvider>();
        InitializeComponent();

        InitializeComplete();

        IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Locals.LoadRecentHistoryAsync);
        _NO_TRANSLATE_Directory.DataSource = repositoryHistory;
        _NO_TRANSLATE_Directory.DisplayMember = nameof(Repository.Path);
        _NO_TRANSLATE_Directory.SelectedIndex = -1;
        _NO_TRANSLATE_Directory.Text = string.IsNullOrEmpty(dir) ? AppSettings.DefaultCloneDestinationPath : dir;
        _NO_TRANSLATE_Directory.ResizeDropDownWidth();
    }

    private void InitClick(object sender, EventArgs e)
    {
        string directoryPath = _NO_TRANSLATE_Directory.Text;

        if (!IsRootedDirectoryPath(directoryPath))
        {
            MessageBoxes.Show(this, _chooseDirectory.Text, _chooseDirectoryCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (File.Exists(directoryPath))
        {
            MessageBoxes.Show(this, _chooseDirectoryNotFile.Text, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        GitModule module = new(_executorProvider, directoryPath);

        if (!System.IO.Directory.Exists(module.WorkingDir))
        {
            System.IO.Directory.CreateDirectory(module.WorkingDir);
        }

        MessageBoxes.Show(this, module.Init(Central.Checked, Central.Checked), _initMsgBoxCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

        _gitModuleChanged?.Invoke(this, new GitModuleEventArgs(module));

        ThreadHelper.JoinableTaskFactory.Run(() => RepositoryHistoryManager.Locals.AddAsMostRecentAsync(directoryPath));
        Close();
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

            return Path.IsPathRooted(path.Trim());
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
        string? userSelectedPath = OsShellUtil.PickFolder(this);

        if (userSelectedPath is not null)
        {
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
