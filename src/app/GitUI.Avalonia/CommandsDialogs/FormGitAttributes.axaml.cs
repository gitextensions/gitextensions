using System.Diagnostics;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public partial class FormGitAttributes : GitModuleForm
{
    private readonly TranslationString _noWorkingDir =
        new(".gitattributes is only supported when there is a working directory.");
    private readonly TranslationString _noWorkingDirCaption =
        new("No working directory");

    private readonly TranslationString _cannotAccessGitattributes =
        new("Failed to save .gitattributes." + Environment.NewLine + "Check if file is accessible.");
    private readonly TranslationString _cannotAccessGitattributesCaption =
        new("Failed to save .gitattributes");

    private readonly TranslationString _saveFileQuestion =
        new("Save changes to .gitattributes?");
    private readonly TranslationString _saveFileQuestionCaption =
        new("Save changes?");

    public string GitAttributesFile = string.Empty;
    private readonly IFullPathResolver _fullPathResolver = null!;

    // The native confirmation and write-error dialogs can dispatch another file action.
    private bool _fileOperationInProgress;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormGitAttributes()
    {
        InitializeComponent();
        WinFormsAutoSizeTextBlock.Attach(label1, includePadding: true, singleLine: false);
        Save.Click += SaveClick;
        InitializeComplete();
    }

    public FormGitAttributes(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WinFormsAutoSizeTextBlock.Attach(label1, includePadding: true, singleLine: false);
        _NO_TRANSLATE_GitAttributesText.IsReadOnly = false;
        Save.Click += SaveClick;
        InitializeComplete();
        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        _NO_TRANSLATE_GitAttributesText.TextLoaded += GitAttributesFileLoaded;
        LoadFile();
        FormGitAttributesLoad(this, e);
    }

    private void LoadFile()
    {
        try
        {
            string? path = _fullPathResolver.Resolve(".gitattributes");
            if (File.Exists(path))
            {
                // The native viewer can publish an unnamed preview before loading this file.
                Save.IsEnabled = false;
                _NO_TRANSLATE_GitAttributesText.IsReadOnly = true;
                _ = _NO_TRANSLATE_GitAttributesText.ViewFileAsync(path);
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
            saved = SaveFile();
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

    private bool SaveFile()
    {
        if (!Save.IsEnabled)
        {
            return false;
        }

        string editorText = _NO_TRANSLATE_GitAttributesText.GetText();
        try
        {
            FileInfoExtensions
                .MakeFileTemporaryWritable(
                    _fullPathResolver.Resolve(".gitattributes")!, // catch NRE below
                    x =>
                    {
                        string fileContent = editorText;
                        if (!fileContent.EndsWith(Environment.NewLine))
                        {
                            fileContent += Environment.NewLine;
                        }

                        File.WriteAllBytes(x, GitModule.SystemEncoding.GetBytes(fileContent));
                    });

            GitAttributesFile = editorText;
            return true;
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(this, _cannotAccessGitattributes.Text + Environment.NewLine + ex.Message,
                _cannotAccessGitattributesCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return false;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        FormGitAttributesClosing(this, e);
        base.OnClosing(e);
    }

    // Avalonia exposes WindowClosingEventArgs at the original FormClosing event boundary.
    private void FormGitAttributesClosing(object sender, WindowClosingEventArgs e)
    {
        if (_fileOperationInProgress)
        {
            e.Cancel = true;
            return;
        }

        _fileOperationInProgress = true;
        try
        {
            bool needToClose = false;

            if (!IsFileUpToDate())
            {
                switch (MessageBoxes.Show(this, _saveFileQuestion.Text, _saveFileQuestionCaption.Text, WinFormsShims.MessageBoxButtons.YesNoCancel, WinFormsShims.MessageBoxIcon.Question))
                {
                    case WinFormsShims.DialogResult.Yes:
                        if (SaveFile())
                        {
                            needToClose = true;
                        }

                        break;
                    case WinFormsShims.DialogResult.No:
                        needToClose = true;
                        break;
                }
            }
            else
            {
                needToClose = true;
            }

            if (!needToClose)
            {
                e.Cancel = true;
            }
        }
        finally
        {
            _fileOperationInProgress = false;
        }
    }

    private void FormGitAttributesLoad(object sender, EventArgs e)
    {
        if (!Module.IsBareRepository())
        {
            return;
        }

        MessageBoxes.Show(this, _noWorkingDir.Text, _noWorkingDirCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        Close();
    }

    private bool IsFileUpToDate()
    {
        return GitAttributesFile == _NO_TRANSLATE_GitAttributesText.GetText();
    }

    private void GitAttributesFileLoaded(object? sender, EventArgs e)
    {
        GitAttributesFile = _NO_TRANSLATE_GitAttributesText.GetText();
        if (_NO_TRANSLATE_GitAttributesText.HasFileName && File.Exists(_fullPathResolver.Resolve(".gitattributes")))
        {
            Save.IsEnabled = true;
            _NO_TRANSLATE_GitAttributesText.IsReadOnly = false;
        }
    }
}
