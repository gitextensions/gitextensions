using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI.CommandsDialogs.GitIgnoreDialog;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormGitIgnore : GitModuleForm
{
    private readonly TranslationString _gitignoreOnlyInWorkingDirSupportedCaption =
        new("No working directory");

    private readonly TranslationString _saveFileQuestionCaption =
        new("Save changes?");

    private readonly bool _localExclude;
    private string _originalGitIgnoreFileContent = string.Empty;

    // The native confirmation and write-error dialogs can dispatch another file action.
    private bool _fileOperationInProgress;

    #region default patterns

    private static readonly string DefaultIgnorePatternsFile = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitExtensions/DefaultIgnorePatterns.txt");

    private static readonly string[] DefaultIgnorePatterns =
    [
        "#Ignore thumbnails created by Windows",
        "Thumbs.db",
        "#Ignore files built by Visual Studio",
        "*.obj",
        "*.exe",
        "*.pdb",
        "*.user",
        "*.aps",
        "*.pch",
        "*.vspscc",
        "*_i.c",
        "*_p.c",
        "*.ncb",
        "*.suo",
        "*.tlb",
        "*.tlh",
        "*.bak",
        "*.cache",
        "*.ilk",
        "*.log",
        "[Bb]in",
        "[Dd]ebug*/",
        "*.lib",
        "*.sbr",
        "obj/",
        "[Rr]elease*/",
        "_ReSharper*/",
        "[Tt]est[Rr]esult*",
        ".vs/",
        ".idea/",
        "#Nuget packages folder",
        "packages/"
    ];

    #endregion

    private readonly IGitIgnoreDialogModel _dialogModel = null!;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormGitIgnore()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    public FormGitIgnore(IGitUICommands commands, bool localExclude)
        : base(commands, enablePositionRestore: false)
    {
        _localExclude = localExclude;
        InitializeComponent();
        _NO_TRANSLATE_GitIgnoreEdit.IsReadOnly = false;
        WireEvents();
        InitializeComplete();

        _dialogModel = CreateGitIgnoreDialogModel(localExclude);

        Text = _dialogModel.FormCaption;
    }

    // WinForms wired these handlers in the Designer.
    private void WireEvents()
    {
        // Avalonia routes editor input through the window before the editor's Escape handler.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = ProcessCmdKey(e.Key, e.KeyModifiers);
            }
        }, RoutingStrategies.Tunnel);
        Save.Click += SaveClick;
        btnCancel.Click += btnCancel_Click;
        AddDefault.Click += AddDefaultClick;
        AddPattern.Click += AddPattern_Click;
        lnkGitIgnorePatterns.Click += lnkGitIgnorePatterns_LinkClicked;
        lnkGitIgnoreGenerate.Click += lnkGitIgnoreGenerate_LinkClicked;
    }

    private IGitIgnoreDialogModel CreateGitIgnoreDialogModel(bool localExclude)
    {
        if (localExclude)
        {
            return new GitLocalExcludeModel(Module);
        }

        return new GitIgnoreModel(Module);
    }

    private string? ExcludeFile => _dialogModel.ExcludeFile;

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        _NO_TRANSLATE_GitIgnoreEdit.TextLoaded += GitIgnoreFileLoaded;
        LoadGitIgnore();
        FormGitIgnoreLoad(this, e);
    }

    protected override bool ProcessCmdKey(Key key, KeyModifiers keyModifiers)
    {
        if (key == Key.Escape && keyModifiers == KeyModifiers.None)
        {
            DialogResult = WinFormsShims.DialogResult.Cancel;
            Close();
            return true;
        }

        return base.ProcessCmdKey(key, keyModifiers);
    }

    private void LoadGitIgnore()
    {
        try
        {
            if (File.Exists(ExcludeFile))
            {
                // The native viewer can publish an unnamed preview before loading this file.
                Save.IsEnabled = false;
                AddDefault.IsEnabled = false;
                _NO_TRANSLATE_GitIgnoreEdit.IsReadOnly = true;
                _ = _NO_TRANSLATE_GitIgnoreEdit.ViewFileAsync(ExcludeFile!);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
        }
    }

    private void SaveClick(object sender, EventArgs e)
    {
        if (_fileOperationInProgress)
        {
            return;
        }

        // Keep the native editor open after a failed write so its draft can be retried.
        bool saved;
        _fileOperationInProgress = true;
        try
        {
            saved = !HasUnsavedChanges() || SaveGitIgnore();
        }
        finally
        {
            _fileOperationInProgress = false;
        }

        if (saved)
        {
            Close();
        }
    }

    private bool SaveGitIgnore()
    {
        if (!Save.IsEnabled || !HasUnsavedChanges() || ExcludeFile is null
            || (!_NO_TRANSLATE_GitIgnoreEdit.HasFileName && File.Exists(ExcludeFile)))
        {
            return false;
        }

        string editorText = _NO_TRANSLATE_GitIgnoreEdit.GetText();
        try
        {
            FileInfoExtensions
                .MakeFileTemporaryWritable(
                    ExcludeFile,
                    x =>
                    {
                        string fileContent = editorText;
                        if (!fileContent.EndsWith(Environment.NewLine))
                        {
                            fileContent += Environment.NewLine;
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(x)!);
                        File.WriteAllBytes(x, GitModule.SystemEncoding.GetBytes(fileContent));
                    });
            _originalGitIgnoreFileContent = editorText;
            return true;
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(this, _dialogModel.CannotAccessFile + Environment.NewLine + ex.Message,
                _dialogModel.CannotAccessFileCaption, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return false;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        FormGitIgnoreFormClosing(this, e);
        base.OnClosing(e);
    }

    // Avalonia exposes WindowClosingEventArgs at the original FormClosing event boundary.
    private void FormGitIgnoreFormClosing(object sender, WindowClosingEventArgs e)
    {
        if (_fileOperationInProgress)
        {
            e.Cancel = true;
            return;
        }

        _fileOperationInProgress = true;
        try
        {
            if (HasUnsavedChanges())
            {
                switch (MessageBoxes.Show(this, _dialogModel.SaveFileQuestion, _saveFileQuestionCaption.Text,
                                    WinFormsShims.MessageBoxButtons.YesNoCancel, WinFormsShims.MessageBoxIcon.Question))
                {
                    case WinFormsShims.DialogResult.Yes:
                        if (!SaveGitIgnore())
                        {
                            e.Cancel = true;
                        }

                        break;
                    case WinFormsShims.DialogResult.Cancel:
                        e.Cancel = true;
                        break;
                }
            }
        }
        finally
        {
            _fileOperationInProgress = false;
        }
    }

    private void FormGitIgnoreLoad(object sender, EventArgs e)
    {
        if (!Module.IsBareRepository())
        {
            return;
        }

        MessageBoxes.Show(this, _dialogModel.FileOnlyInWorkingDirSupported, _gitignoreOnlyInWorkingDirSupportedCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        Close();
    }

    private void AddDefaultClick(object sender, EventArgs e)
    {
        if (_fileOperationInProgress || !AddDefault.IsEnabled || (!_NO_TRANSLATE_GitIgnoreEdit.HasFileName && File.Exists(ExcludeFile)))
        {
            return;
        }

        string[] defaultIgnorePatterns = File.Exists(DefaultIgnorePatternsFile) ? File.ReadAllLines(DefaultIgnorePatternsFile) : DefaultIgnorePatterns;

        string currentFileContent = _NO_TRANSLATE_GitIgnoreEdit.GetText();
        string[] patternsToAdd = [.. defaultIgnorePatterns.Except(currentFileContent.Split([Environment.NewLine], StringSplitOptions.RemoveEmptyEntries))];
        if (patternsToAdd.Length == 0)
        {
            return;
        }

        // workaround to prevent GitIgnoreFileLoaded event handling (it causes wrong _originalGitIgnoreFileContent update)
        // TODO: implement in FileViewer separate events for loading text from file and for setting text directly via ViewText
        _NO_TRANSLATE_GitIgnoreEdit.InvokeAndForget(async () =>
            {
                _NO_TRANSLATE_GitIgnoreEdit.TextLoaded -= GitIgnoreFileLoaded;
                await _NO_TRANSLATE_GitIgnoreEdit.ViewTextAsync(
                    ExcludeFile,
                    $"{currentFileContent}{Environment.NewLine}{string.Join(Environment.NewLine, patternsToAdd)}{Environment.NewLine}");
                _NO_TRANSLATE_GitIgnoreEdit.TextLoaded += GitIgnoreFileLoaded;
            });
    }

    private void AddPattern_Click(object sender, EventArgs e)
    {
        if (_fileOperationInProgress)
        {
            return;
        }

        _fileOperationInProgress = true;
        try
        {
            // The native presenter can only reload the draft after the draft has been saved.
            if (HasUnsavedChanges() && !SaveGitIgnore())
            {
                return;
            }

            UICommands.StartAddToGitIgnoreDialog(this, _localExclude, "*.dll");
            LoadGitIgnore();
        }
        finally
        {
            _fileOperationInProgress = false;
        }
    }

    private bool HasUnsavedChanges()
    {
        return _originalGitIgnoreFileContent != _NO_TRANSLATE_GitIgnoreEdit.GetText();
    }

    private void GitIgnoreFileLoaded(object? sender, EventArgs e)
    {
        _originalGitIgnoreFileContent = _NO_TRANSLATE_GitIgnoreEdit.GetText();
        if (_NO_TRANSLATE_GitIgnoreEdit.HasFileName && File.Exists(ExcludeFile))
        {
            Save.IsEnabled = true;
            AddDefault.IsEnabled = true;
            _NO_TRANSLATE_GitIgnoreEdit.IsReadOnly = false;
        }
    }

    private void lnkGitIgnorePatterns_LinkClicked(object sender, EventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(@"https://github.com/github/gitignore");
    }

    private void lnkGitIgnoreGenerate_LinkClicked(object sender, EventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(@"https://www.gitignore.io/");
    }

    private void btnCancel_Click(object sender, EventArgs e)
    {
        Close();
    }
}
