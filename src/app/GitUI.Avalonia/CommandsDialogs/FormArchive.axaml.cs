using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// The native Avalonia storage provider supplies the platform-specific archive picker.
public sealed partial class FormArchive : GitModuleForm
{
    private readonly TranslationString _saveFileDialogFilterZip =
        new("Zip file (*.zip)");

    private readonly TranslationString _saveFileDialogFilterTar =
        new("Tar file (*.tar)");

    private readonly TranslationString _saveFileDialogCaption =
        new("Save archive as");

    private readonly TranslationString _noRevisionSelected =
        new("You need to choose a target revision.");

    // Native choosers can return after the archive input changed.
    private long _archiveInputVersion;
    private GitRevision? _selectedRevision;
    public GitRevision? SelectedRevision
    {
        get { return _selectedRevision; }
        set
        {
            _archiveInputVersion++;
            _selectedRevision = value;
            commitSummaryUserControl1.Revision = _selectedRevision;
        }
    }

    private GitRevision? _diffSelectedRevision;
    private GitRevision? DiffSelectedRevision
    {
        get { return _diffSelectedRevision; }
        set
        {
            _archiveInputVersion++;
            _diffSelectedRevision = value;
            ////commitSummaryUserControl2.Revision = _diffSelectedRevision;
            if (_diffSelectedRevision is null)
            {
                const string defaultString = "...";
                labelDateCaption.Text = $"{ResourceManager.TranslatedStrings.CommitDate}:";
                labelAuthor.Text = defaultString;
                gbDiffRevision.Header = defaultString;
                labelMessage.Text = defaultString;
            }
            else
            {
                labelDateCaption.Text = $"{ResourceManager.TranslatedStrings.CommitDate}: {_diffSelectedRevision.CommitDate}";
                labelAuthor.Text = _diffSelectedRevision.Author;
                gbDiffRevision.Header = _diffSelectedRevision.ObjectId.ToShortString();
                labelMessage.Text = _diffSelectedRevision.Subject;
            }
        }
    }

    public void SetDiffSelectedRevision(GitRevision? revision)
    {
        checkboxRevisionFilter.IsChecked = revision is not null;
        DiffSelectedRevision = revision;
    }

    public void SetPathArgument(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            checkBoxPathFilter.IsChecked = false;
            textBoxPaths.Text = string.Empty;
        }
        else
        {
            checkBoxPathFilter.IsChecked = true;
            textBoxPaths.Text = path;
        }
    }

    private enum OutputFormat
    {
        Zip,
        Tar
    }

    public FormArchive()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormArchive(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        buttonArchiveRevision.Click += Save_Click;
        btnChooseRevision.Click += btnChooseRevision_Click;
        btnDiffChooseRevision.Click += btnDiffChooseRevision_Click;
        checkBoxPathFilter.IsCheckedChanged += checkBoxPathFilter_CheckedChanged;
        checkboxRevisionFilter.IsCheckedChanged += checkboxRevisionFilter_CheckedChanged;
        checkBoxPathFilter.IsCheckedChanged += (_, _) => _archiveInputVersion++;
        checkboxRevisionFilter.IsCheckedChanged += (_, _) => _archiveInputVersion++;
        _NO_TRANSLATE_radioButtonFormatTar.IsCheckedChanged += (_, _) => _archiveInputVersion++;
        textBoxPaths.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                _archiveInputVersion++;
            }
        };
        AcceptButton = buttonArchiveRevision;
        UpdateFilterState();

        // Avalonia needs an activated window before it can focus the initial button.
        Activated += FormArchive_Load;
    }

    private void FormArchive_Load(object? sender, EventArgs e)
    {
        Activated -= FormArchive_Load;
        buttonArchiveRevision.Focus();
        checkBoxPathFilter_CheckedChanged(this, EventArgs.Empty);
        checkboxRevisionFilter_CheckedChanged(this, EventArgs.Empty);
    }

    private void Save_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || !buttonArchiveRevision.IsEnabled)
        {
            return;
        }

        // The native chooser completes asynchronously. Keep the original single Save action active.
        buttonArchiveRevision.IsEnabled = false;
        this.InvokeAndForget(async () =>
        {
            try
            {
                await SaveAsync();
            }
            finally
            {
                buttonArchiveRevision.IsEnabled = true;
            }
        });
    }

    private async Task SaveAsync()
    {
        if (SelectedRevision is null || (checkboxRevisionFilter.IsChecked == true && DiffSelectedRevision is null))
        {
            MessageBoxes.Show(
                this,
                _noRevisionSelected.Text,
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Exclamation);
            return;
        }

        string revision = SelectedRevision.Guid;
        bool compareRevisions = checkboxRevisionFilter.IsChecked == true;
        string pathArgument = GetPathArgumentFromGui();
        if (pathArgument.Length == 0 && (compareRevisions || checkBoxPathFilter.IsChecked == true))
        {
            // An empty path list makes Git archive the whole revision.
            MessageBoxes.Show(
                this,
                compareRevisions ? TranslatedStrings.NoChanges : "Enter at least one path to archive.",
                _saveFileDialogCaption.Text,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Exclamation);
            return;
        }

        FilePickerSaveOptions options = CreateSaveFileOptions();
        long inputVersion = _archiveInputVersion;
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        IXdgDesktopPortal portal = commands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal) || !OwnsArchiveInput())
        {
            return;
        }

        string? fileName = await PortalPickerGuard.SaveFilePathAsync(StorageProvider, options, portal, OperatingSystem.IsLinux);
        if (!OwnsArchiveInput() || string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        // Git opens its output before validating the revision. Keep the native picker destination intact until Git succeeds.
        using StagedFile stagedFile = new(fileName);
        string arguments = BuildArchiveArguments(stagedFile.FileName, revision, options.DefaultExtension!, pathArgument, compareRevisions);
        bool succeeded = false;
        using (FormProcess form = new(commands, arguments, module.WorkingDir, input: null, useDialogSettings: true))
        {
            form.HandleOnExitCallback = (ref bool isError, FormProcess _) =>
            {
                succeeded = !isError;
                return false;
            };
            form.ShowDialog(this);
        }

        if (!succeeded || !IsVisible || !ReferenceEquals(Module, module))
        {
            return;
        }

        try
        {
            stagedFile.Publish();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBoxes.Show(this, ex.Message, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        Close();

        bool OwnsArchiveInput() => IsVisible && inputVersion == _archiveInputVersion && ReferenceEquals(Module, module);
    }

    private FilePickerSaveOptions CreateSaveFileOptions()
    {
        OutputFormat outputFormat = GetSelectedOutputFormat();
        string fileFilterCaption = outputFormat == OutputFormat.Zip
            ? _saveFileDialogFilterZip.Text
            : _saveFileDialogFilterTar.Text;
        string extension = outputFormat == OutputFormat.Zip ? "zip" : "tar";
        return new FilePickerSaveOptions
        {
            Title = _saveFileDialogCaption.Text,
            SuggestedFileName = GetSuggestedFileName(),
            DefaultExtension = extension,
            FileTypeChoices =
            [
                new FilePickerFileType(fileFilterCaption) { Patterns = [$"*.{extension}"] },
            ],
        };
    }

    private string GetSuggestedFileName()
    {
        string? revision = SelectedRevision?.Guid;

        // TODO (feature): if there is a tag on the revision use the tag name as suggestion
        // TODO (feature): let user decide via GUI
        string filenameSuggestion = string.Format("{0}_{1}", new DirectoryInfo(Module.WorkingDir).Name, revision);
        string[] paths = GetPathLines();
        if (checkBoxPathFilter.IsChecked == true && paths.Length == 1 && !string.IsNullOrWhiteSpace(paths[0]))
        {
            filenameSuggestion += "_" + paths[0].Trim().Replace(".", "_", StringComparison.Ordinal);
        }

        return filenameSuggestion;
    }

    private static string BuildArchiveArguments(string fileName, string revision, string format, string pathArgument, bool compareRevisions)
    {
        // Diff paths are repository filenames. Keep explicit Git path patterns available in the typed filter.
        string globalOptions = compareRevisions ? "--literal-pathspecs " : string.Empty;
        return $"{globalOptions}archive --format=\"{format}\" {revision} --output {fileName.Quote()} -- {pathArgument}";
    }

    private string GetPathArgumentFromGui()
    {
        if (checkBoxPathFilter.IsChecked == true)
        {
            // 1. get all lines (paths) from text box
            // 2. wrap lines that are not empty with ""
            // 3. join together with space as separator
            return string.Join(" ", GetPathLines().Where(path => path.Length > 0).Select(path => path.Quote()));
        }

        if (checkboxRevisionFilter.IsChecked == true)
        {
            // 1. get all changed (and not deleted files) from selected to current revision
            IEnumerable<GitItemStatus> files = UICommands.Module
                .GetDiffFilesWithUntracked(
                    DiffSelectedRevision?.Guid,
                    SelectedRevision?.Guid,
                    StagedStatus.None,
                    noCache: false,
                    cancellationToken: default)
                .Where(file => !file.IsDeleted);

            // 2. wrap file names with ""
            // 3. join together with space as separator
            return string.Join(" ", files.Select(file => file.Name.QuoteNE()));
        }

        return string.Empty;
    }

    private string[] GetPathLines()
        => (textBoxPaths.Text ?? string.Empty).Split(Delimiters.NewLines, StringSplitOptions.None);

    private OutputFormat GetSelectedOutputFormat()
    {
        return _NO_TRANSLATE_radioButtonFormatZip.IsChecked == true ? OutputFormat.Zip : OutputFormat.Tar;
    }

    private void btnChooseRevision_Click(object? sender, EventArgs e)
    {
        long inputVersion = ++_archiveInputVersion;
        using FormChooseCommit chooseForm = new(UICommands, SelectedRevision?.Guid);
        if (chooseForm.ShowDialog(this) == WinFormsShims.DialogResult.OK
            && IsVisible
            && inputVersion == _archiveInputVersion
            && chooseForm.SelectedRevision is not null)
        {
            SelectedRevision = chooseForm.SelectedRevision;
        }
    }

    private void checkBoxPathFilter_CheckedChanged(object? sender, EventArgs e)
    {
        if (checkBoxPathFilter.IsChecked == true)
        {
            checkboxRevisionFilter.IsChecked = false;
        }

        UpdateFilterState();
    }

    private void btnDiffChooseRevision_Click(object? sender, EventArgs e)
    {
        long inputVersion = ++_archiveInputVersion;
        using FormChooseCommit chooseForm = new(UICommands, DiffSelectedRevision?.Guid ?? string.Empty);
        if (chooseForm.ShowDialog(this) == WinFormsShims.DialogResult.OK
            && IsVisible
            && inputVersion == _archiveInputVersion
            && chooseForm.SelectedRevision is not null)
        {
            DiffSelectedRevision = chooseForm.SelectedRevision;
        }
    }

    private void checkboxRevisionFilter_CheckedChanged(object? sender, EventArgs e)
    {
        ////commitSummaryUserControl2.Enabled = checkboxRevisionFilter.Checked;
        ////lblChooseDiffRevision.Enabled = checkboxRevisionFilter.Checked;
        if (checkboxRevisionFilter.IsChecked == true)
        {
            checkBoxPathFilter.IsChecked = false;
        }

        UpdateFilterState();
    }

    private void UpdateFilterState()
    {
        textBoxPaths.IsEnabled = checkBoxPathFilter.IsChecked == true;
        bool revisionFilterEnabled = checkboxRevisionFilter.IsChecked == true;
        gbDiffRevision.IsEnabled = revisionFilterEnabled;
        btnDiffChooseRevision.IsEnabled = revisionFilterEnabled;
    }
}
