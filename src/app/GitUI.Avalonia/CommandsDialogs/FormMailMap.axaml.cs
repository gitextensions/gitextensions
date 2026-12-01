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

public partial class FormMailMap : GitModuleForm
{
    private readonly TranslationString _mailmapOnlyInWorkingDirSupported =
        new(".mailmap is only supported when there is a working directory.");
    private readonly TranslationString _mailmapOnlyInWorkingDirSupportedCaption =
        new("No working directory");

    private readonly TranslationString _cannotAccessMailmap =
        new("Failed to save .mailmap." + Environment.NewLine + "Check if file is accessible.");
    private readonly TranslationString _cannotAccessMailmapCaption =
        new("Failed to save .mailmap");

    private readonly TranslationString _saveFileQuestion =
        new("Save changes to .mailmap?");
    private readonly TranslationString _saveFileQuestionCaption =
        new("Save changes?");

    public string MailMapFile = string.Empty;
    private readonly IFullPathResolver _fullPathResolver = null!;

    // The native confirmation and write-error dialogs can dispatch another file action.
    private bool _fileOperationInProgress;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormMailMap()
    {
        InitializeComponent();
        WinFormsAutoSizeTextBlock.Attach(label1, includePadding: true, singleLine: false);
        Save.Click += SaveClick;
        InitializeComplete();
    }

    public FormMailMap(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WinFormsAutoSizeTextBlock.Attach(label1, includePadding: true, singleLine: false);
        _NO_TRANSLATE_MailMapText.IsReadOnly = false;
        Save.Click += SaveClick;
        InitializeComplete();
        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        _NO_TRANSLATE_MailMapText.TextLoaded += MailMapFileLoaded;
        LoadFile();
        FormMailMapLoad(this, e);
    }

    private void LoadFile()
    {
        try
        {
            string? path = _fullPathResolver.Resolve(".mailmap");
            if (File.Exists(path))
            {
                // The native viewer can publish an unnamed preview before loading this file.
                Save.IsEnabled = false;
                _NO_TRANSLATE_MailMapText.IsReadOnly = true;
                _ = _NO_TRANSLATE_MailMapText.ViewFileAsync(path);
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

        string editorText = _NO_TRANSLATE_MailMapText.GetText();
        try
        {
            string? fileName = _fullPathResolver.Resolve(".mailmap");

            FileInfoExtensions
                .MakeFileTemporaryWritable(
                    fileName!, // catch NRE below
                    x =>
                    {
                        string fileContent = editorText;
                        if (!fileContent.EndsWith(Environment.NewLine))
                        {
                            fileContent += Environment.NewLine;
                        }

                        File.WriteAllBytes(x, GitModule.SystemEncoding.GetBytes(fileContent));
                    });

            MailMapFile = editorText;
            UICommands.RepoChangedNotifier.Notify();

            return true;
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(this, _cannotAccessMailmap.Text + Environment.NewLine + ex.Message,
                _cannotAccessMailmapCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return false;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        FormMailMapFormClosing(this, e);
        base.OnClosing(e);
    }

    // Avalonia exposes WindowClosingEventArgs at the original FormClosing event boundary.
    private void FormMailMapFormClosing(object sender, WindowClosingEventArgs e)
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

    private void FormMailMapLoad(object sender, EventArgs e)
    {
        if (!Module.IsBareRepository())
        {
            return;
        }

        MessageBoxes.Show(this, _mailmapOnlyInWorkingDirSupported.Text, _mailmapOnlyInWorkingDirSupportedCaption.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        Close();
    }

    private bool IsFileUpToDate()
    {
        return MailMapFile == _NO_TRANSLATE_MailMapText.GetText();
    }

    private void MailMapFileLoaded(object? sender, EventArgs e)
    {
        MailMapFile = _NO_TRANSLATE_MailMapText.GetText();
        if (_NO_TRANSLATE_MailMapText.HasFileName && File.Exists(_fullPathResolver.Resolve(".mailmap")))
        {
            Save.IsEnabled = true;
            _NO_TRANSLATE_MailMapText.IsReadOnly = false;
        }
    }
}
