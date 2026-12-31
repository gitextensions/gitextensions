using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Platform.Desktop;
using GitUI;
using GitUI.BuildServerIntegration;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.NBugReports;
using GitUI.ScriptsEngine;
using GitUI.SpellChecker;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUIPluginInterfaces;
using NSubstitute;
using ResourceManager;
using ResourceManager.Hotkey;
using MessageBoxes = GitUI.MessageBoxes;
using ServiceContainer = System.ComponentModel.Design.ServiceContainer;
using TaskDialog = GitUI.Compat.TaskDialog;
using ToolStripDropDownItem = GitUI.Compat.WinFormsControls.ToolStripDropDownItem;
using SplitContainer = GitUI.Compat.WinFormsControls.SplitContainer;

namespace GitExtensionsTests;

// parity-scaffolding: Attribute state only after the consuming control has exercised the corresponding owner.
public sealed partial class PreviewabilityTests
{
    private static void InspectAdditionalConsumers(Window host, Control content, HashSet<string> owners)
    {
        switch (content)
        {
            case GitUI.CommandsDialogs.BrowseDialog.DashboardControl.Dashboard dashboard:
                dashboard.FindControl<GitUI.Compat.WinFormsControls.Panel>("pnlLogo")!.Background.Should().BeAssignableTo<ISolidColorBrush>();
                owners.Add(typeof(GitUI.CommandsDialogs.BrowseDialog.DashboardControl.DashboardTheme).FullName!);
                break;
            case BugReporter.ExceptionDetails details:
                details.FindControl<TreeView>("exceptionTreeView")!.SelectedItem.Should().BeOfType<TreeViewItem>();
                owners.Add(typeof(BugReporter.Program).FullName!);
                break;
            case EditNetSpell message:
                EditNetSpellTestSupport.Accessor spelling = message.GetSpellTestAccessor();
                spelling.MisspelledWords.Should().NotBeEmpty();
                spelling.RenderedMisspellingCount.Should().Be(spelling.MisspelledWords.Count);
                message.Text = string.Empty;
                message.CheckSpelling();
                spelling.MisspelledWords.Should().BeEmpty();
                message.Text = "This sentnce contains a misspeling.";
                message.CheckSpelling();
                // SpellCheckAdorner is the Avalonia rendering surface for SpellCheckEditControl.
                owners.Add(typeof(SpellCheckAdorner).FullName!);
                owners.Add("GitUI.SpellChecker.SpellCheckEditControl");
                break;
            case RevisionGridControl grid:
                InspectRevisionServices(host, grid, owners);
                break;
            case DialogPreview dialog:
                dialog.CheckPage();
                owners.Add(dialog.Service.FullName!);
                if (dialog.Service == typeof(UIReporter))
                {
                    owners.Add(typeof(IBugReporter).FullName!);
                }
                else if (dialog.Service == typeof(InvalidRepositoryRemover))
                {
                    owners.Add(typeof(IInvalidRepositoryRemover).FullName!);
                }

                break;
            case ReportPreview report:
                report.CheckReport();
                owners.Add(typeof(BuildReportTabPageExtension).FullName!);
                break;
            case ToolPreview tools:
                tools.CheckItems();
                owners.Add(typeof(CustomDiffMergeToolProvider).FullName!);
                owners.Add(typeof(RevisionGridMenuCommands).FullName!);
                owners.Add(typeof(IRepositoryHistoryUIService).FullName!);
                owners.Add(typeof(RepositoryHistoryUIService).FullName!);
                owners.Add(typeof(UserScriptContextMenuExtensions).FullName!);
                break;
            case SplitContainer { Tag: SplitterManager manager } split:
                manager.GetTestAccessor().Splitters.Single().IsRestorePending.Should().BeFalse();
                split.ColumnDefinitions[0].ActualWidth.Should().Be(240);
                owners.Add(typeof(SplitterManager).FullName!);
                break;
        }
    }

    private static void InspectTaskbar(Control content, IconButton commit)
    {
        ToolStripPushButton push = content.GetLogicalDescendants().OfType<ToolStripPushButton>().Single(button => button.Name == "toolStripButtonPush");
        IconSplitButton pull = content.GetLogicalDescendants().OfType<IconSplitButton>().Single(button => button.Name == "toolStripButtonPull");
        ITaskbarShell previous = TaskbarManager.TestAccessor.Shell;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new();
        TaskbarManager.TestAccessor.Shell = shell;
        try
        {
            using WindowsJumpListManager manager = new(Substitute.For<IRepositoryDescriptionProvider>());
            manager.CreateJumpList(0x5150, new WindowsThumbnailToolbarButtons(
                new WindowsThumbnailToolbarButton((string)commit.Content!, commit.Icon!, (_, _) => { }),
                new WindowsThumbnailToolbarButton((string)push.Content!, push.Icon!, (_, _) => { }),
                new WindowsThumbnailToolbarButton((string)pull.Content!, pull.Icon!, (_, _) => { }),
                new WindowsThumbnailToolbarButton("Close all", GitUI.Properties.Images.DeleteFile, (_, _) => { })));
            shell.AddedButtons.Select(button => button.Tooltip).Should().Equal((string)commit.Content!, (string)push.Content!, (string)pull.Content!, "Close all");
            shell.AddedButtons.Should().OnlyContain(button => button.Icon != null && button.AddedToTaskbar && button.Enabled);
            manager.EnableThumbnailToolbar(false);
            shell.AddedButtons.Select(button => button.Enabled).Should().Equal(false, false, false, true);
            manager.EnableThumbnailToolbar(true);
            shell.AddedButtons.Should().OnlyContain(button => button.Enabled);
        }
        finally
        {
            TaskbarManager.TestAccessor.Shell = previous;
        }
    }

    private static void InspectRevisionServices(Window host, RevisionGridControl grid, HashSet<string> owners)
    {
        GitRevision first = (GitRevision)grid._gridView.Items[0]!;
        AuthorRevisionHighlighting author = AuthorHighlighting(grid);
        IGitModule module = Substitute.For<IGitModule>();
        author.ProcessRevisionSelectionChange(module, [first]).Should().BeTrue();
        RefreshSelection(grid);
        grid.GetVisualDescendants().Count(item => item.Classes.Contains("revision-authored")).Should().Be(1);
        author.ProcessRevisionSelectionChange(module, []).Should().BeTrue();
        RefreshSelection(grid);
        grid.GetVisualDescendants().Should().NotContain(item => item.Classes.Contains("revision-authored"));
        owners.Add(typeof(AuthorRevisionHighlighting).FullName!);

        BuildStatusColumnProvider column = Watcher(grid).ColumnProvider;
        grid.ColumnProviders.Should().Contain(column);
        Control cell = grid.GetVisualDescendants().OfType<BuildStatusColumnProvider.BuildStatusTextBlock>()
            .Single(item => ReferenceEquals(item.DataContext, first));
        cell.IsEffectivelyVisible.Should().BeTrue();
        cell.Bounds.Width.Should().BeGreaterThan(0);
        owners.Add(typeof(BuildServerWatcher).FullName!);
        RevisionGridToolTipProvider tips = ToolTips(grid);
        tips.ShowRevisionGridTooltips = true;
        Point point = cell.TranslatePoint(new Point(2, cell.Bounds.Height / 2), host)!.Value;
        host.MouseMove(point);
        ToolTip.GetTip(cell).Should().Be("Failed");
        tips.Hide();
        ToolTip.GetIsOpen(cell).Should().BeFalse();
        host.MouseMove(default);
        owners.Add(typeof(RevisionGridToolTipProvider).FullName!);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_authorHighlighting")]
    private static extern ref readonly AuthorRevisionHighlighting AuthorHighlighting(RevisionGridControl grid);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RefreshSelection")]
    private static extern void RefreshSelection(RevisionGridControl grid);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_buildServerWatcher")]
    private static extern ref readonly BuildServerWatcher Watcher(RevisionGridControl grid);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_toolTipProvider")]
    private static extern ref readonly RevisionGridToolTipProvider ToolTips(RevisionGridControl grid);

    private static SplitContainer CreateSplitterPreview()
    {
        IConfigValueStore store = Substitute.For<IConfigValueStore>();
        store.GetValue("Main_Distance").Returns("240");
        SplitterManager manager = new(new SettingsSource<IConfigValueStore>(store));
        SplitContainer split = new() { ColumnDefinitions = new ColumnDefinitions("*,6,*"), Tag = manager };
        GridSplitter splitter = new() { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        split.Children.Add(splitter);
        split.Children.Add(new TextBlock { Text = "Files" });
        TextBlock diff = new() { Text = "Diff" };
        Grid.SetColumn(diff, 2);
        split.Children.Add(diff);
        manager.AddSplitter(split, "Main");
        manager.RestoreSplitters();
        return split;
    }

    private sealed class ReportPreview : UserControl, IDisposable
    {
        private readonly BuildReportTabPageExtension _report;
        private readonly FullBleedTabControl _tabs = new() { Classes = { "gitextensions-workspace-tabs" } };
        private readonly GitRevision _revision = new(ObjectId.Random());

        public ReportPreview()
        {
            SettingsSource settings = Substitute.For<SettingsSource>();
            settings.GetValue(BuildServerSettings.ShowBuildResultPage.Name).Returns("true");
            IGitModule module = Substitute.For<IGitModule>();
            module.GetEffectiveSettings().Returns(settings);
            _tabs.Items.Add(new TabItem { Header = "Diff", Classes = { "gitextensions-workspace-tab" } });
            Content = _tabs;
            _report = new BuildReportTabPageExtension(() => module, _tabs, "Build Report");
            _revision.BuildStatus = new BuildInfo { Url = "https://example.invalid/report" };
            _report.FillBuildReport(_revision);
            _tabs.SelectedIndex = 1;
        }

        public void CheckReport()
        {
            _report.Control!.IsEffectivelyVisible.Should().BeTrue();
            _report.FillBuildReport(null);
            _tabs.Items.Should().HaveCount(1);
            _report.Control.Should().BeNull();
            _report.FillBuildReport(_revision);
            _tabs.Items.Should().HaveCount(2);
            _tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose() => _report.FillBuildReport(null);
    }

    private sealed class DialogPreview : UserControl
    {
        public DialogPreview(Type service)
        {
            Service = service;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window.Classes.Contains("gitextensions-task-dialog"))
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        object? page = window.Content;
                        window.Content = null;
                        window.Close();
                        Content = page;
                    });
                }
            });

            if (service == typeof(MessageBoxes))
            {
                ISetting<bool> preference = AppSettings.DontConfirmResolveConflicts;
                bool saved = preference.Value;
                try
                {
                    preference.Value = false;
                    MessageBoxes.ConfirmSuppressible(null, "Continue?", "Resolve conflicts", preference, defaultNo: true).Should().BeFalse();
                }
                finally
                {
                    preference.Value = saved;
                }
            }
            else if (service == typeof(UIReporter))
            {
                FileNotFoundException error = new("Assembly missing", "Example.dll");
                TaskDialog.ShowDialog(null, UIReporter.TestAccessor.CreateFailedToLoadAnAssemblyReport(error, isTerminating: false));
            }
            else
            {
                new InvalidRepositoryRemover().ShowDeleteInvalidRepositoryDialog("missing").Should().BeFalse();
            }

            DockPanel layout = Content.Should().BeOfType<DockPanel>().Which;
            layout.Children.OfType<Grid>().Should().ContainSingle();
            layout.Children.OfType<Border>().Should().ContainSingle(border => border.Classes.Contains("gitextensions-task-footer"));
        }

        public Type Service { get; }

        public void CheckPage()
        {
            Button[] buttons = this.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            buttons.Length.Should().BeGreaterThanOrEqualTo(2);
            if (Service == typeof(MessageBoxes))
            {
                buttons.Single(button => button.IsDefault).Content.Should().BeOfType<Avalonia.Controls.Primitives.AccessText>().Which.Text.Should().Be("No");
                this.GetVisualDescendants().OfType<CheckBox>().Should().ContainSingle();
            }
            else if (Service == typeof(InvalidRepositoryRemover))
            {
                buttons.Should().ContainSingle(button => button.IsCancel);
            }
            else
            {
                this.GetVisualDescendants().OfType<Expander>().Should().ContainSingle();
            }
        }
    }

    private sealed class ToolPreview : Menu, IDisposable
    {
        private readonly CustomDiffMergeToolProvider _provider = new();
        private readonly MenuItem _tools = new() { Header = "Open with difftool", InputGesture = new KeyGesture(Key.F3) };
        private readonly RevisionGridControl _grid = new();

        protected override Type StyleKeyOverride => typeof(Menu);

        public ToolPreview()
        {
            Items.Add(_tools);
            MenuItem navigate = new() { Header = "Navigate" };
            Items.Add(navigate);
            _grid.MenuCommands.CreateOrUpdateMenuCommands();
            foreach (MenuCommand command in _grid.MenuCommands.NavigateMenuCommands)
            {
                navigate.Items.Add(MenuCommand.CreateToolStripItem(command));
            }

            ToolStripDropDownItem recent = new() { Header = "Recent" };
            RepositoryHistoryUIService history = new(
                Substitute.For<IGitExecutorProvider>(), Substitute.For<IRepositoryCurrentBranchNameCache>(), new InvalidRepositoryRemover());
            history.GetTestAccessor().AddRecentRepositories(recent, new Repository(Path.Join(Path.GetTempPath(), "sample")), "sample", 1);
            Items.Add(recent);

            MenuItem scripts = new() { Header = "Scripts" };
            ContextMenu menu = new() { Items = { scripts } };
            IScriptsManager manager = Substitute.For<IScriptsManager>();
            manager.GetScripts().Returns(new BindingList<ScriptInfo>([new ScriptInfo { Name = "Review", HotkeyCommandIdentifier = 9001 }]));
            IHotkeySettingsLoader loader = Substitute.For<IHotkeySettingsLoader>();
            loader.LoadHotkeys(FormSettings.HotkeySettingsName).Returns([]);
            using ServiceContainer services = new();
            services.AddService(typeof(IScriptsManager), manager);
            services.AddService(typeof(IHotkeySettingsLoader), loader);
            menu.AddUserScripts(scripts, _ => true, _ => false, services).Should().BeTrue();
            menu.Items.Remove(scripts);
            Items.Add(scripts);

            bool showTools = AppSettings.ShowAvailableDiffTools;
            try
            {
                AppSettings.ShowAvailableDiffTools.Value = true;
                IGitModule module = Substitute.For<IGitModule>();
                module.GetEffectiveSetting(Arg.Any<string>(), Arg.Any<string>()).Returns("meld");
                module.GetCustomDiffMergeTools(isDiff: true, Arg.Any<CancellationToken>()).Returns(
                    "'git difftool --tool=<tool>' may be set to one of the following:\n\t\tkdiff3\n\t\tmeld\n");
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
                ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    await _provider.ClearAsync(isDiff: true);
                    await _provider.LoadCustomDiffMergeToolsAsync(
                        module, [new GitUI.CustomDiffMergeTool(_tools, (_, _) => { })], isDiff: true,
                        ThreadHelper.JoinableTaskFactory, timeout.Token, delay: 0);
                });
            }
            finally
            {
                AppSettings.ShowAvailableDiffTools.Value = showTools;
            }
        }

        public void CheckItems()
        {
            MenuItem first = _tools.Items.OfType<MenuItem>().First();
            first.Tag.Should().Be("meld");
            first.FontWeight.Should().Be(FontWeight.Bold);
            first.InputGesture.Should().Be(_tools.InputGesture);
            MenuItem recent = (MenuItem)Items[2]!;
            recent.Items.OfType<MenuItem>().Single().Header.Should().Be("_1: sample");
            MenuItem scripts = (MenuItem)Items[3]!;
            scripts.IsEnabled.Should().BeTrue();
            scripts.Items.OfType<MenuItem>().Single().Header.Should().Be("Review");
            MenuItem navigate = (MenuItem)Items[1]!;
            navigate.Items.Count.Should().Be(_grid.MenuCommands.NavigateMenuCommands.Count);
            navigate.Items.OfType<MenuItem>().Should().Contain(item => item.Name == "GotoCurrentRevision");
        }

        public void Dispose()
        {
            ThreadHelper.JoinableTaskFactory.Run(() => _provider.ClearAsync(isDiff: true));
            ((IDisposable)_grid).Dispose();
        }
    }
}
