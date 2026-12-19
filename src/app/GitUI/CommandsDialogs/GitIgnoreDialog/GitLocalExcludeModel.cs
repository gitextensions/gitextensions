using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using ResourceManager;

namespace GitUI.CommandsDialogs.GitIgnoreDialog;

public class GitLocalExcludeModel : Translate, IGitIgnoreDialogModel
{
    private readonly TranslationString _editLocalExcludeTitle =
        new("Edit .git/info/exclude");

    private readonly TranslationString _localExcludeOnlyInWorkingDirSupported =
        new(".git/info/exclude is only supported when there is a working directory.");

    private readonly TranslationString _cannotAccessLocalExclude =
        new("Failed to save .git/info/exclude." + Environment.NewLine +
                              "Check if file is accessible.");

    private readonly TranslationString _cannotAccessLocalExcludeCaption =
        new("Failed to save .git/info/exclude");

    private readonly TranslationString _saveFileQuestion =
        new("Save changes to .git/info/exclude?");

    private readonly ICurrentGitModuleProvider _moduleProvider;

    /// <summary>
    ///  Creates the editor model for the selected repository's Git-internal exclude file.
    /// </summary>
    public GitLocalExcludeModel(ICurrentGitModuleProvider moduleProvider)
    {
        _moduleProvider = moduleProvider;

        Translator.Translate(this, AppSettings.CurrentTranslation);
    }

    public string FormCaption => _editLocalExcludeTitle.Text;

    public string ExcludeFile => Path.Join(_moduleProvider.Get().ResolveGitInternalPath("info"), "exclude");

    public string FileOnlyInWorkingDirSupported => _localExcludeOnlyInWorkingDirSupported.Text;

    public string CannotAccessFile => _cannotAccessLocalExclude.Text;

    public string CannotAccessFileCaption => _cannotAccessLocalExcludeCaption.Text;

    public string SaveFileQuestion => _saveFileQuestion.Text;
}
