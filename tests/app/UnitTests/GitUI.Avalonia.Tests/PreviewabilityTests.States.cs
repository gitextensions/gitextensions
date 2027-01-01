using System.Reactive.Disposables;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Remotes;
using GitCommands.Submodules;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Plugins.GitStatistics.PieChart;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Avatars;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.LeftPanel;
using GitUI.LeftPanel.ContextMenu;
using GitUI.Models;
using GitUI.SettingControlBindings;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUI.UserControls.RevisionGrid.Graph.Rendering;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitExtensionsTests;

// parity-scaffolding: Emit one independent state verdict per view in the isolated designer.
public sealed partial class PreviewabilityTests
{
    // parity-scaffolding: Use the product row template, including optional columns, in both audits.
    private static IDisposable PopulateRevisionPreview(Control content)
    {
        if (content is GitUI.SpellChecker.EditNetSpell message)
        {
            message.Text = "This sentnce contains a misspeling.";
            // TextChanged clears stale markings before the spelling timer runs.
            Dispatcher.UIThread.RunJobs();

            // LoadDictionary skips design mode. Use the deployed dictionary for the rendered sample.
            bool design = Design.IsDesignMode;
            AppSettings.TestAccessor settings = AppSettings.GetTestAccessor();
            string executable = settings.ApplicationExecutablePath;
            string dictionary = AppSettings.Dictionary;
            try
            {
                SetDesignMode(false);
                settings.ApplicationExecutablePath = Path.Combine(AppContext.BaseDirectory, "GitExtensions.Avalonia.exe");
                AppSettings.Dictionary = "en-US";
                message.CheckSpelling();
            }
            finally
            {
                AppSettings.Dictionary = dictionary;
                settings.ApplicationExecutablePath = executable;
                SetDesignMode(design);
            }
        }

        if (content is not RevisionGridControl grid)
        {
            return Disposable.Empty;
        }

        AvatarProvider original = AppSettings.AvatarProvider;
        AvatarFallbackType fallback = AppSettings.AvatarFallbackType;
        bool authored = AppSettings.HighlightAuthoredRevisions;
        bool notes = AppSettings.ShowGitNotesColumn;
        bool avatars = AppSettings.ShowAuthorAvatarColumn;
        bool text = AppSettings.ShowBuildStatusTextColumn;
        IDisposable restore = Disposable.Create(() =>
        {
            AppSettings.AvatarProvider.Value = original;
            AppSettings.AvatarFallbackType.Value = fallback;
            AvatarService.UpdateAvatarProvider();
            AppSettings.HighlightAuthoredRevisions.Value = authored;
            AppSettings.ShowGitNotesColumn.Value = notes;
            AppSettings.ShowAuthorAvatarColumn.Value = avatars;
            AppSettings.ShowBuildStatusTextColumn.Value = text;
        });

        try
        {
            AppSettings.AvatarProvider.Value = AvatarProvider.None;
            AppSettings.AvatarFallbackType.Value = AvatarFallbackType.AuthorInitials;
            AvatarService.UpdateAvatarProvider();
            AppSettings.HighlightAuthoredRevisions.Value = true;
            AppSettings.ShowGitNotesColumn.Value = true;
            AppSettings.ShowAuthorAvatarColumn.Value = true;
            AppSettings.ShowBuildStatusTextColumn.Value = true;
            grid.ApplyColumnSettings();

            // Exercise status painting independently of the server integration and its live repository.
            grid.ColumnProviders.OfType<BuildStatusColumnProvider>().Single().Column.IsVisible = true;
            ObjectId parent = ObjectId.Random();
            GitRevision[] revisions =
            [
                new GitRevision(ObjectId.Random())
                {
                    ParentIds = [parent],
                    Author = "Author",
                    AuthorEmail = "initials@example.invalid",
                    Subject = "First",
                    HasMultiLineMessage = true,
                    Notes = "Note",
                    BuildStatus = new BuildInfo { Status = BuildStatus.Failure, Description = "Failed" },
                },
                new GitRevision(parent) { ParentIds = [], Author = "Reviewer", Subject = "Second", Notes = string.Empty },
            ];
            revisions[0].Refs = [new GitRef(Substitute.For<IGitModule>(), revisions[0].ObjectId, "refs/heads/main")];
            RevisionGraph graph = grid.GetNativeTestAccessor().Graph;
            graph.HeadId = revisions[0].ObjectId;
            foreach (GitRevision revision in revisions)
            {
                graph.Add(revision);
            }

            graph.HighlightBranch(graph.HeadId);
            graph.LoadingCompleted();
            graph.CacheTo(graph.Count - 1, graph.Count - 1);
            grid.GetNativeTestAccessor().SetRevisions(revisions);
            grid.UpdateLayout();
            return restore;
        }
        catch
        {
            restore.Dispose();
            throw;
        }
    }

    [Test]
    public Task State_audit_should_measure_the_realized_controls_in_each_view() => RunViewAuditAsync(async () =>
    {
        AppSettings.ThemeId = ThemeId.DefaultLight;
        AppSettings.ThemeVariations = ThemeVariations.None;
        AvaloniaThemeSettings.ApplyAppSettings();
        SetDesignMode(true);
        int passed = 0;
        foreach (ViewDescriptor view in GetAuditViews())
        {
            ComponentStateDriver? driver = null;
            HashSet<string> owners = new(StringComparer.Ordinal);
            List<(string Path, ComponentStateDriver Measurement)> consumers = [];
            PreviewabilityResult result = RenderPreview(view, (host, content) =>
            {
                driver = new ComponentStateDriver(host);
                InspectAdditionalConsumers(host, content, owners);
                if (view.ViewType == typeof(GitUI.ConsoleEmulation.PlainText.PlainTextConsoleCommandRunner))
                {
                    content.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single().Text.Should().Be("git status");
                    owners.Add(typeof(GitUI.ConsoleEmulation.ConsoleEmulatorsRegistry).FullName!);
                }

                if (content is RevisionGridControl grid)
                {
                    InspectGraph(host, grid, owners);
                    Grid? row = grid._gridView.GetVisualDescendants().OfType<Grid>()
                        .FirstOrDefault(panel => panel.GetType().DeclaringType == typeof(RevisionGridControl)
                            && panel.Children.Count == grid.ColumnProviders.Count);
                    if (row is not null)
                    {
                        MultilineIndicator? indicator = row.GetVisualDescendants().OfType<MultilineIndicator>()
                            .FirstOrDefault(item => item.IsEffectivelyVisible && item.Bounds.Width > 0 && item.Bounds.Height > 0);
                        if (indicator is not null)
                        {
                            indicator.UpdateAvailableWidth(0);
                            indicator.IsVisible.Should().BeFalse();
                            indicator.UpdateAvailableWidth(indicator.Width * 3);
                            indicator.IsVisible.Should().BeTrue();
                            owners.Add(indicator.GetType().FullName!);
                        }

                        foreach (var provider in grid.ColumnProviders)
                        {
                            if (row.Children[provider.Index] is { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 })
                            {
                                owners.Add(provider.GetType().FullName!);
                                owners.Add(typeof(GitUI.UserControls.RevisionGrid.Columns.ColumnProvider).FullName!);
                            }
                        }
                    }
                }

                if (content is PieChartControl chart)
                {
                    InspectChart(host, chart, owners);
                }

                if (view.ViewType == typeof(FormBrowse))
                {
                    IconButton commit = content.GetLogicalDescendants().OfType<IconButton>().Single(button => button.Name == "toolStripButtonCommit");
                    commit.Icon.Should().BeSameAs(RepoStateVisualiser.Clean.Item1);
                    owners.Add(typeof(IRepoStateVisualiser).FullName!);
                    owners.Add(typeof(RepoStateVisualiser).FullName!);
                    InspectTaskbar(content, commit);
                    owners.Add(typeof(IWindowsJumpListManager).FullName!);
                    owners.Add(typeof(WindowsJumpListManager).FullName!);
                }

                if (content is BlameControl blame)
                {
                    FileViewerInternal author = blame.BlameAuthor.GetLogicalDescendants().OfType<FileViewerInternal>().Single();
                    BlameAuthorMargin margin = author.TextEditor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Single();
                    margin.Bounds.Width.Should().BeGreaterThan(0);
                    author.ShowGutterAvatars = false;
                    margin.IsVisible.Should().BeFalse();
                    author.ShowGutterAvatars = true;
                    margin.IsVisible.Should().BeTrue();
                    owners.Add(typeof(BlameAuthorMargin).FullName!);
                }

                if (content is CommandPreview menu)
                {
                    menu.InspectCommands();
                    owners.Add(typeof(FormBrowseMenus).FullName!);
                    owners.Add(typeof(MenuCommand).FullName!);
                    owners.Add(typeof(MenuUtil).FullName!);
                }

                if (content is HistoryPreview history)
                {
                    history.InspectController();
                    owners.Add(history.Controller.GetType().FullName!);
                    owners.Add(typeof(OutputHistoryControllerBase).FullName!);
                }

                if (content is ColorsSettingsPage colors)
                {
                    colors.SelectedThemeId = ThemeId.DefaultLight;
                    colors.UseSystemVisualStyle.Should().BeTrue();
                    colors.IsChoosingVisualStyleEnabled.Should().BeFalse();
                    colors.SelectedThemeId = ThemeId.DefaultDark;
                    colors.IsChoosingVisualStyleEnabled.Should().BeTrue();
                    owners.Add(typeof(ColorsSettingsPageController).FullName!);
                }

                if (content is FileViewer imageViewer && imageViewer.FindControl<PictureBoxEx>("ImagePreview") is { IsEffectivelyVisible: true } picture)
                {
                    picture.Source.Should().NotBeNull();
                    picture.Bounds.Width.Should().BeGreaterThan(0);
                    imageViewer.IsEnabled = false;
                    picture.IsEffectivelyEnabled.Should().BeFalse();
                    imageViewer.IsEnabled = true;
                    picture.IsEffectivelyEnabled.Should().BeTrue();
                    owners.Add(typeof(PictureBoxEx).FullName!);
                }

                if (view.ViewType == typeof(CreatePullRequestForm))
                {
                    content.Mask();
                    host.UpdateLayout();
                    LoadingControl mask = content.GetVisualDescendants().OfType<LoadingControl>().Single();
                    mask.IsAnimating.Should().BeTrue();
                    mask.IsEffectivelyVisible.Should().BeTrue();
                    content.UnMask();
                    mask.GetVisualParent().Should().BeNull();
                    owners.Add(typeof(GitUIExtensions).FullName!);
                }

                driver.Inspect(content);
                if (view.ViewType == typeof(FormPull))
                {
                    // FormPull uses both scopes. Observe the live window and its command through a nested wait.
                    Button command = content.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
                    Cursor? initial = host.Cursor;
                    using Cursor wait = new(StandardCursorType.Wait);
                    using (FormBusyScope.Enter(host, wait))
                    {
                        host.IsEnabled.Should().BeFalse();
                        command.IsEffectivelyEnabled.Should().BeFalse();
                        host.Cursor.Should().BeSameAs(wait);
                        using (WaitCursorScope.Enter(null, host))
                        {
                            host.Cursor.Should().NotBeNull().And.NotBeSameAs(wait);
                        }

                        host.Cursor.Should().BeSameAs(wait);
                    }

                    host.Cursor.Should().BeSameAs(initial);
                    command.IsEffectivelyEnabled.Should().BeTrue();
                    owners.Add(typeof(FormBusyScope).FullName!);
                    owners.Add(typeof(WaitCursorScope).FullName!);
                }

                if (content is FileViewer viewer)
                {
                    FileViewerInternal editor = viewer.GetLogicalDescendants().OfType<FileViewerInternal>().Single();
                    if (editor.Editor.TextArea.TextView is { VisualLinesValid: true, VisualLines.Count: > 0 } document)
                    {
                        if (editor.DiffHighlightService is { LinesInfo.DiffLines.Count: > 0 } diff)
                        {
                            owners.Add(diff.GetType().FullName!);
                            owners.Add(typeof(DiffHighlightService).FullName!);
                            if (diff is GrepHighlightService && view.Path.EndsWith("/grep", StringComparison.Ordinal))
                            {
                                diff.TextMarkers.Should().NotBeEmpty();
                                editor.Editor.Text.Should().Contain("worker").And.NotContain("\u001b");
                                owners.Add(typeof(AnsiEscapeUtilities).FullName!);
                                owners.Add(typeof(HighlightInfo).FullName!);
                            }

                            if (editor.LineNumbersControl is { IsEffectivelyVisible: true, Bounds.Width: > 0 })
                            {
                                owners.Add(typeof(DiffViewerLineNumberControl).FullName!);
                            }
                        }

                        foreach (var transformer in document.LineTransformers)
                        {
                            if (transformer is GitUI.Theming.ThemeBasedHighlighting && view.Path.EndsWith("/sample.cs", StringComparison.Ordinal))
                            {
                                document.VisualLines.SelectMany(line => line.Elements).Should().Contain(element =>
                                    element.TextRunProperties.ForegroundBrush is ISolidColorBrush);
                                owners.Add(typeof(GitUI.Theming.HighlightingExtension).FullName!);
                            }

                            for (Type? type = transformer.GetType(); type?.Assembly == typeof(FileViewer).Assembly; type = type.BaseType)
                            {
                                owners.Add(type.FullName!);
                            }
                        }
                    }
                }

                for (Type? type = view.ViewType; type is not null && type.Assembly == view.ViewType!.Assembly; type = type.BaseType)
                {
                    owners.Add(type.FullName!);
                }

                if (view.ViewType == typeof(FormSparseWorkingCopy))
                {
                    // The code-built dialog creates the settings object and binds its controls in CreateView.
                    owners.Add(typeof(FormSparseWorkingCopyViewModel).FullName!);
                }

                if (content is SettingControlBindingsCaptureSurface settings)
                {
                    foreach (Type binding in settings.BindingTypes)
                    {
                        owners.Add(binding.FullName!.Split('`')[0]);
                    }
                }

                // Each code-only control gets its own measurement in the real view, including its template children.
                foreach (Control control in CodeOnlyControls(content))
                {
                    ComponentStateDriver consumer = new(host);
                    consumer.Inspect(control);
                    consumers.Add(($"{view.Path}#{control.Name}", consumer));
                }
            });
            List<string> issues = [.. driver?.Issues ?? []];
            if (result.Status != "passed")
            {
                issues.Add($"{result.Status}: {result.ErrorMessage}");
            }

            bool success = result.Status == "passed" && driver?.Passed == true;
            if (view.Path.EndsWith("/Editor/FileViewer.axaml", StringComparison.Ordinal))
            {
                issues.Should().BeEmpty();
                driver!.Checks.Should().Contain(check => check.Contains("#nextChangeButton pressed GitExtensionsNativeToolStripButtonPressedBrush"));
                driver.Checks.Should().Contain(check => check.Contains("#encodingToolStripComboBox enabled GitExtensionsKnownColorControlBrush"));
                driver.Checks.Should().Contain(check => check.Contains("#encodingToolStripComboBox selected foreground"));
                driver.Checks.Should().Contain(check => check.Contains("FileViewerTextArea# focused selection"));
            }

            if (view.Path == "code/GitUI.CommandsDialogs.AboutBoxDialog.FormContributors")
            {
                issues.Should().BeEmpty(view.Path);
                driver!.Checks.Count(check => check.Contains("TextBox# read only GitExtensionsWindowBackgroundBrush")).Should().Be(3);
            }

            if (view.Path.EndsWith("/SimpleHelpDisplayDialog.axaml", StringComparison.Ordinal))
            {
                driver!.Checks.Should().Contain(check => check.Contains("#textBox1 edit content GitExtensionsWindowTextBrush"), view.Path);
            }

            string? requiredCheck = Path.GetFileName(view.Path) switch
            {
                "GitUI.SettingControlBindings.SettingControlBindingsCaptureSurface" => "#numberTextControl disabled background GitExtensionsNativeDisabledNumberEditBackgroundBrush",
                "Dashboard.axaml" => "DashboardLinkLabel# caption pressed GitExtensionsDashboardLinkActiveBrush",
                "UserRepositoriesList.axaml" => "#listView1 selected tile GitExtensionsDashboardStartBackgroundBrush",
                "FormDiff.axaml" or "FormLog.axaml" => "FileViewerTextArea# focused selection GitExtensionsSelectionBackgroundBrush",
                "FormStash.axaml" => "#StashMessage disabled foreground GitExtensionsDisabledForegroundBrush",
                "FormCommitTemplateSettings.axaml" => "#_NO_TRANSLATE_textBoxCommitTemplateName disabled background GitExtensionsControlBackgroundBrush",
                "RevisionGpgInfoControl.axaml" => "#txtCommitGpgInfo read only GitExtensionsNativeDisabledEditBackgroundBrush",
                "ForkAndCloneForm.axaml" => "#searchResultItemDescription read only GitExtensionsKnownColorControlLightLightBrush",
                "FormRemotes.axaml" => "#LocalBranchNameEdit editable GitExtensionsTextInputBackgroundBrush",
                "GitUI.LeftPanel.ContextMenu.GitRefsSortOrderContextMenuItem" => "open GitExtensionsNativeMenuOpenBackgroundBrush",
                "ExceptionDetails.axaml" => "TreeViewItem# expanded GitExtensionsWindowTextBrush",
                "FormGitCommandLog.axaml" => "#LogOutput read only GitExtensionsKnownColorControlLightBrush",
                "FormApplyPatch.axaml" => "#SolveMergeConflicts enabled GitExtensionsMergeConflictsBackgroundBrush",
                "FormResetCurrentBranch.axaml" => "#Soft radio surface GitExtensionsResetSoftBackgroundBrush",
                "HelpToolStripMenuItem.axaml" => "#userManualToolStripMenuItem hover GitExtensionsNativeMenuSelectedBackgroundBrush",
                "PatchGrid.axaml" => "#Patches disabled item GitExtensionsDisabledForegroundBrush",
                "SimpleHelpDisplayDialog.axaml" => "#textBox1 disabled background GitExtensionsControlBackgroundBrush",
                _ => null,
            };
            if (requiredCheck is not null)
            {
                issues.Should().BeEmpty(view.Path);
                driver!.Checks.Should().Contain(check => check.Contains(requiredCheck), view.Path);
            }

            if (success)
            {
                passed++;
            }

            foreach ((string path, ComponentStateDriver measurement) in consumers)
            {
                await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
                {
                    Path = path,
                    Frame = result.Status,
                    measurement.Controls,
                    measurement.Checked,
                    measurement.Checks,
                    measurement.Issues,
                    Passed = result.Status == "passed" && measurement.Passed,
                }));
            }

            await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
            {
                view.Path,
                Owners = owners.Order(StringComparer.Ordinal),
                Frame = result.Status,
                Controls = driver?.Controls ?? 0,
                Checked = driver?.Checked ?? 0,
                Checks = driver?.Checks,
                Issues = issues,
                Passed = success,
            }));
        }

        passed.Should().BeGreaterThan(0);
        SetDesignMode(false);
        await MeasureRepositoryNodesAsync();
    });

    // parity-scaffolding: Drive the provider attached to the real revision grid.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_quickSearchProvider")]
    private static extern ref readonly QuickSearchProvider QuickSearch(RevisionGridControl grid);

    private static void InspectGraph(Window host, RevisionGridControl grid, HashSet<string> owners)
    {
        Border overlay = grid.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("revision-quick-search"));
        overlay.IsVisible.Should().BeFalse();
        QuickSearchProvider quick = QuickSearch(grid);
        quick.OnKeyPress(new TextInputEventArgs { Text = "first" });
        overlay.IsVisible.Should().BeTrue();
        ((TextBlock)overlay.Child!).Text.Should().Contain("first");
        grid.TryFindResource("GitExtensionsToolTipBackgroundBrush", grid.ActualThemeVariant, out object? background).Should().BeTrue();
        overlay.Background.Should().BeSameAs(background);
        quick.Cancel().Should().BeTrue();
        overlay.IsVisible.Should().BeFalse();
        owners.Add(typeof(QuickSearchProvider).FullName!);

        RevisionGridRefRenderer.RefLabelControl label = grid.GetVisualDescendants()
            .OfType<RevisionGridRefRenderer.RefLabelControl>().Single(item => item.GitRef?.CompleteName == "refs/heads/main");
        label.Bounds.Width.Should().BeGreaterThan(0);
        RevisionGraphColumnProvider provider = grid.ColumnProviders.OfType<RevisionGraphColumnProvider>().Single();
        HoverHighlightCalculator.TestAccessor hover = provider.GetTestAccessor().HoverHighlight;
        RevisionGraph graph = grid.GetNativeTestAccessor().Graph;
        graph.GetSegmentsForRow(0)!.GetLaneCount().Should().BeGreaterThan(0);
        Control cell = grid.GetVisualDescendants().OfType<Control>().First(item => item.Classes.Contains("revision-graph-cell"));
        cell.Bounds.Width.Should().BeGreaterThan(0);
        hover.SetHoverHighlight(label.GitRef, 0);
        hover.HighlightedIds.Should().Contain(graph.HeadId!);
        label.ReplaceRemoteNameWithIcon("main");
        host.UpdateLayout();
        label.Icon.Should().Be(RefLabelIcon.RemoteForced);
        using WriteableBitmap? normal = host.CaptureRenderedFrame();
        normal.Should().NotBeNull();
        label.IsHighlighted = true;
        label.Icon.Should().Be(RefLabelIcon.None);
        cell.InvalidateVisual();
        using (host.CaptureRenderedFrame())
        {
            label.IsHighlighted.Should().BeTrue();
        }

        hover.SetHoverHighlight(null);
        hover.HighlightedIds.Should().BeNull();
        label.IsHighlighted = false;
        cell.InvalidateVisual();
        label.Icon.Should().Be(RefLabelIcon.RemoteForced);
        owners.Add(typeof(RefLabelIconRenderer).FullName!);
        owners.Add(typeof(HoverHighlightCalculator).FullName!);
        owners.Add(typeof(RevisionGridRefRenderer).FullName!);
        owners.Add(typeof(GraphRenderer).FullName!);
        owners.Add(typeof(SegmentRenderer).FullName!);
        owners.Add(typeof(RevisionGraphLaneColor).FullName!);
    }

    private static void InspectChart(Window host, PieChartControl chart, HashSet<string> owners)
    {
        PieChartControlTestSupport.Accessor slices = chart.GetTestAccessor();
        slices.SliceCount.Should().Be(2);
        slices.GetEdgeColor(0).Should().NotBe(slices.GetSliceColor(0));
        SliceSelectedArgs? selection = null;
        chart.SliceSelected += (_, args) => selection = args;
        Point hit = slices.GetSliceHitPoint(1);
        slices.FindSlice(hit).Should().Be(1);
        Point target = chart.TranslatePoint(hit, host)!.Value;
        chart.IsEnabled = false;
        host.MouseMove(target);
        host.MouseDown(target, MouseButton.Left);
        host.MouseUp(target, MouseButton.Left);
        selection.Should().BeNull();
        chart.IsEnabled = true;
        host.MouseMove(target);
        host.MouseDown(target, MouseButton.Left);
        host.MouseUp(target, MouseButton.Left);
        slices.HighlightedIndex.Should().Be(1);
        selection!.Value.Should().Be(1);
        selection.ToolTip.Should().Be("Second");
        host.MouseMove(default);
        slices.HighlightedIndex.Should().Be(-1);

        // These source types share the Avalonia chart's slice geometry and edge shading implementation.
        owners.Add(typeof(PieChart3D).FullName!);
        foreach (string name in new[] { "PieSlice", "ColorUtil", "GraphicsUtil", "EdgeColor" })
        {
            owners.Add($"{typeof(PieChart3D).Namespace}.{name}");
        }
    }

    // parity-scaffolding: Exercise the generated Browse commands and caption through an attached menu.
    private sealed class CommandPreview : Menu, IDisposable
    {
        private readonly FormBrowseMenus _menus;
        private bool _enabled = true;
        private bool _selected;

        protected override Type StyleKeyOverride => typeof(Menu);

        public CommandPreview()
        {
            MenuItem repository = new() { Header = "Repository" };
            Items.Add(repository);
            _menus = new FormBrowseMenus(this);
            _menus.AddMenuCommandSet(MainMenuItem.NavigateMenu, []);
            _menus.AddMenuCommandSet(MainMenuItem.ViewMenu,
            [
                MenuCommand.CreateGroupHeader("Group"),
                new MenuCommand
                {
                    Name = "Toggle",
                    Text = "Selection",
                    IsCheckedFunc = () => _selected,
                    IsEnabledFunc = () => _enabled,
                    ExecuteAction = () => _selected = !_selected,
                },
            ]);
            _menus.InsertRevisionGridMainMenuItems(repository);
        }

        public void InspectCommands()
        {
            MenuItem[] items = [.. _menus.ViewMenuItem.Items.OfType<MenuItem>()];
            items[0].IsEnabled.Should().BeFalse();
            items[0].Focusable.Should().BeFalse();
            items[0].IsHitTestVisible.Should().BeFalse();
            items[0].Classes.Should().Contain("gitextensions-menu-caption");
            _selected = true;
            _enabled = false;
            _menus.OnMenuCommandsPropertyChanged();
            items[1].IsChecked.Should().BeTrue();
            items[1].IsEnabled.Should().BeFalse();
            _selected = false;
            _enabled = true;
            _menus.OnMenuCommandsPropertyChanged();
            items[1].IsChecked.Should().BeFalse();
            items[1].IsEnabled.Should().BeTrue();
        }

        public void Dispose() => _menus.Dispose();
    }

    // parity-scaffolding: Keep the output provider subscribed for the whole measurement.
    private sealed class HistoryPreview : Grid, IDisposable
    {
        private readonly OutputHistoryControl _output = new();

        public HistoryPreview(bool panel)
        {
            OutputHistoryModel history = new(5);
            history.RecordHistory("git status");
            Button main = new() { Content = "Commit" };
            if (panel)
            {
                RowDefinitions = new RowDefinitions("*,6,150");
                GridSplitter splitter = new();
                Border host = new();
                SetRow(splitter, 1);
                SetRow(host, 2);
                Children.Add(main);
                Children.Add(splitter);
                Children.Add(host);
                Controller = new OutputHistoryPanelController(history, _output, this, splitter, host, visible: true);
            }
            else
            {
                FullBleedTabControl tabs = new() { Classes = { "gitextensions-workspace-tabs" } };
                tabs.Items.Add(new GitUI.Compat.WinFormsControls.TabPage
                {
                    Classes = { "gitextensions-workspace-tab" },
                    Header = "Commit",
                    Content = main,
                });
                Children.Add(tabs);
                Controller = new OutputHistoryTabController(history, _output, tabs, "Output");
                tabs.SelectedIndex = 1;
            }
        }

        public OutputHistoryControllerBase Controller { get; }

        public void InspectController()
        {
            if (Controller is OutputHistoryPanelController panel)
            {
                panel.Panel2Collapsed = true;
                panel.VisibilityControls[1].IsVisible.Should().BeFalse();
                panel.Panel2Collapsed = false;
                panel.VisibilityControls[1].IsVisible.Should().BeTrue();
            }
            else
            {
                TabControl tabs = (TabControl)Children[0];
                tabs.SelectedIndex = 0;
                Controller.FocusAndToggleIfPanel().Should().BeTrue();
                tabs.SelectedIndex.Should().Be(1);
            }

            Dispatcher.UIThread.RunJobs();
            _output.IsEffectivelyVisible.Should().BeTrue();
            _output.TextBox.IsReadOnly.Should().BeTrue();
            _output.TextBox.Text.Should().Contain("git status");
        }

        public void Dispose() => Controller.Dispose();
    }

    // parity-scaffolding: Apply repository states through the Browse status handler.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateCommitButtonAndGetBrush")]
    private static extern IBrush UpdateCommitButton(FormBrowse browse, IReadOnlyList<GitItemStatus>? status, bool showCount);

    // Changing a branch or tab runs real repository queries even in a designer-built form.
    private static void SupplyAuditCommands(Control control)
    {
        foreach (GitUI.CommandsDialogs.Menus.StartToolStripMenuItem start in control.GetLogicalDescendants().Prepend(control)
            .OfType<GitUI.CommandsDialogs.Menus.StartToolStripMenuItem>())
        {
            IGitUICommands services = Substitute.For<IGitUICommands>();
            IRepositoryHistoryUIService history = Substitute.For<IRepositoryHistoryUIService>();
            history.When(h => h.PopulateFavouriteRepositoriesMenu(Arg.Any<GitUI.Compat.WinFormsControls.ToolStripDropDownItem>()))
                .Do(call => call.ArgAt<MenuItem>(0).Items.Add(new MenuItem { Header = "Favourite" }));
            history.When(h => h.PopulateRecentRepositoriesMenu(Arg.Any<GitUI.Compat.WinFormsControls.ToolStripDropDownItem>()))
                .Do(call => call.ArgAt<MenuItem>(0).Items.Add(new MenuItem { Header = "Recent" }));
            services.GetService(typeof(IRepositoryHistoryUIService)).Returns(history);
            start.Initialize(() => services);
        }

        if (control is FormBrowse statusForm)
        {
            UpdateCommitButton(statusForm, null, true).Should().BeSameAs(RepoStateVisualiser.Unknown.Item2);
            statusForm.toolStripButtonCommit.Icon.Should().BeSameAs(RepoStateVisualiser.Unknown.Item1);
            UpdateCommitButton(statusForm, [new GitItemStatus("file") { Staged = StagedStatus.Index }], true)
                .Should().BeSameAs(RepoStateVisualiser.Staged.Item2);
            statusForm.toolStripButtonCommit.Icon.Should().BeSameAs(RepoStateVisualiser.Staged.Item1);
            UpdateCommitButton(statusForm, [], true).Should().BeSameAs(RepoStateVisualiser.Clean.Item2);
            statusForm.toolStripButtonCommit.Icon.Should().BeSameAs(RepoStateVisualiser.Clean.Item1);
        }

        if (control is FormBrowse browse && browse.ToolStripScripts.Items.Count == 0)
        {
            // An empty scripts strip has no overflow route until a user command exists.
            IconButton script = new() { Content = "Script command", Tag = "userscript" };
            script.Classes.Add("gitextensions-toolbar-button");
            NativeToolStrip.SetItemUseNativeButtonSize(script, true);
            browse.ToolStripScripts.Items.Add(script);
        }

        if (control is ForkAndCloneForm fork)
        {
            IHostedRepository repository = Substitute.For<IHostedRepository>();
            repository.Name.Returns("sample");
            repository.CloneUrl.Returns("https://example.invalid/sample");
            SetRepositories(fork, [repository]);
            fork.GetTestAccessor().SelectSearchResult(0);
        }

        if (control is GitConfigSettingsPage git)
        {
            ToolManager(git) = new(() => null, (_, _) => string.Empty);
        }

        if (control is FormRemotes remotes)
        {
            SetRemotes(remotes, []);
        }

        if (control is ColorsSettingsPage colors)
        {
            // The application forces visual styles for DefaultLight. A dark selection lets the checkbox change.
            colors.PopulateThemeMenu([ThemeId.DefaultLight, ThemeId.DefaultDark]);
            colors.SelectedThemeId = ThemeId.DefaultDark;
        }

        if (control is FormVerify verify)
        {
            verify.GetTestAccessor().SetPreviewRows();
        }

        if (control is not (FormPush or GitUI.UserControls.BranchSelector or FormCompareToBranch or FormFileHistory))
        {
            return;
        }

        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.GetRefs(Arg.Any<GitExtensions.Extensibility.RefsFilter>()).Returns(Array.Empty<IGitRef>());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        if (control is GitModuleForm form)
        {
            SetCommands(form, commands);
        }

        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        foreach (GitUI.UserControls.BranchSelector selector in control.GetLogicalDescendants().Prepend(control).OfType<GitUI.UserControls.BranchSelector>())
        {
            selector.UICommandsSource = source;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HandleSearchResult")]
    private static extern void SetRepositories(ForkAndCloneForm form, IReadOnlyList<IHostedRepository> repositories);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_diffMergeToolConfigurationManager")]
    private static extern ref GitCommands.DiffMergeTools.DiffMergeToolConfigurationManager? ToolManager(GitConfigSettingsPage page);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_UserGitRemotes")]
    private static extern void SetRemotes(FormRemotes form, List<ConfigFileRemote> remotes);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_UICommands")]
    private static extern void SetCommands(GitModuleForm form, IGitUICommands commands);

    // A code-built view has no AXAML descriptor. Keep it out of the designer construction inventory.
    private static IReadOnlyList<ViewDescriptor> GetAuditViews()
    {
        List<ViewDescriptor> views = [.. GetViewDescriptors(includeAllProjects: true)];
        foreach (string mode in new[] { "patch", "combined", "difftastic", "range", "grep", "COMMIT_EDITMSG", "git-rebase-todo", "sample.cs", "preview.png" })
        {
            views.Add(new ViewDescriptor($"code/{typeof(FileViewer).FullName}/{mode}", typeof(FileViewer).FullName!, typeof(FileViewer), () => CreateEditor(mode)));
        }

        foreach (Type service in new[] { typeof(MessageBoxes), typeof(GitUI.NBugReports.UIReporter), typeof(InvalidRepositoryRemover) })
        {
            views.Add(new ViewDescriptor($"code/{service.FullName}", service.FullName!, typeof(DialogPreview), () => new DialogPreview(service)));
        }

        Add(() => new ReportPreview());
        Add(() => new ToolPreview());
        Add(() => CreateSplitterPreview());
        Add(() => new CommandPreview());
        foreach (bool panel in new[] { true, false })
        {
            Type controller = panel ? typeof(OutputHistoryPanelController) : typeof(OutputHistoryTabController);
            views.Add(new ViewDescriptor($"code/{controller.FullName}", controller.FullName!, typeof(HistoryPreview), () => new HistoryPreview(panel)));
        }

        Add(() => new SettingControlBindingsCaptureSurface());
        Add(() => new GitUI.CommandsDialogs.AboutBoxDialog.FormContributors());
        Add(() =>
        {
            GitUI.ConsoleEmulation.ConsoleEmulatorsRegistry registry = new(
                [], Substitute.For<GitCommands.Settings.ISetting<bool>>(), Substitute.For<GitCommands.Settings.ISetting<string>>(),
                Substitute.For<GitCommands.Settings.ISetting<string>>(), () => AppSettings.ConEmuConsoleFont);
            return (GitUI.ConsoleEmulation.PlainText.PlainTextConsoleCommandRunner)registry.CreateCommandController();
        });
        Add(() =>
        {
            IGitModule module = Substitute.For<IGitModule>();
            module.WorkingDir.Returns(Path.GetTempPath());
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(typeof(GitUI.ConsoleEmulation.IConsoleEmulatorsRegistry)).Returns(GitUI.ConsoleEmulation.PlainText.PlainTextConsoleEmulatorsRegistry.Instance);
            return new GitUI.HelperDialogs.FormRemoteProcess(commands, "status");
        });
        Add(() => new GitUI.LeftPanel.ContextMenu.GitRefsSortByContextMenuItem(() => { }));
        Add(() => new GitUI.LeftPanel.ContextMenu.GitRefsSortOrderContextMenuItem(() => { }));
        Add(() => new GitUI.UserControls.SortDiffListContextMenuItem(new DiffListSortService()));
        Add(() =>
        {
            CopyContextMenuItem copy = new();
            copy.SetFilterRefsFunc(refs => refs);
            copy.SetRevisionFunc(() => [new GitRevision(ObjectId.Random()) { Author = "Author", Subject = "Subject" }]);
            copy.RefreshItems();
            return copy;
        });
        Add(() => new LoadingControl { IsAnimating = true });
        Add(() => new ErrorControl());
        Add(() =>
        {
            FormQuickStringSelector selector = new();
            selector.Init(["main", "topic"]);
            return selector;
        });
        Add(() =>
        {
            IGitRef branch = Substitute.For<IGitRef>();
            branch.IsHead.Returns(true);
            branch.Name.Returns("main");
            FormQuickGitRefSelector selector = new();
            selector.Init(FormQuickGitRefSelector.QuickAction.Select, [branch]);
            return selector;
        });
        Add(() =>
        {
            IGitModule module = Substitute.For<IGitModule>();
            string root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            module.WorkingDir.Returns(root);
            module.ResolveGitInternalPath("info").Returns(Path.Join(root, ".git", "info"));
            module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns((string?)null);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            return new FormSparseWorkingCopy(commands);
        });
        return views;

        void Add<T>(Func<T> create) where T : Control
            => views.Add(new ViewDescriptor($"code/{typeof(T).FullName}", typeof(T).FullName!, typeof(T), create));
    }

    private static FileViewer CreateEditor(string mode)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        FileViewer viewer = new() { UICommandsSource = source };
        GitUI.UserControls.FileStatusItem item = new(null, new GitRevision(ObjectId.Random()), new GitItemStatus("sample.cs") { IsTracked = true });
        ThreadHelper.JoinableTaskFactory.Run(() => mode switch
        {
            "preview.png" => ShowImageAsync(viewer, mode, null, new RenderTargetBitmap(new PixelSize(32, 20)), null, CancellationToken.None),
            "patch" => viewer.ViewFixedPatchAsync("sample.patch", "@@ -1 +1 @@\n-old\n+new\n"),
            "combined" => viewer.ViewCombinedDiffAsync(item, "@@@ -1,1 -1,1 +4,2 @@@\n--removed\n++added\n  context\n", null, null),
            "range" => viewer.ViewRangeDiffAsync("sample.cs", "  1: unchanged\n  -: removed\n  text: context\n"),
            "difftastic" => viewer.ViewDifftasticAsync("sample.cs", "sample.cs --- Text\n1 before\n"),
            "grep" => viewer.ViewGrepAsync(item, "12:\u001b[31mworker\u001b[0m content\n"),
            "COMMIT_EDITMSG" => viewer.ViewTextAsync(mode, "Summary\n\nDescription\n# Comment", CancellationToken.None),
            "git-rebase-todo" => viewer.ViewTextAsync(mode, "pick 1234567 Summary\n# Comment", CancellationToken.None),
            _ => viewer.ViewTextAsync(mode, "public class Sample { }", CancellationToken.None),
        });
        return viewer;
    }

    // parity-scaffolding: Feed an in-memory image through the viewer's mode and lifetime handling.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ShowImageAsync")]
    private static extern Task ShowImageAsync(FileViewer viewer, string fileName, GitUI.UserControls.FileStatusItem? item,
        Bitmap image, Action? openWithDifftool, CancellationToken cancellationToken);

    private static IEnumerable<Control> CodeOnlyControls(Control content)
        => content.GetLogicalDescendants().OfType<Control>().Distinct().Where(child =>
            child is GitUI.CommandsDialogs.Menus.WorkingDirectoryToolStripSplitButton
                or GitUI.CommandsDialogs.ToolStripPushButton or GitUI.UserControls.CaseSensitiveComboBox);

    // This populated scope supplies consumer evidence only. It cannot replace the whole-view verdict above.
    private static async Task MeasureRepositoryNodesAsync(Func<string, Control, Task>? inspectTheme = null)
    {
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowRemotes.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.RepoObjectsTreeShowStashes.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
        using RepoObjectsTree control = new();
        Window host = new() { Content = control, Width = 520, Height = 820 };
        try
        {
            host.Show();
            IGitModule module = Substitute.For<IGitModule>();
            control.SetRefs(
                [
                    new GitRef(module, ObjectId.Random(), "refs/heads/main", ""),
                    new GitRef(module, ObjectId.Random(), "refs/heads/topic/work", ""),
                    new GitRef(module, ObjectId.Random(), "refs/heads/topic/next", ""),
                    new GitRef(module, ObjectId.Random(), "refs/bisect/bad", ""),
                    new GitRef(module, ObjectId.Random(), "refs/remotes/origin/main", "origin"),
                    new GitRef(module, ObjectId.Random(), "refs/tags/v1", ""),
                ],
                [new GitRevision(ObjectId.Random()) { ReflogSelector = "refs/stash@{0}", Subject = "On main: saved work" }],
                "main",
                enabledRemotes: [new Remote("origin", "https://example.test/origin.git", "https://example.test/origin.git")],
                disabledRemotes: [new Remote("inactive", "https://example.test/inactive.git", "https://example.test/inactive.git")],
                Substitute.For<IConfigFileRemoteSettingsManager>());
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            string path = Environment.CurrentDirectory;
            accessor.SetWorktrees(
                [
                    new GitWorktree(path, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false),
                    new GitWorktree(Path.Combine(path, "trees", "feature"), GitWorktreeHeadType.Branch, "2222222222222222222222222222222222222222", "topic/work", IsDeleted: false),
                ], path);
            module.WorkingDir.Returns(path);
            module.GetTopModule().Returns(module);
            module.SuperprojectModule.Returns((IGitModule?)null);
            accessor.SetSubmodules(new SubmoduleInfoResult
            {
                Module = module,
                TopProject = new SubmoduleInfo("repository (main)", path, bold: true),
                AllSubmodules =
                {
                    new SubmoduleInfo("modules/library (main)", Path.Combine(path, "modules", "library"), bold: false),
                },
            });
            TreeView tree = accessor.TreeView;
            ExpandChildren(tree);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            using WriteableBitmap frame = host.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The populated repository tree did not render.");
            HasPaintedContent(frame).Should().BeTrue();
            const string pathPrefix = "src/app/GitUI.Avalonia/LeftPanel/RepoObjectsTree.axaml#";
            await InspectMenuAsync(new LocalBranchMenuItems<LocalBranchNode>(control), typeof(LocalBranchMenuItemsStrings));
            await InspectMenuAsync(new RemoteBranchMenuItems<RemoteBranchNode>(control), typeof(RemoteBranchMenuItemsStrings));
            await InspectMenuAsync(new TagMenuItems<TagNode>(control), typeof(TagMenuItemsStrings));

            if (inspectTheme is not null)
            {
                await inspectTheme(pathPrefix + "treeMain", tree);
                return;
            }

            // The decorator belongs to this populated control. Enter commits the keyboard highlight.
            NativeTreeViewExplorerNavigationDecorator navigation = (NativeTreeViewExplorerNavigationDecorator)typeof(RepoObjectsTree)
                .GetField("_explorerNavigationDecorator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(control)!;
            int activated = 0;
            TreeViewItem first = tree.GetRealizedContainers().OfType<TreeViewItem>().First();
            tree.SelectedItem = first;
            navigation.AfterSelect += (_, _) => activated++;
            tree.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            tree.SelectedItem.Should().BeSameAs(first);
            activated.Should().Be(1);
            ComponentStateDriver driver = new(host);
            driver.Inspect(tree);
            await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
            {
                Path = pathPrefix + "treeMain",
                Owners = new[] { typeof(Nodes).FullName, navigation.GetType().FullName },
                Frame = "passed",
                driver.Controls,
                driver.Checked,
                driver.Checks,
                driver.Issues,
                driver.Passed,
            }));
            driver.Issues.Should().BeEmpty();
            driver.Checks.Should().Contain(check => check.Contains("BranchPathNode# expanded"));
            driver.Checks.Should().Contain(check => check.Contains("BasePathNode#BranchPathNode expanded"));
            driver.Checks.Should().Contain(check => check.Contains("BisectNode# selected background"));
            driver.Checks.Should().Contain(check => check.Contains("RemoteRepoFolderNode# expanded"));
            driver.Checks.Should().Contain(check => check.Contains("LocalBranchNode# selected background"));
            driver.Checks.Should().Contain(check => check.Contains("RemoteBranchNode# inactive selection"));
            driver.Checks.Should().Contain(check => check.Contains("WorktreeNode# disabled item"));
            driver.Checks.Should().Contain(check => check.Contains("SubmoduleFolderNode# expanded"));

            async Task InspectMenuAsync(IEnumerable<ToolStripItemWithKey> generator, Type translations)
            {
                ContextMenu menu = new();
                menu.InsertItems(generator.Select(entry => entry.Item));
                string name = generator.GetType().FullName!.Split('`')[0];
                string view = pathPrefix + name;
                try
                {
                    menu.Open(tree);
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                    menu.IsOpen.Should().BeTrue();
                    menu.GetRealizedContainers().OfType<MenuItem>().Should().HaveCountGreaterThan(1);
                    using WriteableBitmap menuFrame = host.CaptureRenderedFrame()
                        ?? throw new InvalidOperationException("The repository menu did not render.");
                    HasPaintedContent(menuFrame).Should().BeTrue();
                    if (inspectTheme is not null)
                    {
                        await inspectTheme(view, menu);
                        return;
                    }

                    ComponentStateDriver commands = new(host);
                    commands.InspectContextMenu(menu);
                    string[] owners =
                    [
                        name, translations.FullName!, typeof(MenuItemsGenerator<>).FullName!.Split('`')[0],
                        typeof(GitUI.LeftPanel.ContextMenu.ToolStripButtonExtensions).FullName!,
                        typeof(GitUI.LeftPanel.ContextMenu.ContextMenuExtensions).FullName!,
                    ];
                    await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
                    {
                        Path = view,
                        Owners = owners,
                        Frame = "passed",
                        commands.Controls,
                        commands.Checked,
                        commands.Checks,
                        commands.Issues,
                        commands.Passed,
                    }));
                    commands.Controls.Should().BeGreaterThan(1);
                    commands.Issues.Should().BeEmpty(view);
                }
                finally
                {
                    menu.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
        }
        finally
        {
            host.Close();
        }

        static void ExpandChildren(ItemsControl parent)
        {
            foreach (TreeViewItem child in parent.Items.OfType<TreeViewItem>().Where(item => item.ItemCount > 0))
            {
                child.IsExpanded = true;
                ExpandChildren(child);
            }
        }
    }

    [AvaloniaTest]
    public void State_driver_should_hold_the_preview_link_through_focus_and_restore_the_latest_visibility()
    {
        HyperlinkButton link = new()
        {
            Name = "_NO_TRANSLATE_lblShowPreview",
            Content = "Preview",
            Classes = { "gitextensions-native-link-label" },
        };
        StackPanel content = new() { Children = { new TextBox(), link } };
        Window host = new() { Content = content };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            link.GotFocus += (_, _) => Dispatcher.UIThread.Post(() => link.IsVisible = false);
            ComponentStateDriver driver = new(host);
            driver.Inspect(content);

            driver.Issues.Should().BeEmpty();
            driver.Checks.Should().Contain(entry => entry.Contains("focused GitExtensionsNativeLinkForegroundBrush"));
            link.IsVisible.Should().BeFalse();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void State_driver_should_measure_button_and_edit_template_parts()
    {
        Button button = new() { Content = "Action" };
        TextBox editor = new() { Text = "Original", IsReadOnly = true };
        HyperlinkButton link = new() { Content = "Link", Classes = { "gitextensions-native-link-label" } };
        NumericUpDown number = new() { Value = 10 };
        HyperlinkButton plain = new() { Content = "Privacy" };
        XhtmlTextBlock block = new();
        block.SetXHTMLText("Revision");
        NativeToolStripTextBox author = new() { Width = 230, Classes = { "gitextensions-fixed-single" } };
        StackPanel content = new() { Children = { button, editor, link, number, plain, block, author } };
        Window host = new() { Content = content };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            ComponentStateDriver driver = new(host);
            driver.Inspect(content);
            driver.Issues.Should().BeEmpty();
            driver.Passed.Should().BeTrue();
            driver.Checks.Should().Contain(entry => entry.Contains("pressed GitExtensionsControlPressedBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("read only GitExtensionsReadOnlyTextInputBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("pressed GitExtensionsNativeLinkActiveBrush"));
            driver.Checks.Count(entry => entry.Contains("fixed single rim GitExtensionsNativeFixedSingleBorderBrush")).Should().Be(2);
            driver.Checks.Count(entry => entry.Contains("disabled arrow GitExtensionsNativeSpinnerDisabledArrowBrush")).Should().Be(2);
            block.SelectionStart.Should().Be(block.SelectionEnd);
            block.GetPlainText().Should().Be("Revision");
            editor.IsReadOnly.Should().BeTrue();
            editor.Text.Should().Be("Original");
            button.IsEnabled.Should().BeTrue();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("")]
    [TestCase("replacement")]
    public void State_driver_should_measure_the_viewer_after_a_pending_load(string next)
    {
        FileViewerTextEditor editor = new() { IsReadOnly = true, Height = 80, Classes = { "gitextensions-diff-editor" } };
        Button before = new() { Content = "Previous" };
        StackPanel content = new() { Children = { before, editor } };
        using InitializedTestForm form = new() { Content = content, Width = 480, Height = 360 };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        before.Focus();
        editor.TextArea.GotFocus += (_, _) => Dispatcher.UIThread.Post(() => editor.Text = next);

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);

        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("focused selection GitExtensionsSelectionBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("unfocused selection GitExtensionsSelectionBackgroundBrush"));
        editor.IsReadOnly.Should().BeTrue();
        editor.Text.Should().Be(next);
    }

    [AvaloniaTest]
    public void State_driver_should_measure_viewer_selection_split_parts_and_scroll_arrows()
    {
        FileViewerTextEditor editor = new() { Text = "Original", IsReadOnly = true, Height = 80, Classes = { "gitextensions-diff-editor" } };
        IconSplitButton split = new() { Content = "Filter", Classes = { "gitextensions-toolbar-button" } };
        ScrollBar scroll = new() { Height = 140, AllowAutoHide = false, Maximum = 100, ViewportSize = 10 };
        Button tool = new() { Content = "Diff", Classes = { "gitextensions-toolbar-button" } };
        ToggleButton toggle = new() { Content = "Check", IsChecked = true, Classes = { "gitextensions-toolbar-button" } };
        IconDropDownButton dropDown = new() { Content = "More", Classes = { "gitextensions-toolbar-button" } };
        IconDropDownButton nativeDropDown = new() { Content = "Menu", UseNativeToolStripLayout = true, Classes = { "gitextensions-toolbar-button" } };
        StackPanel content = new() { Children = { editor, split, scroll, tool, toggle, dropDown, nativeDropDown } };
        using InitializedTestForm form = new() { Content = content, Width = 480, Height = 360 };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        editor.Select(1, 3);

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);
        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("focused selection GitExtensionsSelectionBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_PrimaryButton enabled GitExtensionsTransparentBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_SecondaryButton enabled GitExtensionsTransparentBrush"));
        driver.Checks.Count(entry => entry.Contains("disabled arrow GitExtensionsNativeScrollBarThumbBrush")).Should().BeGreaterThanOrEqualTo(2);
        editor.IsReadOnly.Should().BeTrue();
        scroll.Value.Should().Be(0);
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_PageUpButton pressed page GitExtensionsTransparentBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_PageDownButton pressed page GitExtensionsTransparentBrush"));
        toggle.IsChecked.Should().BeTrue();
        driver.Checks.Should().Contain(entry => entry.Contains("ToggleButton# checked GitExtensionsToolStripCheckedBackgroundBrush"));
        editor.SelectedText.Should().Be("rig");
        editor.Text.Should().Be("Original");
    }

    [AvaloniaTest]
    public void State_driver_should_distinguish_editable_and_list_only_combo_focus()
    {
        ComboBox editable = new() { IsEditable = true, Items = { "origin" }, SelectedIndex = 0 };
        ComboBox list = new() { Items = { "origin" }, SelectedIndex = 0 };
        StackPanel content = new() { Children = { editable, list } };
        using InitializedTestForm form = new() { Content = content };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);
        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("focus border GitExtensionsHighlightBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("focus border GitExtensionsControlBorderBrush"));
    }

    [AvaloniaTest]
    public void State_driver_should_measure_selection_and_drop_down()
    {
        ListBox list = new() { Items = { "First", "Second" }, SelectedIndex = 1 };
        ComboBox combo = new() { IsEditable = true, Items = { "A", "B" }, SelectedIndex = 0 };
        ListBox grid = new() { Items = { "Row" }, Classes = { "gitextensions-data-grid-rows" } };
        StackPanel content = new() { Children = { list, combo, grid } };
        Window host = new() { Content = content, Width = 320, Height = 240 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            ComponentStateDriver driver = new(host);
            driver.Inspect(content);
            driver.Issues.Should().BeEmpty();
            driver.Passed.Should().BeTrue();
            driver.Checks.Should().Contain(entry => entry.Contains("selected background GitExtensionsNativeSelectionBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("inactive selection GitExtensionsInactiveSelectionBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("selected foreground GitExtensionsNativeListBoxSelectionForegroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("selected background GitExtensionsNativeListBoxSelectionBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("inactive selection GitExtensionsNativeListBoxSelectionBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("inactive selection GitExtensionsDataGridViewSelectionBackgroundBrush"));
            list.SelectedIndex.Should().Be(1);
            combo.SelectedIndex.Should().Be(0);
            combo.IsDropDownOpen.Should().BeFalse();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void State_driver_should_realize_empty_and_hidden_lists_and_restore_their_sources()
    {
        string[] source = [];
        ListBox list = new() { ItemsSource = source, Height = 64, Classes = { "gitextensions-data-grid-rows" } };
        TreeView tree = new() { Height = 64, Classes = { "gitextensions-native-tree" } };
        Button button = new() { Content = "Action", IsVisible = false };
        StackPanel content = new() { Children = { list, tree, button }, IsEnabled = false };
        using InitializedTestForm form = new() { Content = content, Width = 360, Height = 300 };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);
        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("selected background GitExtensionsDataGridViewSelectionBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("selected foreground GitExtensionsFileStatusSelectionForegroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("expanded GitExtensionsWindowTextBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("pressed GitExtensionsControlPressedBackgroundBrush"));
        list.ItemsSource.Should().BeSameAs(source);
        list.SelectedIndex.Should().Be(-1);
        tree.ItemsSource.Should().BeNull();
        tree.ItemCount.Should().Be(0);
        button.IsVisible.Should().BeFalse();
        content.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void State_driver_should_reject_a_broken_shared_pressed_style()
    {
        Application app = Application.Current!;
        using AppSettingsTestScope settings = new();
        Style mutation = new(selector => selector.OfType<CheckBox>().Class(":pressed"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Brushes.Magenta) },
        };
        try
        {
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            ComponentStateDriver baseline = Probe();
            baseline.Issues.Should().BeEmpty();
            baseline.Passed.Should().BeTrue();
            baseline.Checks.Should().Contain(entry => entry.Contains("NativeTogglePressedBrush"));
            app.Styles.Add(mutation);
            ComponentStateDriver changed = Probe();
            changed.Passed.Should().BeFalse();
            changed.Issues.Should().Contain(issue => issue.Contains("pressed expected GitExtensionsNativeTogglePressedBrush"));
        }
        finally
        {
            app.Styles.Remove(mutation);
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
        }

        return;

        static ComponentStateDriver Probe()
        {
            CheckBox toggle = new() { Content = "Caption", IsThreeState = true };
            Window host = new() { Content = toggle };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                ComponentStateDriver driver = new(host);
                driver.Inspect(toggle);
                return driver;
            }
            finally
            {
                host.Close();
            }
        }
    }
}
