using System.Xml;
using System.Xml.Serialization;
using GitCommands;
using GitUI.CommandsDialogs;
using GitUI.Editor;
using GitUI.LeftPanel;
using GitUI.ScriptsEngine;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Hotkey;

/// <summary>
///  Provides the ability to manage hotkeys settings.
/// </summary>
public interface IHotkeySettingsManager : IHotkeySettingsLoader
{
    /// <summary>
    ///  Generates the list of preset hotkeys.
    /// </summary>
    /// <returns>The list of preset hotkeys.</returns>
    IReadOnlyList<HotkeySettings> CreateDefaultSettings();

    /// <summary>
    ///  Determines whether the hotkey is already assigned.
    /// </summary>
    /// <returns><see langword="true"/> if the hotkey is available; otherwise, <see langword="false"/>.</returns>
    bool IsUniqueKey(WinFormsShims.Keys keyData);

    /// <summary>
    ///  Loads all preset and user-configured hotkeys.
    /// </summary>
    /// <returns>The union of preset and user-configured hotkeys.</returns>
    IReadOnlyList<HotkeySettings> LoadSettings();

    /// <summary>
    ///  Saves the user-configured hotkeys.
    /// </summary>
    /// <param name="settings">The user-configured hotkeys.</param>
    void SaveSettings(IEnumerable<HotkeySettings> settings);
}

internal sealed class HotkeySettingsManager : IHotkeySettingsManager
{
    private static readonly XmlSerializer _serializer = new(typeof(HotkeySettings[]), [typeof(HotkeyCommand)]);
    private readonly HashSet<WinFormsShims.Keys> _usedKeys = [];
    private readonly IScriptsManager _scriptsManager;

    public HotkeySettingsManager(IScriptsManager scriptsManager)
    {
        _scriptsManager = scriptsManager;
    }

    public bool IsUniqueKey(WinFormsShims.Keys keyData) => _usedKeys.Contains(keyData);

    public IReadOnlyList<HotkeySettings> LoadSettings()
    {
        // Get the default settings
        IReadOnlyList<HotkeySettings> defaultSettings = CreateDefaultSettings();
        HotkeySettings[]? loadedSettings = LoadSerializedSettings();

        MergeIntoDefaultSettings(defaultSettings, loadedSettings);

        return defaultSettings;
    }

    private void UpdateUsedKeys(IEnumerable<HotkeySettings> settings)
    {
        _usedKeys.Clear();

        foreach (HotkeySettings setting in settings)
        {
            if (setting.Commands is not null)
            {
                foreach (HotkeyCommand command in setting.Commands)
                {
                    _usedKeys.Add(command.KeyData);
                }
            }
        }
    }

    /// <summary>Serializes and saves the supplied settings.</summary>
    public void SaveSettings(IEnumerable<HotkeySettings> settings)
    {
        try
        {
            UpdateUsedKeys(settings);

            XmlWriterSettings xmlWriterSettings = new()
            {
                Indent = true,
            };
            using StringWriter writer = new();
            using XmlWriter xmlWriter = XmlWriter.Create(writer, xmlWriterSettings);

            _serializer.Serialize(xmlWriter, settings.ToArray());
            AppSettings.SerializedHotkeys.Value = writer.ToString();
        }
        catch
        {
            // ignore
        }
    }

    internal static void MergeIntoDefaultSettings(
        IEnumerable<HotkeySettings> defaultSettings,
        IEnumerable<HotkeySettings>? loadedSettings)
    {
        if (loadedSettings is null)
        {
            return;
        }

        Dictionary<string, HotkeyCommand> defaultCommands = [];

        FillDictionaryWithCommands();
        AssignHotkeysFromLoaded();

        void AssignHotkeysFromLoaded()
        {
            foreach (HotkeySettings setting in loadedSettings)
            {
                if (setting.Commands is not null && setting.Name is not null)
                {
                    foreach (HotkeyCommand command in setting.Commands)
                    {
                        string dictKey = CalcDictionaryKey(setting.Name, command.CommandCode);
                        if (defaultCommands.TryGetValue(dictKey, out HotkeyCommand? defaultCommand))
                        {
                            defaultCommand.KeyData = command.KeyData;
                        }
                    }
                }
            }
        }

        void FillDictionaryWithCommands()
        {
            foreach (HotkeySettings setting in defaultSettings)
            {
                if (setting.Commands is not null && setting.Name is not null)
                {
                    foreach (HotkeyCommand command in setting.Commands)
                    {
                        string dictKey = CalcDictionaryKey(setting.Name, command.CommandCode);
                        defaultCommands.Add(dictKey, command);
                    }
                }
            }
        }

        static string CalcDictionaryKey(string settingName, int commandCode) => settingName + ":" + commandCode;
    }

    private static HotkeySettings[]? LoadSerializedSettings()
    {
        if (!string.IsNullOrWhiteSpace(AppSettings.SerializedHotkeys.Value))
        {
            return LoadSerializedSettings(AppSettings.SerializedHotkeys.Value);
        }

        return null;
    }

    private static HotkeySettings[]? LoadSerializedSettings(string serializedHotkeys)
    {
        try
        {
            using StringReader reader = new(serializedHotkeys);
            return (HotkeySettings[]?)_serializer.Deserialize(reader);
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<HotkeySettings> CreateDefaultSettings()
        => CreateDefaultSettingsCore(_scriptsManager);

    internal static IReadOnlyList<HotkeySettings> CreateDefaultSettingsCore(IScriptsManager? scriptsManager)
    {
        const WinFormsShims.Keys OpenWithDifftoolHotkey = WinFormsShims.Keys.F3;
        const WinFormsShims.Keys OpenWithDifftoolFirstToLocalHotkey = WinFormsShims.Keys.Alt | WinFormsShims.Keys.F3;
        const WinFormsShims.Keys OpenWithDifftoolSelectedToLocalHotkey = WinFormsShims.Keys.Shift | WinFormsShims.Keys.Alt | WinFormsShims.Keys.F3;
        const WinFormsShims.Keys OpenAsTempFileHotkey = WinFormsShims.Keys.Control | WinFormsShims.Keys.F3;
        const WinFormsShims.Keys OpenAsTempFileWithHotkey = WinFormsShims.Keys.Shift | WinFormsShims.Keys.Control | WinFormsShims.Keys.F3;
        const WinFormsShims.Keys EditFileHotkey = WinFormsShims.Keys.F4;

        HotkeyCommand Hk<TCommand>(TCommand command, WinFormsShims.Keys key)
            where TCommand : struct, Enum
            => new(Convert.ToInt32(command), command.ToString()) { KeyData = key };

        return
        [
            new HotkeySettings(
                FormCommit.HotkeySettingsName,
                Hk(FormCommit.Command.AddSelectionToCommitMessage, WinFormsShims.Keys.C),
                Hk(FormCommit.Command.ConventionalCommit_PrefixMessage, WinFormsShims.Keys.Control | WinFormsShims.Keys.T),
                Hk(FormCommit.Command.ConventionalCommit_PrefixMessageWithScope, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.T),
                Hk(FormCommit.Command.CreateBranch, WinFormsShims.Keys.Control | WinFormsShims.Keys.B),
                Hk(FormCommit.Command.FocusUnstagedFiles, WinFormsShims.Keys.Control | WinFormsShims.Keys.D1),
                Hk(FormCommit.Command.FocusSelectedDiff, WinFormsShims.Keys.Control | WinFormsShims.Keys.D2),
                Hk(FormCommit.Command.FocusStagedFiles, WinFormsShims.Keys.Control | WinFormsShims.Keys.D3),
                Hk(FormCommit.Command.FocusCommitMessage, WinFormsShims.Keys.Control | WinFormsShims.Keys.D4),
                Hk(FormCommit.Command.OpenWithDifftool, OpenWithDifftoolHotkey),
                Hk(FormCommit.Command.Refresh, WinFormsShims.Keys.F5),
                Hk(FormCommit.Command.SelectNext, WinFormsShims.Keys.Control | WinFormsShims.Keys.N),
                Hk(FormCommit.Command.SelectNext_AlternativeHotkey1, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Down),
                Hk(FormCommit.Command.SelectNext_AlternativeHotkey2, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Right),
                Hk(FormCommit.Command.SelectPrevious, WinFormsShims.Keys.Control | WinFormsShims.Keys.P),
                Hk(FormCommit.Command.SelectPrevious_AlternativeHotkey1, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Up),
                Hk(FormCommit.Command.SelectPrevious_AlternativeHotkey2, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Left),
                Hk(FormCommit.Command.StageAll, WinFormsShims.Keys.Control | WinFormsShims.Keys.S),
                Hk(FormCommit.Command.ToggleSelectionFilter, WinFormsShims.Keys.Control | WinFormsShims.Keys.F)),
            new HotkeySettings(
                FormBrowse.HotkeySettingsName,
                Hk(FormBrowse.Command.AddNotes, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.N),
                Hk(FormBrowse.Command.CheckoutBranch, WinFormsShims.Keys.Control | WinFormsShims.Keys.OemPeriod),
                Hk(FormBrowse.Command.CloseRepository, WinFormsShims.Keys.Control | WinFormsShims.Keys.W),
                Hk(FormBrowse.Command.Commit, WinFormsShims.Keys.Control | WinFormsShims.Keys.Space),
                Hk(FormBrowse.Command.CreateBranch, WinFormsShims.Keys.Control | WinFormsShims.Keys.B),
                Hk(FormBrowse.Command.CreateTag, WinFormsShims.Keys.Control | WinFormsShims.Keys.T),
                Hk(FormBrowse.Command.EditFile, EditFileHotkey),
                Hk(FormBrowse.Command.FindFileInSelectedCommit, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.F),
                Hk(FormBrowse.Command.FocusLeftPanel, WinFormsShims.Keys.Control | WinFormsShims.Keys.D0),
                Hk(FormBrowse.Command.FocusRevisionGrid, WinFormsShims.Keys.Control | WinFormsShims.Keys.D1),
                Hk(FormBrowse.Command.FocusCommitInfo, WinFormsShims.Keys.Control | WinFormsShims.Keys.D2),
                Hk(FormBrowse.Command.FocusDiff, WinFormsShims.Keys.Control | WinFormsShims.Keys.D3),
                Hk(FormBrowse.Command.FocusFileTree, WinFormsShims.Keys.Control | WinFormsShims.Keys.D4),
                Hk(FormBrowse.Command.FocusGpgInfo, WinFormsShims.Keys.Control | WinFormsShims.Keys.D5),
                Hk(FormBrowse.Command.FocusGitConsole, WinFormsShims.Keys.Control | WinFormsShims.Keys.D6),
                Hk(FormBrowse.Command.FocusBuildServerStatus, WinFormsShims.Keys.Control | WinFormsShims.Keys.D7),
                Hk(FormBrowse.Command.FocusOutputHistoryAndToggleIfPanel, WinFormsShims.Keys.Control | WinFormsShims.Keys.D9),
                Hk(FormBrowse.Command.FocusNextTab, WinFormsShims.Keys.Control | WinFormsShims.Keys.Tab),
                Hk(FormBrowse.Command.FocusPrevTab, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.Tab),
                Hk(FormBrowse.Command.FocusFilter, WinFormsShims.Keys.Control | WinFormsShims.Keys.E),
                Hk(FormBrowse.Command.GitBash, WinFormsShims.Keys.Control | WinFormsShims.Keys.G),
                Hk(FormBrowse.Command.GitGui, WinFormsShims.Keys.None),
                Hk(FormBrowse.Command.GitGitK, WinFormsShims.Keys.None),
                Hk(FormBrowse.Command.GoToChild, WinFormsShims.Keys.Control | WinFormsShims.Keys.N),
                Hk(FormBrowse.Command.GoToParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.P),
                Hk(FormBrowse.Command.GoToSubmodule, WinFormsShims.Keys.None),
                Hk(FormBrowse.Command.GoToSuperproject, WinFormsShims.Keys.None),
                Hk(FormBrowse.Command.ManageWorkTrees, WinFormsShims.Keys.Control | WinFormsShims.Keys.Alt | WinFormsShims.Keys.W),
                Hk(FormBrowse.Command.MergeBranches, WinFormsShims.Keys.Control | WinFormsShims.Keys.M),
                Hk(FormBrowse.Command.OpenAsTempFile, OpenAsTempFileHotkey),
                Hk(FormBrowse.Command.OpenAsTempFileWith, OpenAsTempFileWithHotkey),
                Hk(FormBrowse.Command.OpenCommitsWithDifftool, WinFormsShims.Keys.None),
                Hk(FormBrowse.Command.OpenRepo, WinFormsShims.Keys.Control | WinFormsShims.Keys.O),
                Hk(FormBrowse.Command.OpenSettings, WinFormsShims.Keys.Control | WinFormsShims.Keys.Oemcomma),
                Hk(FormBrowse.Command.OpenWithDifftool, OpenWithDifftoolHotkey),
                Hk(FormBrowse.Command.OpenWithDifftoolFirstToLocal, OpenWithDifftoolFirstToLocalHotkey),
                Hk(FormBrowse.Command.OpenWithDifftoolSelectedToLocal, OpenWithDifftoolSelectedToLocalHotkey),
                Hk(FormBrowse.Command.PullOrFetch, WinFormsShims.Keys.Control | WinFormsShims.Keys.Down),
                Hk(FormBrowse.Command.Push, WinFormsShims.Keys.Control | WinFormsShims.Keys.Up),
                Hk(FormBrowse.Command.QuickFetch, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.Down),
                Hk(FormBrowse.Command.QuickPull, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.P),
                Hk(FormBrowse.Command.QuickPullOrFetch, WinFormsShims.Keys.F8),
                Hk(FormBrowse.Command.QuickPush, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.Up),
                Hk(FormBrowse.Command.Rebase, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.E),
                Hk(FormBrowse.Command.Stash, WinFormsShims.Keys.Control | WinFormsShims.Keys.Alt | WinFormsShims.Keys.Up),
                Hk(FormBrowse.Command.StashPop, WinFormsShims.Keys.Control | WinFormsShims.Keys.Alt | WinFormsShims.Keys.Down),
                Hk(FormBrowse.Command.StashStaged, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.Alt | WinFormsShims.Keys.Up),
                Hk(FormBrowse.Command.ToggleBetweenArtificialAndHeadCommits, WinFormsShims.Keys.Control | WinFormsShims.Keys.OemBackslash),
                Hk(FormBrowse.Command.ToggleLeftPanel, WinFormsShims.Keys.Control | WinFormsShims.Keys.Alt | WinFormsShims.Keys.C)),
            new HotkeySettings(
                RepoObjectsTree.HotkeySettingsName,
                Hk(RepoObjectsTree.Command.Delete, WinFormsShims.Keys.Delete),
                Hk(RepoObjectsTree.Command.MultiSelect, WinFormsShims.Keys.Control | WinFormsShims.Keys.Space),
                Hk(RepoObjectsTree.Command.MultiSelectWithChildren, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.Space),
                Hk(RepoObjectsTree.Command.Rename, WinFormsShims.Keys.F2),
                Hk(RepoObjectsTree.Command.Search, WinFormsShims.Keys.F3)),
            new HotkeySettings(
                RevisionGridControl.HotkeySettingsName,
                Hk(RevisionGridControl.Command.CompareSelectedCommits, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.CompareToBase, WinFormsShims.Keys.Control | WinFormsShims.Keys.R),
                Hk(RevisionGridControl.Command.CompareToBranch, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.CompareToCurrentBranch, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.CompareToWorkingDirectory, WinFormsShims.Keys.Control | WinFormsShims.Keys.D),
                Hk(RevisionGridControl.Command.CreateAmendCommit, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.CreateFixupCommit, WinFormsShims.Keys.Control | WinFormsShims.Keys.X),
                Hk(RevisionGridControl.Command.CreateSquashCommit, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.X),
                Hk(RevisionGridControl.Command.DeleteRef, WinFormsShims.Keys.Delete),
                Hk(RevisionGridControl.Command.GoToChild, WinFormsShims.Keys.Control | WinFormsShims.Keys.N),
                Hk(RevisionGridControl.Command.GoToCommit, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.G),
                Hk(RevisionGridControl.Command.GoToFirstParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.Left),
                Hk(RevisionGridControl.Command.GoToLastParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.Right),
                Hk(RevisionGridControl.Command.GoToMergeBase, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.K),
                Hk(RevisionGridControl.Command.GoToParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.P),
                Hk(RevisionGridControl.Command.NavigateBackward, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Left),
                Hk(RevisionGridControl.Command.NavigateBackward_AlternativeHotkey, WinFormsShims.Keys.BrowserBack),
                Hk(RevisionGridControl.Command.NavigateForward, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Right),
                Hk(RevisionGridControl.Command.NavigateForward_AlternativeHotkey, WinFormsShims.Keys.BrowserForward),
                Hk(RevisionGridControl.Command.NextQuickSearch, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Down),
                Hk(RevisionGridControl.Command.OpenCommitsWithDifftool, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.PrevQuickSearch, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Up),
                Hk(RevisionGridControl.Command.RenameRef, WinFormsShims.Keys.F2),
                Hk(RevisionGridControl.Command.ResetRevisionPathFilter, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.H),
                Hk(RevisionGridControl.Command.ResetRevisionFilter, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.I),
                Hk(RevisionGridControl.Command.RevisionFilter, WinFormsShims.Keys.Control | WinFormsShims.Keys.I),
                Hk(RevisionGridControl.Command.SelectAsBaseToCompare, WinFormsShims.Keys.Control | WinFormsShims.Keys.L),
                Hk(RevisionGridControl.Command.SelectCurrentRevision, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.C),
                Hk(RevisionGridControl.Command.SelectNextForkPointAsDiffBase, WinFormsShims.Keys.Control | WinFormsShims.Keys.K),
                Hk(RevisionGridControl.Command.ShowAllBranches, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.A),
                Hk(RevisionGridControl.Command.ShowCurrentBranchOnly, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.U),
                Hk(RevisionGridControl.Command.ShowFilteredBranches, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.T),
                Hk(RevisionGridControl.Command.ShowFirstParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.S),
                Hk(RevisionGridControl.Command.ShowReflogReferences, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.L),
                Hk(RevisionGridControl.Command.ShowRemoteBranches, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.R),
                Hk(RevisionGridControl.Command.ToggleAuthorDateCommitDate, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleBetweenArtificialAndHeadCommits, WinFormsShims.Keys.Control | WinFormsShims.Keys.OemBackslash),
                Hk(RevisionGridControl.Command.ToggleDrawNonRelativesGray, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleHighlightSelectedBranch, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.B),
                Hk(RevisionGridControl.Command.ToggleOrderRevisionsByDate, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleRevisionGraph, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleShowGitNotes, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleShowGitNotesColumn, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleHideMergeCommits, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.M),
                Hk(RevisionGridControl.Command.ToggleShowRelativeDate, WinFormsShims.Keys.None),
                Hk(RevisionGridControl.Command.ToggleShowTags, WinFormsShims.Keys.Control | WinFormsShims.Keys.Alt | WinFormsShims.Keys.T)),
            new HotkeySettings(
                FileViewer.HotkeySettingsName,
                Hk(FileViewer.Command.Find, WinFormsShims.Keys.Control | WinFormsShims.Keys.F),
                Hk(FileViewer.Command.Replace, WinFormsShims.Keys.Control | WinFormsShims.Keys.H),
                Hk(FileViewer.Command.FindNextOrOpenWithDifftool, OpenWithDifftoolHotkey),
                Hk(FileViewer.Command.FindPrevious, WinFormsShims.Keys.Shift | OpenWithDifftoolHotkey),
                Hk(FileViewer.Command.GoToLine, WinFormsShims.Keys.Control | WinFormsShims.Keys.G),
                Hk(FileViewer.Command.IncreaseNumberOfVisibleLines, WinFormsShims.Keys.Control | WinFormsShims.Keys.Oemplus),
                Hk(FileViewer.Command.DecreaseNumberOfVisibleLines, WinFormsShims.Keys.Control | WinFormsShims.Keys.OemMinus),
                Hk(FileViewer.Command.NextChange, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Down),
                Hk(FileViewer.Command.PreviousChange, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Up),
                Hk(FileViewer.Command.ShowEntireFile, WinFormsShims.Keys.Control | WinFormsShims.Keys.E),
                Hk(FileViewer.Command.ShowSyntaxHighlighting, WinFormsShims.Keys.X),
                Hk(FileViewer.Command.ShowGitWordColoring, WinFormsShims.Keys.Control | WinFormsShims.Keys.D),
                Hk(FileViewer.Command.ShowDifftastic, WinFormsShims.Keys.Control | WinFormsShims.Keys.T),
                Hk(FileViewer.Command.TreatFileAsText, WinFormsShims.Keys.None),
                Hk(FileViewer.Command.NextOccurrence, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Right),
                Hk(FileViewer.Command.PreviousOccurrence, WinFormsShims.Keys.Alt | WinFormsShims.Keys.Left),
                Hk(FileViewer.Command.StageLines, WinFormsShims.Keys.S),
                Hk(FileViewer.Command.UnstageLines, WinFormsShims.Keys.U),
                Hk(FileViewer.Command.ResetLines, WinFormsShims.Keys.R),
                Hk(FileViewer.Command.StageHunk, WinFormsShims.Keys.Shift | WinFormsShims.Keys.S),
                Hk(FileViewer.Command.UnstageHunk, WinFormsShims.Keys.Shift | WinFormsShims.Keys.U),
                Hk(FileViewer.Command.ResetHunk, WinFormsShims.Keys.Shift | WinFormsShims.Keys.R),
                Hk(FileViewer.Command.IgnoreAllWhitespace, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.W)),
            new HotkeySettings(
                FormResolveConflicts.HotkeySettingsName,
                Hk(FormResolveConflicts.Commands.ChooseBase, WinFormsShims.Keys.B),
                Hk(FormResolveConflicts.Commands.ChooseLocal, WinFormsShims.Keys.L),
                Hk(FormResolveConflicts.Commands.ChooseRemote, WinFormsShims.Keys.R),
                Hk(FormResolveConflicts.Commands.Merge, WinFormsShims.Keys.M),
                Hk(FormResolveConflicts.Commands.Rescan, WinFormsShims.Keys.F5)),
            new HotkeySettings(
                RevisionDiffControl.HotkeySettingsName,
                Hk(RevisionDiffControl.Command.AddFileToGitIgnore, WinFormsShims.Keys.None),
                Hk(RevisionDiffControl.Command.Blame, WinFormsShims.Keys.B),
                Hk(RevisionDiffControl.Command.DeleteSelectedFiles, WinFormsShims.Keys.Delete),
                Hk(RevisionDiffControl.Command.EditFile, WinFormsShims.Keys.F4),
                Hk(RevisionDiffControl.Command.FilterFileInGrid, WinFormsShims.Keys.F),
                Hk(RevisionDiffControl.Command.FindFile, WinFormsShims.Keys.None),
                Hk(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_DiffTab, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.F),
                Hk(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_FileTreeTab, WinFormsShims.Keys.None),
                Hk(RevisionDiffControl.Command.GoToFirstParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.Left),
                Hk(RevisionDiffControl.Command.GoToLastParent, WinFormsShims.Keys.Control | WinFormsShims.Keys.Right),
                Hk(RevisionDiffControl.Command.OpenAsTempFile, WinFormsShims.Keys.Control | WinFormsShims.Keys.F3),
                Hk(RevisionDiffControl.Command.OpenAsTempFileWith, WinFormsShims.Keys.Shift | WinFormsShims.Keys.Control | WinFormsShims.Keys.F3),
                Hk(RevisionDiffControl.Command.OpenInVisualStudio, WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.S),
                Hk(RevisionDiffControl.Command.OpenWithDifftool, WinFormsShims.Keys.F3),
                Hk(RevisionDiffControl.Command.OpenWithDifftoolFirstToLocal, WinFormsShims.Keys.Alt | WinFormsShims.Keys.F3),
                Hk(RevisionDiffControl.Command.OpenWithDifftoolSelectedToLocal, WinFormsShims.Keys.Shift | WinFormsShims.Keys.Alt | WinFormsShims.Keys.F3),
                Hk(RevisionDiffControl.Command.OpenWorkingDirectoryFile, WinFormsShims.Keys.Shift | WinFormsShims.Keys.F4),
                Hk(RevisionDiffControl.Command.OpenWorkingDirectoryFileWith, WinFormsShims.Keys.Shift | WinFormsShims.Keys.Control | WinFormsShims.Keys.F4),
                Hk(RevisionDiffControl.Command.RenameMove, WinFormsShims.Keys.F2),
                Hk(RevisionDiffControl.Command.ResetSelectedFiles, WinFormsShims.Keys.R),
                Hk(RevisionDiffControl.Command.SelectFirstGroupChanges, WinFormsShims.Keys.Control | WinFormsShims.Keys.A),
                Hk(RevisionDiffControl.Command.ShowFileTree, WinFormsShims.Keys.T),
                Hk(RevisionDiffControl.Command.ShowHistory, WinFormsShims.Keys.H),
                Hk(RevisionDiffControl.Command.StageSelectedFile, WinFormsShims.Keys.S),
                Hk(RevisionDiffControl.Command.UnStageSelectedFile, WinFormsShims.Keys.U)),
            new HotkeySettings(
                FormStash.HotkeySettingsName,
                Hk(FormStash.Command.NextStash, WinFormsShims.Keys.Control | WinFormsShims.Keys.N),
                Hk(FormStash.Command.PreviousStash, WinFormsShims.Keys.Control | WinFormsShims.Keys.P),
                Hk(FormStash.Command.Refresh, WinFormsShims.Keys.F5)),
            new HotkeySettings(
                FormSettings.HotkeySettingsName,
                LoadScriptHotkeys()),
        ];

        HotkeyCommand[] LoadScriptHotkeys()
        {
            /* define unusable int for identifying a shortcut for a custom script is pressed
             * all integers above 9000 represent a script hotkey
             * these integers are never matched in the 'switch' routine on a form and
             * therefore execute the 'default' action
             */
            return scriptsManager is null
                ? []
                : [.. scriptsManager.GetScripts()
                    .Where(script => !string.IsNullOrEmpty(script.Name))
                    .Select(script => new HotkeyCommand(script.HotkeyCommandIdentifier, script.GetDisplayName())
                    {
                        KeyData = WinFormsShims.Keys.None,
                    })];
        }
    }

    IReadOnlyList<HotkeyCommand> IHotkeySettingsLoader.LoadHotkeys(string hotkeySettingsName)
    {
        HotkeySettings settings = new();
        HotkeySettings scriptKeys = new();
        IReadOnlyList<HotkeySettings> allSettings = LoadSettings();

        UpdateUsedKeys(allSettings);

        foreach (HotkeySettings setting in allSettings)
        {
            if (setting.Name == hotkeySettingsName)
            {
                settings = setting;
            }

            if (setting.Name == FormSettings.HotkeySettingsName)
            {
                scriptKeys = setting;
            }
        }

        // append general hotkeys to every form
        if (settings.Commands is null || scriptKeys.Commands is null || ReferenceEquals(settings, scriptKeys))
        {
            return settings.Commands ?? [];
        }

        HotkeyCommand[] allKeys = new HotkeyCommand[settings.Commands.Length + scriptKeys.Commands.Length];
        settings.Commands.CopyTo(allKeys, 0);
        scriptKeys.Commands.CopyTo(allKeys, settings.Commands.Length);

        return allKeys;
    }
}
