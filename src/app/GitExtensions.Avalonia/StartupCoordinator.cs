using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitUI;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensions;

internal sealed class StartupCoordinator
{
    private readonly Func<bool> _solveGitCommand;
    private readonly Func<CommonLogic, bool> _autoSolve;
    private readonly Func<CommonLogic, bool> _checkSettings;
    private readonly Func<IGitUICommands, SettingsPageReference, bool> _showSettings;
    private readonly Func<Func<bool>, bool> _locateMissingGit;

    internal StartupCoordinator(IServiceProvider services, Func<Func<bool>, bool> locateMissingGit)
        : this(
            () => CheckSettingsLogic.SolveGitCommand(),
            commonLogic => new CheckSettingsLogic(commonLogic).AutoSolveAllSettings(),
            commonLogic => CheckSettings(commonLogic, services),
            (commands, page) => commands.StartSettingsDialog(owner: null, page),
            locateMissingGit)
    {
    }

    internal StartupCoordinator(
        Func<bool> solveGitCommand,
        Func<CommonLogic, bool> autoSolve,
        Func<CommonLogic, bool> checkSettings,
        Func<IGitUICommands, SettingsPageReference, bool> showSettings,
        Func<Func<bool>, bool> locateMissingGit)
    {
        _solveGitCommand = solveGitCommand;
        _autoSolve = autoSolve;
        _checkSettings = checkSettings;
        _showSettings = showSettings;
        _locateMissingGit = locateMissingGit;
    }

    internal bool EnsurePrerequisites(IGitUICommands commands, IReadOnlyList<string> args)
    {
        // Ensure we can find the git command to execute,
        // unless we are being instructed to uninstall,
        // and run the full checks only if AppSettings.CheckSettings is true.
        if (args.Count >= 2 && args[1] == "uninstall")
        {
            return true;
        }

        if (!_solveGitCommand() && !_locateMissingGit(_solveGitCommand))
        {
            return false;
        }

        using CommonLogic commonLogic = new(commands.Module);
        if (!AppSettings.CheckSettings)
        {
            CheckSettingsLogic.SolveEditor(commonLogic);
            return true;
        }

        if (_checkSettings(commonLogic))
        {
            return true;
        }

        if (_autoSolve(commonLogic) && _checkSettings(commonLogic))
        {
            return true;
        }

        _showSettings(commands, ChecklistSettingsPage.GetPageReference());
        return _solveGitCommand();
    }

    private static bool CheckSettings(CommonLogic commonLogic, IServiceProvider services)
    {
        CheckSettingsLogic checkSettingsLogic = new(commonLogic);
        SettingsPageHostMock pageHost = new(checkSettingsLogic);
        ChecklistSettingsPage page = SettingsPageBase.Create<ChecklistSettingsPage>(
            pageHost,
            services);
        return page.CheckSettings();
    }
}
