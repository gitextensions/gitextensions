using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Compat;
using GitUI.Properties;

namespace GitUI.CommandsDialogs;

partial class FormBrowse
{
    // This file is dedicated to init logic for FormBrowse revisiong grid control

    private void InitRevisionGrid(ObjectId selectedId, ObjectId firstId, bool isFileHistoryMode)
    {
        // Avalonia lists consume Ctrl+A before the form receives the bubbling key event.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control && ProcessHotkey(KeysMapper.ToKeys(e)))
            {
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        RevisionGrid.ArtificialChanged += (_, _) => RefreshGitStatusMonitor();

        RevisionGrid.IndexWatcher.Changed += (_, _) =>
        {
            // Evaluate the state on the UI thread, not when the notification was raised:
            // A notification from the thread pool can be applied after an inline Reset() by the refresh.
            Dispatcher.UIThread.Post(() =>
            {
                if (_loadOperationsCancellationTokenSource.IsCancellationRequested)
                {
                    return;
                }

                ((Image)RefreshButton.Content!).Source =
                    RevisionGrid.IndexWatcher.IndexChanged && AppSettings.ShowGitStatusInBrowseToolbar && Module.IsValidGitWorkingDir()
                        ? Images.ReloadRevisionsDirty
                        : Images.ReloadRevisions;
            });
        };

        RevisionGrid.MenuCommands.MenuChanged += (sender, e) => _formBrowseMenus?.OnMenuCommandsPropertyChanged();

        RevisionGrid.FilterChanged += (sender, e) =>
        {
            Title = _appTitleGenerator!.Generate(Module.WorkingDir, Module.IsValidGitWorkingDir(), RevisionGrid.CurrentBranch.Value, TranslatedStrings.NoBranch, e.PathFilter);

            // PathFilter is a free text field and may contain wildcards, quoting is optional.
            // This is will adjust the string at least for paths added from context menus.
            string? path = e.PathFilter;
            if (path?.Length is > 1 && path[0] == '"' && path[^1] == '"')
            {
                path = path[1..^1];
            }

            if (!string.IsNullOrWhiteSpace(path))
            {
                RelativePath relativePath = RelativePath.From(path);
                revisionDiff.FallbackFollowedFile = relativePath;
                fileTree.FallbackFollowedFile = relativePath;
            }
        };

        bool firstTimeInFileHistoryMode = isFileHistoryMode;
        RevisionGrid.RevisionsLoading += (sender, e) =>
        {
            // Branch-filter refs belong to the revision refresh, not the left panel's visibility.
            ToolStripFilters.RefreshRevisionFunction(e.GetRefs);

            // Open diff in "filehistory" mode
            if (firstTimeInFileHistoryMode)
            {
                firstTimeInFileHistoryMode = false;
                CommitInfoTabControl.SelectedItem = DiffTabPage;
            }

            if (sender is null || !leftPanel.IsVisible)
            {
                // - the event is either not originated from the revision grid, or
                // - the left panel is hidden
                return;
            }

            RefreshLeftPanel(e.GetRefs, e.GetStashRevs, e.ForceRefresh);
        };

        RevisionGrid.RevisionsLoaded += (sender, e) =>
        {
            _repositoryHistoryUIService?.TriggerBranchNameCacheUpdate();

            if (sender is null || !leftPanel.IsVisible)
            {
                // - the event is either not originated from the revision grid, or
                // - the left panel is hidden
                return;
            }

            repoObjectsTree.RefreshRevisionsLoaded();
        };

        RevisionGrid.SelectionChanged += (sender, e) =>
        {
            _selectedRevisionUpdatedTargets = UpdateTargets.None;

            RevisionGrid_SelectionChanged(sender, e);
        };

        RevisionGrid.SelectedId = selectedId;
        RevisionGrid.FirstId = firstId;

        RevisionGrid.ToggledBetweenArtificialAndHeadCommits += (_, _) =>
        {
            // Avalonia's local IsVisible remains true for inactive tab content.
            if (CommitInfoTabControl.SelectedItem != DiffTabPage)
            {
                CommitInfoTabControl.SelectedItem = DiffTabPage;
            }

            if (revisionDiff.IsEffectivelyVisible && TopLevel.GetTopLevel(revisionDiff) == this)
            {
                // force focus of file list
                revisionDiff.SwitchFocus(alreadyContainedFocus: false);
            }
        };

        RevisionGrid.SelectInLeftPanel = SelectInLeftPanel;

        // Framework constraint: streamed rows must recheck the dropdown after initialization returns.
        RevisionGrid.CanFocusRevisionGridWhenShown = () => _NO_TRANSLATE_WorkingDir.Flyout?.IsOpen != true;

        return;

        void SelectInLeftPanel(string gitRef)
        {
            if (!leftPanel.IsVisible)
            {
                toggleLeftPanel_Click(this, EventArgs.Empty);
            }

            repoObjectsTree.SelectGitRef(gitRef);
            repoObjectsTree.Focus();
        }
    }
}
