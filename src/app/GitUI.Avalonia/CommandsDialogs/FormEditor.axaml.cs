using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Compat;
using GitUI.Editor;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormEditor : GitModuleForm
{
    private readonly TranslationString _saveChanges = new("Do you want to save changes?");
    private readonly TranslationString _saveChangesCaption = new("Save changes");
    private readonly TranslationString _cannotOpenFile = new("Cannot open file:");
    private readonly TranslationString _cannotSaveFile = new("Cannot save file:");

    private readonly string? _fileName;

    private bool _hasChanges;

    // A native close or write-error prompt can dispatch a queued Save shortcut.
    private bool _fileOperationInProgress;

    public FormEditor()
    {
        InitializeComponent();
        ConfigureControls();
        InitializeComplete();
    }

    public FormEditor(IGitUICommands commands, string? fileName, bool showWarning, bool readOnly = false, int? lineNumber = null)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        fileViewer.UICommandsSource = this;
        ConfigureControls();
        InitializeComplete();

        // for translation form
        if (fileName is not null)
        {
            _fileName = OpenFile(fileName, lineNumber);
        }

        panelMessage.IsVisible = showWarning;
        fileViewer.IsReadOnly = readOnly;
    }

    private bool HasChanges
    {
        get => _hasChanges;
        set
        {
            // Avalonia can receive text input while its deferred file view shows the unnamed placeholder.
            _hasChanges = value && fileViewer.HasFileName;
            toolStripSaveButton.IsEnabled = _hasChanges;
        }
    }

    private void ConfigureControls()
    {
        // XML attribute whitespace normalization would collapse the original CRLFs and change
        // the established labelWarning.Text translation source.
        labelWarning.Text = "Here be dragons!\r\nChanging this file by hand can be harmful and might break something.\r\nIf you are not sure just close this window.";
        toolStripSaveButton.Click += toolStripSaveButton_Click;
        fileViewer.TextChanged += (_, _) => HasChanges = true;
        fileViewer.TextLoaded += (_, _) => HasChanges = false;

        // Avalonia's tunnel runs the source form commands before FileViewer handles editor keys.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            WinFormsShims.Keys keyData = KeysMapper.ToKeys(e);
            if (keyData == WinFormsShims.Keys.Escape || keyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.S))
            {
                e.Handled = ProcessCmdKey(e.Key, e.KeyModifiers);
            }
        }, RoutingStrategies.Tunnel);
    }

    private string? OpenFile(string fileName, int? line = null)
    {
        try
        {
            // Keep the native viewer and the save command on the same absolute file.
            string workingDirectory = Module.WorkingDir;
            string resolvedFileName = string.IsNullOrEmpty(workingDirectory)
                ? Path.GetFullPath(fileName)
                : Path.GetFullPath(fileName, workingDirectory);
            _ = fileViewer.ViewFileAsync(resolvedFileName, line: line);
            fileViewer.IsReadOnly = false;
            Text = fileName;

            // loading a new file from disk, the text hasn't been changed yet.
            HasChanges = false;
            return resolvedFileName;
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(
                this,
                _cannotOpenFile.Text + Environment.NewLine + ex.Message,
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
            Close();
            return null;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        FormEditor_FormClosing(this, e);
        base.OnClosing(e);
    }

    private void FormEditor_FormClosing(object sender, WindowClosingEventArgs e)
    {
        if (_fileOperationInProgress)
        {
            e.Cancel = true;
            return;
        }

        _fileOperationInProgress = true;
        try
        {
            if (!ConfirmClose())
            {
                e.Cancel = true;
            }
        }
        finally
        {
            _fileOperationInProgress = false;
        }
    }

    private bool ConfirmClose()
    {
        // only offer to save if there's something to save.
        if (!HasChanges)
        {
            SetDialogResultOnClose(WinFormsShims.DialogResult.OK);
            return true;
        }

        WinFormsShims.DialogResult saveChangesAnswer = MessageBoxes.Show(
            this,
            _saveChanges.Text,
            _saveChangesCaption.Text,
            WinFormsShims.MessageBoxButtons.YesNoCancel,
            WinFormsShims.MessageBoxIcon.Question);
        switch (saveChangesAnswer)
        {
            case WinFormsShims.DialogResult.Yes:
                try
                {
                    SaveChanges();
                }
                catch (Exception ex)
                {
                    if (MessageBoxes.Show(
                            this,
                            $"{_cannotSaveFile.Text}{Environment.NewLine}{ex.Message}",
                            TranslatedStrings.Error,
                            WinFormsShims.MessageBoxButtons.OKCancel,
                            WinFormsShims.MessageBoxIcon.Error) == WinFormsShims.DialogResult.Cancel)
                    {
                        return false;
                    }
                }

                SetDialogResultOnClose(WinFormsShims.DialogResult.OK);
                return true;
            case WinFormsShims.DialogResult.Cancel:
                return false;
            default:
                SetDialogResultOnClose(WinFormsShims.DialogResult.Cancel);
                return true;
        }
    }

    private void toolStripSaveButton_Click(object? sender, EventArgs e)
    {
        SaveChangesShowException();
    }

    private void SaveChangesShowException()
    {
        if (_fileOperationInProgress)
        {
            return;
        }

        _fileOperationInProgress = true;
        try
        {
            SaveChanges();
        }
        catch (Exception ex)
        {
            MessageBoxes.ShowError(this, $"{_cannotSaveFile.Text}{Environment.NewLine}{ex.Message}");
        }
        finally
        {
            _fileOperationInProgress = false;
        }
    }

    private void SaveChanges()
    {
        if (HasChanges && !string.IsNullOrEmpty(_fileName))
        {
            if (fileViewer.FilePreamble is null || Module.FilesEncoding.GetPreamble().SequenceEqual(fileViewer.FilePreamble))
            {
                FileUtility.SafeWriteAllText(_fileName, fileViewer.GetText(), Module.FilesEncoding, filePreamble: []);
            }
            else
            {
                FileUtility.SafeWriteAllText(_fileName, fileViewer.GetText(), Module.FilesEncoding, fileViewer.FilePreamble);
            }

            // we've written the changes out to disk now, nothing to save.
            HasChanges = false;
        }
    }

    public override bool ProcessHotkey(WinFormsShims.Keys keyData)
    {
        if (keyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.S))
        {
            SaveChangesShowException();
            return true;
        }

        return base.ProcessHotkey(keyData);
    }

    protected override bool ProcessCmdKey(Key key, KeyModifiers keyModifiers)
    {
        WinFormsShims.Keys keyData = KeysMapper.ToKeys(key, keyModifiers);
        switch (keyData)
        {
            case WinFormsShims.Keys.Escape:
                Close();
                return true;
            case WinFormsShims.Keys.Control | WinFormsShims.Keys.S:
                return ProcessHotkey(keyData);
            default:
                return base.ProcessCmdKey(key, keyModifiers);
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormEditor _formEditor;

        public TestAccessor(FormEditor formEditor)
        {
            _formEditor = formEditor;
        }

        public FileViewer FileViewer => _formEditor.fileViewer;

        public bool HasChanges => _formEditor.HasChanges;

        public void SaveChanges() => _formEditor.SaveChanges();
    }
}
