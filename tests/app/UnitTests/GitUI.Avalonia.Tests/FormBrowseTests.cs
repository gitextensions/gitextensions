using System.Collections.Concurrent;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.ExternalLinks;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.Git.Gpg;
using GitCommands.Logging;
using GitCommands.Settings;
using GitCommands.Submodules;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtensions.Platform.Desktop;
using GitExtensions.Platform.Host;
using GitExtensions.Plugins.AutoCompileSubmodules;
using GitExtensions.Plugins.BackgroundFetch;
using GitExtensions.Plugins.DeleteUnusedBranches;
using GitExtensions.Plugins.FindLargeFiles;
using GitExtensions.Plugins.GitHub3;
using GitExtensions.Plugins.GitStatistics;
using GitExtensions.Plugins.Gource;
using GitExtensions.Plugins.ProxySwitcher;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Avatars;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.Menus;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.SettingsDialog.Plugins;
using GitUI.CommitInfo;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.HelperDialogs;
using GitUI.Hotkey;
using GitUI.LeftPanel;
using GitUI.Models;
using GitUI.Properties;
using GitUI.ScriptsEngine;
using GitUI.Shells;
using GitUI.SpellChecker;
using GitUI.Theming;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUI.UserControls.Settings;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using ResourceManager.Hotkey;
using SkiaSharp;
using SourceControls = GitUI.Compat.WinFormsControls;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FormBrowseTests
{
    private AppSettingsTestScope _settingsScope = null!;
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _revisionGraphShowArtificialCommits;

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Filter_toolbar_input_should_apply_and_reset_an_owned_filter_and_keep_its_history()
    {
        const string approved = "filter target";
        const string discarded = "discarded criterion";
        const string tracked = "tracked.txt";
        GitModule module = CreateRepositoryWithInitialCommit();
        File.AppendAllText(Path.Combine(module.WorkingDir, tracked), "\nfilter target content\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", approved.Quote() }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        GitUICommands commands = new(_serviceContainer, module);
        AppSettings.RevisionFilterDropdowns = [];
        AppSettings.ShowGitStatusInBrowseToolbar.Value = true;
        using (FormBrowse browse = await OpenAsync())
        {
            FilterToolBar toolbar = browse.FindControl<FilterToolBar>("ToolStripFilters")!;
            IconSplitButton advanced = toolbar.FindControl<IconSplitButton>("tsbtnAdvancedFilter")!;
            TextBlock status = browse.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            MenuFlyout menu = (MenuFlyout)advanced.Flyout!;
            Button primary = advanced.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_PrimaryButton");
            Button arrow = advanced.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_SecondaryButton");

            menu.Items.OfType<MenuItem>().Single(item => item.Name == "tsmiResetAllFilters").IsEnabled.Should().BeFalse();
            int clicks = 0;
            advanced.Click += (_, _) => clicks++;
            await EditAdvancedAsync(() =>
            {
                using WriteableBitmap? frame = browse.CaptureRenderedFrame();
                browse.toolStripButtonCommit.Bounds.Width.Should().Be(browse.toolStripButtonCommit.Width);
                primary.IsEffectivelyEnabled.Should().BeTrue();
                primary.IsEffectivelyVisible.Should().BeTrue();
                Rect bounds = PrimaryBounds();
                bounds.Width.Should().BeGreaterThan(0);
                Point point = bounds.Center;
                browse.MouseMove(point);
                Visual? target = browse.InputHitTest(point) as Visual;
                (ReferenceEquals(target, primary) || (target is not null && primary.IsVisualAncestorOf(target)))
                    .Should().BeTrue($"Advanced Filter primary should be under the pointer at {point}, hit {target}");

                browse.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                try
                {
                    advanced.ButtonPressed.Should().BeTrue();
                    PrimaryBounds().Should().Be(bounds, "the filter strip should stay in place through the first press");
                }
                finally
                {
                    browse.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                }

                clicks.Should().Be(1, "one primary click should reach Advanced Filter");
                menu.IsOpen.Should().BeFalse("the empty filter opens the editor directly");

                Rect PrimaryBounds() => new(primary.TranslatePoint(default, browse)!.Value, primary.Bounds.Size);
            }, expected: string.Empty, text: discarded, approve: false);
            status.Text.Should().Be("2 revisions");
            AppSettings.RevisionFilterDropdowns.Should().NotContain(discarded);

            Click(browse, arrow, MouseButton.Left);
            MenuItem editorCommand = menu.Items.OfType<MenuItem>().Single(item => item.Name == "tsmiAdvancedFilter");
            await WaitUntilAsync(() => TopLevel.GetTopLevel(editorCommand) is not null && editorCommand.Bounds.Width > 0);
            await EditAdvancedAsync(() => Click(TopLevel.GetTopLevel(editorCommand)!, editorCommand, MouseButton.Left),
                expected: string.Empty, text: approved, approve: true);
            await WaitUntilAsync(() => status.Text == "1 revisions" && browse.RevisionGrid.SelectedRevision?.ObjectId == head);

            await EditAdvancedAsync(() => browse.PressKey(Key.I, PhysicalKey.I, RawInputModifiers.Control),
                expected: approved, text: null, approve: false);
            Click(browse, primary, MouseButton.Left);
            MenuItem resetPath = menu.Items.OfType<MenuItem>().Single(item => item.Name == "tsmiResetPathFilters");
            await WaitUntilAsync(() => TopLevel.GetTopLevel(resetPath) is not null && resetPath.IsEffectivelyEnabled);
            Click(TopLevel.GetTopLevel(resetPath)!, resetPath, MouseButton.Left);
            await WaitUntilAsync(() => !resetPath.IsEnabled);

            browse.PressKey(Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Shift);
            await WaitUntilAsync(() => status.Text == "2 revisions");
            ComboBox quick = toolbar.FindControl<ComboBox>("tstxtRevisionFilter")!;
            TextBox? input = null;
            await WaitUntilAsync(() =>
            {
                browse.UpdateLayout();
                input = quick.GetVisualDescendants().OfType<TextBox>().SingleOrDefault();
                return input is not null && TopLevel.GetTopLevel(input) == browse && input.Bounds.Width > 0;
            }, () => "the quick filter editor should be attached to the visible toolbar");
            Click(browse, input!, MouseButton.Left);
            browse.KeyTextInput(approved);
            browse.PressKey(Key.Enter, PhysicalKey.Enter);
            await WaitUntilAsync(() => status.Text == "1 revisions" && browse.RevisionGrid.SelectedRevision?.ObjectId == head);
            AppSettings.RevisionFilterDropdowns.Should().Contain(approved).And.NotContain(discarded);

            async Task EditAdvancedAsync(Action open, string expected, string? text, bool approve)
            {
                TaskCompletionSource complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
                using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormRevisionFilter>((dialog, _) =>
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            dialog.Owner.Should().BeSameAs(browse);
                            TextBox message = dialog.FindControl<TextBox>("Message")!;
                            (message.Text ?? string.Empty).Should().Be(expected);
                            if (text is not null)
                            {
                                Click(dialog, dialog.FindControl<CheckBox>("MessageCheck")!, MouseButton.Left);
                                Click(dialog, message, MouseButton.Left);
                                dialog.KeyTextInput(text);
                                message.Text.Should().Be(text);
                                Click(dialog, dialog.FindControl<CheckBox>("PathFilterCheck")!, MouseButton.Left);
                                TextBox path = dialog.FindControl<TextBox>("PathFilter")!;
                                Click(dialog, path, MouseButton.Left);
                                dialog.KeyTextInput(tracked);
                                path.Text.Should().Be(tracked);
                            }

                            if (approve)
                            {
                                Click(dialog, dialog.FindControl<Button>("Ok")!, MouseButton.Left);
                            }
                            else
                            {
                                dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                            }

                            dialog.IsVisible.Should().BeFalse();
                            complete.TrySetResult();
                        }
                        catch (Exception exception)
                        {
                            complete.TrySetException(exception);
                            dialog.Close();
                        }
                    }));
                open();
                await complete.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
        }

        using FormBrowse reopened = await OpenAsync();
        ComboBox filters = reopened.FindControl<FilterToolBar>("ToolStripFilters")!.FindControl<ComboBox>("tstxtRevisionFilter")!;
        Click(reopened, filters, MouseButton.Left);
        await WaitUntilAsync(() => filters.Items.OfType<string>().Contains(approved));
        filters.Items.OfType<string>().Should().NotContain(discarded);
        return;

        async Task<FormBrowse> OpenAsync()
        {
            FormBrowse form = new(commands, new BrowseArguments()) { Width = 1650, Height = 880 };
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));

            // The status monitor can widen Commit and move the filter strip after the grid has loaded both revisions.
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head
                && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "2 revisions"
                && form.toolStripButtonCommit.Content is "Commit (0)",
                () => $"the clean two-commit repository should have loaded its toolbar status, got {form.toolStripButtonCommit.Content}");
            form.UpdateLayout();
            return form;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Revision_diff_input_should_follow_file_selection_wheel_and_the_selected_file_history()
    {
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettings.UseBrowseForFileHistory.Value = false;
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        GitModule module = CreateRepositoryWithInitialCommit();
        File.WriteAllText(Path.Combine(module.WorkingDir, "a-file.txt"), "first diff fixture\n");
        File.WriteAllText(Path.Combine(module.WorkingDir, "b-file.txt"), "second diff fixture\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "a-file.txt", "b-file.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "two-files" }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 850 };
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
            Click(form, form.DiffTabPage, MouseButton.Left);
            FileStatusList files = form.revisionDiff.FileStatusList;
            GitUI.Editor.FileViewer viewer = form.revisionDiff.FileViewer;
            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.DiffTabPage);
            await WaitUntilAsync(() => files.GitItemStatuses.Count == 2 && FindRow("a-file.txt") is not null);
            Click(form, FindRow("a-file.txt")!, MouseButton.Left);
            await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "a-file.txt" && viewer.GetText().Contains("first diff fixture", StringComparison.Ordinal));

            form.PressKey(Key.Down, PhysicalKey.ArrowDown);
            await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "b-file.txt" && viewer.GetText().Contains("second diff fixture", StringComparison.Ordinal));
            form.UpdateLayout();
            Control editor = viewer.TextEditor.TextArea;
            Point wheelTarget = editor.TranslatePoint(new Rect(editor.Bounds.Size).Center, form)!.Value;
            form.MouseWheel(wheelTarget, new Vector(0, 1), RawInputModifiers.Alt);
            await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "a-file.txt" && viewer.GetText().Contains("first diff fixture", StringComparison.Ordinal));

            Click(form, form.CommitInfoTabPage, MouseButton.Left);
            Click(form, form.DiffTabPage, MouseButton.Left);
            await WaitUntilAsync(() => files.IsEffectivelyVisible && files.SelectedItem?.Item.Name == "a-file.txt");
            viewer.GetText().Should().Contain("first diff fixture");
            form.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(head);

            TaskCompletionSource observedHistory = new();
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormFileHistory>((history, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        history.UICommands.Module.WorkingDir.Should().Be(form.UICommands.Module.WorkingDir);
                        history.Title.Should().Contain("a-file.txt");
                        observedHistory.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        observedHistory.TrySetException(ex);
                    }
                    finally
                    {
                        history.Close();
                    }
                }));
            Control file = FindRow("a-file.txt")!;
            Point row = file.TranslatePoint(new Rect(file.Bounds.Size).Center, form)!.Value;
            form.MouseMove(row);
            form.MouseDown(row, MouseButton.Left);
            form.MouseUp(row, MouseButton.Left);
            form.MouseDown(row, MouseButton.Left);
            form.MouseUp(row, MouseButton.Left);
            await observedHistory.Task.WaitAsync(TimeSpan.FromSeconds(20));
            files.SelectedItem?.Item.Name.Should().Be("a-file.txt");

            Control? FindRow(string path) => files.GetTestAccessor().FileStatusListView.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                control is ListBoxItem or TreeViewItem && control.DataContext switch
                {
                    FileStatusItem file => file.Item.Name == path,
                    DiffTreeNode folderOrFile => folderOrFile.Item?.Item.Name == path,
                    _ => false,
                });
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_file_tree_folder_input_should_show_its_contents_and_restore_the_selected_folder()
    {
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        string folderPath = Path.Combine(module.WorkingDir, "folder");
        Directory.CreateDirectory(folderPath);
        File.WriteAllText(Path.Combine(folderPath, "alpha.txt"), "alpha fixture\n");
        File.WriteAllText(Path.Combine(folderPath, "beta.txt"), "beta fixture\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "folder" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "nested" }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 850 };
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
            Click(form, form.TreeTabPage, MouseButton.Left);
            FileStatusList files = form.fileTree.FileStatusList;
            TreeView tree = files.FindControl<TreeView>("tvFiles")!;
            await WaitUntilAsync(() => form.fileTree.DisplayedRevision?.ObjectId == head && FindFolderHeader() is { Bounds.Width: > 0 });
            Click(form, FindFolderHeader()!, MouseButton.Left);
            await AssertFolderAsync();
            FindFolder()!.IsKeyboardFocusWithin.Should().BeTrue();

            Click(form, form.CommitInfoTabPage, MouseButton.Left);
            Click(form, form.TreeTabPage, MouseButton.Left);
            await AssertFolderAsync();
            files.IsKeyboardFocusWithin.Should().BeTrue("File tree returns focus to its source selection when reopened");

            TreeViewItem? FindFolder()
                => tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .SingleOrDefault(row => row.DataContext is FileTreeNode { IsFolder: true } node
                        && node.FullPath == "folder");

            Control? FindFolderHeader()
            {
                TreeViewItem? folder = FindFolder();
                return folder?.GetVisualDescendants().OfType<Control>()
                    .SingleOrDefault(control => control.Name == "PART_HeaderPresenter" && ReferenceEquals(control.TemplatedParent, folder));
            }

            async Task AssertFolderAsync()
            {
                await WaitUntilAsync(() => files.SelectedFolder == RelativePath.From("folder")
                    && form.fileTree.FileViewer.GetText().Contains("(2) folder/", StringComparison.Ordinal));
                files.SelectedGitItems.Select(item => item.Name).Should().BeEquivalentTo(["folder/alpha.txt", "folder/beta.txt"]);
                string text = form.fileTree.FileViewer.GetText();
                text.Should().Contain("alpha.txt").And.Contain("beta.txt");
                text.Should().NotContain("tracked.txt");
                (form.fileTree.DisplayedRevision?.ObjectId).Should().Be(head);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Platform(Include = "Win")]
    public async Task Browse_file_tree_input_should_keep_registered_windows_icons_with_their_files_after_refresh()
    {
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        const string textFile = "association.txt";
        const string renamedTextFile = "renamed.txt";
        const string pngFile = "association.png";
        const string zipFile = "association.zip";
        foreach (string name in new[] { textFile, pngFile, zipFile })
        {
            File.WriteAllText(Path.Combine(module.WorkingDir, name), $"content in {name}");
        }

        Commit("Add files with desktop associations");
        ObjectId initial = module.GetCurrentCheckout();
        WindowsAssociatedFileIconSource source = new();
        string textIcon = RegisteredIcon(textFile);
        string pngIcon = RegisteredIcon(pngFile);
        string zipIcon = RegisteredIcon(zipFile);
        new[] { textIcon, pngIcon, zipIcon }.Distinct().Should().HaveCountGreaterThan(1);

        FileAssociatedIconProvider provider = new();
        provider.ResetCache();
        WinFormsShims.IIconExtractor? previous = WinFormsShims.ShimHost.IconExtractor;
        WinFormsShims.ShimHost.IconExtractor = new AssociatedFileIconExtractor(source);
        try
        {
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 850 };
            form.Show();
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == initial);
            Click(form, form.TreeTabPage, MouseButton.Left);

            TreeView tree = form.fileTree.FileStatusList.FindControl<TreeView>("tvFiles")!;
            await WaitUntilAsync(() => form.fileTree.DisplayedRevision?.ObjectId == initial
                && RowIcon(textFile) == textIcon && RowIcon(pngFile) == pngIcon && RowIcon(zipFile) == zipIcon);

            File.Move(Path.Combine(module.WorkingDir, textFile), Path.Combine(module.WorkingDir, renamedTextFile));
            Commit("Rename the associated text file");
            ObjectId refreshed = module.GetCurrentCheckout();
            form.PressKey(Key.F5, PhysicalKey.F5);
            var grid = form.RevisionGrid._gridView;
            await WaitUntilAsync(() => grid.Items.OfType<GitRevision>().Any(revision => revision.ObjectId == refreshed));
            GitRevision newRevision = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == refreshed);
            grid.ScrollIntoView(newRevision);
            await WaitUntilAsync(() => grid.ContainerFromItem(newRevision) is { IsEffectivelyVisible: true });
            Click(form, grid.ContainerFromItem(newRevision)!, MouseButton.Left);
            await WaitUntilAsync(() => form.fileTree.DisplayedRevision?.ObjectId == refreshed
                && RowIcon(renamedTextFile) == textIcon && RowIcon(pngFile) == pngIcon && RowIcon(zipFile) == zipIcon);
            RowIcon(textFile).Should().BeNull();

            TreeViewItem renamedRow = FindRow(renamedTextFile)!;
            Control header = renamedRow.GetVisualDescendants().OfType<Control>()
                .Single(control => control.Name == "PART_HeaderPresenter" && ReferenceEquals(control.TemplatedParent, renamedRow));
            Click(form, header, MouseButton.Left);
            await WaitUntilAsync(() => form.fileTree.FileViewer.GetText().Contains($"content in {textFile}", StringComparison.Ordinal));
            form.fileTree.FileStatusList.SelectedItem!.Item.Name.Should().Be(renamedTextFile);
            form.Close();

            TreeViewItem? FindRow(string name)
                => tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .FirstOrDefault(row => row.DataContext is FileTreeNode { IsFolder: false } node && node.FullPath == name);

            string? RowIcon(string name)
            {
                IImage? source = FindRow(name)?.GetVisualDescendants().OfType<Image>().FirstOrDefault()?.Source;
                return source is NativeTreeImageListImage.ScaledImage { Original: Bitmap file }
                    ? Fingerprint(file)
                    : null;
            }
        }
        finally
        {
            WinFormsShims.ShimHost.IconExtractor = previous;
            provider.ResetCache();
        }

        void Commit(string message)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "-A" }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", message.Quote() }).Should().BeTrue();
        }

        string RegisteredIcon(string name)
        {
            using Bitmap icon = (Bitmap)source.Get(module.WorkingDir, name)!;
            icon.Should().NotBeNull();
            return Fingerprint(icon);
        }

        static string Fingerprint(Bitmap bitmap)
        {
            using MemoryStream output = new();
            bitmap.Save(output, PngBitmapEncoderOptions.Default);
            return Convert.ToHexString(SHA256.HashData(output.ToArray()));
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Platform(Include = "Linux")]
    public async Task Browse_file_tree_input_should_keep_the_fallback_for_a_removed_mime_association_after_refresh()
    {
        const string associatedFile = "registered.ge-parity-registered";
        const string missingFile = "unregistered.ge-parity-missing";
        const string renamedMissingFile = "unregistered-renamed.ge-parity-missing";
        const string registered = "70:application/x-ge-parity-icon:*.ge-parity-registered\n";
        const string removed = "70:application/x-ge-parity-icon:*.ge-parity-missing\n";
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        string profile = Path.Combine(module.WorkingDir, ".git", "xdg-data");
        string mime = Path.Combine(profile, "mime");
        string icons = Path.Combine(profile, "icons");
        string icon = Path.Combine(icons, "hicolor", "16x16", "mimetypes", "application-x-ge-parity-icon.png");
        Directory.CreateDirectory(mime);
        Directory.CreateDirectory(Path.GetDirectoryName(icon)!);
        using (RenderTargetBitmap registeredImage = new(new PixelSize(3, 3)))
        {
            registeredImage.Save(icon, PngBitmapEncoderOptions.Default);
        }

        string globFile = Path.Combine(mime, "globs2");
        File.WriteAllText(globFile, registered + removed);
        FreedesktopAssociatedFileIconSource source = new([profile], [icons]);
        using (Bitmap original = (Bitmap)source.Get(module.WorkingDir, missingFile)!)
        {
            original.PixelSize.Should().Be(new PixelSize(3, 3));
        }

        File.WriteAllText(globFile, registered);
        source.Get(module.WorkingDir, missingFile).Should().BeNull();
        File.WriteAllText(Path.Combine(module.WorkingDir, associatedFile), "registered icon");
        File.WriteAllText(Path.Combine(module.WorkingDir, missingFile), "contents of the unregistered file");
        Commit("Add both association states to the File tree");
        ObjectId initial = module.GetCurrentCheckout();
        FileAssociatedIconProvider provider = new();
        provider.ResetCache();
        AssociatedFileIconExtractor extractor = new(source);
        TaskCompletionSource<WinFormsShims.Icon?> lookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WinFormsShims.IIconExtractor observedExtractor = Substitute.For<WinFormsShims.IIconExtractor>();
        observedExtractor.Extract(Arg.Any<string>()).Returns(call =>
        {
            string filePath = call.Arg<string>();
            WinFormsShims.Icon? result = extractor.Extract(filePath);
            if (Path.GetFileName(filePath) == missingFile)
            {
                lookup.TrySetResult(result);
            }

            return result;
        });
        WinFormsShims.IIconExtractor? previous = WinFormsShims.ShimHost.IconExtractor;
        WinFormsShims.ShimHost.IconExtractor = observedExtractor;
        try
        {
            GitUICommands commands = new(_serviceContainer, module);
            using FormBrowse form = new(commands, new BrowseArguments()) { Width = 1200, Height = 850 };
            form.Show();
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == initial);
            Click(form, form.TreeTabPage, MouseButton.Left);
            TreeView tree = form.fileTree.FileStatusList.FindControl<TreeView>("tvFiles")!;
            await WaitUntilAsync(() => form.fileTree.DisplayedRevision?.ObjectId == initial
                && RowIcon(associatedFile) is Bitmap { PixelSize: { Width: 3, Height: 3 } }
                && ReferenceEquals(RowIcon(missingFile), GitUI.Properties.Images.File));
            (await lookup.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeNull();

            File.Move(Path.Combine(module.WorkingDir, missingFile), Path.Combine(module.WorkingDir, renamedMissingFile));
            Commit("Rename the file with the missing association");
            ObjectId refreshed = module.GetCurrentCheckout();
            form.PressKey(Key.F5, PhysicalKey.F5);
            var grid = form.RevisionGrid._gridView;
            await WaitUntilAsync(() => grid.Items.OfType<GitRevision>().Any(revision => revision.ObjectId == refreshed));
            GitRevision newRevision = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == refreshed);
            grid.ScrollIntoView(newRevision);
            await WaitUntilAsync(() => grid.ContainerFromItem(newRevision) is { IsEffectivelyVisible: true });
            Click(form, grid.ContainerFromItem(newRevision)!, MouseButton.Left);
            await WaitUntilAsync(() => form.fileTree.DisplayedRevision?.ObjectId == refreshed
                && RowIcon(associatedFile) is Bitmap { PixelSize: { Width: 3, Height: 3 } }
                && ReferenceEquals(RowIcon(renamedMissingFile), GitUI.Properties.Images.File));
            RowIcon(missingFile).Should().BeNull();
            observedExtractor.DidNotReceive().Extract(Arg.Is<string>(path => Path.GetFileName(path) == renamedMissingFile));
            form.Close();

            using FormBrowse reopened = new(commands, new BrowseArguments()) { Width = 1200, Height = 850 };
            reopened.Show();
            await WaitUntilAsync(() => reopened.RevisionGrid.SelectedRevision?.ObjectId == refreshed);
            Click(reopened, reopened.TreeTabPage, MouseButton.Left);
            tree = reopened.fileTree.FileStatusList.FindControl<TreeView>("tvFiles")!;
            await WaitUntilAsync(() => reopened.fileTree.DisplayedRevision?.ObjectId == refreshed
                && ReferenceEquals(RowIcon(renamedMissingFile), GitUI.Properties.Images.File));
            TreeViewItem row = FindRow(renamedMissingFile)!;
            Control header = row.GetVisualDescendants().OfType<Control>()
                .Single(control => control.Name == "PART_HeaderPresenter" && ReferenceEquals(control.TemplatedParent, row));
            Click(reopened, header, MouseButton.Left);
            await WaitUntilAsync(() => reopened.fileTree.FileViewer.GetText().Contains("contents of the unregistered file", StringComparison.Ordinal));
            reopened.fileTree.FileStatusList.SelectedItem!.Item.Name.Should().Be(renamedMissingFile);
            reopened.Close();

            TreeViewItem? FindRow(string name)
                => tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .FirstOrDefault(row => row.DataContext is FileTreeNode { IsFolder: false } node && node.FullPath == name);

            IImage? RowIcon(string name)
                => FindRow(name)?.GetVisualDescendants().OfType<Image>().FirstOrDefault()?.Source;
        }
        finally
        {
            WinFormsShims.ShimHost.IconExtractor = previous;
            provider.ResetCache();
        }

        void Commit(string message)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "-A" }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", message.Quote() }).Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Revision_diff_patch_input_should_stage_only_the_selected_historical_line_and_refresh_browse()
    {
        const string tracked = "tracked.txt";
        const string selected = "selected-line";
        const string omitted = "omitted-line";
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        GitModule module = CreateRepositoryWithInitialCommit();
        string currentBranch = module.GetSelectedBranch();
        string path = Path.Combine(module.WorkingDir, tracked);
        File.WriteAllText(path, "content\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "newline" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "-b", "patch-source" }).Should().BeTrue();
        File.AppendAllText(path, $"{selected}\n{omitted}\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "patch-source" }).Should().BeTrue();
        ObjectId sourceCommit = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { currentBranch }).Should().BeTrue();

        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1280, Height = 890 };
        browse.Show();
        ListBox grid = browse.RevisionGrid._gridView;
        await WaitUntilAsync(() => grid.Items.OfType<GitRevision>().Any(revision => revision.ObjectId == sourceCommit));
        GitRevision historical = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == sourceCommit);
        grid.ScrollIntoView(historical);
        await WaitUntilAsync(() => grid.ContainerFromItem(historical) is { IsEffectivelyVisible: true });
        Click(browse, grid.ContainerFromItem(historical)!, MouseButton.Left);
        await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == sourceCommit);
        Click(browse, browse.DiffTabPage, MouseButton.Left);
        GitUI.Editor.FileViewer viewer = browse.revisionDiff.FileViewer;
        await WaitUntilAsync(() => viewer.IsEffectivelyVisible
            && viewer.GetText().Contains($"+{selected}", StringComparison.Ordinal));
        browse.revisionDiff.FileStatusList.SelectedItem?.Item.Name.Should().Be(tracked);

        Click(browse, viewer.TextEditor.TextArea, MouseButton.Left);
        browse.PressKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
        int offset = viewer.GetText().IndexOf($"+{selected}", StringComparison.Ordinal);
        int targetLine = viewer.TextEditor.Document!.GetLineByOffset(offset).LineNumber;
        for (int line = 1; line < targetLine; line++)
        {
            browse.PressKey(Key.Down, PhysicalKey.ArrowDown);
        }

        browse.PressKey(Key.Home, PhysicalKey.Home);
        browse.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Shift);
        viewer.GetSelectedText().Should().Be($"+{selected}");
        browse.PressKey(Key.S, PhysicalKey.S);
        module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached", "--", tracked })
            .Should().Contain($"+{selected}").And.NotContain($"+{omitted}");
        File.ReadAllText(path).Should().Contain(selected).And.NotContain(omitted);

        await WaitUntilAsync(() => grid.Items.OfType<GitRevision>().Any(revision => revision.ObjectId == ObjectId.IndexId));
        GitRevision index = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == ObjectId.IndexId);
        grid.ScrollIntoView(index);
        await WaitUntilAsync(() => grid.ContainerFromItem(index) is { IsEffectivelyVisible: true });
        Click(browse, grid.ContainerFromItem(index)!, MouseButton.Left);
        await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == ObjectId.IndexId
            && viewer.GetText().Contains($"+{selected}", StringComparison.Ordinal)
            && !viewer.GetText().Contains($"+{omitted}", StringComparison.Ordinal));
        browse.revisionDiff.FileStatusList.SelectedItem?.Item.Name.Should().Be(tracked);
        Click(browse, browse.CommitInfoTabPage, MouseButton.Left);
        Click(browse, browse.DiffTabPage, MouseButton.Left);
        await WaitUntilAsync(() => browse.CommitInfoTabControl.SelectedItem == browse.DiffTabPage
            && browse.revisionDiff.FileStatusList.SelectedItem?.Item.Name == tracked);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(typeof(BlameViewerSettingsPage))]
    [TestCase(typeof(DiffViewerSettingsPage))]
    [TestCase(typeof(FormBrowseRepoSettingsPage))]
    [TestCase(typeof(ConfirmationsSettingsPage))]
    [TestCase(typeof(CommitDialogSettingsPage))]
    [TestCase(typeof(AppearanceFontsSettingsPage))]
    [TestCase(typeof(AdvancedSettingsPage))]
    public async Task Settings_page_checkboxes_should_reopen_with_the_applied_input(Type pageType)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        SettingsPageReferenceByType reference = new(pageType);
        Dictionary<string, bool?> edited = [];
        using (FormSettings form = await OpenAsync())
        {
            try
            {
                Control page = FindPage(form);
                CheckBox[] checkboxes = [.. page.GetVisualDescendants().OfType<CheckBox>().Where(IsSetting)];
                checkboxes.Should().NotBeEmpty();
                foreach (CheckBox check in checkboxes)
                {
                    if (!check.IsEffectivelyEnabled)
                    {
                        continue;
                    }

                    check.BringIntoView();
                    Point hit = default;
                    await WaitUntilAsync(() =>
                    {
                        using WriteableBitmap? frame = form.CaptureRenderedFrame();
                        return check.TranslatePoint(new Point(10, check.Bounds.Height / 2), form) is Point point
                            && form.InputHitTest(hit = point) is Visual part
                            && (ReferenceEquals(check, part) || check.IsVisualAncestorOf(part));
                    }, () => $"the settings checkbox '{NameOf(check)}' should have a pointer target");
                    bool? previous = check.IsChecked;
                    form.MouseDown(hit, MouseButton.Left);
                    form.MouseUp(hit, MouseButton.Left);
                    check.IsChecked.Should().NotBe(previous, NameOf(check));
                    edited.Add(NameOf(check), check is GitUI.Compat.WinFormsEvents.CheckBox legacy ? legacy.Checked : check.IsChecked);
                }

                edited.Should().NotBeEmpty();
                Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                await WaitUntilAsync(() => !form.IsVisible);
            }
            finally
            {
                form.Close();
            }
        }

        using FormSettings reopened = await OpenAsync();
        try
        {
            Dictionary<string, CheckBox> checks = FindPage(reopened).GetVisualDescendants().OfType<CheckBox>()
                .Where(IsSetting).ToDictionary(NameOf);
            foreach ((string name, bool? value) in edited)
            {
                checks[name].IsChecked.Should().Be(value, name);
            }
        }
        finally
        {
            reopened.Close();
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, reference) { Width = 1100, Height = 930 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(FindPage(form)) == form && FindPage(form).IsEffectivelyVisible);
            return form;
        }

        Control FindPage(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<Control>().Single(page => page.GetType() == pageType);

        static bool IsSetting(CheckBox control)
            => control.IsEffectivelyVisible && (control.FindAncestorOfType<SettingsCheckBox>() is not null
                || (control.Name is string name && (name.StartsWith("chk", StringComparison.Ordinal)
                    || name.StartsWith("cb", StringComparison.Ordinal) || name == "ShowEolMarkerAsGlyph")));

        static string NameOf(CheckBox control) => control.FindAncestorOfType<SettingsCheckBox>()?.Name ?? control.Name!;
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task General_settings_input_should_round_trip_each_preference_and_discard_a_second_edit()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        const int maximumCommits = 1234;
        const int quickSearchTimeout = 425;
        string clonePath = Path.Combine(module.WorkingDir, "clone destination");
        Directory.CreateDirectory(clonePath);
        AppSettings.MaxRevisionGraphCommits.Value = 0;
        AppSettings.ShowGitStatusInBrowseToolbar.Value = false;
        AppSettings.ShowGitStatusForArtificialCommits.Value = false;
        AppSettings.ShowSubmoduleStatus.Value = false;
        AppSettings.DefaultPullAction.Value = GitPullAction.None;
        AppSettings.UpdateSubmodulesOnCheckout.Value = null;
        string[] independentChecks =
        [
            "chkShowStashCountInBrowseWindow", "chkShowAheadBehindDataInBrowseWindow",
            "chkCheckForUncommittedChangesInCheckoutBranch", "chkCloseProcessDialog", "chkShowGitCommandLine",
            "chkUseHistogramDiffAlgorithm", "chkStashUntrackedFiles", "chkFollowRenamesInFileHistory",
            "chkFollowRenamesInFileHistoryExact", "chkStartWithRecentWorkingDir", "chkTelemetry",
        ];
        Dictionary<string, bool?> preferenceValues = [];

        using (FormSettings form = await OpenAsync())
        {
            try
            {
                GeneralSettingsPage page = GetPage(form);
                GeneralSettingsPageTestSupport.Accessor controls = page.GetTestAccessor();
                controls.ShowSubmoduleStatusInBrowse.IsEnabled.Should().BeFalse();
                Click(form, controls.ShowGitStatusInToolbar, MouseButton.Left);
                controls.ShowSubmoduleStatusInBrowse.IsEnabled.Should().BeTrue();
                Click(form, controls.ShowGitStatusForArtificialCommits, MouseButton.Left);
                Click(form, controls.ShowSubmoduleStatusInBrowse, MouseButton.Left);
                Click(form, controls.LimitCommits, MouseButton.Left);
                controls.MaxCommits.IsEnabled.Should().BeTrue();
                SetNumber(form, controls.MaxCommits, maximumCommits);
                SetNumber(form, page.FindControl<NumericUpDown>("RevisionGridQuickSearchTimeout")!, quickSearchTimeout);

                foreach (string field in independentChecks)
                {
                    CheckBox check = page.FindControl<CheckBox>(field)!;
                    bool? original = check.IsChecked;
                    Click(form, check, MouseButton.Left);
                    check.IsChecked.Should().Be(!original.GetValueOrDefault());
                    preferenceValues.Add(field, check.IsChecked);
                }

                Click(form, controls.UpdateModules, MouseButton.Left);
                controls.UpdateModules.IsChecked.Should().BeFalse();
                string?[] picked = [null, clonePath];
                int requests = 0;
                using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, _ => picked[requests++]);
                Button chooseFolder = page.FindControl<Button>("btnDefaultDestinationBrowse")!;
                string? previousPath = controls.DefaultCloneDestination.Text;
                Click(form, chooseFolder, MouseButton.Left);
                controls.DefaultCloneDestination.Text.Should().Be(previousPath);
                Click(form, chooseFolder, MouseButton.Left);
                controls.DefaultCloneDestination.Text.Should().Be(clonePath);
                requests.Should().Be(2);
                PathIcon arrow = controls.DefaultPullAction.GetVisualDescendants().OfType<PathIcon>()
                    .Single(icon => icon.Name == "DropDownGlyph");
                Click(form, arrow, MouseButton.Left);
                await WaitUntilAsync(() => controls.DefaultPullAction.IsDropDownOpen);
                ComboBoxItem rebase = controls.DefaultPullAction.Items.OfType<ComboBoxItem>()
                    .Single(item => item.Tag is GitPullAction.Rebase);
                Click(TopLevel.GetTopLevel(rebase)!, rebase, MouseButton.Left);
                controls.DefaultPullAction.Text.Should().Be("Pull - rebase");
                Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                await WaitUntilAsync(() => !form.IsVisible);
            }
            finally
            {
                form.Close();
            }
        }

        AppSettings.DefaultCloneDestinationPath.Value.Should().Be(clonePath);
        AppSettings.DefaultPullAction.Value.Should().Be(GitPullAction.Rebase);
        AppSettings.MaxRevisionGraphCommits.Value.Should().Be(maximumCommits);
        AppSettings.RevisionGridQuickSearchTimeout.Value.Should().Be(quickSearchTimeout);
        using (FormSettings reopened = await OpenAsync())
        {
            try
            {
                GeneralSettingsPage page = GetPage(reopened);
                GeneralSettingsPageTestSupport.Accessor controls = page.GetTestAccessor();
                controls.ShowGitStatusInToolbar.IsChecked.Should().BeTrue();
                controls.ShowGitStatusForArtificialCommits.IsChecked.Should().BeTrue();
                controls.ShowSubmoduleStatusInBrowse.IsChecked.Should().BeTrue();
                controls.UpdateModules.IsChecked.Should().BeFalse();
                controls.MaxCommits.Value.Should().Be(maximumCommits);
                controls.DefaultCloneDestination.Text.Should().Be(clonePath);
                ((ComboBoxItem)controls.DefaultPullAction.SelectedItem!).Tag.Should().Be(GitPullAction.Rebase);
                controls.DefaultPullAction.Text.Should().Be("Pull - rebase");
                foreach ((string field, bool? value) in preferenceValues)
                {
                    page.FindControl<CheckBox>(field)!.IsChecked.Should().Be(value);
                }

                Click(reopened, controls.LimitCommits, MouseButton.Left);
                controls.MaxCommits.IsEnabled.Should().BeFalse();
                Click(reopened, reopened.GetTestAccessor().CancelButton, MouseButton.Left);
                await WaitUntilAsync(() => !reopened.IsVisible);
            }
            finally
            {
                reopened.Close();
            }
        }

        using FormSettings afterCancel = await OpenAsync();
        try
        {
            GetPage(afterCancel).GetTestAccessor().MaxCommits.Value.Should().Be(maximumCommits);
        }
        finally
        {
            afterCancel.Close();
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings dialog = new(commands, GeneralSettingsPage.GetPageReference()) { Width = 1150, Height = 930 };
            dialog.Show();
            await WaitUntilAsync(() => GetPage(dialog).IsEffectivelyVisible);
            return dialog;
        }

        static GeneralSettingsPage GetPage(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<GeneralSettingsPage>().Single();

        static void SetNumber(Window window, NumericUpDown number, int value)
        {
            TextBox field = number.GetVisualDescendants().OfType<TextBox>().Single();
            window.ClickControl(field);
            window.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            window.KeyTextInput(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            window.PressKey(Key.Tab, PhysicalKey.Tab);
            number.Value.Should().Be(value);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Ssh_settings_input_should_restore_the_client_paths_and_apply_git_ssh_immediately()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        string path = Path.Combine(module.WorkingDir, OperatingSystem.IsWindows() ? "ssh-fixture.exe" : "ssh-fixture");
        File.WriteAllText(path, "unused picker fixture");
        string? previousSsh = Environment.GetEnvironmentVariable("GIT_SSH");
        AppSettings.SshPath = string.Empty;
        IStorageProvider provider = Substitute.For<IStorageProvider>();
        IStorageFile selected = Substitute.For<IStorageFile>();
        selected.Path.Returns(new Uri(path));
        int requests = 0;
        provider.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
            Task.FromResult<IReadOnlyList<IStorageFile>>(++requests == 1 ? [] : [selected]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(provider);
        using IDisposable picker = FileRevealTests.InstallStorageFactory(factory);

        try
        {
            using (FormSettings form = await OpenAsync())
            {
                try
                {
                    SshSettingsPage page = Page(form);
                    RadioButton openSsh = page.FindControl<RadioButton>("OpenSSH")!;
                    RadioButton putty = page.FindControl<RadioButton>("Putty")!;
                    RadioButton other = page.FindControl<RadioButton>("Other")!;
                    TextBox otherPath = page.FindControl<TextBox>("OtherSsh")!;
                    Button browse = page.FindControl<Button>("OtherSshBrowse")!;
                    openSsh.IsChecked.Should().BeTrue();
                    otherPath.IsEnabled.Should().BeFalse();
                    putty.IsVisible.Should().Be(OperatingSystem.IsWindows());
                    using (form.CaptureRenderedFrame())
                    {
                        TextBlock description = page.FindControl<TextBlock>("label18")!;
                        form.TryFindResource("GitExtensionsKnownColorInfoBrush", form.ActualThemeVariant, out object? info).Should().BeTrue();
                        ((ISolidColorBrush)description.Background!).Color.Should().Be(((ISolidColorBrush)info!).Color);
                        otherPath.Bounds.Height.Should().Be(21);
                        browse.Bounds.Height.Should().Be(25);
                    }

                    if (OperatingSystem.IsWindows())
                    {
                        Click(form, putty, MouseButton.Left);
                        foreach (string name in new[] { "PlinkPath", "PuttygenPath", "PageantPath" })
                        {
                            TextBox field = page.FindControl<TextBox>(name)!;
                            field.IsEnabled.Should().BeTrue();
                            Click(form, field, MouseButton.Left);
                            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                            form.KeyTextInput(path);
                        }

                        CheckBox autostart = page.FindControl<CheckBox>("AutostartPageant")!;
                        if (autostart.IsChecked != true)
                        {
                            Click(form, autostart, MouseButton.Left);
                        }
                    }

                    Click(form, other, MouseButton.Left);
                    otherPath.IsEnabled.Should().BeTrue();
                    string? initial = otherPath.Text;
                    Click(form, browse, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 1);
                    otherPath.Text.Should().Be(initial);
                    Click(form, browse, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 2 && otherPath.Text == path);
                    Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                    await WaitUntilAsync(() => !form.IsVisible);
                }
                finally
                {
                    form.Close();
                }
            }

            AppSettings.SshPath.Should().Be(path);
            Environment.GetEnvironmentVariable("GIT_SSH").Should().Be(path);
            using FormSettings reopened = await OpenAsync();
            try
            {
                SshSettingsPage page = Page(reopened);
                page.FindControl<RadioButton>("Other")!.IsChecked.Should().BeTrue();
                page.FindControl<TextBox>("OtherSsh")!.Text.Should().Be(path);
                if (OperatingSystem.IsWindows())
                {
                    Click(reopened, page.FindControl<RadioButton>("Putty")!, MouseButton.Left);
                    foreach (string name in new[] { "PlinkPath", "PuttygenPath", "PageantPath" })
                    {
                        page.FindControl<TextBox>(name)!.Text.Should().Be(path);
                    }

                    page.FindControl<CheckBox>("AutostartPageant")!.IsChecked.Should().BeTrue();
                }

                Click(reopened, page.FindControl<RadioButton>("OpenSSH")!, MouseButton.Left);
                page.FindControl<TextBox>("OtherSsh")!.IsEnabled.Should().BeFalse();
                Click(reopened, reopened.GetTestAccessor().CancelButton, MouseButton.Left);
                await WaitUntilAsync(() => !reopened.IsVisible);
            }
            finally
            {
                reopened.Close();
            }

            AppSettings.SshPath.Should().Be(path);
            Environment.GetEnvironmentVariable("GIT_SSH").Should().Be(path);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_SSH", previousSsh);
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, SshSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            form.Show();
            await WaitUntilAsync(() => Page(form).IsEffectivelyVisible);
            return form;
        }

        static SshSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<SshSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Git_config_input_should_apply_only_the_selected_scope_and_reopen_after_a_cancelled_edit()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        string globalConfig = Path.Combine(module.WorkingDirGitDir, "parity-global.gitconfig");
        string template = Path.Combine(module.WorkingDirGitDir, "message-template.txt");
        string tools = Directory.CreateDirectory(Path.Combine(_workingDirectory, "fixture-tool-paths")).FullName;
        string diffPath = Path.Combine(tools, "fixture-diff");
        string mergePath = Path.Combine(tools, "fixture-merge");
        File.WriteAllText(diffPath, "diff fixture");
        File.WriteAllText(mergePath, "merge fixture");
        File.WriteAllText(template, "Local template\n");
        File.WriteAllText(globalConfig, "[user]\n\tname = Existing Global\n\temail = global@example.test\n");
        string? priorGlobal = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", globalConfig);
        KeyValuePair<string, Encoding>[] originalEncodings = [.. AppSettings.AvailableEncodings];
        AppSettings.AvailableEncodings.Clear();
        AppSettings.AvailableEncodings.Add(Encoding.UTF8.WebName, Encoding.UTF8);

        IStorageProvider storage = Substitute.For<IStorageProvider>();
        int requests = 0;
        Encoding? encodingChoice = null;
        List<Uri?> startingLocations = [];
        IStorageFolder toolsLocation = Substitute.For<IStorageFolder>();
        toolsLocation.Path.Returns(new Uri(tools));
        List<Uri> initialQueries = [];
        storage.TryGetFolderFromPathAsync(Arg.Do<Uri>(initialQueries.Add)).Returns(toolsLocation);
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(call =>
        {
            startingLocations.Add(call.Arg<FilePickerOpenOptions>().SuggestedStartLocation?.Path);
            string? answer = ++requests switch
            {
                2 => diffPath,
                3 => mergePath,
                5 => template,
                _ => null,
            };
            if (answer is null)
            {
                return Task.FromResult<IReadOnlyList<IStorageFile>>([]);
            }

            IStorageFile result = Substitute.For<IStorageFile>();
            result.Path.Returns(new Uri(answer));
            return Task.FromResult<IReadOnlyList<IStorageFile>>([result]);
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable picker = FileRevealTests.InstallStorageFactory(factory);

        try
        {
            using (FormSettings form = await OpenAsync())
            {
                try
                {
                    GitConfigSettingsPage page = Page(form);
                    SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
                    TextBox name = page.FindControl<TextBox>("GlobalUserName")!;
                    TextBox email = page.FindControl<TextBox>("GlobalUserEmail")!;
                    TextBox commitTemplate = page.FindControl<TextBox>("txtCommitTemplatePath")!;
                    ComboBox encodings = page.FindControl<ComboBox>("Global_FilesEncoding")!;
                    Click(form, header.FindControl<RadioButton>("EffectiveRB")!, MouseButton.Left);
                    page.ReadOnly.Should().BeTrue();
                    encodings.IsEditable.Should().BeTrue();
                    EditablePart(encodings).IsEffectivelyVisible.Should().BeTrue();
                    EditablePart(encodings).IsEffectivelyEnabled.Should().BeFalse();
                    Click(form, header.FindControl<RadioButton>("LocalRB")!, MouseButton.Left);
                    page.ReadOnly.Should().BeFalse();
                    EditablePart(encodings).IsEffectivelyEnabled.Should().BeTrue();
                    EditablePart(encodings).Text.Should().BeNullOrEmpty();
                    Replace(form, name, "Local Name");
                    Replace(form, email, "local@example.test");
                    ComboBox editor = page.FindControl<ComboBox>("GlobalEditor")!;
                    Replace(form, editor.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox"),
                        "parity-editor --wait");
                    ComboBox credentials = page.FindControl<ComboBox>("cbxCredentialHelper")!;
                    Replace(form, EditablePart(credentials), "parity-credential-helper");
                    ComboBox merge = page.FindControl<ComboBox>("_NO_TRANSLATE_cboMergeTool")!;
                    ComboBox diff = page.FindControl<ComboBox>("_NO_TRANSLATE_cboDiffTool")!;
                    Replace(form, EditablePart(merge), "kdiff3");
                    Replace(form, EditablePart(diff), "kdiff3");
                    await WaitUntilAsync(() => page.FindControl<Button>("btnDiffToolCommandSuggest")!.IsEffectivelyEnabled
                        && page.FindControl<Button>("btnMergeToolCommandSuggest")!.IsEffectivelyEnabled);
                    Click(form, page.FindControl<Button>("btnDiffToolCommandSuggest")!, MouseButton.Left);
                    Click(form, page.FindControl<Button>("btnMergeToolCommandSuggest")!, MouseButton.Left);
                    TextBox diffCommand = page.FindControl<TextBox>("txtDiffToolCommand")!;
                    TextBox mergeCommand = page.FindControl<TextBox>("txtMergeToolCommand")!;
                    diffCommand.Text.Should().Contain("$LOCAL").And.Contain("$REMOTE");
                    mergeCommand.Text.Should().Contain("$LOCAL").And.Contain("$REMOTE").And.Contain("$MERGED");
                    TextBox diffToolPath = page.FindControl<TextBox>("txtDiffToolPath")!;
                    TextBox mergeToolPath = page.FindControl<TextBox>("txtMergeToolPath")!;
                    string earlier = Path.Combine(tools, "earlier").ToPosixPath();
                    Replace(form, diffToolPath, earlier);
                    form.PressKey(Key.Tab, PhysicalKey.Tab);
                    Button browseDiff = page.FindControl<Button>("btnDiffToolBrowse")!;
                    Click(form, browseDiff, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 1);
                    diffToolPath.Text.Should().Be(earlier);
                    Click(form, browseDiff, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 2 && diffToolPath.Text == diffPath.ToPosixPath());
                    Click(form, page.FindControl<Button>("btnMergeToolBrowse")!, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 3 && mergeToolPath.Text == mergePath.ToPosixPath());
                    initialQueries[0].Should().NotBeNull();
                    initialQueries[0].LocalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Should().Be(tools);
                    startingLocations[0].Should().NotBeNull();
                    Path.TrimEndingDirectorySeparator(startingLocations[0]!.LocalPath).Should().Be(tools);
                    Replace(form, diffCommand, "fixture-diff");
                    Replace(form, mergeCommand, "fixture-merge");

                    int encodingPrompts = 0;
                    Exception? encodingFailure = null;
                    using IDisposable encodingOpened = Window.WindowOpenedEvent.AddClassHandler<FormAvailableEncodings>((dialog, _) =>
                        Dispatcher.UIThread.Post(() =>
                        {
                            try
                            {
                                dialog.Owner.Should().BeSameAs(form);
                                if (++encodingPrompts == 1)
                                {
                                    dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                                    return;
                                }

                                ListBox available = dialog.FindControl<ListBox>("ListAvailableEncodings")!;
                                Encoding utf16 = available.Items.OfType<Encoding>().Single(item => item.CodePage == Encoding.Unicode.CodePage);
                                available.ScrollIntoView(utf16);
                                DispatcherPump.Wait(async () =>
                                {
                                    await WaitUntilAsync(() => available.ContainerFromItem(utf16) is { IsEffectivelyVisible: true });
                                    return true;
                                });
                                dialog.ClickControl(available.ContainerFromItem(utf16)!);
                                dialog.ClickControl(dialog.FindControl<Button>("ToLeft")!);
                                dialog.PressKey(Key.Enter, PhysicalKey.Enter);
                            }
                            catch (Exception exception)
                            {
                                encodingFailure = exception;
                            }
                            finally
                            {
                                if (dialog.IsVisible)
                                {
                                    dialog.Close();
                                }
                            }
                        }));
                    Button configureEncoding = page.FindControl<Button>("ConfigureEncoding")!;
                    Click(form, configureEncoding, MouseButton.Left);
                    AppSettings.AvailableEncodings.Keys.Should().Equal(Encoding.UTF8.WebName);
                    Click(form, configureEncoding, MouseButton.Left);
                    encodingFailure.Should().BeNull();
                    AppSettings.AvailableEncodings.Keys.Should().Contain(Encoding.Unicode.WebName);
                    Replace(form, EditablePart(encodings), "UTF");
                    EditablePart(encodings).Text.Should().Be("UTF");
                    encodingChoice = encodings.Items.OfType<Encoding>()
                        .Single(candidate => candidate.CodePage == Encoding.Unicode.CodePage);
                    Point toggle = encodings.TranslatePoint(
                        new Point(encodings.Bounds.Width - 9, encodings.Bounds.Height / 2), form)!.Value;
                    form.MouseDown(toggle, MouseButton.Left);
                    form.MouseUp(toggle, MouseButton.Left);
                    await WaitUntilAsync(() => encodings.IsDropDownOpen
                        && encodings.ContainerFromItem(encodingChoice) is { IsEffectivelyVisible: true });
                    Control choice = encodings.ContainerFromItem(encodingChoice)!;
                    choice.GetVisualDescendants().OfType<TextBlock>().Should().Contain(block => block.Text == encodingChoice.EncodingName);
                    TopLevel menu = TopLevel.GetTopLevel(choice)!;
                    Point pick = choice.TranslatePoint(new Rect(choice.Bounds.Size).Center, menu)!.Value;
                    menu.MouseDown(pick, MouseButton.Left);
                    menu.MouseUp(pick, MouseButton.Left);
                    encodings.SelectedItem.Should().Be(encodingChoice);
                    EditablePart(encodings).Text.Should().Be(encodingChoice.EncodingName);
                    Button browse = page.FindControl<Button>("btnCommitTemplateBrowse")!;
                    string? initial = commitTemplate.Text;
                    Click(form, browse, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 4);
                    commitTemplate.Text.Should().Be(initial);
                    Click(form, browse, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 5 && commitTemplate.Text == template);
                    Click(form, page.FindControl<RadioButton>("globalAutoCrlfInput")!, MouseButton.Left);
                    Click(form, header.FindControl<RadioButton>("GlobalRB")!, MouseButton.Left);
                    name.Text.Should().Be("Existing Global");
                    email.Text.Should().Be("global@example.test");
                    Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                    await WaitUntilAsync(() => !form.IsVisible);
                }
                finally
                {
                    form.Close();
                }
            }

            ReadLocal("user.name").Should().Be("Local Name");
            ReadLocal("user.email").Should().Be("local@example.test");
            ReadLocal("core.editor").Should().Be("parity-editor --wait");
            ReadLocal("credential.helper").Should().Be("parity-credential-helper");
            ReadLocal("i18n.filesencoding").Should().Be(encodingChoice!.WebName);
            ReadLocal("difftool.kdiff3.cmd").Should().Be("fixture-diff");
            ReadLocal("mergetool.kdiff3.cmd").Should().Be("fixture-merge");
            ReadLocal("difftool.kdiff3.path").Should().Be(diffPath.ToPosixPath());
            ReadLocal("mergetool.kdiff3.path").Should().Be(mergePath.ToPosixPath());
            ReadLocal("commit.template").Should().Be(template);
            ReadLocal("core.autocrlf").Should().Be("input");
            File.ReadAllText(globalConfig).Should().Contain("Existing Global").And.NotContain("Local Name");

            using FormSettings reopened = await OpenAsync();
            try
            {
                GitConfigSettingsPage page = Page(reopened);
                SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
                Click(reopened, header.FindControl<RadioButton>("LocalRB")!, MouseButton.Left);
                TextBox name = page.FindControl<TextBox>("GlobalUserName")!;
                name.Text.Should().Be("Local Name");
                page.FindControl<TextBox>("txtCommitTemplatePath")!.Text.Should().Be(template);
                ComboBox encodings = page.FindControl<ComboBox>("Global_FilesEncoding")!;
                (encodings.SelectedItem as Encoding).Should().Be(encodingChoice);
                EditablePart(encodings).Text.Should().Be(encodingChoice!.EncodingName);
                page.FindControl<TextBox>("txtDiffToolCommand")!.Text.Should().Be("fixture-diff");
                page.FindControl<TextBox>("txtMergeToolCommand")!.Text.Should().Be("fixture-merge");
                Replace(reopened, name, "Unapproved");
                Click(reopened, reopened.GetTestAccessor().CancelButton, MouseButton.Left);
                await WaitUntilAsync(() => !reopened.IsVisible);
            }
            finally
            {
                reopened.Close();
            }

            ReadLocal("user.name").Should().Be("Local Name");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", priorGlobal);
            AppSettings.AvailableEncodings.Clear();
            foreach ((string key, Encoding encoding) in originalEncodings)
            {
                AppSettings.AvailableEncodings.Add(key, encoding);
            }
        }

        string ReadLocal(string name)
            => module.GitExecutable.GetOutput(new GitArgumentBuilder("config") { "--local", "--get", name }).Trim();

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, GitConfigSettingsPage.GetPageReference()) { Width = 1120, Height = 920 };
            form.Show();
            await WaitUntilAsync(() => Page(form).IsEffectivelyVisible);
            return form;
        }

        static GitConfigSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<GitConfigSettingsPage>().Single();

        static TextBox EditablePart(ComboBox box)
            => box.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");

        static void Replace(Window form, TextBox field, string value)
        {
            form.ClickControl(field);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(value);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Advanced_git_config_input_should_save_every_visible_option_to_the_selected_scope()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        (string Key, string Value)[] settings =
        [
            ("pull.ff", "only"),
            ("pull.rebase", "merges"),
            ("fetch.prune", "true"),
            ("merge.autostash", "true"),
            ("rebase.autostash", "true"),
            ("rebase.autosquash", "true"),
            ("rebase.updaterefs", "true"),
            ("rerere.enabled", "true"),
            ("rerere.autoupdate", "true"),
            ("status.showuntrackedfiles", "all"),
            ("core.untrackedcache", "false"),
            ("core.fsmonitor", "false"),
        ];
        List<(string Key, string Value)> changed = [];
        using (FormSettings form = await OpenLocalAsync())
        {
            try
            {
                foreach ((string key, string value) in settings)
                {
                    ComboBox box = FindBox(form, key);
                    if (!box.IsEffectivelyVisible)
                    {
                        key.Should().Be("rebase.updaterefs");
                        continue;
                    }

                    box.BringIntoView();
                    await WaitUntilAsync(() => box.GetVisualDescendants().OfType<TextBox>().Any(part => part.IsEffectivelyVisible));
                    TextBox editor = box.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");
                    form.ClickControl(editor);
                    form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    form.KeyTextInput(value);
                    form.PressKey(Key.Tab, PhysicalKey.Tab);
                    box.Text.Should().Be(value, key);
                    changed.Add((key, value));
                }

                form.ClickControl(form.FindControl<Button>("buttonOk")!);
                await WaitUntilAsync(() => !form.IsVisible);
            }
            finally
            {
                form.Close();
            }
        }

        using FormSettings reopened = await OpenLocalAsync();
        try
        {
            foreach ((string key, string value) in changed)
            {
                module.GitExecutable.GetOutput(new GitArgumentBuilder("config") { "--local", "--get", key }).Trim().Should().Be(value, key);
                FindBox(reopened, key).Text.Should().Be(value, key);
            }
        }
        finally
        {
            reopened.Close();
        }

        static GitConfigAdvancedSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<GitConfigAdvancedSettingsPage>().Single();

        static ComboBox FindBox(FormSettings form, string key)
        {
            string id = "_NO_TRANSLATE_cbx" + key.Replace(".", string.Empty, StringComparison.Ordinal);
            return Page(form).GetLogicalDescendants().OfType<ComboBox>().Single(box => box.Name == id);
        }

        async Task<FormSettings> OpenLocalAsync()
        {
            FormSettings form = new(commands, new SettingsPageReferenceByType(typeof(GitConfigAdvancedSettingsPage))) { Width = 1100, Height = 900 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            SettingsPageHeader header = (SettingsPageHeader)Page(form).GuiControl;
            form.ClickControl(header.FindControl<RadioButton>("LocalRB")!);
            Page(form).ReadOnly.Should().BeFalse();
            return form;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Colors_settings_input_should_reopen_the_theme_and_use_the_two_distinct_theme_folders()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        ThemeId originalTheme = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        AppSettings.ThemeId = ThemeId.DefaultLight;
        AppSettings.ThemeVariations = [];
        AvaloniaThemeSettings.ApplyAppSettings();
        WinFormsShims.IOsShell previousShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        string[] names =
        [
            "MulticolorBranches", "chkDrawAlternateBackColor", "DrawNonRelativesGray",
            "DrawNonRelativesTextGray", "chkHighlightAuthored", "chkFillRefLabels",
        ];
        Dictionary<string, bool?> picks = [];
        try
        {
            using (FormSettings form = await OpenAsync())
            {
                try
                {
                    ColorsSettingsPage page = Page(form);
                    ComboBox themes = page.FindControl<ComboBox>("_NO_TRANSLATE_cbSelectTheme")!;
                    page.SelectedThemeId.Should().Be(ThemeId.DefaultLight);
                    Click(form, themes, MouseButton.Left);
                    await WaitUntilAsync(() => themes.IsDropDownOpen);
                    object dark = themes.Items.Single(item => string.Equals(item?.ToString(), ThemeId.DefaultDark.Name, StringComparison.OrdinalIgnoreCase))!;
                    await WaitUntilAsync(() => themes.ContainerFromItem(dark) is ComboBoxItem row && TopLevel.GetTopLevel(row) is not null);
                    ComboBoxItem choice = (ComboBoxItem)themes.ContainerFromItem(dark)!;
                    Click(TopLevel.GetTopLevel(choice)!, choice, MouseButton.Left);
                    page.SelectedThemeId.Should().Be(ThemeId.DefaultDark);
                    page.FindControl<Control>("_NO_TRANSLATE_restartNeededPanel")!.IsVisible.Should().BeTrue();
                    CheckBox colorblind = page.FindControl<CheckBox>("chkColorblind")!;
                    Click(form, colorblind, MouseButton.Left);
                    colorblind.IsChecked.Should().BeTrue();
                    CheckBox style = page.FindControl<CheckBox>("chkUseSystemVisualStyle")!;
                    Click(form, style, MouseButton.Left);
                    bool? styleChoice = style.IsChecked;
                    foreach (string name in names)
                    {
                        CheckBox check = page.FindControl<CheckBox>(name)!;
                        bool? initial = check.IsChecked;
                        Click(form, check, MouseButton.Left);
                        check.IsChecked.Should().Be(!initial.GetValueOrDefault());
                        picks.Add(name, check.IsChecked);
                    }

                    SplitButton folders = page.FindControl<SplitButton>("sbOpenThemeFolder")!;
                    MenuFlyout popup = (MenuFlyout)folders.Flyout!;
                    await ClickFolderAsync("tsmiApplicationFolder");
                    await ClickFolderAsync("tsmiUserFolder");
                    ThemePathProvider paths = new();
                    shell.Received(1).TryLaunch(paths.AppThemesDirectory, WinFormsShims.OsShellLaunchKind.ShowInDirectory);
                    paths.UserThemesDirectory.Should().NotBeNull();
                    shell.Received(1).TryLaunch(paths.UserThemesDirectory!, WinFormsShims.OsShellLaunchKind.ShowInDirectory);
                    paths.AppThemesDirectory.Should().NotBe(paths.UserThemesDirectory);
                    Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                    await WaitUntilAsync(() => !form.IsVisible);
                    AppSettings.UseSystemVisualStyle.Value.Should().Be(styleChoice.GetValueOrDefault());

                    async Task ClickFolderAsync(string name)
                    {
                        Click(form, folders, MouseButton.Left);
                        await WaitUntilAsync(() => popup.IsOpen);
                        MenuItem target = popup.Items.OfType<MenuItem>().Single(menu => menu.Name == name);
                        Click(TopLevel.GetTopLevel(target)!, target, MouseButton.Left);
                        await WaitUntilAsync(() => !popup.IsOpen);
                    }
                }
                finally
                {
                    form.Close();
                }
            }

            AppSettings.ThemeId.Should().Be(ThemeId.DefaultDark);
            AppSettings.ThemeVariations.Should().Equal(ThemeVariations.Colorblind);
            using FormSettings reopened = await OpenAsync();
            try
            {
                ColorsSettingsPage page = Page(reopened);
                page.SelectedThemeId.Should().Be(ThemeId.DefaultDark);
                page.FindControl<CheckBox>("chkColorblind")!.IsChecked.Should().BeTrue();
                foreach ((string name, bool? value) in picks)
                {
                    page.FindControl<CheckBox>(name)!.IsChecked.Should().Be(value);
                }
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = previousShell;
            AppSettings.ThemeId = originalTheme;
            AppSettings.ThemeVariations = originalVariations;
            AvaloniaThemeSettings.ApplyAppSettings();
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, ColorsSettingsPage.GetPageReference()) { Width = 1100, Height = 900 };
            form.Show();
            await WaitUntilAsync(() => Page(form).IsEffectivelyVisible);
            return form;
        }

        static ColorsSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<ColorsSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Appearance_settings_input_should_reopen_avatar_dictionary_and_language_choices()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        AppSettings.AvatarProvider.Value = AvatarProvider.Default;
        AppSettings.AvatarFallbackType.Value = AvatarFallbackType.AuthorInitials;
        AppSettings.Translation.Value = "English";
        AppSettings.Dictionary = "none";
        AppSettings.TruncatePathMethod.Value = TruncatePathMethod.None;
        AppSettings.AvatarImageCacheDays.Value = 30;
        (string Name, Func<bool> CurrentValue)[] toggles =
        [
            ("chkShowRelativeDate", () => AppSettings.RelativeDate),
            ("chkShowRepoCurrentBranch", () => AppSettings.ShowRepoCurrentBranch),
            ("chkShowCurrentBranchInVisualStudio", () => AppSettings.ShowCurrentBranchInVisualStudio),
            ("chkEnableAutoScale", () => AppSettings.EnableAutoScale),
            ("ShowAuthorAvatarInCommitInfo", () => AppSettings.ShowAuthorAvatarInCommitInfo),
            ("ShowAuthorAvatarInCommitGraph", () => AppSettings.ShowAuthorAvatarColumn),
        ];
        Dictionary<string, bool> changedToggles = new();
        string canary = Path.Combine(module.WorkingDirGitDir, "parity-avatar-cache");
        File.WriteAllText(canary, "cached fixture");
        IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
        cleaner.ClearCacheAsync().Returns(_ =>
        {
            File.Delete(canary);
            return Task.CompletedTask;
        });
        _serviceContainer.AddService<IAvatarCacheCleaner>(cleaner);
        WinFormsShims.IOsShell previousShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        using TcpListener avatarServer = new(IPAddress.Loopback, 0);
        avatarServer.Start();
        int avatarPort = ((IPEndPoint)avatarServer.LocalEndpoint).Port;
        string avatarTemplate = $"http://127.0.0.1:{avatarPort}/avatar?email={{email}}&size={{imagesize}}";
        const string language = "German";
        try
        {
            using (FormSettings form = await OpenAsync())
            {
                try
                {
                    AppearanceSettingsPage page = Page(form);
                    ComboBox provider = page.FindControl<ComboBox>("AvatarProvider")!;
                    ComboBox fallback = page.FindControl<ComboBox>("_NO_TRANSLATE_NoImageService")!;
                    ComboBox dictionary = page.FindControl<ComboBox>("Dictionary")!;
                    ComboBox languages = page.FindControl<ComboBox>("Language")!;
                    TextBox custom = page.FindControl<TextBox>("txtCustomAvatarTemplate")!;
                    foreach ((string name, Func<bool> currentValue) in toggles)
                    {
                        CheckBox check = page.FindControl<CheckBox>(name)!;
                        if (!check.IsEffectivelyVisible)
                        {
                            name.Should().Be("chkShowCurrentBranchInVisualStudio");
                            OperatingSystem.IsWindows().Should().BeFalse();
                            continue;
                        }

                        bool before = currentValue();
                        check.IsChecked.Should().Be(before);
                        Click(form, check, MouseButton.Left);
                        check.IsChecked.Should().Be(!before);
                        changedToggles.Add(name, !before);
                    }

                    await ChooseAsync(form, page.FindControl<ComboBox>("truncatePathMethod")!, 3);
                    NumericUpDown cacheDays = page.FindControl<NumericUpDown>("_NO_TRANSLATE_DaysToCacheImages")!;
                    TextBox cacheDaysEditor = cacheDays.GetVisualDescendants().OfType<TextBox>().Single();
                    form.ClickControl(cacheDaysEditor);
                    form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    form.KeyTextInput("47");
                    form.PressKey(Key.Tab, PhysicalKey.Tab);
                    cacheDays.Value.Should().Be(47);
                    custom.IsVisible.Should().BeFalse();
                    await ChooseAsync(form, provider, Array.IndexOf(Enum.GetValues<AvatarProvider>(), AvatarProvider.Custom));
                    custom.IsVisible.Should().BeTrue();
                    form.ClickControl(custom);
                    form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    form.KeyTextInput(avatarTemplate);
                    await ChooseAsync(form, fallback, Array.IndexOf(Enum.GetValues<AvatarFallbackType>(), AvatarFallbackType.Retro));
                    Click(form, dictionary, MouseButton.Left);
                    await WaitUntilAsync(() => dictionary.IsDropDownOpen && dictionary.Items.Contains("en-US"));
                    await ChoosePopupItemAsync(dictionary, dictionary.Items.IndexOf("en-US"));
                    await ChooseAsync(form, languages, languages.Items.IndexOf(language));
                    foreach (string name in new[] { "helpTranslate", "downloadDictionary" })
                    {
                        Click(form, page.FindControl<HyperlinkButton>(name)!, MouseButton.Left);
                    }

                    shell.Received(2).TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri);
                    Click(form, page.FindControl<Button>("ClearImageCache")!, MouseButton.Left);
                    await WaitUntilAsync(() => !File.Exists(canary));
                    Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                    await WaitUntilAsync(() => !form.IsVisible);
                }
                finally
                {
                    form.Close();
                }
            }

            AppSettings.AvatarProvider.Value.Should().Be(AvatarProvider.Custom);
            AppSettings.AvatarFallbackType.Value.Should().Be(AvatarFallbackType.Retro);
            AppSettings.CustomAvatarTemplate.Value.Should().Be(avatarTemplate);
            AppSettings.Dictionary.Should().Be("en-US");
            AppSettings.Translation.Value.Should().Be(language);
            AppSettings.AvatarImageCacheDays.Value.Should().Be(47);
            foreach ((string name, Func<bool> currentValue) in toggles.Where(toggle => changedToggles.ContainsKey(toggle.Name)))
            {
                currentValue().Should().Be(changedToggles[name]);
            }

            PathFormatter formatter = new(Typeface.Default, 12);
            formatter.FormatTextForDrawing(240, "nested/file.txt", "nested/file.txt").text.Should().Be("file.txt");
            using FormSettings reopened = await OpenAsync();
            try
            {
                AppearanceSettingsPage page = Page(reopened);
                page.FindControl<TextBox>("txtCustomAvatarTemplate")!.Text.Should().Be(avatarTemplate);
                page.FindControl<ComboBox>("Dictionary")!.SelectedItem.Should().Be("en-US");
                page.FindControl<ComboBox>("Language")!.SelectedItem.Should().Be(language);
                page.FindControl<ComboBox>("truncatePathMethod")!.SelectedIndex.Should().Be(3);
                page.FindControl<NumericUpDown>("_NO_TRANSLATE_DaysToCacheImages")!.Value.Should().Be(47);
                foreach ((string name, bool expected) in changedToggles)
                {
                    page.FindControl<CheckBox>(name)!.IsChecked.Should().Be(expected);
                }

                await ChooseAsync(reopened, page.FindControl<ComboBox>("AvatarProvider")!,
                    Array.IndexOf(Enum.GetValues<AvatarProvider>(), AvatarProvider.None));
                Click(reopened, reopened.GetTestAccessor().CancelButton, MouseButton.Left);
                await WaitUntilAsync(() => !reopened.IsVisible);
            }
            finally
            {
                reopened.Close();
            }

            AppSettings.AvatarProvider.Value.Should().Be(AvatarProvider.Custom);
            await VerifyInstalledResourcesAsync();
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = previousShell;
            AppSettings.Translation.Value = "English";
            ResourceManager.TranslatedStrings.Reinitialize();
            GitUI.TranslatedStrings.Reinitialize();
        }

        async Task VerifyInstalledResourcesAsync()
        {
            FieldInfo activeTranslation = typeof(AppSettings).GetField("_currentTranslation", BindingFlags.Static | BindingFlags.NonPublic)!;
            string? previousTranslation = (string?)activeTranslation.GetValue(null);
            try
            {
                AppSettings.CurrentTranslation = null;
                using FormSettings localized = await OpenAsync();
                Page(localized).FindControl<TextBlock>("lblLanguage")!.Text.Should().Be("Sprache (Neustart erforderlich)");
                localized.Close();
            }
            finally
            {
                AppSettings.CurrentTranslation = previousTranslation;
            }

            using EditNetSpell editor = new();
            Window editorWindow = new() { Content = editor };
            try
            {
                editorWindow.Show();
                EditNetSpellTestSupport.Accessor spell = editor.GetSpellTestAccessor();
                editorWindow.ClickControl(spell.TextBox);
                editorWindow.KeyTextInput("This sentnce has an error.");
                await WaitUntilAsync(() => spell.MisspelledWords.Any(range => editor.Text[range.Start..range.End] == "sentnce"));
                File.Exists(Path.Combine(spell.DictionaryPath, "en-US.dic")).Should().BeTrue();
            }
            finally
            {
                editorWindow.Close();
            }

            byte[] avatar = AvatarImage.Encode(Images.User80);
            using CancellationTokenSource deadline = new(TestTimeouts.Operation);
            IAvatarProvider persistedProvider = AvatarService.CreateAvatarProvider(AppSettings.AvatarProvider.Value, null)!;
            Task<string?> request = RespondAsync();
            byte[]? loaded = await persistedProvider.GetAvatarAsync("fixture@example.invalid", "Parity", 32).WaitAsync(deadline.Token);
            loaded.Should().Equal(avatar);
            (await request).Should().Be("GET /avatar?email=fixture%40example.invalid&size=32 HTTP/1.1");

            async Task<string?> RespondAsync()
            {
                using TcpClient client = await avatarServer.AcceptTcpClientAsync(deadline.Token);
                await using NetworkStream stream = client.GetStream();
                using StreamReader reader = new(stream, leaveOpen: true);
                string? requestLine = await reader.ReadLineAsync(deadline.Token);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(deadline.Token)))
                {
                }

                byte[] response = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {avatar.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response, deadline.Token);
                await stream.WriteAsync(avatar, deadline.Token);
                return requestLine;
            }
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, AppearanceSettingsPage.GetPageReference()) { Width = 1150, Height = 930 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        static AppearanceSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<AppearanceSettingsPage>().Single();

        static async Task ChooseAsync(Window form, ComboBox combo, int index)
        {
            Click(form, combo, MouseButton.Left);
            await WaitUntilAsync(() => combo.IsDropDownOpen);
            await ChoosePopupItemAsync(combo, index);
        }

        static async Task ChoosePopupItemAsync(ComboBox combo, int index)
        {
            await WaitUntilAsync(() => combo.ContainerFromIndex(index) is ComboBoxItem row && TopLevel.GetTopLevel(row) is not null);
            ComboBoxItem item = (ComboBoxItem)combo.ContainerFromIndex(index)!;
            Click(TopLevel.GetTopLevel(item)!, item, MouseButton.Left);
            await WaitUntilAsync(() => combo.SelectedIndex == index && !combo.IsDropDownOpen);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Hotkey_settings_input_should_discard_then_persist_a_binding_and_execute_its_browse_action()
    {
        AppSettings.SerializedHotkeys.Value = string.Empty;
        CreateRepositoryWithInitialCommit();
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        GitUICommands commands = new(_serviceContainer, module);
        foreach (bool accept in new[] { false, true })
        {
            using FormSettings form = new(commands, ScriptsSettingsPage.GetPageReference()) { Width = 1120, Height = 860 };
            form.Show();
            try
            {
                await NavigateFromScriptsToHotkeysAsync(form);
                ControlHotkeys editor = await PickCommitAsync(form);
                TextboxHotkey input = editor.FindControl<TextboxHotkey>("txtHotkey")!;
                Button apply = editor.FindControl<Button>("bApply")!;
                Button clear = editor.FindControl<Button>("bClear")!;
                Button reset = editor.FindControl<Button>("bResetToDefaults")!;
                Click(form, input, MouseButton.Left);
                form.PressKey(Key.F6, PhysicalKey.F6, RawInputModifiers.Control);
                input.KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F6);
                Click(form, apply, MouseButton.Left);
                SelectedCommit(editor).KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F6);
                TreeView tree = form.GetTestAccessor().SettingsTreeView.FindControl<TreeView>("treeView1")!;
                TreeViewItem scripts = tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .Single(item => item.Tag is ScriptsSettingsPage);
                await ClickSettingsTreeItemAsync(form, scripts);
                await NavigateFromScriptsToHotkeysAsync(form);
                editor = await PickCommitAsync(form);
                SelectedCommit(editor).KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F6);
                if (accept)
                {
                    await PickCommitAsync(form);
                    Click(form, clear, MouseButton.Left);
                    SelectedCommit(editor).KeyData.Should().Be(WinFormsShims.Keys.None);
                    Click(form, reset, MouseButton.Left);
                    editor = await PickCommitAsync(form);
                    SelectedCommit(editor).KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.Space);
                    Click(form, input, MouseButton.Left);
                    form.PressKey(Key.F6, PhysicalKey.F6, RawInputModifiers.Control);
                    Click(form, apply, MouseButton.Left);
                }

                Click(form, accept ? form.FindControl<Button>("buttonOk")! : form.GetTestAccessor().CancelButton, MouseButton.Left);
                await WaitUntilAsync(() => !form.IsVisible);
                IHotkeySettingsLoader loader = _serviceContainer.GetRequiredService<IHotkeySettingsLoader>();
                loader.LoadHotkeys(FormBrowse.HotkeySettingsName)
                    .Single(command => command.CommandCode == (int)FormBrowse.Command.Commit).KeyData
                    .Should().Be(WinFormsShims.Keys.Control | (accept ? WinFormsShims.Keys.F6 : WinFormsShims.Keys.Space));
            }
            finally
            {
                form.Close();
            }
        }

        using (FormSettings reopened = new(commands, HotkeysSettingsPage.GetPageReference()) { Width = 1120, Height = 860 })
        {
            reopened.Show();
            try
            {
                ControlHotkeys editor = await PickCommitAsync(reopened);
                SelectedCommit(editor).KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F6);
            }
            finally
            {
                reopened.Close();
            }
        }

        using FormBrowse browse = new(commands, new BrowseArguments());
        int commits = 0;
        WindowBase? commitOwner = null;
        using IDisposable observed = Window.WindowOpenedEvent.AddClassHandler<FormCommit>((commit, _) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                commitOwner = commit.Owner;
                commits++;
                commit.Close();
            });
        });
        browse.Show();
        try
        {
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            browse.PressKey(Key.F6, PhysicalKey.F6, RawInputModifiers.Control);
            commits.Should().Be(1);
            commitOwner.Should().BeSameAs(browse);
            module.GitExecutable.GetOutput("status --porcelain").Should().BeNullOrWhiteSpace();
        }
        finally
        {
            browse.Close();
        }

        static async Task NavigateFromScriptsToHotkeysAsync(FormSettings form)
        {
            SettingsTreeViewUserControl settingsTree = form.GetTestAccessor().SettingsTreeView;
            TreeView tree = settingsTree.FindControl<TreeView>("treeView1")!;
            await WaitUntilAsync(() => tree.SelectedItem is TreeViewItem { Tag: ScriptsSettingsPage });
            TreeViewItem scripts = (TreeViewItem)tree.SelectedItem!;
            await ClickSettingsTreeItemAsync(form, scripts);
            form.PressKey(Key.Down, PhysicalKey.ArrowDown);
            await WaitUntilAsync(() => tree.SelectedItem is TreeViewItem { Tag: HotkeysSettingsPage });
        }

        static HotkeyCommand SelectedCommit(ControlHotkeys editor)
            => editor.FindControl<ListBox>("listMappings")!.Items.Cast<HotkeyCommand>()
                .Single(command => command.CommandCode == (int)FormBrowse.Command.Commit);

        static async Task<ControlHotkeys> PickCommitAsync(FormSettings form)
            => (await PickBrowseHotkeyAsync(form, FormBrowse.Command.Commit)).Editor;
    }

    private static async Task ClickSettingsTreeItemAsync(FormSettings form, TreeViewItem item)
    {
        item.BringIntoView();
        Control? header = null;
        await WaitUntilAsync(() =>
        {
            using WriteableBitmap? frame = form.CaptureRenderedFrame();
            header = item.GetVisualDescendants().OfType<ContentPresenter>()
                .SingleOrDefault(control => control.Name == "PART_HeaderPresenter" && control.TemplatedParent == item);
            return header?.TranslatePoint(new Rect(header.Bounds.Size).Center, form) is not null;
        });
        form.ClickControl(header!);
    }

    private static async Task<(ControlHotkeys Editor, HotkeyCommand Command)> PickBrowseHotkeyAsync(FormSettings form, FormBrowse.Command command)
    {
        HotkeysSettingsPage page = form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<HotkeysSettingsPage>().Single();
        await WaitUntilAsync(() => TopLevel.GetTopLevel(page) == form);
        ControlHotkeys editor = page.FindControl<ControlHotkeys>("controlHotkeys")!;
        ListBox scopes = editor.FindControl<ListBox>("cmbSettings")!;
        HotkeySettings browseScope = scopes.Items.Cast<HotkeySettings>().Single(scope => scope.Name == FormBrowse.HotkeySettingsName);
        scopes.ScrollIntoView(browseScope);
        await WaitUntilAsync(() => scopes.ContainerFromItem(browseScope) is { IsEffectivelyVisible: true });
        form.ClickControl(scopes.ContainerFromItem(browseScope)!);
        ListBox mappings = editor.FindControl<ListBox>("listMappings")!;
        HotkeyCommand mapping = mappings.Items.Cast<HotkeyCommand>().Single(candidate => candidate.CommandCode == (int)command);
        mappings.ScrollIntoView(mapping);
        await WaitUntilAsync(() => mappings.ContainerFromItem(mapping) is { IsEffectivelyVisible: true });
        // The virtual row can be realized before its scroll offset is arranged.
        form.UpdateLayout();
        form.ClickControl(mappings.ContainerFromItem(mapping)!);
        mappings.SelectedItem.Should().BeSameAs(mapping);
        return (editor, mapping);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(0, true)]
    [TestCase(60, true)]
    [TestCase(5, false)]
    [TestCase(0, true, true)]
    public async Task Background_fetch_should_run_the_configured_command_and_notify_after_success(int interval, bool onOpen, bool fetchSubmodules = false)
    {
        using GitModuleTestHelper repository = new("scheduled-fetch");
        using GitModuleTestHelper? remote = fetchSubmodules ? new("scheduled-fetch-remote") : null;
        if (remote is not null)
        {
            repository.AddSubmodule(remote, "nested");
            IGitModule nested = repository.Module.GetSubmodule("nested");
            nested.IsValidGitWorkingDir().Should().BeTrue();
            nested.GitExecutable.RunCommand("config --local protocol.file.allow always").Should().BeTrue();
            remote.Module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "after-clone" }).Should().BeTrue();
        }

        GitModule module = repository.Module;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "fixture" }).Should().BeTrue();
        SettingsSource settings = Substitute.For<SettingsSource>();
        IGitPluginSettingsContainer container = Substitute.For<IGitPluginSettingsContainer>();
        container.GetSettingsSource().Returns(settings);
        BackgroundFetchPlugin plugin = new() { SettingsContainer = container };
        ISetting[] options = plugin.GetSettings().ToArray();
        settings.GetValue(options[0].Name).Returns("branch scheduled");
        settings.GetValue(options[1].Name).Returns(interval.ToString(System.Globalization.CultureInfo.InvariantCulture));
        settings.GetValue(options[2].Name).Returns("true");
        settings.GetValue(options[3].Name).Returns(fetchSubmodules ? "true" : "false");
        settings.GetValue(options[4].Name).Returns(onOpen ? "true" : "false");

        // On Windows the process check also sees Git commands in unrelated repositories and other test hosts.
        IGitModule scheduledModule = Substitute.For<IGitModule>();
        scheduledModule.IsValidGitWorkingDir().Returns(module.IsValidGitWorkingDir());
        scheduledModule.GetEffectiveSettings().Returns(module.GetEffectiveSettings());
        scheduledModule.GitExecutable.Returns(module.GitExecutable);
        scheduledModule.IsRunningGitProcess().Returns(interval == 0, false);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(scheduledModule);
        TaskCompletionSource refreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        commands.RepoChangedNotifier.When(notifier => notifier.Notify()).Do(_ => refreshed.TrySetResult());

        plugin.Register(commands);
        try
        {
            await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            scheduledModule.Received(interval == 0 ? 2 : 1).IsRunningGitProcess();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("show-ref") { "--verify", "--quiet", "refs/heads/scheduled" }).Should().BeTrue();
            if (remote is not null)
            {
                IGitModule nested = module.GetSubmodule("nested");
                nested.GitExecutable.GetOutput("rev-parse --verify refs/remotes/origin/after-clone").Trim()
                    .Should().Be(remote.Module.GetCurrentCheckout().ToString());
            }

            commands.RepoChangedNotifier.Received(1).Notify();
        }
        finally
        {
            plugin.Unregister(commands);
        }

        container.Received(1).SetSettingsSource(null);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(typeof(AutoCompileSubModulesPlugin), 3)]
    [TestCase(typeof(BackgroundFetchPlugin), 5)]
    [TestCase(typeof(DeleteUnusedBranchesPlugin), 10)]
    [TestCase(typeof(FindLargeFilesPlugin), 1)]
    [TestCase(typeof(GitHub3Plugin), 3)]
    [TestCase(typeof(GitStatisticsPlugin), 3)]
    [TestCase(typeof(GourcePlugin), 2)]
    [TestCase(typeof(ProxySwitcherPlugin), 4)]
    public async Task Plugin_settings_input_should_restore_every_editable_value_in_the_repository_scope(Type pluginType, int editableSettings)
    {
        IGitPlugin instance = (IGitPlugin)Activator.CreateInstance(pluginType)!;
        ISetting[] settings = [.. instance.GetSettings()];
        bool registeredByTest;
        lock (PluginRegistry.Plugins)
        {
            registeredByTest = PluginRegistry.Plugins.All(plugin => plugin.GetType() != pluginType);
            if (registeredByTest)
            {
                PluginRegistry.Plugins.Add(instance);
            }
        }

        try
        {
            GitModule module = CreateRepositoryWithInitialCommit();
            GitUICommands commands = new(_serviceContainer, module);
            SettingsPageReferenceByType reference = new(pluginType);
            Dictionary<int, object?> expected = [];
            using (FormSettings form = await OpenAsync())
            {
                Control[] editors = GetEditors(form);
                for (int row = 0; row < editors.Length; row++)
                {
                    Control editor = editors[row];
                    if (editor is HyperlinkButton or TextBox { IsReadOnly: true })
                    {
                        continue;
                    }

                    editor.BringIntoView();
                    form.UpdateLayout();
                    switch (editor)
                    {
                        case CheckBox toggle:
                            bool check = toggle.IsChecked != true;
                            form.ClickControl(toggle);
                            if (toggle.IsChecked != check)
                            {
                                form.ClickControl(toggle);
                            }

                            toggle.IsChecked.Should().Be(check);
                            break;
                        case NumericUpDown number:
                            decimal value = number.Value == 37 ? 41 : 37;
                            TextBox numberText = number.GetVisualDescendants().OfType<TextBox>().Single();
                            EnterText(form, numberText, value.ToString(System.Globalization.CultureInfo.CurrentCulture));
                            form.PressKey(Key.Tab, PhysicalKey.Tab);
                            number.Value.Should().Be(value);
                            break;
                        case TextBox text:
                            string input = settings[row] is NumberSetting<float> ? "37" : $"fixture-option-{row}";
                            EnterText(form, text, input);
                            text.Text.Should().Be(input);
                            break;
                        default:
                            throw new InvalidOperationException($"Unexpected editor for {pluginType.Name}, row {row}: {editor.GetType().Name}");
                    }

                    expected.Add(row, ReadValue(editor));
                }

                expected.Should().HaveCount(editableSettings);
                form.ClickControl(form.FindControl<Button>("buttonOk")!);
                await WaitUntilAsync(() => !form.IsVisible);
            }

            using FormSettings reopened = await OpenAsync();
            Control[] restored = GetEditors(reopened);
            foreach ((int row, object? value) in expected)
            {
                ReadValue(restored[row]).Should().Be(value, $"the value for {pluginType.Name}, row {row}, should reopen");
            }

            reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);

            async Task<FormSettings> OpenAsync()
            {
                FormSettings form = new(commands, reference) { Width = 1220, Height = 900 };
                form.Show();
                try
                {
                    PluginSettingsPage page = Page(form);
                    await WaitUntilAsync(() => TopLevel.GetTopLevel(page) == form && page.IsEffectivelyVisible);
                    Control header = (Control)page.GuiControl;
                    RadioButton effective = header.FindControl<RadioButton>("EffectiveRB")!;
                    if (effective.IsChecked != true)
                    {
                        form.ClickControl(effective);
                    }

                    using IDisposable? frame = form.CaptureRenderedFrame();
                    form.TryFindResource("GitExtensionsKnownColorControlDarkBrush", form.ActualThemeVariant, out object? disabledText).Should().BeTrue();
                    Color disabledColor = ((ISolidColorBrush)disabledText!).Color;
                    Grid table = page.FindControl<Grid>("tableLayoutPanel1")!.Children.OfType<Grid>().Single();
                    table.Children.OfType<TextBlock>().Select(caption => (caption.Foreground as ISolidColorBrush)?.Color)
                        .Should().OnlyContain(color => color == disabledColor);
                    GetEditors(form).Should().OnlyContain(editor => !editor.IsEffectivelyEnabled);

                    RadioButton local = header.FindControl<RadioButton>("LocalRB")!;
                    if (local.IsChecked != true)
                    {
                        form.ClickControl(local);
                    }

                    local.IsChecked.Should().BeTrue();
                    form.UpdateLayout();
                    return form;
                }
                catch
                {
                    ((IDisposable)form).Dispose();
                    throw;
                }
            }

            PluginSettingsPage Page(FormSettings form)
                => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<PluginSettingsPage>()
                    .Single(page => page.PageReference.Equals(reference));

            Control[] GetEditors(FormSettings form)
                => Page(form).FindControl<Grid>("tableLayoutPanel1")!.Children.OfType<Grid>().Single()
                    .Children.Where(control => Grid.GetColumn(control) == 1).OrderBy(Grid.GetRow).ToArray();
        }
        finally
        {
            if (registeredByTest)
            {
                lock (PluginRegistry.Plugins)
                {
                    PluginRegistry.Plugins.Remove(instance);
                }
            }
        }

        return;

        static void EnterText(FormSettings form, TextBox editor, string text)
        {
            form.ClickControl(editor);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(text);
        }

        static object? ReadValue(Control editor)
            => editor switch
            {
                CheckBox toggle => toggle.IsChecked,
                NumericUpDown number => number.Value,
                TextBox text => text.Text,
                _ => throw new ArgumentException("The editor type has no persisted value.", nameof(editor)),
            };
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Git_paths_and_home_input_should_keep_the_approved_locations_after_reopening()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        string commandName = OperatingSystem.IsWindows() ? "git.exe" : "git";
        PathUtil.TryFindFullPath(commandName, out string? gitPath).Should().BeTrue();
        string customHome = Directory.CreateDirectory(Path.Combine(module.WorkingDirGitDir, "fixture home")).FullName;
        File.WriteAllText(Path.Combine(customHome, ".gitconfig"), "[user]\n\tname = Fixture Home\n");
        string previousGit = AppSettings.GitCommandValue;
        string previousTools = AppSettings.LinuxToolsDir;
        string originalHome = AppSettings.CustomHomeDir;
        bool originalUserProfileHome = AppSettings.UserProfileHomeDir;
        string[] names = ["PATH", "HOME", "DISPLAY", "SSH_ASKPASS", "SSH_ASKPASS_REQUIRE"];
        Dictionary<string, string?> previousEnvironment = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        int requests = 0;
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile chosen = Substitute.For<IStorageFile>();
        chosen.Path.Returns(new Uri(gitPath!));
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
            Task.FromResult<IReadOnlyList<IStorageFile>>(++requests == 1 ? [] : [chosen]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable picker = FileRevealTests.InstallStorageFactory(factory);
        IEnvironmentAbstraction previousDiscovery = FormFixHomeTestSupport.EnvironmentAbstraction;
        IEnvironmentAbstraction discovery = Substitute.For<IEnvironmentAbstraction>();
        discovery.GetEnvironmentVariable("HOME").Returns(_ => Environment.GetEnvironmentVariable("HOME"));
        discovery.GetFolderPath(Environment.SpecialFolder.Personal).Returns(string.Empty);
        FormFixHomeTestSupport.EnvironmentAbstraction = discovery;
        try
        {
            using (FormSettings form = await OpenAsync())
            {
                try
                {
                    GitSettingsPage page = Page(form);
                    TextBox path = page.FindControl<TextBox>("GitPath")!;
                    Button browse = page.FindControl<Button>("BrowseGitPath")!;
                    string? initial = path.Text;
                    Click(form, browse, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 1);
                    path.Text.Should().Be(initial);
                    Click(form, browse, MouseButton.Left);
                    await WaitUntilAsync(() => requests == 2 && path.Text == gitPath);
                    await ChangeHomeAsync(form, approve: false);
                    AppSettings.CustomHomeDir.Value.Should().Be(originalHome);
                    await ChangeHomeAsync(form, approve: true);
                    AppSettings.CustomHomeDir.Value.Should().Be(customHome);
                    EnvironmentConfiguration.GetHomeDir().Should().Be(customHome);
                    Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                    await WaitUntilAsync(() => !form.IsVisible);
                }
                finally
                {
                    form.Close();
                }
            }

            AppSettings.GitCommandValue.Should().Be(gitPath);
            module.GitExecutable.GetOutput("--version").Should().Contain("git version");
            using FormSettings reopened = await OpenAsync();
            try
            {
                Page(reopened).FindControl<TextBox>("GitPath")!.Text.Should().Be(gitPath);
                await ChangeHomeAsync(reopened, approve: false, verifyLoaded: true);
                AppSettings.CustomHomeDir.Value.Should().Be(customHome);
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            FormFixHomeTestSupport.EnvironmentAbstraction = previousDiscovery;
            AppSettings.GitCommandValue = previousGit;
            AppSettings.LinuxToolsDir = previousTools;
            AppSettings.CustomHomeDir.Value = originalHome;
            AppSettings.UserProfileHomeDir.Value = originalUserProfileHome;
            foreach ((string name, string? value) in previousEnvironment)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, GitSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        async Task ChangeHomeAsync(FormSettings form, bool approve, bool verifyLoaded = false)
        {
            TaskCompletionSource completion = new();
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormFixHome>((dialog, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        dialog.Owner.Should().BeSameAs(form);
                        dialog.FindControl<Button>("ok")!.IsDefault.Should().BeTrue();
                        RadioButton other = dialog.FindControl<RadioButton>("otherHome")!;
                        TextBox folder = dialog.FindControl<TextBox>("otherHomeDir")!;
                        if (verifyLoaded)
                        {
                            other.IsChecked.Should().BeTrue();
                            folder.Text.Should().Be(customHome);
                        }
                        else
                        {
                            Click(dialog, other, MouseButton.Left);
                            Click(dialog, folder, MouseButton.Left);
                            dialog.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                            dialog.KeyTextInput(customHome);
                        }

                        if (approve)
                        {
                            dialog.PressKey(Key.Enter, PhysicalKey.Enter);
                        }
                        else
                        {
                            dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                        }

                        dialog.IsVisible.Should().BeFalse();
                        completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        dialog.Close();
                        completion.TrySetException(ex);
                    }
                }));
            Click(form, Page(form).FindControl<Button>("ChangeHomeButton")!, MouseButton.Left);
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }

        static GitSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<GitSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Checklist_git_discovery_input_should_reopen_with_a_working_command()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        string initial = AppSettings.GitCommandValue;
        string missing = Path.Combine(module.WorkingDirGitDir, "missing-git");
        using IDisposable nativeMessages = DialogTestSupport.UseNativeMessageBoxes();
        try
        {
            string discovered;
            using (FormSettings form = new(commands, ChecklistSettingsPage.GetPageReference()) { Width = 1120, Height = 880 })
            {
                form.Show();
                ChecklistSettingsPage checklist = form.GetLogicalDescendants().OfType<ChecklistSettingsPage>().Single();
                await WaitUntilAsync(() => checklist.IsEffectivelyVisible);
                TaskCompletionSource acknowledged = new();
                using IDisposable message = DialogTestSupport.OnMessageBoxOpened(dialog =>
                {
                    try
                    {
                        dialog.Owner.Should().BeSameAs(form);
                        AppSettings.GitCommandValue.Should().NotBe(missing);
                        Button ok = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "OK"));
                        Click(dialog, ok, MouseButton.Left);
                        acknowledged.SetResult();
                    }
                    catch (Exception exception)
                    {
                        dialog.Close();
                        acknowledged.TrySetException(exception);
                    }
                });
                AppSettings.GitCommandValue = missing;
                Click(form, checklist.FindControl<Button>("GitFound")!, MouseButton.Left);
                await acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(20));
                GitSettingsPage git = form.GetLogicalDescendants().OfType<GitSettingsPage>().Single();
                await WaitUntilAsync(() => git.IsEffectivelyVisible);
                discovered = git.FindControl<TextBox>("GitPath")!.Text!;
                discovered.Should().Be(AppSettings.GitCommandValue).And.NotBe(missing);
                Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                await WaitUntilAsync(() => !form.IsVisible);
            }

            using FormSettings reopened = new(commands, GitSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            reopened.Show();
            GitSettingsPage page = reopened.GetLogicalDescendants().OfType<GitSettingsPage>().Single();
            await WaitUntilAsync(() => page.IsEffectivelyVisible);
            page.FindControl<TextBox>("GitPath")!.Text.Should().Be(discovered);
            new Executable(AppSettings.GitCommandValue, module.WorkingDir).GetOutput("--version").Should().Contain("git version");
            Click(reopened, reopened.FindControl<Button>("buttonCancel")!, MouseButton.Left);
        }
        finally
        {
            AppSettings.GitCommandValue = initial;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Effective_Git_advanced_settings_should_restore_native_disabled_colors_and_allow_local_editing()
    {
        GitUICommands commands = new(_serviceContainer, CreateRepositoryWithInitialCommit());
        using FormSettings form = new(commands, new SettingsPageReferenceByType(typeof(GitConfigAdvancedSettingsPage))) { Width = 1120, Height = 880 };
        form.Show();
        GitConfigAdvancedSettingsPage page = form.GetLogicalDescendants().OfType<GitConfigAdvancedSettingsPage>().Single();
        await WaitUntilAsync(() => page.IsEffectivelyVisible);
        Control header = (Control)page.GuiControl;
        RadioButton effective = header.FindControl<RadioButton>("EffectiveRB")!;
        if (effective.IsChecked != true)
        {
            Click(form, effective, MouseButton.Left);
        }

        Label caption = page.FindControl<Label>("lblPullFF")!;
        Grid settings = page.FindControl<Grid>("tlpnlMain")!;
        ComboBox field = settings.Children.OfType<ComboBox>().Single(combo => Grid.GetRow(combo) == 0);
        using (form.CaptureRenderedFrame())
        {
            field.IsEffectivelyEnabled.Should().BeFalse();
            form.TryFindResource("GitExtensionsTransparentBrush", form.ActualThemeVariant, out object? transparent).Should().BeTrue();
            settings.Children.OfType<Button>().Where(icon => icon.Name!.StartsWith("pic", StringComparison.Ordinal))
                .Should().NotBeEmpty().And.OnlyContain(icon => ReferenceEquals(icon.Background, transparent));
            form.TryFindResource("GitExtensionsKnownColorControlDarkBrush", form.ActualThemeVariant, out object? disabledText).Should().BeTrue();
            ((ISolidColorBrush)caption.Foreground!).Color.Should().Be(((ISolidColorBrush)disabledText!).Color);
            field.IsEditable.Should().BeTrue();
            Border surface = field.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Background");
            Border inset = field.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "EditInset");
            TextBox editor = field.GetVisualDescendants().OfType<TextBox>().Single(textBox => textBox.Name == "PART_EditableTextBox");
            Border editorSurface = editor.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement");
            CheckColor(surface.Background, "GitExtensionsNativeComboDisabledFaceBrush");
            CheckColor(surface.BorderBrush, "GitExtensionsNativeComboDisabledBorderBrush");
            inset.IsVisible.Should().BeTrue();
            CheckColor(inset.Background, "GitExtensionsNativeComboDisabledEditBrush");
            CheckColor(editor.Foreground, "GitExtensionsNativeComboDisabledTextBrush");
            ((ISolidColorBrush)editorSurface.Background!).Color.A.Should().Be(0, "the editable combo paints its disabled field in the inset");
        }

        Click(form, header.FindControl<RadioButton>("LocalRB")!, MouseButton.Left);
        await WaitUntilAsync(() => field.IsEffectivelyEnabled);
        CheckColor(field.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Background").Background,
            "GitExtensionsNativeComboEditBackgroundBrush");
        Click(form, form.FindControl<Button>("buttonCancel")!, MouseButton.Left);

        void CheckColor(IBrush? brush, string key)
        {
            form.TryFindResource(key, form.ActualThemeVariant, out object? expected).Should().BeTrue();
            brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(((ISolidColorBrush)expected!).Color);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Checklist_registry_input_should_discover_installed_Git_and_reopen_the_installed_global_editor()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("The Git for Windows registry discovery route is Windows-only.");
            return;
        }

        const string uninstallKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Git_is1";
        string? install = Microsoft.Win32.Registry.GetValue(uninstallKey, "InstallLocation", null) as string;
        string editorPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        string? registryGit = install is null ? null : Path.Combine(install, "bin", "git.exe");
        if (!File.Exists(registryGit) || !File.Exists(editorPath))
        {
            Assert.Ignore("This route requires registered Git for Windows and the installed Windows editor.");
            return;
        }

        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        using AppSettingsTestScope settings = new();
        string[] variables = ["GITEXT_GIT", "ProgramFiles", "ProgramFiles(x86)", "PATH", "GIT_CONFIG_GLOBAL", "GIT_EDITOR", "VISUAL", "EDITOR"];
        Dictionary<string, string?> environment = variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        using IDisposable restoreEnvironment = System.Reactive.Disposables.Disposable.Create(() =>
        {
            foreach ((string name, string? value) in environment)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        });

        Environment.SetEnvironmentVariable("GITEXT_GIT", null);
        Environment.SetEnvironmentVariable("ProgramFiles", module.WorkingDirGitDir);
        Environment.SetEnvironmentVariable("ProgramFiles(x86)", module.WorkingDirGitDir);
        Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", Path.Combine(module.WorkingDirGitDir, "parity-global.gitconfig"));
        Environment.SetEnvironmentVariable("GIT_EDITOR", null);
        Environment.SetEnvironmentVariable("VISUAL", null);
        Environment.SetEnvironmentVariable("EDITOR", null);

        AppSettings.GitCommandValue = registryGit!;
        using IDisposable nativeMessages = DialogTestSupport.UseNativeMessageBoxes();
        using (FormSettings form = new(commands, ChecklistSettingsPage.GetPageReference()) { Width = 1120, Height = 880 })
        {
            form.Show();
            ChecklistSettingsPage checklist = form.GetLogicalDescendants().OfType<ChecklistSettingsPage>().Single();
            await WaitUntilAsync(() => checklist.IsEffectivelyVisible);
            TaskCompletionSource acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable message = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(form);
                    Button ok = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "OK"));
                    Click(dialog, ok, MouseButton.Left);
                    acknowledged.TrySetResult();
                }
                catch (Exception exception)
                {
                    dialog.Close();
                    acknowledged.TrySetException(exception);
                }
            });
            AppSettings.GitCommandValue = Path.Combine(module.WorkingDirGitDir, "missing-git");
            Click(form, checklist.FindControl<Button>("GitFound")!, MouseButton.Left);
            await acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Path.GetFullPath(AppSettings.GitCommandValue).Should().Be(registryGit, "the registry is the first available Git installation");
            Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        using (FormSettings form = await OpenGlobalConfigAsync())
        {
            ComboBox editor = Page(form).FindControl<ComboBox>("GlobalEditor")!;
            TextBox field = editor.GetVisualDescendants().OfType<TextBox>().Single();
            Click(form, field, MouseButton.Left);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(editorPath);
            form.PressKey(Key.Tab, PhysicalKey.Tab);
            Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        using FormSettings reopened = await OpenGlobalConfigAsync();
        using CommonLogic settingsStore = new(module);
        string? token = settingsStore.GetGlobalEditor();
        token.Should().NotBeNullOrEmpty();
        Path.GetFullPath(token!).Should().Be(editorPath);
        Path.GetFullPath(Page(reopened).FindControl<ComboBox>("GlobalEditor")!.Text!).Should().Be(editorPath);
        new Executable(AppSettings.GitCommandValue, module.WorkingDir).GetOutput("--version").Should().Contain("git version");
        Click(reopened, reopened.FindControl<Button>("buttonCancel")!, MouseButton.Left);

        async Task<FormSettings> OpenGlobalConfigAsync()
        {
            FormSettings form = new(commands, GitConfigSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            form.Show();
            await WaitUntilAsync(() => Page(form).IsEffectivelyVisible);
            RadioButton global = ((Control)Page(form).GuiControl).FindControl<RadioButton>("GlobalRB")!;
            if (global.IsChecked != true)
            {
                Click(form, global, MouseButton.Left);
            }

            await WaitUntilAsync(() => Page(form).FindControl<ComboBox>("GlobalEditor")!.IsEffectivelyEnabled);
            return form;
        }

        static GitConfigSettingsPage Page(FormSettings form)
            => form.GetLogicalDescendants().OfType<GitConfigSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Git_tools_folder_input_should_keep_only_the_approved_path_and_resolve_the_configured_shell()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        const string toolsShell = "sh.exe";
        string[] environmentNames = ["PATH", "HOME", "TERM", "DISPLAY", "SSH_ASKPASS", "SSH_ASKPASS_REQUIRE"];
        Dictionary<string, string?> environment = environmentNames.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        using IDisposable restoreEnvironment = System.Reactive.Disposables.Disposable.Create(() =>
        {
            foreach ((string name, string? value) in environment)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        });
        if (!OperatingSystem.IsWindows())
        {
            using FormSettings form = await OpenAsync();
            GitSettingsPage page = Page(form);
            page.FindControl<TextBox>("LinuxToolsDir")!.IsEffectivelyVisible.Should().BeFalse();
            page.FindControl<Button>("BrowseLinuxToolsDir")!.IsEffectivelyVisible.Should().BeFalse();
            return;
        }

        string initial = Directory.CreateDirectory(Path.Combine(module.WorkingDirGitDir, "initial tools")).FullName;
        string approved = Directory.CreateDirectory(Path.Combine(module.WorkingDirGitDir, "approved tools")).FullName;
        string expectedShell = Path.Combine(approved, toolsShell);
        File.WriteAllText(Path.Combine(initial, toolsShell), string.Empty);
        File.WriteAllText(expectedShell, string.Empty);
        AppSettings.LinuxToolsDir = initial;
        using (FormSettings form = await OpenAsync())
        {
            GitSettingsPage page = Page(form);
            TextBox path = page.FindControl<TextBox>("LinuxToolsDir")!;
            Button browse = page.FindControl<Button>("BrowseLinuxToolsDir")!;
            int requests = 0;
            using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, directory =>
            {
                directory.Should().NotBeNull();
                Path.TrimEndingDirectorySeparator(directory!).Should().Be(initial);
                return ++requests == 1 ? null : approved;
            });
            form.ClickControl(browse);
            requests.Should().Be(1);
            Path.TrimEndingDirectorySeparator(path.Text!).Should().Be(initial);
            form.ClickControl(browse);
            requests.Should().Be(2);
            Path.TrimEndingDirectorySeparator(path.Text!).Should().Be(approved);
            form.ClickControl(form.FindControl<Button>("buttonOk")!);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        using FormSettings reopened = await OpenAsync();
        Path.TrimEndingDirectorySeparator(Page(reopened).FindControl<TextBox>("LinuxToolsDir")!.Text!).Should().Be(approved);
        PathUtil.TryFindShellPath(toolsShell, out string? shellPath).Should().BeTrue();
        shellPath.Should().Be(expectedShell);
        reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);
        return;

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, GitSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        static GitSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<GitSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Scripts_settings_tree_navigation_should_focus_the_selected_script_after_sizing_the_command_column()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        IScriptsManager scripts = _serviceContainer.GetRequiredService<IScriptsManager>();
        scripts.GetScripts().Clear();
        scripts.GetScripts().Add(new ScriptInfo { Name = "Example", Command = "git", Arguments = new string('W', 120) });
        using FormSettings form = new(commands, HotkeysSettingsPage.GetPageReference()) { Width = 1000, Height = 790 };
        form.Show();
        try
        {
            TreeView tree = form.GetTestAccessor().SettingsTreeView.FindControl<TreeView>("treeView1")!;
            await WaitUntilAsync(() => tree.SelectedItem is TreeViewItem { Tag: HotkeysSettingsPage });
            TreeViewItem node = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(item => item.Tag is ScriptsSettingsPage);
            await ClickSettingsTreeItemAsync(form, node);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            ListBox list = ((ScriptsSettingsPage)node.Tag!).FindControl<ListBox>("lvScripts")!;
            list.SelectedIndex.Should().Be(0);
            list.IsKeyboardFocusWithin.Should().BeTrue();
            list.Scroll!.Extent.Width.Should().BeGreaterThan(list.Scroll.Viewport.Width + 100);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Scripts_settings_input_should_restore_the_command_arguments_and_execution_options()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        _serviceContainer.GetRequiredService<IScriptsManager>().GetScripts().Clear();
        string iconPath = Path.Combine(module.WorkingDirGitDir, "fixture-icon.png");
        using (RenderTargetBitmap bitmap = new(new PixelSize(9, 11)))
        {
            bitmap.Save(iconPath, PngBitmapEncoderOptions.Default);
        }

        (string Name, string Text)[] fields =
        [
            ("txtName", "Review script"),
            ("txtCommand", "pwsh"),
            ("txtArguments", "-NoProfile -Command Write-Output"),
            ("txtIconFilePath", iconPath),
        ];
        (string Name, bool Value)[] flags =
        [
            ("chkEnabled", false),
            ("chkAskConfirmation", true),
            ("chkRunInBackground", true),
            ("chkIsPowerShell", true),
            ("chkAddToRevisionGridContextMenu", true),
        ];

        using (FormSettings form = await OpenAsync())
        {
            ScriptsSettingsPage page = Page(form);
            form.ClickControl(page.FindControl<Button>("btnAdd")!);
            foreach ((string name, string value) in fields)
            {
                TextBox editor = page.FindControl<TextBox>(name)!;
                editor.BringIntoView();
                form.UpdateLayout();
                form.ClickControl(editor);
                form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                form.KeyTextInput(value);
                editor.Text.Should().Be(value);
            }

            ComboBox onEvent = page.FindControl<ComboBox>("cbxOnEvent")!;
            onEvent.BringIntoView();
            form.UpdateLayout();
            form.ClickControl(onEvent);
            await WaitUntilAsync(() => onEvent.IsDropDownOpen && onEvent.ContainerFromIndex(1) is ComboBoxItem);
            ComboBoxItem beforeCommit = (ComboBoxItem)onEvent.ContainerFromIndex(1)!;
            Click(TopLevel.GetTopLevel(beforeCommit)!, beforeCommit, MouseButton.Left);
            onEvent.SelectedItem.Should().Be(ScriptEvent.BeforeCommit);
            foreach ((string name, bool value) in flags)
            {
                CheckBox check = page.FindControl<CheckBox>(name)!;
                check.BringIntoView();
                form.UpdateLayout();
                check.IsChecked.Should().Be(!value);
                form.ClickControl(check);
                check.IsChecked.Should().Be(value);
            }

            form.ClickControl(form.FindControl<Button>("buttonOk")!);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        ScriptInfo persisted = new ScriptsManager().GetScripts().Should().ContainSingle().Subject;
        persisted.HotkeyCommandIdentifier.Should().BeGreaterThan(ScriptsManager.MinimumUserScriptID);
        persisted.OnEvent.Should().Be(ScriptEvent.BeforeCommit);
        persisted.GetIcon()!.Size.Should().Be(new Size(9, 11));
        using FormSettings reopened = await OpenAsync();
        ScriptsSettingsPage restored = Page(reopened);
        foreach ((string name, string value) in fields)
        {
            restored.FindControl<TextBox>(name)!.Text.Should().Be(value);
        }

        foreach ((string name, bool value) in flags)
        {
            restored.FindControl<CheckBox>(name)!.IsChecked.Should().Be(value);
        }

        restored.FindControl<ComboBox>("cbxOnEvent")!.SelectedItem.Should().Be(ScriptEvent.BeforeCommit);
        reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);
        return;

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, ScriptsSettingsPage.GetPageReference()) { Width = 1200, Height = 1020 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        static ScriptsSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<ScriptsSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Advanced_settings_input_should_reopen_and_normalise_a_branch_with_the_selected_separator()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        AppSettings.AutoNormaliseBranchName.Value = false;
        AppSettings.AutoNormaliseSymbol = "_";
        using (FormSettings form = await OpenAsync())
        {
            AdvancedSettingsPage page = Page(form);
            ComboBox separator = page.FindControl<ComboBox>("cboAutoNormaliseSymbol")!;
            separator.IsEffectivelyEnabled.Should().BeFalse();
            SettingsCheckBox settingsCheck = page.FindControl<SettingsCheckBox>("chkAutoNormaliseBranchName")!;
            form.ClickControl(settingsCheck.FindControl<CheckBox>("checkBox")!);
            separator.IsEffectivelyEnabled.Should().BeTrue();
            form.ClickControl(separator);
            await WaitUntilAsync(() => separator.IsDropDownOpen && separator.ContainerFromIndex(1) is ComboBoxItem);
            ComboBoxItem dash = (ComboBoxItem)separator.ContainerFromIndex(1)!;
            Click(TopLevel.GetTopLevel(dash)!, dash, MouseButton.Left);
            separator.SelectedItem.Should().Be("-");
            form.ClickControl(form.FindControl<Button>("buttonOk")!);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        using (FormSettings reopened = await OpenAsync())
        {
            AdvancedSettingsPage page = Page(reopened);
            page.FindControl<SettingsCheckBox>("chkAutoNormaliseBranchName")!.Checked.Should().BeTrue();
            page.FindControl<ComboBox>("cboAutoNormaliseSymbol")!.SelectedItem.Should().Be("-");
            using IDisposable? frame = reopened.CaptureRenderedFrame();
            CheckBox warning = page.FindControl<CheckBox>("chkUseLocalChangesAction")!;
            warning.Bounds.Height.Should().BeGreaterThan(page.FindControl<CheckBox>("chkAlwaysShowCheckoutDlg")!.Bounds.Height);
            warning.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Indicator")
                .VerticalAlignment.Should().Be(Avalonia.Layout.VerticalAlignment.Top);
            reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);
        }

        using FormCreateBranch create = new(commands, module.GetCurrentCheckout());
        create.Show();
        TextBox branch = create.FindControl<TextBox>("BranchNameTextBox")!;
        await WaitUntilAsync(() => branch.IsEffectivelyVisible && branch.Bounds.Width > 0);
        create.ClickControl(branch);
        create.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
        create.KeyTextInput("feature/review notes");
        branch.Text.Should().Be("feature/review notes");
        create.PressKey(Key.Tab, PhysicalKey.Tab);
        branch.Text.Should().Be("feature/review-notes");
        create.PressKey(Key.Escape, PhysicalKey.Escape);
        return;

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, AdvancedSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        static AdvancedSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<AdvancedSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(typeof(DiffViewerSettingsPage), "VerticalRulerPosition", 87)]
    [TestCase(typeof(DiffViewerSettingsPage), "MaxDiffFileSize", 77)]
    [TestCase(typeof(FormBrowseRepoSettingsPage), "_NO_TRANSLATE_OutputHistoryDepth", 51)]
    [TestCase(typeof(CommitDialogSettingsPage), "_NO_TRANSLATE_CommitDialogNumberOfPreviousMessages", 27)]
    public async Task Settings_numeric_input_should_round_trip_the_page_value(Type pageType, string name, int value)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        SettingsPageReferenceByType reference = new(pageType);
        using (FormSettings form = await OpenAsync())
        {
            try
            {
                NumericUpDown control = FindPage(form).FindControl<NumericUpDown>(name)!;
                control.BringIntoView();
                await WaitUntilAsync(() => control.GetVisualDescendants().OfType<TextBox>().Any(text => text.IsEffectivelyVisible));
                TextBox input = control.GetVisualDescendants().OfType<TextBox>().Single();
                Click(form, input, MouseButton.Left);
                form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                form.KeyTextInput(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                form.PressKey(Key.Tab, PhysicalKey.Tab);
                control.Value.Should().Be(value);
                Click(form, form.FindControl<Button>("buttonOk")!, MouseButton.Left);
                await WaitUntilAsync(() => !form.IsVisible);
            }
            finally
            {
                form.Close();
            }
        }

        using FormSettings reopened = await OpenAsync();
        try
        {
            FindPage(reopened).FindControl<NumericUpDown>(name)!.Value.Should().Be(value);
        }
        finally
        {
            reopened.Close();
        }

        Control FindPage(FormSettings window)
            => window.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<Control>().Single(page => page.GetType() == pageType);

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, reference) { Width = 1100, Height = 900 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(FindPage(form)) == form);
            return form;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Sorting_settings_input_should_apply_and_restore_every_order_and_priority()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        string[] choices = ["_NO_TRANSLATE_cmbRevisionsSortBy", "_NO_TRANSLATE_cmbBranchesSortBy", "_NO_TRANSLATE_cmbBranchesOrder"];
        List<int> selected = [];
        const string branches = "^topics/;^main$";
        const string remotes = "^review$;^origin$";
        using (FormSettings form = await OpenAsync())
        {
            try
            {
                Control page = FindPage(form);
                foreach (string name in choices)
                {
                    ComboBox box = page.FindControl<ComboBox>(name)!;
                    int next = (box.SelectedIndex + 1) % box.ItemCount;
                    object item = box.Items[next]!;
                    Point toggle = box.TranslatePoint(new Point(box.Bounds.Width - 9, box.Bounds.Height / 2), form)!.Value;
                    form.MouseDown(toggle, MouseButton.Left);
                    form.MouseUp(toggle, MouseButton.Left);
                    await WaitUntilAsync(() => box.IsDropDownOpen && box.ContainerFromItem(item) is { IsEffectivelyVisible: true });
                    Control choice = box.ContainerFromItem(item)!;
                    TopLevel popup = TopLevel.GetTopLevel(choice)!;
                    Point hit = choice.TranslatePoint(new Rect(choice.Bounds.Size).Center, popup)!.Value;
                    popup.MouseDown(hit, MouseButton.Left);
                    popup.MouseUp(hit, MouseButton.Left);
                    box.SelectedIndex.Should().Be(next);
                    selected.Add(next);
                }

                Enter(page.FindControl<TextBox>("txtPrioBranchNames")!, branches);
                Enter(page.FindControl<TextBox>("txtPrioRemoteNames")!, remotes);
                form.ClickControl(form.FindControl<Button>("buttonOk")!);
                await WaitUntilAsync(() => !form.IsVisible);

                void Enter(TextBox field, string value)
                {
                    form.ClickControl(field);
                    form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    form.KeyTextInput(value);
                }
            }
            finally
            {
                form.Close();
            }
        }

        ((int)AppSettings.RevisionSortOrder.Value).Should().Be(selected[0]);
        ((int)AppSettings.RefsSortBy.Value).Should().Be(selected[1]);
        ((int)AppSettings.RefsSortOrder.Value).Should().Be(selected[2]);
        ((string)AppSettings.PrioritizedBranchNames).Should().Be(branches);
        ((string)AppSettings.PrioritizedRemoteNames).Should().Be(remotes);
        using FormSettings reopened = await OpenAsync();
        try
        {
            Control page = FindPage(reopened);
            choices.Select(name => page.FindControl<ComboBox>(name)!.SelectedIndex).Should().Equal(selected);
            page.FindControl<TextBox>("txtPrioBranchNames")!.Text.Should().Be(branches);
            page.FindControl<TextBox>("txtPrioRemoteNames")!.Text.Should().Be(remotes);
        }
        finally
        {
            reopened.Close();
        }

        static SortingSettingsPage FindPage(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<SortingSettingsPage>().Single();

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, SortingSettingsPage.GetPageReference()) { Width = 1100, Height = 900 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(FindPage(form)) == form);
            return form;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Detailed_settings_input_should_restore_the_global_graph_and_each_scoped_value()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        using InitializedTestForm owner = new() { Width = 1170, Height = 970 };
        owner.Show();
        SettingsPageReferenceByType reference = new(typeof(DetailedSettingsPage));
        string[] toggles =
        [
            "chkMergeGraphLanesHavingCommonParent", "chkRenderGraphWithDiagonals",
            "chkStraightenGraphDiagonals", "chkRemotesFromServer", "addLogMessages",
        ];
        List<bool?> updated = [];
        (string Field, string Text)[] inputs =
        [
            ("nbMessages", "17"),
            ("txtAiDiffPromptPrefix", "fixture prefix"),
            ("txtAiDiffPromptSuffix", "fixture suffix"),
        ];

        (await OpenAsync(async (form, page) =>
        {
            foreach (string name in toggles)
            {
                CheckBox box = page.FindControl<CheckBox>(name)!;
                box.IsEffectivelyEnabled.Should().BeTrue(name);
                bool? previous = box.IsChecked;
                form.ClickControl(box);
                box.IsChecked.Should().NotBe(previous, name);
                updated.Add(box.IsChecked);
            }

            foreach ((string field, string text) in inputs)
            {
                TextBox box = page.FindControl<TextBox>(field)!;
                box.BringIntoView();
                await WaitUntilAsync(() =>
                {
                    using WriteableBitmap? frame = form.CaptureRenderedFrame();
                    return box.TranslatePoint(new Rect(box.Bounds.Size).Center, form) is Point hit
                        && form.InputHitTest(hit) is Visual visual
                        && (ReferenceEquals(visual, box) || box.IsVisualAncestorOf(visual));
                }, () => $"the text input '{field}' should be visible");
                form.ClickControl(box);
                form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                form.KeyTextInput(text);
            }

            form.ClickControl(form.FindControl<Button>("buttonApply")!);
            form.IsVisible.Should().BeTrue();
            AppSettings.MergeGraphLanesHavingCommonParent.Value.Should().Be(updated[0] == true);
            AppSettings.RenderGraphWithDiagonals.Value.Should().Be(updated[1] == true);
            AppSettings.StraightenGraphDiagonals.Value.Should().Be(updated[2] == true);
            form.ClickControl(form.FindControl<Button>("buttonOk")!);
        })).Should().Be(WinFormsShims.DialogResult.OK);

        (await OpenAsync((form, page) =>
        {
            toggles.Select(name => page.FindControl<CheckBox>(name)!.IsChecked).Should().Equal(updated);
            foreach ((string field, string text) in inputs)
            {
                page.FindControl<TextBox>(field)!.Text.Should().Be(text, field);
            }

            form.ClickControl(form.FindControl<Button>("buttonCancel")!);
            return Task.CompletedTask;
        })).Should().NotBe(WinFormsShims.DialogResult.OK);

        async Task<WinFormsShims.DialogResult> OpenAsync(Func<FormSettings, DetailedSettingsPage, Task> input)
        {
            TaskCompletionSource completion = new();
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormSettings>((form, args) =>
                _ = Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    try
                    {
                        form.Owner.Should().BeSameAs(owner);
                        form.Width = 1170;
                        form.Height = 970;
                        DetailedSettingsPage page = form.GetTestAccessor().SettingsTreeView.SettingsPages
                            .OfType<DetailedSettingsPage>().Single();
                        await WaitUntilAsync(() => TopLevel.GetTopLevel(page) == form);
                        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
                        RadioButton global = header.FindControl<RadioButton>("GlobalRB")!;
                        if (global.IsChecked != true)
                        {
                            await WaitUntilAsync(() =>
                            {
                                using WriteableBitmap? frame = form.CaptureRenderedFrame();
                                return global.TranslatePoint(new Rect(global.Bounds.Size).Center, form) is Point hit
                                    && form.InputHitTest(hit) is Visual visual
                                    && (ReferenceEquals(visual, global) || global.IsVisualAncestorOf(visual));
                            }, () => "the global settings selector should be visible");
                            form.ClickControl(global);
                        }

                        global.IsChecked.Should().BeTrue();
                        page.ReadOnly.Should().BeFalse();
                        await input(form, page);
                        completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                        form.Close();
                    }
                }));

            using IDisposable watchdog = DispatcherTimer.Run(() =>
            {
                if (completion.TrySetException(new TimeoutException("The Settings input did not close its dialog.")))
                {
                    owner.Close();
                }

                return false;
            }, TimeSpan.FromSeconds(20));
            WinFormsShims.DialogResult result = FormSettings.ShowSettingsDialog(commands, owner, reference);
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return result;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Appearance_font_input_should_restore_each_font_and_apply_the_line_ending_style_to_the_diff()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        (string Button, string Resource, int Size)[] fonts =
        [
            ("diffFontChangeButton", "GitExtensionsFixedWidthFontSize", 13),
            ("applicationFontChangeButton", "GitExtensionsUiFontSize", 14),
            ("commitFontChangeButton", "GitExtensionsCommitFontSize", 15),
            ("monospaceFontChangeButton", "GitExtensionsMonospaceFontSize", 16),
        ];
        using AppSettingsTestScope fontSettings = new();
        AppSettings.ShowEolMarkerAsGlyph.Value = false;
        try
        {
            using (FormSettings form = await OpenAsync())
            {
                AppearanceFontsSettingsPage page = Page(form);
                foreach ((string button, _, int size) in fonts)
                {
                    Exception? failure = null;
                    using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FontDialogWindow>((dialog, _) =>
                        Dispatcher.UIThread.Post(() =>
                        {
                            try
                            {
                                dialog.Owner.Should().BeSameAs(form);
                                NumericUpDown number = dialog.FindControl<NumericUpDown>("nudFontSize")!;
                                TextBox field = number.GetVisualDescendants().OfType<TextBox>().Single();
                                dialog.ClickControl(field);
                                dialog.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                                dialog.KeyTextInput(size.ToString(System.Globalization.CultureInfo.CurrentCulture));
                                dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                                number.Value.Should().Be(size);
                                dialog.ClickControl(dialog.FindControl<Button>("btnOk")!);
                            }
                            catch (Exception exception)
                            {
                                failure = exception;
                                dialog.Close();
                            }
                        }));
                    form.ClickControl(page.FindControl<Button>(button)!);
                    failure.Should().BeNull();
                    page.FindControl<Button>(button)!.Content.Should().BeOfType<string>().Which.Should().EndWith($", {size}");
                }

                form.ClickControl(page.FindControl<CheckBox>("ShowEolMarkerAsGlyph")!);
                form.ClickControl(form.FindControl<Button>("buttonOk")!);
                await WaitUntilAsync(() => !form.IsVisible);
            }

            using (FormSettings reopened = await OpenAsync())
            {
                AppearanceFontsSettingsPage page = Page(reopened);
                foreach ((string button, _, int size) in fonts)
                {
                    page.FindControl<Button>(button)!.Content.Should().BeOfType<string>().Which.Should().EndWith($", {size}");
                }

                using IDisposable? frame = reopened.CaptureRenderedFrame();
                Grid layout = page.FindControl<Grid>("tableLayoutPanel1")!;
                Button[] fontButtons = fonts.Select(font => page.FindControl<Button>(font.Button)!).ToArray();
                fontButtons.Select(button => button.Bounds.Width).Distinct().Should().ContainSingle();
                fontButtons[0].Bounds.Width.Should().Be(230.5, "the widest button previews Cascadia Mono at 16 points");
                CheckBox eolGlyph = page.FindControl<CheckBox>("ShowEolMarkerAsGlyph")!;
                eolGlyph.TranslatePoint(default, layout)!.Value.X.Should().BeGreaterThan(fontButtons[0].Bounds.Right);
                eolGlyph.IsChecked.Should().BeTrue();
                reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);
            }

            AvaloniaFontSettings.ApplyAppSettings();
            foreach ((_, string resource, int size) in fonts)
            {
                Application.Current!.Resources[resource].Should().Be(AvaloniaFontSettings.ToDeviceIndependentPixels(size));
            }

            using FormBrowse browse = new(commands, new BrowseArguments()) { Width = 1200, Height = 850 };
            browse.Show();
            await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == module.GetCurrentCheckout());
            browse.ClickControl(browse.DiffTabPage);
            GitUI.Editor.FileViewer viewer = browse.revisionDiff.FileViewer;
            await WaitUntilAsync(() => viewer.GetText().Length > 0 && viewer.IsEffectivelyVisible);
            viewer.Font.Size.Should().Be(13);
            viewer.TextEditor.Options.EndOfLineCRLFGlyph.Should().Be("¶");
            viewer.TextEditor.Options.EndOfLineCRGlyph.Should().Be("¶");
            viewer.TextEditor.Options.EndOfLineLFGlyph.Should().Be("¶");
        }
        finally
        {
            fontSettings.Dispose();
            AvaloniaFontSettings.ApplyAppSettings();
        }

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, AppearanceFontsSettingsPage.GetPageReference()) { Width = 1120, Height = 880 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        static AppearanceFontsSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<AppearanceFontsSettingsPage>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Console_style_input_should_restore_an_approved_emulator_theme_and_font_then_reset_the_font()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        IConsoleEmulator plain = Substitute.For<IConsoleEmulator>();
        plain.Name.Returns("plain-fixture");
        plain.DisplayName.Returns("Plain fixture");
        plain.AvailableThemes.Returns(Array.Empty<string>());
        IConsoleEmulator themed = Substitute.For<IConsoleEmulator>();
        themed.Name.Returns("themed-fixture");
        themed.DisplayName.Returns("Themed fixture");
        themed.AvailableThemes.Returns(new[] { "Dark", "Light" });
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.AvailableConsoleEmulators.Returns([plain, themed]);
        _serviceContainer.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _serviceContainer.AddService<IConsoleEmulatorsRegistry>(registry);
        AppSettings.ConsoleEmulatorName.Value = plain.Name;
        AppSettings.ConEmuStyle.Value = "Default";
        AppSettings.ConEmuConsoleFont = null;
        using (FormSettings form = await OpenAsync())
        {
            try
            {
                ConsoleStyleSettingsPage page = Page(form);
                ComboBox emulator = page.FindControl<ComboBox>("cboConsoleEmulator")!;
                ComboBox theme = page.FindControl<ComboBox>("_NO_TRANSLATE_cboStyle")!;
                theme.IsEnabled.Should().BeFalse();
                await PickAsync(form, emulator, themed);
                theme.IsEnabled.Should().BeTrue();
                await PickAsync(form, theme, "Dark");
                Exception? failure = null;
                using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FontDialogWindow>((dialog, _) =>
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            dialog.Owner.Should().BeSameAs(form);
                            NumericUpDown number = dialog.FindControl<NumericUpDown>("nudFontSize")!;
                            TextBox field = number.GetVisualDescendants().OfType<TextBox>().Single();
                            dialog.ClickControl(field);
                            dialog.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                            dialog.KeyTextInput("15");
                            dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                            number.Value.Should().Be(15);
                            dialog.ClickControl(dialog.FindControl<Button>("btnOk")!);
                        }
                        catch (Exception exception)
                        {
                            failure = exception;
                            dialog.Close();
                        }
                    }));
                form.ClickControl(page.FindControl<Button>("consoleFontChangeButton")!);
                failure.Should().BeNull();
                await SaveAsync(form);
            }
            finally
            {
                form.Close();
            }
        }

        AppSettings.ConsoleEmulatorName.Value.Should().Be(themed.Name);
        AppSettings.ConEmuStyle.Value.Should().Be("Dark");
        AppSettings.ConEmuConsoleFont!.Size.Should().Be(15);
        using FormSettings reopened = await OpenAsync();
        try
        {
            ConsoleStyleSettingsPage page = Page(reopened);
            page.FindControl<ComboBox>("cboConsoleEmulator")!.SelectedItem.Should().BeSameAs(themed);
            page.FindControl<ComboBox>("_NO_TRANSLATE_cboStyle")!.SelectedItem.Should().Be("Dark");
            page.FindControl<Button>("consoleFontChangeButton")!.Content.Should().BeOfType<string>().Which.Should().EndWith(", 15");
            reopened.ClickControl(page.FindControl<Button>("consoleFontResetButton")!);
            await SaveAsync(reopened);
            AppSettings.ConEmuConsoleFont.Should().BeNull();
        }
        finally
        {
            reopened.Close();
        }

        static ConsoleStyleSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<ConsoleStyleSettingsPage>().Single();

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, ConsoleStyleSettingsPage.GetPageReference()) { Width = 1050, Height = 860 };
            form.Show();
            await WaitUntilAsync(() => TopLevel.GetTopLevel(Page(form)) == form);
            return form;
        }

        static async Task SaveAsync(FormSettings form)
        {
            form.ClickControl(form.FindControl<Button>("buttonOk")!);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        static async Task PickAsync(Window form, ComboBox box, object item)
        {
            form.ClickControl(box);
            await WaitUntilAsync(() => box.IsDropDownOpen && box.ContainerFromItem(item) is { IsEffectivelyVisible: true });
            Control row = box.ContainerFromItem(item)!;
            TopLevel popup = TopLevel.GetTopLevel(row)!;
            Point hit = row.TranslatePoint(new Rect(row.Bounds.Size).Center, popup)!.Value;
            popup.MouseDown(hit, MouseButton.Left);
            popup.MouseUp(hit, MouseButton.Left);
            box.SelectedItem.Should().Be(item);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Revision_links_input_should_restore_the_local_definition_and_display_the_link_in_browse()
    {
        const string category = "Local tracker";
        const string caption = "Ticket {1}";
        const string uri = "https://tracker.test/tickets/{1}";
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "ticket-42" }).Should().BeTrue();
        module.SetSetting("remote.upstream.url", "https://fetch.example.test/repo");
        module.SetSetting("remote.upstream.pushurl", "https://tracker.test/repo");
        GitUICommands commands = new(_serviceContainer, module);
        (string Name, string Value)[] textFields =
        [
            ("_NO_TRANSLATE_Name", category),
            ("_NO_TRANSLATE_SearchPatternEdit", @"ticket-(\d+)"),
            ("_NO_TRANSLATE_NestedPatternEdit", @"\d+"),
            ("_NO_TRANSLATE_RemotePatern", @"tracker\.test"),
            ("_NO_TRANSLATE_UseRemotes", "upstream|fork"),
        ];
        (string Name, bool IsChecked)[] toggles =
        [
            ("MessageChx", false),
            ("LocalBranchChx", true),
            ("RemoteBranchChx", true),
            ("chxURL", false),
            ("chxPushURL", true),
            ("chkOnlyFirstRemote", false),
        ];

        using (FormSettings form = await OpenAsync())
        {
            RevisionLinksSettingsPage page = Page(form);
            IconSplitButton add = page.FindControl<IconSplitButton>("Add")!;
            form.ClickControl(add.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_PrimaryButton"));
            foreach ((string name, string value) in textFields)
            {
                ReplaceText(form, page.FindControl<TextBox>(name)!, value);
            }

            foreach ((string name, bool expected) in toggles)
            {
                CheckBox check = page.FindControl<CheckBox>(name)!;
                check.IsChecked.Should().Be(!expected);
                form.ClickControl(check);
                check.IsChecked.Should().Be(expected);
            }

            form.ClickControl(page.FindControl<Button>("_NO_TRANSLATE_AddLink")!);
            await WaitUntilAsync(() => FormatEditors(page).Length == 2);
            TextBox[] editors = FormatEditors(page);
            ReplaceText(form, editors[0], caption);
            ReplaceText(form, editors[1], uri);
            form.ClickControl(form.FindControl<Button>("buttonOk")!);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        using (FormSettings reopened = await OpenAsync())
        {
            RevisionLinksSettingsPage page = Page(reopened);
            foreach ((string name, string value) in textFields)
            {
                page.FindControl<TextBox>(name)!.Text.Should().Be(value);
            }

            foreach ((string name, bool expected) in toggles)
            {
                page.FindControl<CheckBox>(name)!.IsChecked.Should().Be(expected);
            }

            page.FindControl<CheckBox>("EnabledChx")!.IsChecked.Should().BeTrue();
            await WaitUntilAsync(() => FormatEditors(page).Length == 2);
            FormatEditors(page).Select(editor => editor.Text).Should().Equal(caption, uri);
            reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);
        }

        GitModule reloadedModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), module.WorkingDir);
        new ExternalLinksStorage().Load(DistributedSettings.CreateEffective(reloadedModule)).Should().ContainSingle()
            .Which.LinkFormats.Should().ContainSingle().Which.Format.Should().Be(uri);
        ObjectId latest = reloadedModule.GetCurrentCheckout();
        GitUICommands reloadedCommands = new(_serviceContainer, reloadedModule);
        using FormBrowse browse = new(reloadedCommands, new BrowseArguments()) { Width = 1200, Height = 850 };
        browse.Show();
        await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == latest);
        browse.ClickControl(browse.CommitInfoTabPage);
        await WaitUntilAsync(() => browse.GetVisualDescendants().OfType<XhtmlTextBlock>()
            .Any(block => block.GetPlainText().Contains("Ticket 42", StringComparison.Ordinal)));
        return;

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, RevisionLinksSettingsPage.GetPageReference()) { Width = 1260, Height = 880 };
            form.Show();
            try
            {
                RevisionLinksSettingsPage page = Page(form);
                await WaitUntilAsync(() => TopLevel.GetTopLevel(page) == form);
                RadioButton local = ((Control)page.GuiControl).FindControl<RadioButton>("LocalRB")!;
                if (local.IsChecked != true)
                {
                    form.ClickControl(local);
                }

                local.IsChecked.Should().BeTrue();
                form.UpdateLayout();
                return form;
            }
            catch
            {
                ((IDisposable)form).Dispose();
                throw;
            }
        }

        static TextBox[] FormatEditors(RevisionLinksSettingsPage page)
            => page.FindControl<ListBox>("LinksGrid")!.GetVisualDescendants().OfType<TextBox>().ToArray();

        static RevisionLinksSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<RevisionLinksSettingsPage>().Single();

        static void ReplaceText(FormSettings form, TextBox editor, string value)
        {
            form.ClickControl(editor);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(value);
            editor.Text.Should().Be(value);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Build_server_input_should_reopen_the_local_provider_and_enable_the_report_tab()
    {
        const string provider = "Jenkins";
        const string project = "parity-project";
        const string server = "https://ci.example.test";
        GitModule module = CreateRepositoryWithInitialCommit();
        GitUICommands commands = new(_serviceContainer, module);
        SettingsPageReferenceByType reference = new(typeof(BuildServerIntegrationSettingsPage));
        using (CommonLogic logic = new(module))
        {
            DistributedSettings local = logic.DistributedSettingsSet.LocalSettings;
            BuildServerSettings.IntegrationEnabled[local] = false;
            BuildServerSettings.ShowBuildResultPage[local] = false;
            logic.DistributedSettingsSet.Save();
        }

        using (FormSettings form = await OpenAsync())
        {
            BuildServerIntegrationSettingsPage.TestAccessor page = Page(form).GetTestAccessor();
            await WaitUntilAsync(() => page.BuildServerType.IsEnabled && page.BuildServerType.Items.Contains(provider));
            form.ClickControl(page.checkBoxEnableBuildServerIntegration);
            form.ClickControl(page.checkBoxShowBuildResultPage);
            page.checkBoxEnableBuildServerIntegration.IsChecked.Should().BeTrue();
            page.checkBoxShowBuildResultPage.IsChecked.Should().BeTrue();
            form.ClickControl(page.BuildServerType);
            await WaitUntilAsync(() => page.BuildServerType.IsDropDownOpen);
            int providerIndex = page.BuildServerType.Items.IndexOf(provider);
            page.BuildServerType.SelectedIndex.Should().Be(0);
            for (int index = 0; index < providerIndex; index++)
            {
                form.PressKey(Key.Down, PhysicalKey.ArrowDown);
            }

            form.PressKey(Key.Enter, PhysicalKey.Enter);
            await WaitUntilAsync(() => Equals(page.BuildServerType.SelectedItem, provider)
                && page.buildServerSettingsPanel.Content is Control);
            form.UpdateLayout();
            Control control = (Control)page.buildServerSettingsPanel.Content!;
            TextBox serverUrl = control.FindControl<TextBox>("JenkinsServerUrl")!;
            ReplaceText(form, serverUrl, server);
            serverUrl.SelectAll();
            form.PressKey(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control | RawInputModifiers.Shift);
            serverUrl.SelectedText.Should().Be("https://ci.example.");
            ReplaceText(form, control.FindControl<TextBox>("JenkinsProjectName")!, project);
            form.ClickControl(form.FindControl<Button>("buttonOk")!);
            await WaitUntilAsync(() => !form.IsVisible);
        }

        using (FormSettings reopened = await OpenAsync())
        {
            BuildServerIntegrationSettingsPage.TestAccessor page = Page(reopened).GetTestAccessor();
            await WaitUntilAsync(() => page.BuildServerType.IsEnabled && page.buildServerSettingsPanel.Content is Control);
            page.BuildServerType.SelectedItem.Should().Be(provider);
            page.checkBoxEnableBuildServerIntegration.IsChecked.Should().BeTrue();
            page.checkBoxShowBuildResultPage.IsChecked.Should().BeTrue();
            Control control = (Control)page.buildServerSettingsPanel.Content!;
            control.FindControl<TextBox>("JenkinsServerUrl")!.Text.Should().Be(server);
            control.FindControl<TextBox>("JenkinsProjectName")!.Text.Should().Be(project);
            reopened.ClickControl(reopened.FindControl<Button>("buttonCancel")!);
        }

        GitModule reloaded = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), module.WorkingDir);
        BuildServerSettings.IntegrationEnabled.ValueOrDefault(reloaded.GetEffectiveSettings()).Should().BeTrue();
        TabControl tabs = new();
        BuildReportTabPageExtension report = new(() => reloaded, tabs, "Build Report");
        GitRevision revision = new(reloaded.GetCurrentCheckout()) { BuildStatus = new BuildInfo { Url = server } };
        try
        {
            report.FillBuildReport(revision);
            tabs.Items.OfType<TabItem>().Should().ContainSingle().Which.Header.Should().Be("Build Report");
            report.Control.Should().BeOfType<HyperlinkButton>().Which.Content.Should().Be(GitUI.TranslatedStrings.OpenReport);
        }
        finally
        {
            report.FillBuildReport(null);
        }

        return;

        async Task<FormSettings> OpenAsync()
        {
            FormSettings form = new(commands, reference) { Width = 1120, Height = 880 };
            form.Show();
            try
            {
                BuildServerIntegrationSettingsPage page = Page(form);
                await WaitUntilAsync(() => TopLevel.GetTopLevel(page) == form);
                RadioButton local = ((Control)page.GuiControl).FindControl<RadioButton>("LocalRB")!;
                if (local.IsChecked != true)
                {
                    form.ClickControl(local);
                }

                local.IsChecked.Should().BeTrue();
                return form;
            }
            catch
            {
                ((IDisposable)form).Dispose();
                throw;
            }
        }

        static BuildServerIntegrationSettingsPage Page(FormSettings form)
            => form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<BuildServerIntegrationSettingsPage>().Single();

        static void ReplaceText(FormSettings form, TextBox editor, string value)
        {
            form.ClickControl(editor);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(value);
            editor.Text.Should().Be(value);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_avatar_menu_input_should_keep_the_selected_revision_and_reject_the_late_image_after_switching()
    {
        const string firstEmail = "avalonia@example.com";
        const string secondEmail = "pending@example.test";
        AppSettings.AvatarProvider.Value = AvatarProvider.None;
        AppSettings.ShowAuthorAvatarColumn.Value = false;
        AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId parent = module.GetCurrentCheckout();
        module.SetSetting("user.email", secondEmail);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "pending-avatar" }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        byte[] parentImage = Encode(new PixelSize(19, 13));
        byte[] obsoleteImage = Encode(new PixelSize(13, 19));
        TaskCompletionSource<byte[]?> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync(firstEmail, Arg.Any<string?>(), Arg.Any<int>()).Returns(Task.FromResult<byte[]?>(parentImage));
        provider.GetAvatarAsync(secondEmail, Arg.Any<string?>(), Arg.Any<int>()).Returns(pending.Task);
        List<Task> loads = [];
        Action<Func<Task>> schedule = work => loads.Add(work());
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1290, Height = 880 };
        AvatarControl avatar = browse.CommitInfoTabPage.GetLogicalDescendants().OfType<CommitInfoHeader>().Single().FindControl<AvatarControl>("avatarControl")!;
        typeof(AvatarControl).GetField("_avatarProvider", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(avatar, provider);
        typeof(AvatarControl).GetField("_scheduleUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(avatar, schedule);
        browse.Show();
        try
        {
            await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == head
                && provider.ReceivedCalls().Any(call => Equals(call.GetArguments()[0], secondEmail)));
            Image image = avatar.FindControl<Image>("_avatarImage")!;
            await WaitUntilAsync(() => image.IsEffectivelyVisible && image.Bounds.Width > 0);
            ContextMenu menu = image.ContextMenu!;
            Click(browse, image, MouseButton.Right);
            await WaitUntilAsync(() => menu.IsOpen);
            MenuItem providerMenu = menu.Items.OfType<MenuItem>().Single(item => item.Name == "avatarProviderToolStripMenuItem");
            Click(TopLevel.GetTopLevel(providerMenu)!, providerMenu, MouseButton.Left);
            await WaitUntilAsync(() => providerMenu.IsSubMenuOpen);
            providerMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, AvatarProvider.None)).IsChecked.Should().BeTrue();
            browse.PressKey(Key.Escape, PhysicalKey.Escape);
            browse.PressKey(Key.Escape, PhysicalKey.Escape);
            await WaitUntilAsync(() => !menu.IsOpen);
            browse.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(head);

            ListBox grid = browse.RevisionGrid._gridView;
            GitRevision revision = grid.Items.OfType<GitRevision>().Single(item => item.ObjectId == parent);
            await WaitUntilAsync(() => grid.ContainerFromItem(revision) is { IsEffectivelyVisible: true });
            Click(browse, grid.ContainerFromItem(revision)!, MouseButton.Left);
            await WaitUntilAsync(() => avatar.Email == firstEmail && image.Source is Bitmap bitmap && bitmap.PixelSize == new PixelSize(19, 13));
            Bitmap current = (Bitmap)image.Source!;
            pending.SetResult(obsoleteImage);
            await Task.WhenAll(loads.Where(load => !load.IsCanceled)).WaitAsync(TimeSpan.FromSeconds(10));
            browse.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(parent);
            image.Source.Should().BeSameAs(current);
        }
        finally
        {
            pending.TrySetResult(null);
            browse.Close();
        }

        return;

        static byte[] Encode(PixelSize size)
        {
            using RenderTargetBitmap image = new(size);
            using MemoryStream stream = new();
            image.Save(stream, PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_signature_tab_should_follow_real_revisions_and_reopen_with_the_saved_preference()
    {
        AppSettings.ShowGpgInformation.Value = true;
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId unsigned = module.GetCurrentCheckout();
        string key = Path.Combine(module.WorkingDirGitDir, "parity-signing-key");
        string signers = Path.Combine(module.WorkingDirGitDir, "parity-signers");
        new Executable("ssh-keygen", module.WorkingDir).RunCommand(new ArgumentBuilder
        {
            "-q", "-t", "ed25519", "-N", "\"\"", "-f", key.Quote(),
        }).Should().BeTrue();
        File.WriteAllText(signers, $"parity@example.test {File.ReadAllText(key + ".pub").Trim()}\n");
        module.SetSetting("gpg.format", "ssh");
        module.SetSetting("gpg.ssh.allowedSignersFile", signers);
        module.SetSetting("user.signingkey", key);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-S", "-m", "signed-fixture" })
            .Should().BeTrue();
        ObjectId signed = module.GetCurrentCheckout();
        module.GitExecutable.GetOutput(new GitArgumentBuilder("log") { "-1", "--pretty=format:%G?", signed.ToString() })
            .Should().Be("G", "Git must trust the key from the fixture's allowed signers file");
        GitUICommands commands = new(_serviceContainer, module);

        using (FormBrowse browse = new(commands, new BrowseArguments()) { Width = 1200, Height = 850 })
        {
            browse.Show();
            try
            {
                await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == signed
                    && browse.CommitInfoTabControl.Items.Contains(browse.GpgInfoTabPage));
                await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                await WaitUntilAsync(() =>
                {
                    browse.UpdateLayout();
                    TabItem tab = browse.GpgInfoTabPage;
                    return tab.IsEffectivelyVisible
                        && tab.TranslatePoint(new Rect(tab.Bounds.Size).Center, browse) is Point center
                        && browse.InputHitTest(center) is Visual hit
                        && (ReferenceEquals(hit, tab) || tab.IsVisualAncestorOf(hit));
                }, () => "the signed revision's GPG tab should have a pointer hit target");
                Click(browse, browse.GpgInfoTabPage, MouseButton.Left);
                browse.CommitInfoTabControl.SelectedItem.Should().BeSameAs(browse.GpgInfoTabPage);
                Image signature = browse.revisionGpgInfo1.FindControl<Image>("commitSignPicture")!;
                TextBox detail = browse.revisionGpgInfo1.FindControl<TextBox>("txtCommitGpgInfo")!;
                await WaitUntilAsync(() => signature.IsVisible && ReferenceEquals(signature.Source, Images.CommitSignatureOk),
                    () => $"the signed revision should show its valid signature, actual text: {detail.Text}");
                Click(browse, browse.CommitInfoTabPage, MouseButton.Left);
                browse.CommitInfoTabControl.SelectedItem.Should().BeSameAs(browse.CommitInfoTabPage);
                browse.PressKey(Key.D5, PhysicalKey.Digit5, RawInputModifiers.Control);
                browse.CommitInfoTabControl.SelectedItem.Should().BeSameAs(browse.GpgInfoTabPage);
                ListBox revisions = browse.RevisionGrid._gridView;
                GitRevision unsignedRevision = revisions.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == unsigned);
                Control row = revisions.ContainerFromItem(unsignedRevision)!;
                Click(browse, row, MouseButton.Left);
                browse.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(unsigned);
                await WaitUntilAsync(() => !signature.IsVisible && detail.Text == "Commit is not signed");
                browse.CommitInfoTabControl.Items.Should().Contain(browse.GpgInfoTabPage);

                using FormSettings settings = new(commands, FormBrowseRepoSettingsPage.GetPageReference());
                settings.Show(browse);
                try
                {
                    await WaitUntilAsync(() => settings.GetVisualDescendants().OfType<SettingsCheckBox>()
                        .Any(check => check.Name == "chkShowGpgInformation" && check.IsEffectivelyVisible));
                    SettingsCheckBox show = settings.GetVisualDescendants().OfType<SettingsCheckBox>().Single(check => check.Name == "chkShowGpgInformation");
                    show.Checked.Should().BeTrue();
                    settings.ClickControl(show.FindControl<CheckBox>("checkBox")!);
                    settings.ClickControl(settings.FindControl<Button>("buttonOk")!);
                    await WaitUntilAsync(() => !settings.IsVisible && !AppSettings.ShowGpgInformation);
                }
                finally
                {
                    settings.Close();
                }
            }
            finally
            {
                browse.Close();
            }
        }

        using FormBrowse reopened = new(commands, new BrowseArguments());
        reopened.Show();
        try
        {
            await WaitUntilAsync(() => reopened.RevisionGrid.SelectedRevision?.ObjectId == signed);
            reopened.CommitInfoTabControl.Items.Should().NotContain(reopened.GpgInfoTabPage);
            reopened.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(signed);
        }
        finally
        {
            reopened.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_activation_should_skip_artificial_diff_refresh_while_a_process_dialog_is_open()
    {
        AppSettings.RefreshArtificialCommitOnApplicationActivated.Value = true;
        GitUICommands commands = new(_serviceContainer, CreateRepositoryWithInitialCommit());
        using FormBrowse browse = new(commands, new BrowseArguments());
        browse.Show();
        await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Click(browse, browse.DiffTabPage, MouseButton.Left);
        await WaitUntilAsync(() => browse.revisionDiff.IsEffectivelyVisible);

        IRevisionGridInfo grid = Substitute.For<IRevisionGridInfo>();
        grid.GetSelectedRevisions().Returns(Array.Empty<GitRevision>());
        browse.revisionDiff.Bind(grid, Substitute.For<IRevisionGridUpdate>(), null, null, null);
        using (IdleProcessDialog process = new(commands))
        {
            process.Show();
            ActivateBrowse();
            grid.DidNotReceive().GetSelectedRevisions();
            process.Close();
        }

        ActivateBrowse();
        grid.Received(1).GetSelectedRevisions();

        void ActivateBrowse()
        {
            // Headless windows can stay active simultaneously. Deliver the native focus return.
            RaiseNativeActivation(browse, active: false);
            grid.ClearReceivedCalls();
            RaiseNativeActivation(browse, active: true);
            browse.IsActive.Should().BeTrue();
        }
    }

    // The headless platform has no window manager. Raise the backend callbacks driven by WM_ACTIVATE on Windows.
    private static void RaiseNativeActivation(Window window, bool active)
    {
        object impl = window.PlatformImpl!;
        PropertyInfo callback = impl.GetType().GetInterfaces()
            .Select(contract => contract.GetProperty(active ? "Activated" : "Deactivated"))
            .First(property => property?.PropertyType == typeof(Action))!;
        ((Action)callback.GetValue(impl)!).Invoke();
    }

    private sealed class IdleProcessDialog(IGitUICommands commands)
        : FormProcess(commands, "version", commands.Module.WorkingDir, input: null, useDialogSettings: false)
    {
        // Only the open process window matters for activation. Do not start an external command.
        protected override void OnRuntimeLoad(EventArgs e)
        {
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_should_keep_focus_in_the_lower_pane_when_returning_to_commit_with_ctrl_shift_tab()
    {
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
        browse.Show();
        await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Click(browse, browse.CommitInfoTabPage, MouseButton.Left);
        browse.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
        await WaitUntilAsync(() => browse.CommitInfoTabControl.SelectedItem == browse.DiffTabPage
            && browse.CommitInfoTabControl.IsKeyboardFocusWithin);

        browse.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        browse.UpdateLayout();

        browse.CommitInfoTabControl.SelectedItem.Should().BeSameAs(browse.CommitInfoTabPage);
        browse.CommitInfoTabControl.IsKeyboardFocusWithin.Should().BeTrue();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_and_diff_splitter_drags_should_restore_both_widths_after_hiding_the_diff_and_reopening()
    {
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId revision = module.GetCurrentCheckout();
        double leftWidth;
        double fileWidth;
        using (FormBrowse form = ShowBrowse())
        {
            try
            {
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                Grid main = form.FindControl<Grid>("MainSplitContainer")!;
                GridSplitter sidebar = form.FindControl<GridSplitter>("leftPanelSplitter")!;
                double initialLeftWidth = main.ColumnDefinitions[0].ActualWidth;
                Drag(form, sidebar, 44);
                leftWidth = main.ColumnDefinitions[0].ActualWidth;
                leftWidth.Should().BeApproximately(initialLeftWidth + 44, 2);

                Click(form, form.DiffTabPage, MouseButton.Left);
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.DiffTabPage);
                Grid diff = form.revisionDiff.FindControl<Grid>("DiffSplitContainer")!;
                GridSplitter divider = form.revisionDiff.FindControl<GridSplitter>("DiffSplitter")!;
                double initialFileWidth = diff.ColumnDefinitions[0].ActualWidth;
                Drag(form, divider, 38);
                fileWidth = diff.ColumnDefinitions[0].ActualWidth;
                fileWidth.Should().BeApproximately(initialFileWidth + 38, 2);

                Click(form, form.CommitInfoTabPage, MouseButton.Left);
                await WaitUntilAsync(() => form.CommitInfoTabControl.SelectedItem == form.CommitInfoTabPage
                    && (TopLevel.GetTopLevel(divider) is null || !divider.IsEffectivelyVisible));
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = ShowBrowse();
        try
        {
            await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Grid main = reopened.FindControl<Grid>("MainSplitContainer")!;
            main.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(leftWidth, 2);
            Click(reopened, reopened.DiffTabPage, MouseButton.Left);
            Grid diff = reopened.revisionDiff.FindControl<Grid>("DiffSplitContainer")!;
            diff.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(fileWidth, 2);
            await WaitUntilAsync(() => reopened.revisionDiff.DisplayedRevision?.ObjectId == revision);
            reopened.PressKey(Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
            await WaitUntilAsync(() => reopened.CommitInfoTabControl.SelectedItem == reopened.CommitInfoTabPage
                && !reopened.revisionDiff.IsKeyboardFocusWithin);
            reopened.PressKey(Key.D3, PhysicalKey.Digit3, RawInputModifiers.Control);
            await WaitUntilAsync(() => reopened.CommitInfoTabControl.SelectedItem == reopened.DiffTabPage
                && reopened.revisionDiff.FileStatusList.IsKeyboardFocusWithin);
            reopened.PressKey(Key.D3, PhysicalKey.Digit3, RawInputModifiers.Control);
            await WaitUntilAsync(() => reopened.revisionDiff.FileViewer.IsKeyboardFocusWithin);
            diff.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(fileWidth, 2);
        }
        finally
        {
            reopened.Close();
        }

        return;

        FormBrowse ShowBrowse()
        {
            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1160, Height = 800 };
            form.Show();
            return form;
        }

        static void Drag(Window owner, GridSplitter splitter, double distance)
        {
            owner.UpdateLayout();
            Point start = splitter.TranslatePoint(new Rect(splitter.Bounds.Size).Center, owner)!.Value;
            owner.MouseMove(start);
            owner.MouseDown(start, MouseButton.Left);
            Point finish = new(start.X + distance, start.Y);
            owner.MouseMove(finish, RawInputModifiers.LeftMouseButton);
            owner.MouseUp(finish, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task GitIgnore_actions_should_apply_defaults_and_the_owned_pattern_then_reopen_saved_rules()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        string path = Path.Combine(module.WorkingDir, ".gitignore");
        File.WriteAllText(path, "# existing ignore");
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        WinFormsShims.IOsShell originalShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        browse.Show();
        try
        {
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await UseIgnoreAsync(async ignore =>
            {
                DialogTestSupport.GitIgnoreAccessor controls = ignore.GetTestAccessor();
                HyperlinkButton patterns = ignore.FindControl<HyperlinkButton>("lnkGitIgnorePatterns")!;
                HyperlinkButton generate = ignore.FindControl<HyperlinkButton>("lnkGitIgnoreGenerate")!;
                ignore.ClickControl(patterns);
                ignore.PressKey(Key.Tab, PhysicalKey.Tab);
                generate.IsFocused.Should().BeTrue();
                ignore.PressKey(Key.Enter, PhysicalKey.Enter);
                shell.Received(1).TryLaunch("https://www.gitignore.io/", WinFormsShims.OsShellLaunchKind.OpenUri);
                shell.Received(1).TryLaunch("https://github.com/github/gitignore", WinFormsShims.OsShellLaunchKind.OpenUri);
                ignore.ClickControl(controls.AddDefault);
                await WaitUntilAsync(() => controls.Editor.GetText().Contains("Thumbs.db", StringComparison.Ordinal));

                Exception? failure = null;
                using IDisposable pattern = Window.WindowOpenedEvent.AddClassHandler<FormAddToGitIgnore>((child, _) =>
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            child.Owner.Should().BeSameAs(ignore);
                            TextBox editor = child.FindControl<TextBox>("FilePattern")!;
                            child.ClickControl(editor);
                            child.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                            child.KeyTextInput("parity-*.tmp");
                            child.ClickControl(child.FindControl<Button>("AddToIgnore")!);
                            child.IsVisible.Should().BeFalse();
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            child.Close();
                        }
                    }));
                ignore.ClickControl(controls.AddPattern);
                failure.Should().BeNull();
                await WaitUntilAsync(() => controls.Editor.GetText().Contains("parity-*.tmp", StringComparison.Ordinal));
                ignore.ClickControl(controls.Save);
            });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("check-ignore") { "--quiet", "Thumbs.db" }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("check-ignore") { "--quiet", "parity-application.tmp" }).Should().BeTrue();
            await UseIgnoreAsync(ignore =>
            {
                DialogTestSupport.GitIgnoreAccessor controls = ignore.GetTestAccessor();
                controls.Editor.GetText().Should().Contain("# existing ignore").And.Contain("Thumbs.db").And.Contain("parity-*.tmp");
                ignore.PressKey(Key.Escape, PhysicalKey.Escape);
                return Task.CompletedTask;
            });
        }
        finally
        {
            browse.Close();
            WinFormsShims.ShimHost.OsShell = originalShell;
        }

        return;

        async Task UseIgnoreAsync(Func<FormGitIgnore, Task> drive)
        {
            TaskCompletionSource done = new();
            using IDisposable window = Window.WindowOpenedEvent.AddClassHandler<FormGitIgnore>((ignore, args) =>
                _ = Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    try
                    {
                        ignore.Owner.Should().BeSameAs(browse);
                        await WaitUntilAsync(() => ignore.GetTestAccessor().Save.IsEnabled);
                        await drive(ignore);
                        ignore.IsVisible.Should().BeFalse();
                        done.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                        ignore.Close();
                    }
                }));
            MenuItem menu = GetMainMenuItem(browse, "repositoryToolStripMenuItem");
            Click(browse, menu, MouseButton.Left);
            MenuItem edit = menu.Items.OfType<MenuItem>().Single(item => item.Name == "editgitignoreToolStripMenuItem1");
            Click(TopLevel.GetTopLevel(edit)!, edit, MouseButton.Left);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(".gitignore", "editgitignoreToolStripMenuItem1", "parity-fixture.*")]
    [TestCase(".gitattributes", "editGitAttributesToolStripMenuItem", "*.txt text")]
    [TestCase(".mailmap", "editmailmapToolStripMenuItem", "Canonical Name <canonical@example.test> <alias@example.test>")]
    public async Task Repository_rule_menu_should_reopen_saved_text_and_preserve_it_after_a_cancelled_edit(string fileName, string menuName, string rule)
    {
        using IDisposable messageBoxes = DialogTestSupport.UseNativeMessageBoxes();
        GitModule module = CreateRepositoryWithInitialCommit();
        string path = Path.Combine(module.WorkingDir, fileName);
        const string initial = "# fixture";
        string savedRule = rule + Environment.NewLine;
        string savedComment = initial + Environment.NewLine;
        File.WriteAllText(path, initial);
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        browse.Show();
        try
        {
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await DriveEditorAsync(initial, (dialog, viewer, save) =>
            {
                EnterRule(dialog, viewer, rule);
                dialog.ClickControl(save);
            });
            File.ReadAllText(path).Should().Be(savedRule);
            switch (fileName)
            {
                case ".gitattributes":
                    module.GitExecutable.GetOutput(new GitArgumentBuilder("check-attr") { "text", "--", "tracked.txt" })
                        .Trim().Should().Be("tracked.txt: text: set");
                    break;
                case ".mailmap":
                    module.GitExecutable.GetOutput(new GitArgumentBuilder("check-mailmap") { "Alias <alias@example.test>".Quote() })
                        .Trim().Should().Be("Canonical Name <canonical@example.test>");
                    break;
                default:
                    module.GitExecutable.RunCommand(new GitArgumentBuilder("check-ignore") { "--quiet", "parity-fixture.log" })
                        .Should().BeTrue();
                    break;
            }

            await DriveEditorAsync(savedRule, (dialog, viewer, _) =>
            {
                EnterRule(dialog, viewer, "# discarded");
                string[] answers = ["Cancel", "No"];
                int prompts = 0;
                using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(confirmation =>
                {
                    try
                    {
                        confirmation.Owner.Should().BeSameAs(dialog);
                        string answer = answers[prompts++];
                        ClickAnswer(confirmation, answer);
                    }
                    catch
                    {
                        confirmation.Close();
                        throw;
                    }
                });
                dialog.PressKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.Control);
                prompts.Should().Be(0);
                if (dialog is FormGitIgnore ignore)
                {
                    dialog.ClickControl(ignore.GetTestAccessor().Cancel);
                }
                else
                {
                    dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                }

                dialog.IsVisible.Should().BeTrue();
                viewer.GetText().Should().Be("# discarded");
                dialog.Activate();
                Dispatcher.UIThread.RunJobs();
                dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                prompts.Should().Be(2);
            });
            File.ReadAllText(path).Should().Be(savedRule);

            await DriveEditorAsync(savedRule, (dialog, viewer, _) =>
            {
                EnterRule(dialog, viewer, initial);
                using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(confirmation => ClickAnswer(confirmation, "Yes"));
                dialog.PressKey(Key.Escape, PhysicalKey.Escape);
            });
            File.ReadAllText(path).Should().Be(savedComment);
            await DriveEditorAsync(savedComment, (dialog, _, _) => dialog.PressKey(Key.Escape, PhysicalKey.Escape));
        }
        finally
        {
            browse.Close();
        }

        return;

        async Task DriveEditorAsync(string expected, Action<Window, GitUI.Editor.FileViewer, Button> drive)
        {
            TaskCompletionSource completion = new();
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, args) =>
            {
                (GitUI.Editor.FileViewer? viewer, Button? save) = dialog switch
                {
                    FormGitIgnore ignore => (ignore.GetTestAccessor().Editor, ignore.GetTestAccessor().Save),
                    FormGitAttributes attributes => (attributes.GetTestAccessor().Editor, attributes.GetTestAccessor().Save),
                    FormMailMap mailMap => (mailMap.GetTestAccessor().Editor, mailMap.GetTestAccessor().Save),
                    _ => (null, null),
                };
                if (viewer is null || save is null)
                {
                    return;
                }

                _ = Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    try
                    {
                        dialog.Owner.Should().BeSameAs(browse);
                        await WaitUntilAsync(() => viewer.GetText() == expected && save.IsEnabled);
                        drive(dialog, viewer, save);
                        dialog.IsVisible.Should().BeFalse();
                        completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                        using IDisposable dismissPrompt = DialogTestSupport.OnMessageBoxOpened(confirmation => ClickAnswer(confirmation, "No"));
                        dialog.Close();
                    }
                });
            });
            MenuItem repository = GetMainMenuItem(browse, "repositoryToolStripMenuItem");
            Click(browse, repository, MouseButton.Left);
            MenuItem edit = repository.Items.OfType<MenuItem>().Single(item => item.Name == menuName);
            Click(TopLevel.GetTopLevel(edit)!, edit, MouseButton.Left);
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }

        static void EnterRule(Window dialog, GitUI.Editor.FileViewer viewer, string text)
        {
            Click(dialog, viewer.TextEditor.TextArea, MouseButton.Left);
            dialog.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            dialog.KeyTextInput(text);
            viewer.GetText().Should().Be(text);
        }

        static void ClickAnswer(Window confirmation, string answer)
        {
            try
            {
                Button button = confirmation.GetVisualDescendants().OfType<Button>().Single(candidate => Equals(candidate.Content, answer));
                Click(confirmation, button, MouseButton.Left);
                confirmation.IsVisible.Should().BeFalse();
            }
            finally
            {
                if (confirmation.IsVisible)
                {
                    confirmation.Close();
                }
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Browse_create_ref_menu_should_reopen_the_new_branch_or_tag_at_the_selected_commit(bool isTag)
    {
        using GitModuleTestHelper repository = new("browse-ref-actions");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "fixture" }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        const string created = "parity-created";
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.CloseProcessDialog.Value = true;

        using (FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()))
        {
            form.Width = 1200;
            form.Height = 850;
            form.Show();
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
                if (isTag)
                {
                    await DriveAsync<FormCreateTag>(form, () => OpenCreateMenu(form, "tagToolStripMenuItem"), dialog =>
                    {
                        dialog.TypeText(dialog.FindControl<TextBox>("textBoxTagName")!, created);
                        dialog.ClickControl(dialog.FindControl<Button>("Ok")!);
                    });
                }
                else
                {
                    await DriveAsync<FormCreateBranch>(form, () => OpenCreateMenu(form, "branchToolStripMenuItem"), dialog =>
                    {
                        TextBox name = dialog.FindControl<TextBox>("BranchNameTextBox")!;
                        dialog.ClickControl(name);
                        dialog.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                        dialog.KeyTextInput(created);
                        CheckBox checkout = dialog.FindControl<CheckBox>("chkCheckoutAfterCreate")!;
                        if (checkout.IsChecked == true)
                        {
                            dialog.ClickControl(checkout);
                        }

                        dialog.ClickControl(dialog.FindControl<Button>("cmdOk")!);
                    });
                }

                ReadRefs().Should().Contain(refItem => refItem.LocalName == created && refItem.ObjectId == head);
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        reopened.Show();
        try
        {
            await WaitUntilAsync(() => reopened.RevisionGrid.SelectedRevision?.ObjectId == head);
            await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            ReadRefs().Should().Contain(refItem => refItem.LocalName == created && refItem.ObjectId == head);
        }
        finally
        {
            reopened.Close();
        }

        return;

        static async Task DriveAsync<TDialog>(FormBrowse owner, Action open, Action<TDialog> drive) where TDialog : Window
        {
            TaskCompletionSource completion = new();
            using IDisposable messages = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                string message = string.Join(" ", dialog.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));
                completion.TrySetException(new InvalidOperationException(message));
                dialog.Close();
            });
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<TDialog>((dialog, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        dialog.Owner.Should().BeSameAs(owner);
                        dialog.UpdateLayout();
                        drive(dialog);
                        dialog.IsVisible.Should().BeFalse();
                        completion.TrySetResult();
                    }
                    catch (Exception e)
                    {
                        completion.TrySetException(e);
                        dialog.Close();
                    }
                }));
            open();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }

        static void OpenCreateMenu(FormBrowse form, string name)
        {
            MenuItem menu = GetMainMenuItem(form, "commandsToolStripMenuItem");
            Click(form, menu, MouseButton.Left);
            menu.IsSubMenuOpen.Should().BeTrue();
            MenuItem command = GetTaggedMenuItem(menu, name);
            Click(TopLevel.GetTopLevel(command)!, command, MouseButton.Left);
        }

        IEnumerable<IGitRef> ReadRefs() => module.GetRefs(isTag ? RefsFilter.Tags : RefsFilter.Heads);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("mnubtnCopyWorktreePath")]
    [TestCase("mnubtnShowWorktreeInFolder")]
    public async Task Browse_worktree_context_should_target_the_clicked_checkout(string action)
    {
        using GitModuleTestHelper repository = new("worktree-actions");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "fixture" }).Should().BeTrue();
        string linked = Path.Combine(repository.TemporaryPath, "linked checkout");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "-b", "linked-branch", "--", linked.Quote() }).Should().BeTrue();
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        FieldInfo clipboardField = typeof(WinFormsShims.ShimHost).GetField("_clipboard", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? previousClipboard = clipboardField.GetValue(null);
        WinFormsShims.IClipboard clipboard = Substitute.For<WinFormsShims.IClipboard>();
        WinFormsShims.IOsShell previousShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        try
        {
            WinFormsShims.ShimHost.Clipboard = clipboard;
            WinFormsShims.ShimHost.OsShell = shell;
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            RepoObjectsTree.TestAccessor tree = form.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor();
            TreeViewItem? FindLinked() => tree.TreeView.GetVisualDescendants().OfType<TreeViewItem>().SingleOrDefault(item =>
                item.Tag is WorktreeNode worktree && Path.TrimEndingDirectorySeparator(worktree.Worktree.Path) == linked);
            await WaitUntilAsync(() => FindLinked() is not null);
            TreeViewItem node = FindLinked()!;
            string target = ((WorktreeNode)node.Tag!).Worktree.Path;
            Control hit = node.GetVisualDescendants().OfType<Border>().First(border =>
                border.Name == "PART_LayoutRoot" && border.TemplatedParent == node);
            Click(form, hit, MouseButton.Right);
            await WaitUntilAsync(() => tree.ContextMenu.IsOpen);
            MenuItem item = tree.ContextMenu.Items.OfType<MenuItem>().Single(command => command.Name == action);
            item.IsEnabled.Should().BeTrue();
            Click(TopLevel.GetTopLevel(item)!, item, MouseButton.Left);
            await WaitUntilAsync(() => !tree.ContextMenu.IsOpen);
            if (action == "mnubtnCopyWorktreePath")
            {
                clipboard.Received(1).SetText(target);
                shell.ReceivedCalls().Should().BeEmpty();
            }
            else
            {
                shell.Received(1).TryLaunch(target, WinFormsShims.OsShellLaunchKind.OpenDirectory);
                clipboard.DidNotReceive().SetText(Arg.Any<string>());
            }

            form.UICommands.Module.WorkingDir.Should().Be(module.WorkingDir);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = previousShell;
            clipboardField.SetValue(null, previousClipboard);
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task Browse_worktree_context_should_apply_only_confirmed_switch_or_delete_to_the_linked_checkout(bool delete, bool confirm)
    {
        using GitModuleTestHelper repository = new("worktree-context");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "fixture" }).Should().BeTrue();
        string linked = Path.Combine(repository.TemporaryPath, "linked-checkout");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "-b", "linked-branch", "--", linked.Quote() }).Should().BeTrue();
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        AppSettings.DontConfirmSwitchWorktree.Value = false;
        GitModule? resultingModule = null;

        using (FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()))
        {
            form.Show();
            try
            {
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                RepoObjectsTree.TestAccessor tree = form.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor();
                await WaitUntilAsync(() => FindLinked(tree) is not null);
                TreeViewItem node = FindLinked(tree)!;
                Control hit = node.GetVisualDescendants().OfType<Border>().First(border =>
                    border.Name == "PART_LayoutRoot" && border.TemplatedParent == node);
                Click(form, hit, MouseButton.Right);
                await WaitUntilAsync(() => tree.ContextMenu.IsOpen);
                MenuItem item = tree.ContextMenu.Items.OfType<MenuItem>().Single(command =>
                    command.Name == (delete ? "mnubtnDeleteWorktree" : "mnubtnOpenWorktree"));
                item.IsEnabled.Should().BeTrue();
                TaskCompletionSource<WindowBase?> observedOwner = new();
                Exception? unexpectedPrompt = null;
                using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, args) =>
                {
                    if (dialog.Classes.Contains("gitextensions-task-dialog"))
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            try
                            {
                                dialog.UpdateLayout();
                                WindowBase? owner = dialog.Owner;
                                string answer = confirm ? "Yes" : "No";
                                Button button = dialog.GetVisualDescendants().OfType<Button>()
                                    .Single(candidate => candidate.Content is AccessText label
                                        && AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(label.Text ?? string.Empty) == answer);
                                Click(dialog, button, MouseButton.Left);
                                dialog.IsVisible.Should().BeFalse();
                                observedOwner.TrySetResult(owner);
                            }
                            catch (Exception e)
                            {
                                unexpectedPrompt = e;
                                dialog.Close();
                            }
                        });
                    }
                });
                Click(TopLevel.GetTopLevel(item)!, item, MouseButton.Left);
                if (unexpectedPrompt is not null)
                {
                    throw new InvalidOperationException("The worktree route showed an unexpected prompt.", unexpectedPrompt);
                }

                (await observedOwner.Task.WaitAsync(TimeSpan.FromSeconds(20))).Should().BeSameAs(form);
                await WaitUntilAsync(() => !tree.ContextMenu.IsOpen);
                if (delete && confirm)
                {
                    await WaitUntilAsync(() => !Directory.Exists(linked));
                }
                else if (confirm)
                {
                    await WaitUntilAsync(() => Path.TrimEndingDirectorySeparator(form.UICommands.Module.WorkingDir) == linked);
                }

                resultingModule = (GitModule)form.UICommands.Module;
                Path.TrimEndingDirectorySeparator(resultingModule.WorkingDir).Should()
                    .Be(confirm && !delete ? linked : Path.TrimEndingDirectorySeparator(module.WorkingDir));
                Directory.Exists(linked).Should().Be(!delete || !confirm);
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, resultingModule!), new BrowseArguments());
        reopened.Show();
        try
        {
            await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            RepoObjectsTree.TestAccessor tree = reopened.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor();
            int expectedCount = delete && confirm ? 1 : 2;
            await WaitUntilAsync(() => tree.TreeView.Items.OfType<TreeViewItem>()
                .Any(item => item.Tag is WorktreeTree && item.Items.Count == expectedCount));
            TreeViewItem worktrees = tree.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is WorktreeTree);
            worktrees.Items.OfType<TreeViewItem>().Select(item => item.Tag).OfType<WorktreeNode>()
                .Count(item => Path.TrimEndingDirectorySeparator(item.Worktree.Path) == linked)
                .Should().Be(expectedCount - 1);
            if (confirm && !delete)
            {
                reopened.UICommands.Module.GetSelectedBranch().Should().Be("linked-branch");
            }
        }
        finally
        {
            reopened.Close();
        }

        return;

        TreeViewItem? FindLinked(RepoObjectsTree.TestAccessor tree)
            => tree.TreeView.GetVisualDescendants().OfType<TreeViewItem>().SingleOrDefault(item =>
                item.Tag is WorktreeNode worktree && Path.TrimEndingDirectorySeparator(worktree.Worktree.Path) == linked);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Start_history_should_open_recent_and_favourite_repositories_and_keep_the_clear_after_reopening(bool keyboard)
    {
        using GitModuleTestHelper recent = new("menu-recent");
        using GitModuleTestHelper favourite = new("menu-favourite");
        await LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([new Repository(recent.Module.WorkingDir)]);
        await LocalRepositoryHistory.Manager.SaveFavouriteHistoryAsync([new Repository(favourite.Module.WorkingDir) { Category = "Fixture group" }]);
        AppSettings.ShowRepoCurrentBranch.Value = false;
        GitModule empty = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        using (FormBrowse form = new(new GitUICommands(_serviceContainer, empty), new BrowseArguments()))
        {
            form.Show();
            try
            {
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                MenuItem start = GetMainMenuItem(form, "fileToolStripMenuItem");
                MenuItem recentMenu = await OpenSectionAsync(form, start, "tsmiRecentRepositories");
                MenuItem recentItem = recentMenu.Items.OfType<MenuItem>().Single(item =>
                    item.Tag is Repository repository && repository.Path == recent.Module.WorkingDir);
                Choose(recentMenu, recentItem);
                await WaitUntilAsync(() => form.UICommands.Module.WorkingDir == recent.Module.WorkingDir);
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));

                MenuItem favourites = await OpenSectionAsync(form, start, "tsmiFavouriteRepositories");
                MenuItem category = favourites.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Fixture group"));
                Choose(favourites, category);
                await WaitUntilAsync(() => category.IsSubMenuOpen);
                MenuItem favouriteItem = category.Items.OfType<MenuItem>().Single(item =>
                    item.Tag is Repository repository && repository.Path == favourite.Module.WorkingDir);
                await WaitUntilAsync(() => TopLevel.GetTopLevel(favouriteItem) is not null && favouriteItem.Bounds.Height > 0);
                Choose(category, favouriteItem);
                await WaitUntilAsync(() => form.UICommands.Module.WorkingDir == favourite.Module.WorkingDir);
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));

                recentMenu = await OpenSectionAsync(form, start, "tsmiRecentRepositories");
                Choose(recentMenu, GetTaggedMenuItem(recentMenu, "tsmiRecentRepositoriesClear"));
                (await LocalRepositoryHistory.Manager.LoadRecentHistoryAsync()).Should().BeEmpty();
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, empty), new BrowseArguments());
        reopened.Show();
        try
        {
            await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            MenuItem start = GetMainMenuItem(reopened, "fileToolStripMenuItem");
            MenuItem recentMenu = await OpenSectionAsync(reopened, start, "tsmiRecentRepositories");
            recentMenu.Items.OfType<MenuItem>().Should().NotContain(item => item.Tag is Repository);
            (await LocalRepositoryHistory.Manager.LoadFavouriteHistoryAsync()).Should().ContainSingle()
                .Which.Path.Should().Be(favourite.Module.WorkingDir);
            reopened.PressKey(Key.Escape, PhysicalKey.Escape);
        }
        finally
        {
            reopened.Close();
        }

        return;

        void Choose(MenuItem owner, MenuItem item)
        {
            if (keyboard)
            {
                ChooseMenuItemWithKeys(owner, item);
            }
            else
            {
                Click(TopLevel.GetTopLevel(item)!, item, MouseButton.Left);
            }
        }

        async Task<MenuItem> OpenSectionAsync(FormBrowse form, MenuItem start, string sectionName)
        {
            if (keyboard)
            {
                form.PressKey(Key.S, PhysicalKey.S, RawInputModifiers.Alt, symbol: "s");
            }
            else
            {
                Click(form, start, MouseButton.Left);
            }

            await WaitUntilAsync(() => start.IsSubMenuOpen);
            MenuItem section = GetTaggedMenuItem(start, sectionName);
            if (section.IsEnabled)
            {
                Choose(start, section);
            }

            return section;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_remote_context_should_persist_deactivation_and_reactivate_the_same_remote_after_reopening()
    {
        using GitModuleTestHelper repository = new("browse-remote");
        using GitModuleTestHelper peer = new("local-peer");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "fixture" }).Should().BeTrue();
        string remotePath = Path.TrimEndingDirectorySeparator(peer.Module.WorkingDir);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "peer", remotePath.Quote() }).Should().BeTrue();
        AppSettings.RepoObjectsTreeShowRemotes.Value = true;

        using (FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()))
        {
            form.Show();
            try
            {
                RepoObjectsTree.TestAccessor tree = await ReadTreeAsync(form);
                await WaitUntilAsync(() => FindRemote(tree, enabled: true) is not null);
                TreeViewItem node = FindRemote(tree, enabled: true)!;
                Click(form, RowHit(node), MouseButton.Right);
                await InvokeMenuAsync(tree, "DisableRemote");
                module.GetRemoteNames().Should().NotContain("peer");
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        reopened.Show();
        try
        {
            RepoObjectsTree.TestAccessor tree = await ReadTreeAsync(reopened);
            await WaitUntilAsync(() => FindInactive(tree) is not null);
            TreeViewItem inactive = FindInactive(tree)!;
            if (!inactive.IsExpanded)
            {
                ToggleButton chevron = inactive.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
                    button.TemplatedParent == inactive && button.Name == "PART_ExpandCollapseChevron");
                Click(reopened, chevron, MouseButton.Left);
            }

            await WaitUntilAsync(() => inactive.IsExpanded);
            await WaitUntilAsync(() => FindRemote(tree, enabled: false) is not null);
            TreeViewItem disabled = FindRemote(tree, enabled: false)!;
            Click(reopened, RowHit(disabled), MouseButton.Left);
            reopened.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            await InvokeMenuAsync(tree, "EnableRemote");
            module.GetRemoteNames().Should().Contain("peer");
            module.GetEffectiveSetting("remote.peer.url").Should().Be(remotePath);
            await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() => tree.TreeView.GetVisualDescendants().OfType<TreeViewItem>()
                .Any(item => item.Tag is RemoteRepoNode { Enabled: true, FullPath: "peer" }));
        }
        finally
        {
            reopened.Close();
        }

        return;

        static TreeViewItem? FindInactive(RepoObjectsTree.TestAccessor tree)
            => tree.TreeView.Items.OfType<TreeViewItem>().SingleOrDefault(item => item.Tag is RemoteBranchTree)
                ?.Items.OfType<TreeViewItem>().SingleOrDefault(item => item.Tag is RemoteRepoFolderNode);

        static TreeViewItem? FindRemote(RepoObjectsTree.TestAccessor tree, bool enabled)
            => tree.TreeView.GetVisualDescendants().OfType<TreeViewItem>()
                .SingleOrDefault(item => item.Tag is RemoteRepoNode { FullPath: "peer" } remote && remote.Enabled == enabled);

        static async Task InvokeMenuAsync(RepoObjectsTree.TestAccessor tree, string action)
        {
            await WaitUntilAsync(() => tree.ContextMenu.IsOpen);
            MenuItem item = tree.GetActionMenuItem(action);
            item.IsEnabled.Should().BeTrue();
            Click(TopLevel.GetTopLevel(item)!, item, MouseButton.Left);
            await WaitUntilAsync(() => !tree.ContextMenu.IsOpen);
        }

        static async Task<RepoObjectsTree.TestAccessor> ReadTreeAsync(FormBrowse form)
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            form.UpdateLayout();
            return form.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor();
        }

        static Control RowHit(TreeViewItem node)
            => node.GetVisualDescendants().OfType<ContentPresenter>().First(presenter =>
                presenter.Name == "PART_HeaderPresenter" && presenter.TemplatedParent == node);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("initNewRepositoryToolStripMenuItem", false)]
    [TestCase("initNewRepositoryToolStripMenuItem", true)]
    [TestCase("cloneToolStripMenuItem", false)]
    [TestCase("cloneToolStripMenuItem", true)]
    [TestCase("openToolStripMenuItem", false)]
    [TestCase("openToolStripMenuItem", true)]
    [TestCase("picker", false)]
    [TestCase("picker", true)]
    [TestCase("shortcut", true)]
    public async Task Start_menu_should_route_owned_repository_commands_and_record_only_an_approved_pick(string action, bool keyboard)
    {
        GitModule original = CreateRepositoryWithInitialCommit();
        using GitModuleTestHelper picked = new("start-picked");
        picked.Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "picked" }).Should().BeTrue();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, original), new BrowseArguments());
        form.Show();
        try
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            form.RevisionGrid._gridView.Focus().Should().BeTrue();
            object? before = form.FocusManager?.GetFocusedElement();
            MenuItem start = GetMainMenuItem(form, "fileToolStripMenuItem");
            if (keyboard)
            {
                form.KeyPress(Key.S, RawInputModifiers.Alt, PhysicalKey.S, keySymbol: "s");
                form.KeyRelease(Key.S, RawInputModifiers.Alt, PhysicalKey.S, keySymbol: "s");
            }
            else
            {
                Click(form, start, MouseButton.Left);
            }

            await WaitUntilAsync(() => start.IsSubMenuOpen);
            MenuItem command = GetTaggedMenuItem(start, action is "picker" or "shortcut" ? "openToolStripMenuItem" : action);
            Type dialogType = action switch
            {
                "initNewRepositoryToolStripMenuItem" => typeof(FormInit),
                "cloneToolStripMenuItem" => typeof(FormClone),
                _ => typeof(FormOpenDirectory),
            };

            TaskCompletionSource<WindowBase?> observedOwner = new();
            bool pickedFolder = false;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, args) =>
            {
                if (dialog.GetType() != dialogType)
                {
                    return;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        WindowBase? owner = dialog.Owner;
                        if (action == "picker")
                        {
                            using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(dialog, _ =>
                            {
                                pickedFolder = true;
                                return picked.Module.WorkingDir;
                            });
                            dialog.ClickControl(dialog.FindControl<Button>("folderBrowserButton")!);
                        }
                        else
                        {
                            dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                        }

                        dialog.IsVisible.Should().BeFalse();
                        observedOwner.TrySetResult(owner);
                    }
                    catch (Exception e)
                    {
                        observedOwner.TrySetException(e);
                        dialog.Close();
                    }
                });
            });

            TopLevel popup = TopLevel.GetTopLevel(command)!;
            if (action == "shortcut")
            {
                command.InputGesture!.Key.Should().Be(Key.O);
                popup.PressKey(Key.Escape, PhysicalKey.Escape);
                await WaitUntilAsync(() => !start.IsSubMenuOpen);
                form.PressKey(Key.O, PhysicalKey.O, RawInputModifiers.Control, symbol: "o");
            }
            else if (keyboard)
            {
                ChooseMenuItemWithKeys(start, command);
            }
            else
            {
                Click(popup, command, MouseButton.Left);
            }

            (await observedOwner.Task.WaitAsync(TimeSpan.FromSeconds(20))).Should().BeSameAs(form);
            await WaitUntilAsync(() => !start.IsSubMenuOpen);
            if (action == "picker")
            {
                pickedFolder.Should().BeTrue();
                await WaitUntilAsync(() => form.UICommands.Module.WorkingDir == picked.Module.WorkingDir);
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                form.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(picked.Module.GetCurrentCheckout());
            }
            else
            {
                form.UICommands.Module.WorkingDir.Should().Be(original.WorkingDir);
                form.FocusManager?.GetFocusedElement().Should().BeSameAs(before);
            }

            IList<Repository> recent = await LocalRepositoryHistory.Manager.LoadRecentHistoryAsync();
            recent.Any(repository => repository.Path == picked.Module.WorkingDir).Should().Be(action == "picker");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task Tools_menu_should_keep_the_current_Browse_owner_for_settings_and_command_log(bool dashboard, bool keyboard)
    {
        GitModule module = dashboard
            ? new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory)
            : CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (dashboard)
            {
                form.Activate();
                await WaitUntilAsync(() => form.GetLogicalDescendants().OfType<Dashboard>()
                    .Any(view => view.userRepositoriesList.textBoxSearch.IsFocused));
            }
            else
            {
                form.RevisionGrid._gridView.Focus().Should().BeTrue();
            }

            IInputElement? before = form.FocusManager?.GetFocusedElement();
            MenuItem tools = GetMainMenuItem(form, "toolsToolStripMenuItem");
            await OpenToolsAsync();
            GetTaggedMenuItem(tools, "gitGUIToolStripMenuItem").IsEnabled.Should().Be(!module.IsBareRepository());
            GetTaggedMenuItem(tools, "gitBashToolStripMenuItem").IsVisible.Should().BeTrue();
            GetTaggedMenuItem(tools, "kGitToolStripMenuItem").IsVisible.Should().BeTrue();
            GetTaggedMenuItem(tools, "PuTTYToolStripMenuItem").IsVisible.Should().Be(OperatingSystem.IsWindows());
            MenuItem settings = GetTaggedMenuItem(tools, "settingsToolStripMenuItem");
            MenuItem log = GetTaggedMenuItem(tools, "gitcommandLogToolStripMenuItem");
            log.InputGesture!.Key.Should().Be(Key.F12);

            TaskCompletionSource<WindowBase?> settingsOwner = new();
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormSettings>((dialog, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        WindowBase? owner = dialog.Owner;
                        dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                        dialog.IsVisible.Should().BeFalse();
                        settingsOwner.TrySetResult(owner);
                    }
                    catch (Exception e)
                    {
                        settingsOwner.TrySetException(e);
                        dialog.Close();
                    }
                }));
            Choose(settings);
            (await settingsOwner.Task.WaitAsync(TimeSpan.FromSeconds(20))).Should().BeSameAs(form);
            await WaitUntilAsync(() => !tools.IsSubMenuOpen);
            form.FocusManager?.GetFocusedElement().Should().BeSameAs(before);
            GetOpenCommandLog().Should().BeNull();

            await OpenToolsAsync();
            Choose(log);
            await WaitUntilAsync(() => GetOpenCommandLog() is { IsVisible: true });
            FormGitCommandLog commandLog = GetOpenCommandLog()!;
            try
            {
                commandLog.Owner.Should().BeSameAs(form);
                tools.IsSubMenuOpen.Should().BeFalse();
                commandLog.PressKey(Key.Escape, PhysicalKey.Escape);
                await WaitUntilAsync(() => !commandLog.IsVisible);
                form.Activate();
                form.PressKey(Key.F12, PhysicalKey.F12);
                await WaitUntilAsync(() => GetOpenCommandLog() is { IsVisible: true });
                FormGitCommandLog reopened = GetOpenCommandLog()!;
                reopened.Owner.Should().BeSameAs(form);
                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                await WaitUntilAsync(() => !reopened.IsVisible);
            }
            finally
            {
                if (commandLog.IsVisible)
                {
                    commandLog.Close();
                }
            }
        }
        finally
        {
            form.Close();
        }

        return;

        void Choose(MenuItem item)
        {
            TopLevel popup = TopLevel.GetTopLevel(item)!;
            if (keyboard)
            {
                ChooseMenuItemWithKeys(GetMainMenuItem(form, "toolsToolStripMenuItem"), item);
            }
            else
            {
                Click(popup, item, MouseButton.Left);
            }
        }

        async Task OpenToolsAsync()
        {
            if (keyboard)
            {
                form.KeyPress(Key.T, RawInputModifiers.Alt, PhysicalKey.T, keySymbol: "t");
                form.KeyRelease(Key.T, RawInputModifiers.Alt, PhysicalKey.T, keySymbol: "t");
            }
            else
            {
                Click(form, GetMainMenuItem(form, "toolsToolStripMenuItem"), MouseButton.Left);
            }

            await WaitUntilAsync(() => GetMainMenuItem(form, "toolsToolStripMenuItem").IsSubMenuOpen);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Tools_menu_input_should_refresh_the_saved_settings_hotkey_on_the_same_browse_window()
    {
        AppSettings.SerializedHotkeys.Value = string.Empty;
        // Exercise immediate settings refresh even when the file watcher has yet to deliver the save.
        AppSettings.SettingsContainer.SettingsCache.GetTestAccessor().FileSystemWatcher.EnableRaisingEvents = false;
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1290, Height = 880 };
        browse.Show();
        try
        {
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            ListBox grid = browse.RevisionGrid._gridView;
            grid.Focus().Should().BeTrue();
            MenuItem tools = GetMainMenuItem(browse, "toolsToolStripMenuItem");
            MenuItem settings = GetTaggedMenuItem(tools, "settingsToolStripMenuItem");
            settings.InputGesture!.Key.Should().Be(Key.OemComma);
            Click(browse, tools, MouseButton.Left);
            await WaitUntilAsync(() => tools.IsSubMenuOpen);
            await DriveSettingsAsync(() => Click(TopLevel.GetTopLevel(settings)!, settings, MouseButton.Left), save: true);
            browse.FocusManager!.GetFocusedElement().Should().BeSameAs(grid);

            browse.PressKey(Key.T, PhysicalKey.T, RawInputModifiers.Alt, symbol: "t");
            await WaitUntilAsync(() => tools.IsSubMenuOpen);
            settings.InputGesture!.Key.Should().Be(Key.F10);
            settings.InputGesture.KeyModifiers.Should().Be(KeyModifiers.Control);
            browse.PressKey(Key.Escape, PhysicalKey.Escape);
            await WaitUntilAsync(() => !tools.IsSubMenuOpen);
            await DriveSettingsAsync(() => browse.PressKey(Key.F10, PhysicalKey.F10, RawInputModifiers.Control), save: false);
            browse.FocusManager!.GetFocusedElement().Should().BeSameAs(grid);
        }
        finally
        {
            browse.Close();
        }

        return;

        async Task DriveSettingsAsync(Action open, bool save)
        {
            TaskCompletionSource completion = new();
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormSettings>((form, _) =>
                Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    try
                    {
                        form.Owner.Should().BeSameAs(browse);
                        SettingsTreeViewUserControl settingsTree = form.GetTestAccessor().SettingsTreeView;
                        TreeView tree = settingsTree.FindControl<TreeView>("treeView1")!;
                        TextBox search = settingsTree.FindControl<TextBox>("textBoxFind")!;
                        await WaitUntilAsync(() => tree.SelectedItem is TreeViewItem && search.IsEffectivelyVisible && search.Bounds.Width > 0);
                        Click(form, search, MouseButton.Left);
                        form.KeyTextInput("Hotkeys");
                        TreeViewItem item = tree.AllNodes().Single(node => node.Tag is HotkeysSettingsPage);
                        await WaitUntilAsync(() => item.Classes.Contains("settings-search-match"));
                        await ClickSettingsTreeItemAsync(form, item);
                        await WaitUntilAsync(() => ((HotkeysSettingsPage)item.Tag!).IsEffectivelyVisible);
                        (ControlHotkeys editor, HotkeyCommand command) = await PickBrowseHotkeyAsync(form, FormBrowse.Command.OpenSettings);
                        if (save)
                        {
                            Click(form, editor.FindControl<TextboxHotkey>("txtHotkey")!, MouseButton.Left);
                            form.PressKey(Key.F10, PhysicalKey.F10, RawInputModifiers.Control);
                            Click(form, editor.FindControl<Button>("bApply")!, MouseButton.Left);
                        }

                        command.KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F10);
                        Click(form, form.FindControl<Button>(save ? "buttonOk" : "buttonCancel")!, MouseButton.Left);
                        completion.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        form.Close();
                        completion.TrySetException(exception);
                    }
                }));
            open();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Dashboard_search_should_open_the_selected_repository_and_keep_history_after_return_and_reopen(bool keyboard)
    {
        using GitModuleTestHelper recent = new("dashboard-recent");
        using GitModuleTestHelper favourite = new("dashboard-favourite");
        foreach (GitModule module in new[] { recent.Module, favourite.Module })
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "fixture" }).Should().BeTrue();
        }

        string chosenPath = keyboard ? favourite.Module.WorkingDir : recent.Module.WorkingDir;
        string searchText = keyboard ? "dashboard-favourite" : "dashboard-recent";
        AppSettings.ShowRepoCurrentBranch.Value = false;
        await LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([new Repository(recent.Module.WorkingDir)]);
        await LocalRepositoryHistory.Manager.SaveFavouriteHistoryAsync([new Repository(favourite.Module.WorkingDir) { Category = "Test group" }]);
        GitModule dashboardModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);

        using (FormBrowse form = new(new GitUICommands(_serviceContainer, dashboardModule), new BrowseArguments()))
        {
            form.Show();
            try
            {
                Dashboard dashboard = await FindDashboardAsync(form);
                UserRepositoriesList list = dashboard.userRepositoriesList;
                TextBox search = list.textBoxSearch;
                form.Activate();
                await WaitUntilAsync(() => search.IsFocused);
                for (int index = 0; index < 20 && form.FocusManager?.GetFocusedElement() is not DashboardLinkLabel; index++)
                {
                    form.PressKey(Key.Tab, PhysicalKey.Tab);
                }

                form.FocusManager?.GetFocusedElement().Should().BeOfType<DashboardLinkLabel>();
                Click(form, search, MouseButton.Left);
                await WaitUntilAsync(() => list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Count() == 2);
                form.KeyTextInput(searchText);
                await WaitUntilAsync(() => list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Count() == 1);
                if (keyboard)
                {
                    form.PressKey(Key.Down, PhysicalKey.ArrowDown);
                    list.listView1.IsKeyboardFocusWithin.Should().BeTrue();
                    form.PressKey(Key.Enter, PhysicalKey.Enter);
                }
                else
                {
                    form.UpdateLayout();
                    ListBoxItem row = list.GetVisualDescendants().OfType<ListBoxItem>()
                        .Single(tile => tile.Content is UserRepositoriesList.RepositoryListItem);
                    Click(form, row, MouseButton.Left);
                }

                await WaitUntilAsync(() => form.UICommands.Module.WorkingDir == chosenPath && !dashboard.IsVisible);
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text.Should().Be("1 revisions");

                MenuItem repositoryMenu = GetMainMenuItem(form, "repositoryToolStripMenuItem");
                Click(form, repositoryMenu, MouseButton.Left);
                repositoryMenu.IsSubMenuOpen.Should().BeTrue();
                MenuItem close = GetTaggedMenuItem(repositoryMenu, "closeToolStripMenuItem");
                Click(TopLevel.GetTopLevel(close)!, close, MouseButton.Left);
                Dashboard returned = await FindDashboardAsync(form);
                returned.userRepositoriesList.Should().BeSameAs(list);
                form.PressKey(Key.F5, PhysicalKey.F5);
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                returned.userRepositoriesList.Should().BeSameAs(list);
                list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()
                    .Should().Contain(item => item.Repository.Repo.Path == chosenPath);
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, dashboardModule), new BrowseArguments());
        reopened.Show();
        try
        {
            Dashboard dashboard = await FindDashboardAsync(reopened);
            var history = dashboard.userRepositoriesList.listView1.Items;
            await WaitUntilAsync(() => history.OfType<UserRepositoriesList.RepositoryListItem>()
                .Any(item => item.IsFavourite && item.Repository.Repo.Category == "Test group"));
            history.OfType<UserRepositoriesList.RepositoryListItem>().Should()
                .Contain(item => item.Repository.Repo.Path == chosenPath);
            (await LocalRepositoryHistory.Manager.LoadRecentHistoryAsync()).Should().Contain(repo => repo.Path == chosenPath);
        }
        finally
        {
            reopened.Close();
        }

        return;

        static async Task<Dashboard> FindDashboardAsync(FormBrowse form)
        {
            await WaitUntilAsync(() => form.GetLogicalDescendants().OfType<Dashboard>().Any(control => control.IsVisible));
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            return form.GetLogicalDescendants().OfType<Dashboard>().Single(control => control.IsVisible);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("Create new repository", typeof(FormInit), false)]
    [TestCase("Create new repository", typeof(FormInit), true)]
    [TestCase("Open repository", typeof(FormOpenDirectory), false)]
    [TestCase("Open repository", typeof(FormOpenDirectory), true)]
    [TestCase("Clone repository", typeof(FormClone), false)]
    [TestCase("Clone repository", typeof(FormClone), true)]
    public async Task Dashboard_actions_should_keep_the_same_idle_owner_after_cancelling(string caption, Type dialogType, bool keyboard)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            form.Activate();
            await WaitUntilAsync(() => form.GetLogicalDescendants().OfType<Dashboard>()
                .Any(view => view.userRepositoriesList.textBoxSearch.IsFocused));
            Dashboard dashboard = form.GetLogicalDescendants().OfType<Dashboard>().Single();
            DashboardLinkLabel action = dashboard.GetVisualDescendants().OfType<DashboardLinkLabel>().Single(link =>
                link.GetVisualDescendants().OfType<DashboardTextBlock>().Any(text => text.Text == caption));
            TaskCompletionSource<WindowBase?> observedOwner = new();
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, args) =>
            {
                if (dialog.GetType() != dialogType)
                {
                    return;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        WindowBase? owner = dialog.Owner;
                        dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                        dialog.IsVisible.Should().BeFalse();
                        observedOwner.TrySetResult(owner);
                    }
                    catch (Exception ex)
                    {
                        observedOwner.TrySetException(ex);
                        dialog.Close();
                    }
                });
            });

            if (keyboard)
            {
                List<string> visited = [];
                for (int step = 0; step < 20 && !action.IsFocused; step++)
                {
                    form.PressKey(Key.Tab, PhysicalKey.Tab);
                    InputElement? focused = form.FocusManager?.GetFocusedElement() as InputElement;
                    string? text = (focused as Control)?.GetVisualDescendants().OfType<DashboardTextBlock>().FirstOrDefault()?.Text;
                    visited.Add(text ?? (focused as Control)?.Name ?? focused?.GetType().Name ?? "<none>");
                }

                action.IsFocused.Should().BeTrue($"Tab visited {string.Join(", ", visited)}");
                form.PressKey(Key.Enter, PhysicalKey.Enter);
            }
            else
            {
                Click(form, action, MouseButton.Left);
            }

            (await observedOwner.Task.WaitAsync(TimeSpan.FromSeconds(20))).Should().BeSameAs(form);
            dashboard.IsVisible.Should().BeTrue();
            form.UICommands.Module.Should().BeSameAs(module);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("enter")]
    [TestCase("ok")]
    [TestCase("escape")]
    [TestCase("cancel")]
    public async Task Dashboard_category_input_should_survive_reopening_only_after_approval(string action)
    {
        using GitModuleTestHelper repository = new("dashboard-category");
        string path = repository.Module.WorkingDir;
        const string category = "Review repositories";
        bool accepted = action is "enter" or "ok";
        await LocalRepositoryHistory.Manager.SaveFavouriteHistoryAsync([new Repository(path)]);
        AppSettings.ShowRepoCurrentBranch.Value = false;
        GitModule noRepository = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);

        using (FormBrowse form = new(new GitUICommands(_serviceContainer, noRepository), new BrowseArguments()))
        {
            form.Show();
            try
            {
                UserRepositoriesList list = await FindListAsync(form);
                ListBoxItem tile = GetTile(list);
                Click(form, tile, MouseButton.Right);
                list.contextMenuStripRepository.IsOpen.Should().BeTrue();
                Click(TopLevel.GetTopLevel(list.tsmiCategories)!, list.tsmiCategories, MouseButton.Left);
                await WaitUntilAsync(() => list.tsmiCategories.IsSubMenuOpen);
                MenuItem add = list.tsmiCategoryAdd;
                bool droveDialog = false;
                Exception? inputFailure = null;
                using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormDashboardCategoryTitle>((dialog, _) =>
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            dialog.Owner.Should().BeSameAs(form);
                            TextBox name = dialog.FindControl<TextBox>("txtCategoryName")!;
                            Button ok = dialog.FindControl<Button>("btnOk")!;
                            Button cancel = dialog.FindControl<Button>("btnCancel")!;
                            dialog.Activate();
                            dialog.UpdateLayout();
                            Dispatcher.UIThread.RunJobs(DispatcherPriority.Loaded);
                            string? focused = (dialog.FocusManager?.GetFocusedElement() as Control)?.Name;
                            name.IsKeyboardFocusWithin.Should().BeTrue($"the initial control was {focused}");
                            ok.IsDefault.Should().BeTrue();
                            cancel.IsCancel.Should().BeTrue();
                            dialog.KeyTextInput(category);
                            name.Text.Should().Be(category);
                            dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                            ok.IsFocused.Should().BeTrue();
                            dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                            cancel.IsFocused.Should().BeTrue();
                            if (action == "escape")
                            {
                                dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                            }
                            else if (action == "enter")
                            {
                                dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                                name.IsKeyboardFocusWithin.Should().BeTrue();
                                dialog.PressKey(Key.Enter, PhysicalKey.Enter);
                            }
                            else
                            {
                                dialog.ClickControl(accepted ? ok : cancel);
                            }

                            dialog.DialogResult.Should().Be(accepted ? WinFormsShims.DialogResult.OK : WinFormsShims.DialogResult.Cancel);
                            droveDialog = true;
                        }
                        catch (Exception e)
                        {
                            inputFailure = e;
                        }
                        finally
                        {
                            if (dialog.IsVisible)
                            {
                                dialog.Close();
                            }
                        }
                    }));
                Click(TopLevel.GetTopLevel(add)!, add, MouseButton.Left);
                await WaitUntilAsync(() => droveDialog || inputFailure is not null);
                inputFailure.Should().BeNull();
                list.contextMenuStripRepository.IsOpen.Should().BeFalse();
            }
            finally
            {
                form.Close();
            }
        }

        IList<Repository> saved = await LocalRepositoryHistory.Manager.LoadFavouriteHistoryAsync();
        saved.Should().ContainSingle().Which.Category.Should().Be(accepted ? category : null);
        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, noRepository), new BrowseArguments());
        reopened.Show();
        try
        {
            UserRepositoriesList list = await FindListAsync(reopened);
            UserRepositoriesList.RepositoryListItem tile = (UserRepositoriesList.RepositoryListItem)GetTile(list).Content!;
            tile.Repository.Repo.Category.Should().Be(accepted ? category : null);
        }
        finally
        {
            reopened.Close();
        }

        return;

        async Task<UserRepositoriesList> FindListAsync(FormBrowse form)
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            UserRepositoriesList list = form.GetLogicalDescendants().OfType<Dashboard>().Single().userRepositoriesList;
            await WaitUntilAsync(() => list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()
                .Any(item => item.Repository.Repo.Path == path));
            form.UpdateLayout();
            return list;
        }

        ListBoxItem GetTile(UserRepositoriesList list)
            => list.GetVisualDescendants().OfType<ListBoxItem>().Single(item =>
                item.Content is UserRepositoriesList.RepositoryListItem row && row.Repository.Repo.Path == path);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("tsbShowBranches", "LocalBranchTree")]
    [TestCase("tsbShowRemotes", "RemoteBranchTree")]
    [TestCase("tsbShowWorktrees", "WorktreeTree")]
    [TestCase("tsbShowTags", "TagTree")]
    [TestCase("tsbShowSubmodules", "SubmoduleTree")]
    [TestCase("tsbShowStashes", "StashTree")]
    public async Task Browse_tree_options_should_restore_pointer_visibility_and_order_after_reopening(string toggleName, string rootType)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowRemotes.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
        AppSettings.RepoObjectsTreeShowStashes.Value = true;
        AppSettings.RepoObjectsTreeBranchesIndex.Value = 0;
        AppSettings.RepoObjectsTreeRemotesIndex.Value = 1;
        AppSettings.RepoObjectsTreeWorktreesIndex.Value = 2;
        AppSettings.RepoObjectsTreeTagsIndex.Value = 3;
        AppSettings.RepoObjectsTreeSubmodulesIndex.Value = 4;
        AppSettings.RepoObjectsTreeStashesIndex.Value = 5;

        string[] savedOrder;
        using (FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()))
        {
            form.Width = 1200;
            form.Height = 850;
            form.Show();
            try
            {
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
                RepoObjectsTree tree = form.GetLogicalDescendants().OfType<RepoObjectsTree>().Single();
                RepoObjectsTree.TestAccessor accessor = tree.GetTestAccessor();
                string[] initialOrder = ReadOrder(accessor);
                initialOrder.Should().Contain(rootType);

                await MoveTagsAsync(form, accessor, "MoveUp");
                AppSettings.RepoObjectsTreeTagsIndex.Value.Should().Be(2);
                await MoveTagsAsync(form, accessor, "MoveDown");
                ReadOrder(accessor).Should().Equal(initialOrder);
                await MoveTagsAsync(form, accessor, "MoveUp");

                TreeViewItem tags = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is TagTree);
                await ClickLabelAsync(form, tags, MouseButton.Left);
                form.PressKey(Key.Apps, PhysicalKey.ContextMenu);
                accessor.ContextMenu.IsOpen.Should().BeTrue();
                TopLevel popup = TopLevel.GetTopLevel(accessor.GetActionMenuItem("MoveDown"))!;
                popup.PressKey(Key.Escape, PhysicalKey.Escape);
                await WaitUntilAsync(() => !accessor.ContextMenu.IsOpen);
                tags.IsKeyboardFocusWithin.Should().BeTrue();

                ToggleButton toggle = tree.FindControl<ToggleButton>(toggleName)!;
                toggle.IsChecked.Should().BeTrue();
                Click(form, toggle, MouseButton.Left);
                toggle.IsChecked.Should().BeFalse();
                savedOrder = ReadOrder(accessor);
                savedOrder.Should().NotContain(rootType);
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        reopened.Width = 1200;
        reopened.Height = 850;
        reopened.Show();
        try
        {
            await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            RepoObjectsTree tree = reopened.GetLogicalDescendants().OfType<RepoObjectsTree>().Single();
            RepoObjectsTree.TestAccessor accessor = tree.GetTestAccessor();
            ReadOrder(accessor).Should().Equal(savedOrder).And.OnlyHaveUniqueItems();
            tree.FindControl<ToggleButton>(toggleName)!.IsChecked.Should().BeFalse();
            TreeViewItem first = accessor.TreeView.Items.OfType<TreeViewItem>().First();
            await ClickLabelAsync(reopened, first, MouseButton.Left);
            reopened.PressKey(Key.Down, PhysicalKey.ArrowDown);
            accessor.TreeView.SelectedItem.Should().NotBeSameAs(first);
            accessor.TreeView.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            reopened.Close();
        }

        return;

        static async Task ClickLabelAsync(FormBrowse form, TreeViewItem item, MouseButton button)
        {
            TextBlock label = (TextBlock)((StackPanel)item.Header!).Children[1];
            Point position = default;
            await WaitUntilAsync(() =>
            {
                using WriteableBitmap? frame = form.CaptureRenderedFrame();
                return label.TranslatePoint(new Point(5, label.Bounds.Height / 2), form) is Point point
                    && ReferenceEquals(form.InputHitTest(position = point), label);
            });
            form.MouseMove(position);
            form.MouseDown(position, button);
            form.MouseUp(position, button);
        }

        static async Task MoveTagsAsync(FormBrowse form, RepoObjectsTree.TestAccessor accessor, string action)
        {
            TreeViewItem tags = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is TagTree);
            await ClickLabelAsync(form, tags, MouseButton.Right);
            await WaitUntilAsync(() => accessor.ContextMenu.IsOpen);
            MenuItem command = accessor.GetActionMenuItem(action);
            command.IsEnabled.Should().BeTrue();
            Click(TopLevel.GetTopLevel(command)!, command, MouseButton.Left);
            await WaitUntilAsync(() => !accessor.ContextMenu.IsOpen);
        }

        static string[] ReadOrder(RepoObjectsTree.TestAccessor accessor)
            => [.. accessor.TreeView.Items.OfType<TreeViewItem>().Select(item => item.Tag!.GetType().Name)];
    }

    [AvaloniaTest]
    public void Desktop_route_should_open_an_existing_file_or_recent_repository_in_its_own_directory([Values] bool recent)
    {
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        string directory = Directory.CreateDirectory(Path.Join(_workingDirectory, "test repo")).FullName;
        GitModule module = new(executors, directory.EnsureTrailingPathSeparator());
        module.GitExecutable.RunCommand("init --quiet").Should().BeTrue();
        string file = recent ? Path.Join(_workingDirectory, "recent.gitext") : Path.Join(directory, "file.txt");
        File.WriteAllText(file, recent ? directory : "content");
        GitUICommands commands = new(_serviceContainer, new GitModule(executors, _workingDirectory));
        FormBrowse? opened = null;
        using IDisposable windowOpened = Window.WindowOpenedEvent.AddClassHandler<FormBrowse>((window, _) => opened = window);
        try
        {
            commands.RunCommand(recent ? ["gitextensions", "openrepo", file] : ["gitextensions", file]).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            opened.Should().NotBeNull();
            Path.TrimEndingDirectorySeparator(opened!.UICommands.Module.WorkingDir).Should().Be(directory);
        }
        finally
        {
            opened?.Close();
            (opened as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    public void Desktop_route_should_return_the_selected_path_and_preserve_outside_files()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory.EnsureTrailingPathSeparator());
        module.GitExecutable.RunCommand("init --quiet").Should().BeTrue();
        string tracked = Path.Join(module.WorkingDir, "tracked.txt");
        File.WriteAllText(tracked, "text");
        module.GitExecutable.RunCommand("add tracked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("-c user.name=Tester -c user.email=test@example.org commit -qm tracked").Should().BeTrue();
        GitUICommands commands = new(_serviceContainer, module);
        string outside = typeof(FormBrowseTests).Assembly.Location;
        MethodInfo normalize = typeof(GitUICommands).GetMethod("NormalizeFileName", BindingFlags.Instance | BindingFlags.NonPublic)!;
        normalize.Invoke(commands, [outside]).Should().Be(outside.Replace('\\', '/'));
        normalize.Invoke(commands, [tracked]).Should().Be("tracked.txt");

        string? patchDirectory = null;
        Exception? error = null;
        using IDisposable patch = Window.WindowOpenedEvent.AddClassHandler<FormApplyPatch>((window, _) =>
        {
            patchDirectory = window.FindControl<RadioButton>("PatchDirMode")!.IsChecked == true
                ? window.FindControl<TextBox>("PatchDir")!.Text
                : null;
            Dispatcher.UIThread.Post(() => window.Close());
        });
        commands.StartApplyPatchDialog(null, module.WorkingDir).Should().BeTrue();
        patchDirectory.Should().Be(module.WorkingDir);

        using IDisposable search = Window.WindowOpenedEvent.AddClassHandler<SearchWindow<string>>((window, args) =>
        {
            Dispatcher.UIThread.Post(() => { _ = SelectFileAsync(); });

            async Task SelectFileAsync()
            {
                try
                {
                    SearchControl<string> control = window.GetLogicalDescendants().OfType<SearchControl<string>>().Single();
                    window.KeyTextInput("tracked");
                    Dispatcher.UIThread.RunJobs();
                    await control.PendingSearch.WaitAsync(TimeSpan.FromSeconds(8));
                    window.PressKey(Key.Enter, PhysicalKey.Enter);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                }
            }
        });
        TextWriter saved = Console.Out;
        using StringWriter output = new();
        try
        {
            Console.SetOut(output);
            bool result = commands.GetTestAccessor().RunCommandBasedOnArgument(["", "searchfile"]);
            error.Should().BeNull();
            result.Should().BeTrue();
        }
        finally
        {
            Console.SetOut(saved);
        }

        output.ToString().Should().Contain(tracked);
    }

    [AvaloniaTest]
    [Platform("Linux")]
    [TestCase(false)]
    [TestCase(true)]
    public void Open_repository_command_should_prefer_the_literal_repository_file_path(bool literalPathExists)
    {
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        string trimmedPath = Path.Combine(_workingDirectory, "repository");
        string literalPath = trimmedPath + " ";
        InitializeRepository(trimmedPath);
        if (literalPathExists)
        {
            InitializeRepository(literalPath);
        }

        string repositoryFile = Path.Combine(_workingDirectory, "recent.gitext");
        File.WriteAllText(repositoryFile, literalPathExists ? literalPath : $"  {trimmedPath}\nLegacy metadata");
        GitUICommands commands = new(_serviceContainer, new GitModule(executors, _workingDirectory));
        FormBrowse? opened = null;
        using IDisposable windowOpened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormBrowse browse)
            {
                opened = browse;
            }
        });

        try
        {
            commands.RunCommand(["gitextensions", "openrepo", repositoryFile]).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();

            FormBrowse browse = opened.Should().BeOfType<FormBrowse>().Subject;
            Path.TrimEndingDirectorySeparator(browse.UICommands.Module.WorkingDir)
                .Should().Be(literalPathExists ? literalPath : trimmedPath);
        }
        finally
        {
            if (opened is { IsVisible: true })
            {
                opened.Close();
            }

            (opened as IDisposable)?.Dispose();
        }

        void InitializeRepository(string directory)
        {
            Directory.CreateDirectory(directory);
            GitModule module = new(executors, directory.EnsureTrailingPathSeparator());
            module.GitExecutable.RunCommand("init --quiet").Should().BeTrue();
            Directory.Exists(Path.Combine(directory, ".git")).Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void RefreshButton_should_apply_a_queued_index_notification_only_to_the_active_window(bool close)
    {
        AppSettings.ShowGitStatusInBrowseToolbar.Value = true;
        CreateRepositoryWithInitialCommit();
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;

        // The refresh resets the watchers in the background, which must not re-enable them after the test took them over
        grid.CancelBackgroundTasks();
        IndexWatcher watcher = grid.IndexWatcher;
        Image icon = (Image)form.FindControl<Button>("RefreshButton")!.Content!;
        watcher.Reset();
        FileSystemWatcher fileWatcher = GetIndexFileWatcher(watcher);
        fileWatcher.Path.Should().Be(module.WorkingDirGitDir);
        if (!fileWatcher.EnableRaisingEvents)
        {
            // The test delivers notifications itself. Start with a clean index even if the host has no watcher slots.
            GetIndexWatcherEnabled(watcher) = true;
            watcher.Reset();
        }

        fileWatcher.EnableRaisingEvents = false;
        Dispatcher.UIThread.RunJobs();
        icon.Source.Should().BeSameAs(Images.ReloadRevisions);

        using ManualResetEventSlim changed = new();
        watcher.Changed += ObserveIndex;
        bool showedDirty = false;
        icon.PropertyChanged += (_, e) =>
        {
            if (e.Property == Image.SourceProperty && ReferenceEquals(icon.Source, Images.ReloadRevisionsDirty))
            {
                showedDirty = true;
            }
        };

        try
        {
            // IndexWatcher ignores index rewrites with unchanged entries, so stage a new file to change them.
            File.WriteAllText(Path.Combine(_workingDirectory, "staged.txt"), "staged");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "staged.txt" });
            FileSystemEventArgs notification = new(WatcherChangeTypes.Changed, module.WorkingDirGitDir, "index");
            _ = Task.Run(() => DeliverIndexChange(fileWatcher, notification));
            changed.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

            if (close)
            {
                form.Close();
            }
            else
            {
                watcher.Reset();
            }

            Dispatcher.UIThread.RunJobs();

            showedDirty.Should().BeFalse();
            icon.Source.Should().BeSameAs(Images.ReloadRevisions);
        }
        finally
        {
            watcher.Changed -= ObserveIndex;
            form.Close();
        }

        return;

        void ObserveIndex(object? sender, IndexChangedEventArgs args)
        {
            if (args.IsIndexChanged)
            {
                changed.Set();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Activation_should_check_for_unreported_changes_only_for_a_WSL_index(bool wsl)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        using FormBrowse form = new(commands, new BrowseArguments());
        IndexWatcher watcher = form.RevisionGrid.IndexWatcher;
        GetIndexWatcherEnabled(watcher) = true;
        GetIndexWatchPath(watcher) = wsl ? @"\\wsl.localhost\test\repo\.git" : _workingDirectory;
        bool requested = false;
        module.GitCommonDirectory.Returns(_ =>
        {
            // Stop at the shared watcher's scan boundary without accessing a real distribution.
            requested = true;
            throw new OperationCanceledException();
        });

        ActivateBrowse(form);
        await ThreadHelper.JoinPendingOperationsAsync(CancellationToken.None).WaitAsync(TestTimeouts.Operation);

        requested.Should().Be(wsl);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnActivate")]
    private static extern void ActivateBrowse(FormBrowse form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_gitDirPath")]
    private static extern ref string? GetIndexWatchPath(IndexWatcher watcher);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_GitIndexWatcher")]
    private static extern FileSystemWatcher GetIndexFileWatcher(IndexWatcher watcher);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_enabled")]
    private static extern ref bool GetIndexWatcherEnabled(IndexWatcher watcher);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnChanged")]
    private static extern void DeliverIndexChange(FileSystemWatcher watcher, FileSystemEventArgs notification);

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_branch_double_click_should_offer_the_selected_ref_and_keep_the_checkout_when_declined()
    {
        const string branch = "review-fixture";
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId target = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { branch }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "later" }).Should().BeTrue();
        ObjectId checkout = module.GetCurrentCheckout();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.ConfirmBranchCheckout.Value = true;
        GitUICommands commands = new(_serviceContainer, module);

        using (FormBrowse browse = new(commands, new BrowseArguments()) { Width = 1260, Height = 880 })
        {
            browse.Show();
            RepoObjectsTree tree = browse.GetLogicalDescendants().OfType<RepoObjectsTree>().Single();
            TreeView treeView = tree.GetTestAccessor().TreeView;
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() => treeView.Items.OfType<TreeViewItem>()
                .Where(item => item.Tag is LocalBranchTree)
                .SelectMany(item => item.Items.OfType<TreeViewItem>())
                .Any(item => item.Tag is LocalBranchNode node && node.FullPath == branch));
            TreeViewItem root = treeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is LocalBranchTree);
            TreeViewItem leaf = root.Items.OfType<TreeViewItem>().Single(item => item.Tag is LocalBranchNode node && node.FullPath == branch);
            if (!root.IsExpanded)
            {
                Click(browse, (Control)root.Header!, MouseButton.Left);
                browse.PressKey(Key.Right, PhysicalKey.ArrowRight);
            }

            TextBlock caption = (TextBlock)((StackPanel)leaf.Header!).Children[1];
            Point targetPoint = default;
            await WaitUntilAsync(() =>
            {
                using WriteableBitmap? frame = browse.CaptureRenderedFrame();
                return caption.TranslatePoint(new Point(5, caption.Bounds.Height / 2), browse) is Point hit
                    && ReferenceEquals(browse.InputHitTest(targetPoint = hit), caption);
            });
            browse.MouseDown(targetPoint, MouseButton.Left);
            browse.MouseUp(targetPoint, MouseButton.Left);
            await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == target);
            treeView.SelectedItem.Should().BeSameAs(leaf);

            await Task.Delay(600);
            TaskCompletionSource confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable messages = DialogTestSupport.UseNativeMessageBoxes();
            using IDisposable opened = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(browse);
                    dialog.GetVisualDescendants().OfType<TextBlock>().Should()
                        .Contain(text => text.Text != null && text.Text.Contains(branch, StringComparison.Ordinal));
                    dialog.AnswerMessageBox(accept: false);
                    confirmed.TrySetResult();
                }
                catch (Exception exception)
                {
                    confirmed.TrySetException(exception);
                    dialog.Close();
                }
            });
            browse.MouseDown(targetPoint, MouseButton.Left);
            browse.MouseUp(targetPoint, MouseButton.Left);
            browse.MouseDown(targetPoint, MouseButton.Left);
            browse.MouseUp(targetPoint, MouseButton.Left);
            await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            module.GetCurrentCheckout().Should().Be(checkout);
            browse.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(target);
        }

        using FormBrowse reopened = new(commands, new BrowseArguments());
        reopened.Show();
        await WaitUntilAsync(() => reopened.RevisionGrid.SelectedRevision?.ObjectId == checkout);
        module.RevParse($"refs/heads/{branch}").Should().Be(target);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_stash_context_input_should_keep_the_stash_on_decline_and_remove_it_on_confirmation()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        File.AppendAllText(Path.Combine(module.WorkingDir, "tracked.txt"), "\nparked content\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("stash") { "push", "-m", "fixture-stash" }).Should().BeTrue();
        ObjectId saved = module.RevParse("refs/stash");
        saved.IsZero.Should().BeFalse();
        AppSettings.RepoObjectsTreeShowStashes.Value = true;
        AppSettings.DontConfirmStashDrop.Value = false;
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        GitUICommands commands = new(_serviceContainer, module);
        using (FormBrowse browse = new(commands, new BrowseArguments()) { Width = 1250, Height = 870 })
        {
            browse.Show();
            RepoObjectsTree tree = browse.GetLogicalDescendants().OfType<RepoObjectsTree>().Single();
            RepoObjectsTree.TestAccessor accessor = tree.GetTestAccessor();
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() => FindStash(accessor) is not null);
            TreeViewItem stash = FindStash(accessor)!;
            TreeViewItem root = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is StashTree);
            if (!root.IsExpanded)
            {
                Click(browse, (Control)root.Header!, MouseButton.Left);
                browse.PressKey(Key.Right, PhysicalKey.ArrowRight);
            }

            TextBlock caption = (TextBlock)((StackPanel)stash.Header!).Children[1];
            await WaitUntilAsync(() => TopLevel.GetTopLevel(caption) == browse && caption.Bounds.Width > 0);
            Click(browse, caption, MouseButton.Right);
            await AnswerDropAsync(accept: false);
            module.RevParse("refs/stash").Should().Be(saved);
            accessor.TreeView.SelectedItem.Should().BeSameAs(stash);

            Click(browse, caption, MouseButton.Left);
            browse.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            await AnswerDropAsync(accept: true);
            await WaitUntilAsync(() => module.RevParse("refs/stash").IsZero);
            await WaitUntilAsync(() => FindStash(accessor) is null);

            async Task AnswerDropAsync(bool accept)
            {
                await WaitUntilAsync(() => accessor.ContextMenu.IsOpen);
                MenuItem drop = tree.mnubtnDropStash;
                drop.IsEffectivelyEnabled.Should().BeTrue();
                TaskCompletionSource answered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                using IDisposable dialogOpened = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
                {
                    if (!dialog.Classes.Contains("gitextensions-task-dialog"))
                    {
                        return;
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            dialog.Owner.Should().BeSameAs(browse);
                            string answer = accept ? "Yes" : "No";
                            Button button = dialog.GetVisualDescendants().OfType<Button>()
                                .Single(candidate => candidate.Content is AccessText label
                                    && AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(label.Text ?? string.Empty) == answer);
                            Click(dialog, button, MouseButton.Left);
                            dialog.IsVisible.Should().BeFalse();
                            answered.TrySetResult();
                        }
                        catch (Exception exception)
                        {
                            dialog.Close();
                            answered.TrySetException(exception);
                        }
                    });
                });
                Click(TopLevel.GetTopLevel(drop)!, drop, MouseButton.Left);
                await answered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                await WaitUntilAsync(() => !accessor.ContextMenu.IsOpen);
            }
        }

        using FormBrowse reopened = new(commands, new BrowseArguments());
        reopened.Show();
        await reopened.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
        FindStash(reopened.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor()).Should().BeNull();
        return;

        static TreeViewItem? FindStash(RepoObjectsTree.TestAccessor accessor)
            => accessor.TreeView.Items.OfType<TreeViewItem>().Where(item => item.Tag is StashTree)
                .SelectMany(item => item.Items.OfType<TreeViewItem>()).SingleOrDefault(item => item.Tag is StashNode);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_local_fetch_input_should_keep_the_remote_process_owned_and_publish_the_fetched_ref()
    {
        const string fetchedBranch = "fetched-fixture";
        GitModule module = CreateRepositoryWithInitialCommit();
        using GitModuleTestHelper upstream = new("local-fetch");
        upstream.Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", fetchedBranch }).Should().BeTrue();
        ObjectId remoteHead = upstream.Module.GetCurrentCheckout();
        upstream.Module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { fetchedBranch }).Should().BeTrue();
        string remotePath = upstream.Module.WorkingDir.ToPosixPath().Quote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", remotePath }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "backup", remotePath }).Should().BeTrue();
        AppSettings.CloseProcessDialog.Value = false;
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 850 };
        browse.Show();
        await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
        IconSplitButton pull = browse.FindControl<IconSplitButton>("toolStripButtonPull")!;
        Button arrow = pull.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_SecondaryButton");
        Click(browse, arrow, MouseButton.Left);
        MenuItem fetch = ((MenuFlyout)pull.Flyout!).Items.OfType<MenuItem>().Single(item => item.Name == "fetchAllToolStripMenuItem");
        await WaitUntilAsync(() => TopLevel.GetTopLevel(fetch) is not null && fetch.IsEffectivelyVisible);

        TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormRemoteProcess>((process, _) =>
            Dispatcher.UIThread.Post(() => ThreadHelper.FileAndForget(() => InspectAsync(process))));
        Click(TopLevel.GetTopLevel(fetch)!, fetch, MouseButton.Left);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        GitModule reloaded = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), module.WorkingDir);
        reloaded.RevParse($"refs/remotes/origin/{fetchedBranch}").Should().Be(remoteHead);
        return;

        async Task InspectAsync(FormRemoteProcess process)
        {
            try
            {
                process.Owner.Should().BeSameAs(browse);
                await WaitUntilAsync(() => process.GetOkButton().IsEnabled
                    && process.GetOutputString().Contains(fetchedBranch, StringComparison.Ordinal));
                process.GetOutputString().Should().Contain("origin/" + fetchedBranch);
                Click(process, process.GetOkButton(), MouseButton.Left);
                completed.TrySetResult();
            }
            catch (Exception exception)
            {
                process.Close();
                completed.TrySetException(exception);
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_tree_context_input_should_track_a_local_ref_and_open_the_selected_submodule()
    {
        const string branchName = "context-topic";
        const string renamedBranch = "context-topic-renamed";
        const string childPath = "modules/child";
        const string trackedFile = "submodule.txt";
        const string originalContent = "submodule contents";
        const string commitMessage = "Commit from the submodule context menu";
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CloseCommitDialogAfterLastCommit.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithInitialCommit();
        string sourceDirectory = Path.Combine(module.WorkingDir, ".git", "fixture-submodule");
        Directory.CreateDirectory(sourceDirectory);
        GitModule source = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), sourceDirectory);
        source.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        source.SetSetting("user.name", "Avalonia Test");
        source.SetSetting("user.email", "avalonia@example.com");
        source.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "base" }).Should().BeTrue();
        ObjectId initialChildCommit = source.GetCurrentCheckout();
        File.WriteAllText(Path.Combine(sourceDirectory, trackedFile), originalContent);
        source.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", trackedFile }).Should().BeTrue();
        source.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "submodule" }).Should().BeTrue();
        ObjectId childCommit = source.GetCurrentCheckout();

        module.GitExecutable.RunCommand(new GitArgumentBuilder("-c")
        {
            "protocol.file.allow=always", "submodule", "add", "--", sourceDirectory, childPath,
        }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "add-submodule" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { branchName }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        string expectedDirectory = Path.Combine(module.WorkingDir, "modules", "child");
        GitModule childModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), expectedDirectory);
        childModule.SetSetting("user.name", "Avalonia Test");
        childModule.SetSetting("user.email", "avalonia@example.com");
        string trackedPath = Path.Combine(expectedDirectory, trackedFile);
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
        GitUICommands commands = new(_serviceContainer, module);

        using (FormBrowse browse = new(commands, new BrowseArguments()) { Width = 1250, Height = 870 })
        {
            browse.Show();
            RepoObjectsTree.TestAccessor accessor = await GetTreeAsync(browse);
            TreeViewItem localRoot = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is LocalBranchTree);
            await ExpandAsync(browse, localRoot);
            TreeViewItem local = localRoot.Items.OfType<TreeViewItem>()
                .Single(item => item.Tag is LocalBranchNode node && node.FullPath == branchName);
            await SelectAndOpenMenuAsync(browse, accessor, local, keyboard: false);
            MenuItem rename = accessor.GetActionMenuItem("RenameBranch");
            rename.IsEffectivelyEnabled.Should().BeTrue();
            TaskCompletionSource<string?> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

            using (Window.WindowOpenedEvent.AddClassHandler<FormRenameBranch>((dialog, _) => Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(browse);
                    TextBox name = dialog.FindControl<TextBox>("BranchNameTextBox")!;
                    string? originalName = name.Text;
                    Click(dialog, name, MouseButton.Left);
                    dialog.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    dialog.KeyTextInput(renamedBranch);
                    Click(dialog, dialog.FindControl<Button>("Ok")!, MouseButton.Left);
                    opened.TrySetResult(originalName);
                }
                catch (Exception exception)
                {
                    dialog.Close();
                    opened.TrySetException(exception);
                }
            })))
            {
                Click(TopLevel.GetTopLevel(rename)!, rename, MouseButton.Left);
                (await opened.Task.WaitAsync(TimeSpan.FromSeconds(15))).Should().Be(branchName);
            }

            await WaitUntilAsync(() => !accessor.ContextMenu.IsOpen && module.RevParse($"refs/heads/{renamedBranch}") == head);
            module.RevParse($"refs/heads/{branchName}").IsZero.Should().BeTrue();

            TreeViewItem submoduleRoot = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is SubmoduleTree);
            await ExpandAsync(browse, submoduleRoot);
            TreeViewItem superproject = Nodes(submoduleRoot).Single(item => item.Tag is SubmoduleNode { IsCurrent: true });
            await ExpandAsync(browse, superproject);
            await SelectAndOpenMenuAsync(browse, accessor, superproject, keyboard: true);
            MenuItem manage = accessor.GetActionMenuItem("ManageSubmodules");
            manage.IsEffectivelyEnabled.Should().BeTrue();
            TaskCompletionSource inspected = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using (Window.WindowOpenedEvent.AddClassHandler<Window>((window, eventArgs) =>
            {
                if (window is FormSubmodules dialog)
                {
                    Dispatcher.UIThread.Post(() => _ = InspectSubmoduleAsync(dialog));
                }
            }))
            {
                Click(TopLevel.GetTopLevel(manage)!, manage, MouseButton.Left);
                await inspected.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }

            string superprojectPath = ((SubmoduleNode)superproject.Tag!).Info.Path;
            await WaitUntilAsync(() => !accessor.ContextMenu.IsOpen
                && accessor.TreeView.SelectedItem is TreeViewItem { Tag: SubmoduleNode { IsCurrent: true } selected }
                && selected.Info.Path == superprojectPath,
                () => "the refreshed tree should preserve the selected superproject");
            submoduleRoot.IsExpanded.Should().BeTrue();
            module.GetCurrentCheckout().Should().Be(head);

            const string parentUrlSetting = "config --local --get submodule.modules/child.url";
            const string childUrlSetting = "config --local --get remote.origin.url";
            string sourceUrl = module.GitExecutable.GetOutput(parentUrlSetting).TrimEnd();
            sourceUrl.Should().NotBeNullOrEmpty();
            string staleUrl = Path.Combine(module.WorkingDir, ".git", "stale-submodule");
            childModule.SetSetting("remote.origin.url", staleUrl);
            module.SetSetting("submodule.modules/child.url", staleUrl);
            await InvokeSubmoduleActionAsync(browse, accessor, "SynchronizeSubmodules", current: true);
            await WaitUntilAsync(() => UrlsMatch(module.GitExecutable.GetOutput(parentUrlSetting), sourceUrl)
                && UrlsMatch(childModule.GitExecutable.GetOutput(childUrlSetting), sourceUrl),
                () => $"Synchronize should restore {sourceUrl}; parent URL: {module.GitExecutable.GetOutput(parentUrlSetting)}, child URL: {childModule.GitExecutable.GetOutput(childUrlSetting)}");

            childModule.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "--detach", initialChildCommit.ToString() }).Should().BeTrue();
            File.Exists(trackedPath).Should().BeFalse();
            await InvokeSubmoduleActionAsync(browse, accessor, "UpdateSubmodule");
            await WaitUntilAsync(() => childModule.GetCurrentCheckout() == childCommit && File.Exists(trackedPath),
                () => "Update should check out the commit pinned in the superproject");
            File.ReadAllText(trackedPath).Should().Be(originalContent);

            File.WriteAllText(trackedPath, "stash this submodule edit");
            await InvokeSubmoduleActionAsync(browse, accessor, "StashSubmodule");
            await WaitUntilAsync(() => !childModule.RevParse("refs/stash").IsZero && File.ReadAllText(trackedPath) == originalContent,
                () => "Stash should capture the edit in the child only and restore the tracked file");
            childModule.GitExecutable.GetOutput($"show refs/stash:{trackedFile}").TrimEnd().Should().Be("stash this submodule edit");
            module.RevParse("refs/stash").IsZero.Should().BeTrue();

            string untrackedPath = Path.Combine(expectedDirectory, "reset-me.txt");
            File.WriteAllText(trackedPath, "reset this submodule edit");
            File.WriteAllText(untrackedPath, "untracked submodule file");
            TaskCompletionSource reset = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using (Window.WindowOpenedEvent.AddClassHandler<FormResetChanges>((dialog, _) => Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(browse);
                    Click(dialog, dialog.FindControl<CheckBox>("cbDeleteNewFilesAndDirectories")!, MouseButton.Left);
                    Click(dialog, dialog.FindControl<Button>("btnReset")!, MouseButton.Left);
                    reset.TrySetResult();
                }
                catch (Exception exception)
                {
                    dialog.Close();
                    reset.TrySetException(exception);
                }
            })))
            {
                await InvokeSubmoduleActionAsync(browse, accessor, "ResetSubmodule");
                await reset.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }

            await WaitUntilAsync(() => !File.Exists(untrackedPath) && File.ReadAllText(trackedPath) == originalContent,
                () => "Reset should restore the tracked file and remove the checked untracked file");
            async Task InspectSubmoduleAsync(FormSubmodules dialog)
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(browse);
                    ListBox modules = dialog.FindControl<ListBox>("Submodules")!;
                    await WaitUntilAsync(() => modules.Items.Count == 1 && modules.ContainerFromIndex(0) is Control { Bounds.Width: > 0 });
                    Click(dialog, modules.ContainerFromIndex(0)!, MouseButton.Left);
                    dialog.FindControl<TextBox>("SubModuleLocalPath")!.Text.Should().Be(childPath);
                    dialog.Close();
                    inspected.TrySetResult();
                }
                catch (Exception exception)
                {
                    dialog.Close();
                    inspected.TrySetException(exception);
                }
            }
        }

        using FormBrowse reopened = new(commands, new BrowseArguments()) { Width = 1250, Height = 870 };
        reopened.Show();
        RepoObjectsTree.TestAccessor reopenedTree = await GetTreeAsync(reopened);
        TreeViewItem reopenedLocal = reopenedTree.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is LocalBranchTree);
        await WaitUntilAsync(() => reopenedLocal.Items.OfType<TreeViewItem>()
            .Any(item => item.Tag is LocalBranchNode node && node.FullPath == renamedBranch));
        module.RevParse($"refs/heads/{renamedBranch}").Should().Be(head);
        TreeViewItem restoredRoot = reopenedTree.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is SubmoduleTree);
        restoredRoot.IsExpanded.Should().BeTrue();
        childModule.GetCurrentCheckout().Should().Be(childCommit);
        childModule.RevParse("refs/stash").IsZero.Should().BeFalse();
        File.ReadAllText(trackedPath).Should().Be(originalContent);

        const string committedContent = "commit this submodule edit";
        File.WriteAllText(trackedPath, committedContent);
        TaskCompletionSource committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        string applicationExecutable = settingsAccessor.ApplicationExecutablePath;
        settingsAccessor.ApplicationExecutablePath = Path.Combine(AppContext.BaseDirectory, "GitExtensions.Avalonia.exe");
        try
        {
            using UpstreamTaskDialogObserver detachedHead = new(dialog =>
            {
                dialog.Owner.Should().BeOfType<FormCommit>();
                Button proceed = dialog.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Content is AccessText caption && caption.Text == GitUI.TranslatedStrings.ButtonContinue);
                Click(dialog, proceed, MouseButton.Left);
            });
            using IDisposable openedCommit = Window.WindowOpenedEvent.AddClassHandler<FormCommit>((dialog, args) =>
                Dispatcher.UIThread.Post(() => _ = EnterCommitAsync(dialog)));
            await InvokeSubmoduleActionAsync(reopened, reopenedTree, "CommitSubmodule");
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            detachedHead.Failure.Should().BeNull();
            detachedHead.Count.Should().Be(1);
        }
        finally
        {
            settingsAccessor.ApplicationExecutablePath = applicationExecutable;
        }

        ObjectId committedChild = childModule.GetCurrentCheckout();
        childModule.RevParse("HEAD^").Should().Be(childCommit);
        childModule.GitExecutable.GetOutput($"show HEAD:{trackedFile}").TrimEnd().Should().Be(committedContent);
        module.GetCurrentCheckout().Should().Be(head);

        await InvokeSubmoduleActionAsync(reopened, reopenedTree, "OpenSubmodule");
        await WaitUntilAsync(() => Path.TrimEndingDirectorySeparator(reopened.UICommands.Module.WorkingDir) == expectedDirectory);
        reopened.UICommands.Module.GetCurrentCheckout().Should().Be(committedChild);
        reopened.UICommands.Module.GetRevision(committedChild, shortFormat: true, loadRefs: false).Subject.Should().Be(commitMessage);

        async Task EnterCommitAsync(FormCommit dialog)
        {
            try
            {
                dialog.Owner.Should().BeSameAs(reopened);
                Path.TrimEndingDirectorySeparator(dialog.Module.WorkingDir).Should().Be(expectedDirectory);
                FileStatusList unstaged = dialog.FindControl<FileStatusList>("Unstaged")!;
                FileStatusList staged = dialog.FindControl<FileStatusList>("Staged")!;
                Button stageAll = dialog.FindControl<Button>("toolStageAllItem")!;
                await WaitUntilAsync(() => unstaged.GitItemFilteredStatuses.Any(item => item.Name == trackedFile) && stageAll.IsEffectivelyEnabled);
                Click(dialog, stageAll, MouseButton.Left);
                await WaitUntilAsync(() => staged.GitItemFilteredStatuses.Any(item => item.Name == trackedFile));
                TextBox input = dialog.GetTestAccessor().Message.GetVisualDescendants().OfType<TextBox>().Single();
                Click(dialog, input, MouseButton.Left);
                dialog.KeyTextInput(commitMessage);
                dialog.GetTestAccessor().Message.Text.Should().Be(commitMessage);
                Button commit = dialog.FindControl<Button>("Commit")!;
                await WaitUntilAsync(() => commit.IsEffectivelyEnabled);
                Click(dialog, commit, MouseButton.Left);
                await WaitUntilAsync(() => !dialog.IsVisible && childModule.GetCurrentCheckout() != childCommit);
                committed.TrySetResult();
            }
            catch (Exception exception)
            {
                dialog.Close();
                committed.TrySetException(exception);
            }
        }

        static async Task InvokeSubmoduleActionAsync(FormBrowse browse, RepoObjectsTree.TestAccessor accessor, string action, bool current = false)
        {
            await WaitUntilAsync(() => !accessor.ContextMenu.IsOpen);
            TreeViewItem root = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is SubmoduleTree);
            TreeViewItem target = Nodes(root).Single(item => item.Tag is SubmoduleNode node
                && (current ? node.IsCurrent : node.SubmoduleName == "child"));
            foreach (TreeViewItem parent in Nodes(root).Where(item => !ReferenceEquals(item, target) && Nodes(item).Contains(target)))
            {
                await ExpandAsync(browse, parent);
            }

            await SelectAndOpenMenuAsync(browse, accessor, target, keyboard: false);
            MenuItem menuItem = accessor.GetActionMenuItem(action);
            menuItem.IsEffectivelyEnabled.Should().BeTrue();
            Click(TopLevel.GetTopLevel(menuItem)!, menuItem, MouseButton.Left);
        }

        async Task<RepoObjectsTree.TestAccessor> GetTreeAsync(FormBrowse browse)
        {
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            RepoObjectsTree.TestAccessor accessor = browse.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor();
            await WaitUntilAsync(() => accessor.TreeView.Items.OfType<TreeViewItem>()
                .Where(item => item.Tag is SubmoduleTree).SelectMany(Nodes)
                .Any(item => item.Tag is SubmoduleNode node && node.SubmoduleName == "child"));
            return accessor;
        }

        static IEnumerable<TreeViewItem> Nodes(TreeViewItem root)
            => new[] { root }.Concat(root.Items.OfType<TreeViewItem>().SelectMany(Nodes));

        static bool UrlsMatch(string actual, string expected)
            => actual.TrimEnd().Replace('\\', '/') == expected.Replace('\\', '/');

        static async Task ExpandAsync(FormBrowse browse, TreeViewItem item)
        {
            if (!item.IsExpanded)
            {
                await ClickHeaderAsync(browse, item, MouseButton.Left);
                browse.PressKey(Key.Right, PhysicalKey.ArrowRight);
                await WaitUntilAsync(() => item.IsExpanded);
            }
        }

        static async Task SelectAndOpenMenuAsync(FormBrowse browse, RepoObjectsTree.TestAccessor accessor, TreeViewItem row, bool keyboard)
        {
            await ClickHeaderAsync(browse, row, keyboard ? MouseButton.Left : MouseButton.Right);
            if (keyboard)
            {
                await WaitUntilAsync(() => ReferenceEquals(accessor.TreeView.SelectedItem, row) && accessor.TreeView.IsKeyboardFocusWithin,
                    () => "the selected submodule row should have keyboard focus before opening its context menu");
                browse.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            }

            await WaitUntilAsync(() => accessor.ContextMenu.IsOpen, () => $"the context menu did not open for {row.Tag?.GetType().Name}");
            accessor.TreeView.SelectedItem.Should().BeSameAs(row);
        }

        static async Task ClickHeaderAsync(FormBrowse browse, TreeViewItem row, MouseButton button)
        {
            TextBlock caption = ((StackPanel)row.Header!).Children.OfType<TextBlock>().First();
            Point position = default;
            await WaitUntilAsync(() =>
            {
                using WriteableBitmap? frame = browse.CaptureRenderedFrame();
                return caption.TranslatePoint(new Point(5, caption.Bounds.Height / 2), browse) is Point point
                    && ReferenceEquals(browse.InputHitTest(position = point), caption);
            }, () => $"the pointer should hit the visible caption for {row.Tag?.GetType().Name}");
            browse.MouseMove(position);
            browse.MouseDown(position, button);
            browse.MouseUp(position, button);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_repository_switch_input_should_rebind_the_tree_and_dispatch_hotkeys_to_the_new_repository()
    {
        const string oldBranch = "old-repository-only";
        const string configKey = "parityroute.visit";
        const string configValue = "from-script";
        GitModule first = CreateRepositoryWithInitialCommit();
        first.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { oldBranch }).Should().BeTrue();
        using GitModuleTestHelper picked = new("hotkey-picked-repository");
        GitModule second = picked.Module;
        second.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "second-repository" }).Should().BeTrue();
        ObjectId secondHead = second.GetCurrentCheckout();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;

        IScriptsManager scripts = _serviceContainer.GetRequiredService<IScriptsManager>();
        scripts.GetScripts().Clear();
        ScriptInfo script = new()
        {
            Name = "Record repository",
            Command = AppSettings.GitCommand,
            Arguments = $"config --local {configKey} {configValue}",
            Enabled = true,
            RunInBackground = true,
            HotkeyCommandIdentifier = ScriptsManager.MinimumUserScriptID + 1,
        };
        scripts.GetScripts().Add(script);
        IHotkeySettingsManager hotkeys = _serviceContainer.GetRequiredService<IHotkeySettingsManager>();
        const WinFormsShims.Keys scriptKey = WinFormsShims.Keys.Control | WinFormsShims.Keys.Alt | WinFormsShims.Keys.F9;
        hotkeys.SaveSettings([new HotkeySettings(
            FormSettings.HotkeySettingsName,
            new HotkeyCommand(script.HotkeyCommandIdentifier, script.Name) { KeyData = scriptKey })]);
        _serviceContainer.GetRequiredService<IHotkeySettingsLoader>().LoadHotkeys(FormSettings.HotkeySettingsName)
            .Should().ContainSingle(command => command.CommandCode == script.HotkeyCommandIdentifier && command.KeyData == scriptKey);

        using FormBrowse browse = new(new GitUICommands(_serviceContainer, first), new BrowseArguments()) { Width = 1260, Height = 880 };
        browse.Show();
        await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
        TreeView tree = browse.GetLogicalDescendants().OfType<RepoObjectsTree>().Single().GetTestAccessor().TreeView;
        await WaitUntilAsync(() => LocalBranches().Any(item => item.Tag is LocalBranchNode node && node.FullPath == oldBranch));
        TreeViewItem old = LocalBranches().Single(item => item.Tag is LocalBranchNode node && node.FullPath == oldBranch);
        TextBlock header = (TextBlock)((StackPanel)old.Header!).Children[1];
        Click(browse, header, MouseButton.Left);
        tree.SelectedItem.Should().BeSameAs(old);
        browse.PressKey(Key.F9, PhysicalKey.F9, RawInputModifiers.Control | RawInputModifiers.Alt);
        await WaitUntilAsync(() => ReadRecordedValue(first) == configValue);
        ReadRecordedValue(second).Should().BeEmpty();
        first.GitExecutable.RunCommand(new GitArgumentBuilder("config") { "--local", "--unset", configKey }).Should().BeTrue();

        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable observed = Window.WindowOpenedEvent.AddClassHandler<FormOpenDirectory>((dialog, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(browse);
                    using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(dialog, _ => second.WorkingDir);
                    dialog.ClickControl(dialog.FindControl<Button>("folderBrowserButton")!);
                    dialog.IsVisible.Should().BeFalse();
                    opened.TrySetResult();
                }
                catch (Exception exception)
                {
                    dialog.Close();
                    opened.TrySetException(exception);
                }
            }));
        browse.PressKey(Key.O, PhysicalKey.O, RawInputModifiers.Control);
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await WaitUntilAsync(() => browse.Module.WorkingDir == second.WorkingDir
            && browse.RevisionGrid.SelectedRevision?.ObjectId == secondHead
            && LocalBranches().Any(item => item.Tag is LocalBranchNode { IsCurrent: true }));
        LocalBranches().Where(item => item.Tag is LocalBranchNode node && node.FullPath == oldBranch).Should().BeEmpty();
        tree.SelectedItem.Should().NotBeSameAs(old);

        var selectedRow = browse.RevisionGrid._gridView.ContainerFromItem(browse.RevisionGrid.SelectedRevision!);
        selectedRow.Should().NotBeNull();
        Click(browse, selectedRow!, MouseButton.Left);
        browse.PressKey(Key.F9, PhysicalKey.F9, RawInputModifiers.Control | RawInputModifiers.Alt);
        await WaitUntilAsync(() => ReadRecordedValue(second) == configValue);
        ReadRecordedValue(first).Should().BeEmpty();
        return;

        IEnumerable<TreeViewItem> LocalBranches()
            => tree.Items.OfType<TreeViewItem>().Where(item => item.Tag is LocalBranchTree)
                .SelectMany(item => item.Items.OfType<TreeViewItem>());

        static string ReadRecordedValue(IGitModule module)
            => module.GitExecutable.Execute(
                new GitArgumentBuilder("config") { "--local", "--get", configKey },
                throwOnErrorExit: false).StandardOutput.TrimEnd();
    }

    [AvaloniaTest]
    public void Browse_working_directory_should_display_the_original_initial_caption_without_translating_it()
    {
        using FormBrowse form = new();
        WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")!;

        selector.Content.Should().Be("WorkingDir");
        ITranslation translation = Substitute.For<ITranslation>();
        form.AddTranslationItems(translation);
        translation.DidNotReceive().AddTranslationItem(nameof(FormBrowse), selector.Name!, "Text", Arg.Any<string>());
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Dashboard_group_input_should_remove_missing_history_and_restore_the_original_group_default_on_reopen()
    {
        using GitModuleTestHelper favourite = new("dashboard-kept-favourite");
        using GitModuleTestHelper recent = new("dashboard-kept-recent");
        foreach (GitModule repository in new[] { recent.Module, favourite.Module })
        {
            repository.GitExecutable.RunCommand("commit --quiet --allow-empty -m fixture").Should().BeTrue();
        }

        const string category = "Reviewed repositories";
        string stale = Path.Combine(_workingDirectory, "missing-repository").EnsureTrailingPathSeparator();
        AppSettings.ShowRepoCurrentBranch.Value = false;
        await LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([new Repository(stale), new Repository(recent.Module.WorkingDir)]);
        await LocalRepositoryHistory.Manager.SaveFavouriteHistoryAsync([new Repository(favourite.Module.WorkingDir) { Category = category }]);
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);

        using (FormBrowse form = Open())
        {
            try
            {
                UserRepositoriesList list = await GetListAsync(form);
                await WaitUntilAsync(() => Repositories(list).Count() == 3);
                ListBoxItem recentTile = await VisibleTileAsync(form, list, recent.Module.WorkingDir);
                Click(form, recentTile, MouseButton.Right);
                list.contextMenuStripRepository.IsOpen.Should().BeTrue();
                MenuItem removeMissing = list.contextMenuStripRepository.Items.OfType<MenuItem>()
                    .Single(item => item.Name == "tsmiRemoveMissingReposFromList");
                Click(TopLevel.GetTopLevel(removeMissing)!, removeMissing, MouseButton.Left);
                await WaitUntilAsync(() => Repositories(list).Count() == 2);
                Repositories(list).Select(item => item.Repository.Repo.Path).Should().BeEquivalentTo(
                    recent.Module.WorkingDir, favourite.Module.WorkingDir);

                ListBoxItem kept = await VisibleTileAsync(form, list, favourite.Module.WorkingDir);
                ToggleButton group = Group(list);
                group.IsChecked.Should().BeTrue();
                Click(form, group, MouseButton.Left);
                await WaitUntilAsync(() => group.IsChecked == false && !kept.IsEffectivelyVisible);
                form.PressKey(Key.Space, PhysicalKey.Space);
                await WaitUntilAsync(() => group.IsChecked == true && kept.IsEffectivelyVisible);
                Click(form, group, MouseButton.Left);
                await WaitUntilAsync(() => group.IsChecked == false && !kept.IsEffectivelyVisible);
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = Open();
        try
        {
            UserRepositoriesList list = await GetListAsync(reopened);
            await WaitUntilAsync(() => Repositories(list).Count() == 2);
            (await VisibleTileAsync(reopened, list, favourite.Module.WorkingDir)).IsEffectivelyVisible.Should().BeTrue();
            Group(list).IsChecked.Should().BeTrue("the original rebuilds each group expanded");
            Repositories(list).Where(item => item.IsFavourite).Should().ContainSingle().Which.Repository.Repo.Category.Should().Be(category);
            Repositories(list).Where(item => !item.IsFavourite).Should().ContainSingle().Which.Repository.Repo.Path.Should().Be(recent.Module.WorkingDir);
        }
        finally
        {
            reopened.Close();
        }

        FormBrowse Open()
        {
            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1000, Height = 750 };
            form.Show();
            return form;
        }

        async Task<UserRepositoriesList> GetListAsync(FormBrowse form)
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() => form.GetLogicalDescendants().OfType<Dashboard>().Any(dashboard => dashboard.IsVisible));
            return form.GetLogicalDescendants().OfType<Dashboard>().Single(dashboard => dashboard.IsVisible).userRepositoriesList;
        }

        async Task<ListBoxItem> VisibleTileAsync(FormBrowse form, UserRepositoriesList list, string path)
        {
            UserRepositoriesList.RepositoryListItem item = Repositories(list).Single(repository => repository.Repository.Repo.Path == path);
            list.listView1.ScrollIntoView(item);
            await WaitUntilAsync(() =>
            {
                using IDisposable? frame = form.CaptureRenderedFrame();
                return list.listView1.ContainerFromItem(item) is { IsEffectivelyVisible: true };
            });
            return (ListBoxItem)list.listView1.ContainerFromItem(item)!;
        }

        static IEnumerable<UserRepositoriesList.RepositoryListItem> Repositories(UserRepositoriesList list)
            => list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>();

        static ToggleButton Group(UserRepositoriesList list) => list.listView1
            .GetVisualDescendants().OfType<ToggleButton>().Single(toggle =>
                toggle.Tag is UserRepositoriesList.RepositoryGroupItem group && group.Name == category);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Working_directory_fixed_actions_should_dismiss_the_popup_before_opening_their_real_dialog(bool configure)
    {
        using FormBrowse form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
        form.Show();
        WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")!;
        MenuFlyout menu = (MenuFlyout)selector.Flyout!;
        Window? openedDialog = null;
        WindowBase? dialogOwner = null;
        bool popupWasOpen = false;
        bool deadlineExpired = false;
        int dialogCount = 0;
        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };
        deadline.Tick += (_, _) =>
        {
            deadline.Stop();
            deadlineExpired = true;
            openedDialog?.Close();
            menu.Hide();
        };
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, args) =>
        {
            if (configure ? dialog is FormRecentReposSettings : dialog is FormOpenDirectory)
            {
                openedDialog = dialog;
                popupWasOpen = menu.IsOpen;
                dialog.Opened += (_, _) =>
                {
                    dialogOwner = dialog.Owner;
                    dialogCount++;
                    Dispatcher.UIThread.Post(dialog.Close);
                };
            }
        });
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            await form.JoinLoadOperationsForTestAsync(timeout.Token);
            selector.ShowDropDown();
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            MenuItem item = (MenuItem)menu.Items[menu.Items.Count - (configure ? 1 : 4)]!;
            TopLevel popup = TopLevel.GetTopLevel(item)!;
            deadline.Start();
            Click(popup, item, MouseButton.Left);
            await WaitUntilAsync(() => dialogCount > 0);
            deadlineExpired.Should().BeFalse();
            dialogCount.Should().Be(1);
            dialogOwner.Should().BeSameAs(form);
            popupWasOpen.Should().BeFalse("the native flyout must dismiss before entering a synchronous modal flow");
            menu.IsOpen.Should().BeFalse();
        }
        finally
        {
            deadline.Stop();
            menu.Hide();
            openedDialog?.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Working_directory_menu_captions_should_use_the_real_container_font()
    {
        WinFormsShims.Font originalFont = AppSettings.Font;
        AppSettings.Font = new WinFormsShims.Font(originalFont.Name, 9);
        AppSettings.MaxTopRepositories.Value = 0;
        AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.MiddleDots;
        AppSettings.RecentReposComboMinWidth.Value = 240;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
        MenuFlyout? menu = null;
        try
        {
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")!;
            selector.FontFamily = new FontFamily(originalFont.Name);
            selector.FontSize = 32;
            selector.FontWeight = FontWeight.Normal;
            selector.FontStyle = FontStyle.Normal;
            string path = Path.Join(_workingDirectory, "source-font-measurement", "repo");
            Repository recent = new(path);
            Repository favourite = new(path) { Category = "Team" };
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([recent]);
            await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync([favourite]);
            using WinFormsShims.Font containerFont = new(selector.FontFamily.Name, 24);
            string expectedCaption = Caption(containerFont);
            SourceControls.ToolStripDropDownItem favouriteContainer = selector.GetTestAccessor().CategorisedRepositoriesMenu;
            string expectedFavouriteCaption = Caption(favouriteContainer.Font);
            expectedFavouriteCaption.Should().NotBe(expectedCaption,
                "the separate source favourite item keeps its own font before it is attached");
            expectedCaption.Should().NotBe(Caption(AppSettings.Font), "this path must distinguish the authored menu font from application defaults");
            selector.ShowDropDown();
            Dispatcher.UIThread.RunJobs();
            menu = (MenuFlyout)selector.Flyout!;
            menu.IsOpen.Should().BeTrue();
            MenuItem recentItem = menu.Items.OfType<MenuItem>().Single(item => item.Tag is Repository);
            MenuItem favouriteRoot = menu.Items.OfType<MenuItem>().Single(item => item.Items.Count > 0);
            MenuItem favouriteItem = favouriteRoot.Items.OfType<MenuItem>().Single()
                .Items.OfType<MenuItem>().Single();
            string expectedHeader = AvaloniaTranslationUtils.ToAvaloniaMnemonics("&1: " + expectedCaption);
            recentItem.Header.Should().Be(expectedHeader);
            favouriteRoot.Should().BeSameAs(favouriteContainer);
            favouriteItem.Header.Should().Be(AvaloniaTranslationUtils.ToAvaloniaMnemonics("&1: " + expectedFavouriteCaption));
            return;

            string Caption(WinFormsShims.Font font)
            {
                List<RecentRepoInfo> top = [];
                List<RecentRepoInfo> tail = [];
                new RecentRepoSplitter { MeasureFont = font }.SplitRecentRepos([recent], top, tail);
                return top.Concat(tail).Single().Caption!;
            }
        }
        finally
        {
            menu?.Hide();
            form.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    public async Task Working_directory_reopening_should_rebuild_from_current_saved_history_without_duplicates()
    {
        using FormBrowse form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
        form.Show();
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            await form.JoinLoadOperationsForTestAsync(timeout.Token);
            WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")!;
            MenuFlyout menu = (MenuFlyout)selector.Flyout!;
            for (int opening = 0; opening < 3; opening++)
            {
                string path = Path.Join(_workingDirectory, "menu-" + opening);
                await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(path)]);
                string favouritePath = Path.Join(_workingDirectory, "favourite-" + opening);
                await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync([new Repository(favouritePath) { Category = "Team" }]);
                selector.ShowDropDown();
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().BeTrue();
                menu.Items.OfType<MenuItem>().Where(item => item.Tag is Repository or RepositoryHistoryEntry or RecentRepoInfo)
                    .Select(item => item.Tag switch
                    {
                        Repository repository => repository.Path,
                        RepositoryHistoryEntry entry => entry.Repository.Path,
                        RecentRepoInfo info => info.Repo.Path,
                        _ => throw new InvalidOperationException(),
                    }).Should().Equal(new[] { path }, "each opening clears once before the shared producer appends current rows");
                MenuItem favourites = menu.Items.OfType<MenuItem>().Single(item => item.Items.Count > 0);
                favourites.Items.OfType<MenuItem>().Should().ContainSingle();
                favourites.Items.OfType<MenuItem>().Single().Items.OfType<MenuItem>()
                    .Select(item => item.Tag switch
                    {
                        Repository repository => repository.Path,
                        RepositoryHistoryEntry entry => entry.Repository.Path,
                        RecentRepoInfo info => info.Repo.Path,
                        _ => throw new InvalidOperationException(),
                    }).Should().Equal(new[] { favouritePath });
                menu.Items.OfType<MenuItem>().Where(item => item.Header is TextBox).Should().ContainSingle();
                menu.Hide();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("broadcast")]
    [TestCase("taskbar")]
    [TestCase("taskbar-bits")]
    [TestCase("taskbar-veto")]
    [TestCase("unrelated")]
    [TestCase("unrelated-bits")]
    [TestCase("unregistered-broadcast")]
    [TestCase("native-modal")]
    [TestCase("linux-launcher")]
    public async Task Native_close_requests_should_reach_the_real_modal_before_BrowseAsync(string reason)
    {
        WindowsCloseRequests.TestAccessor.ClearInstalledHooks();
        var previousRegister = WindowsCloseRequests.TestAccessor.Register;
        var previousAttach = WindowsCloseRequests.TestAccessor.Attach;
        var previousDetach = WindowsCloseRequests.TestAccessor.Detach;
        const uint closeAllMessage = 0xc123;
        string? registeredName = null;
        TopLevel? attachedWindow = null;
        Win32Properties.CustomWndProcHookCallback? observed = null;
        int removals = 0;
        FormBrowse? form = null;
        FormFilePrompt? modal = null;
        bool vetoClose = reason == "taskbar-veto";
        List<string> closed = [];
        Exception? failure = null;
        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };
        deadline.Tick += (_, _) =>
        {
            deadline.Stop();
            failure = new AssertionException("The owned modal-close request did not complete.");
            vetoClose = false;
            modal?.Close();
        };
        try
        {
            WindowsCloseRequests.TestAccessor.Register = name =>
            {
                registeredName = name;
                return reason is "unregistered-broadcast" or "linux-launcher" ? 0 : closeAllMessage;
            };
            WindowsCloseRequests.TestAccessor.Attach = (window, callback) =>
            {
                attachedWindow = window;
                observed = callback;
            };
            WindowsCloseRequests.TestAccessor.Detach = (window, callback) =>
            {
                window.Should().BeSameAs(form);
                callback.Should().BeSameAs(observed);
                removals++;
            };
            form = new FormBrowse(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
            registeredName.Should().Be("Global.GitExtensions.CloseAllInstances");
            attachedWindow.Should().BeSameAs(form);
            Win32Properties.CustomWndProcHookCallback hook = observed.Should().BeOfType<Win32Properties.CustomWndProcHookCallback>().Subject;
            form.Show();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            await form.JoinLoadOperationsForTestAsync(timeout.Token);
            using IUserInputPrompt prompt = _serviceContainer.GetRequiredService<IFilePromptCreator>().Create();
            modal = (FormFilePrompt)prompt;
            modal.Closing += (_, e) => e.Cancel |= vetoClose;
            modal.Closed += (_, _) => closed.Add("modal");
            form.Closed += (_, _) => closed.Add("browse");
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    modal.Owner.Should().BeSameAs(form);
                    modal.IsVisible.Should().BeTrue();
                    if (reason == "linux-launcher")
                    {
                        new LinuxLauncherShell().InvokeAction(LinuxLauncherActions.CloseAll);
                        closed.Should().Equal("modal", "browse");
                        return;
                    }

                    bool handled = false;
                    uint message = reason switch
                    {
                        "broadcast" or "native-modal" => closeAllMessage,
                        "unregistered-broadcast" => 0,
                        _ => 0x0112,
                    };
                    nint command = reason switch
                    {
                        "taskbar" or "taskbar-veto" => 0xf060,
                        "taskbar-bits" => 0xf063,
                        "unrelated-bits" => 0xf023,
                        _ => 0xf020,
                    };
                    bool closeRequested = reason is not ("unrelated" or "unrelated-bits" or "unregistered-broadcast");
                    hook(form.TryGetPlatformHandle()?.Handle ?? 0, message, command, 0, ref handled);
                    handled.Should().Be(closeRequested);
                    if (!closeRequested || vetoClose)
                    {
                        modal.IsVisible.Should().BeTrue();
                        form.IsVisible.Should().BeTrue();
                        closed.Should().BeEmpty();
                    }

                    if (vetoClose)
                    {
                        vetoClose = false;
                        handled = false;
                        hook(form.TryGetPlatformHandle()?.Handle ?? 0, message, command, 0, ref handled);
                        handled.Should().BeTrue();
                    }
                    else if (!closeRequested)
                    {
                        modal.Close();
                        form.Close();
                    }
                }
                catch (Exception exception)
                {
                    failure = exception;
                    vetoClose = false;
                    modal.Close();
                }
            });
            deadline.Start();
            if (reason == "native-modal")
            {
                await ((Window)modal).ShowDialog<object?>(form);
            }
            else
            {
                prompt.ShowDialog(form);
            }

            deadline.Stop();
            failure.Should().BeNull();
            await WaitUntilAsync(() => closed.Count == 2);
            closed.Should().Equal("modal", "browse");
            modal.IsVisible.Should().BeFalse();
            form.IsVisible.Should().BeFalse();
            removals.Should().Be(1);
            hook.Method.Name.Should().Be("WndProc");
        }
        finally
        {
            deadline.Stop();
            vetoClose = false;
            modal?.Close();
            form?.Close();
            WindowsCloseRequests.TestAccessor.Register = previousRegister;
            WindowsCloseRequests.TestAccessor.Attach = previousAttach;
            WindowsCloseRequests.TestAccessor.Detach = previousDetach;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Taskbar_thumbnail_toolbar_should_follow_the_original_Browse_wiringAsync(bool isDashboard)
    {
        const nint browseHandle = 0x5150;
        const nint dialogHandle = 0x6160;
        const uint closeAllMessage = 0xc124;
        ITaskbarShell previousShell = TaskbarManager.TestAccessor.Shell;
        Func<string, uint>? previousRegister = WindowsCloseRequests.TestAccessor.Register;
        Action<uint>? previousBroadcast = WindowsCloseRequests.TestAccessor.Broadcast;
        Func<TopLevel, nint>? previousHandle = ApplicationForms.TestAccessor.Handle;
        Func<nint>? previousActiveWindow = ApplicationForms.TestAccessor.ActiveWindow;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new();
        List<uint> broadcasts = [];
        FormBrowse? form = null;
        Window? dialog = null;
        nint activeWindow = 0;
        try
        {
            WindowsJumpListManagerTests.ClearSharedIconCache();
            TaskbarManager.TestAccessor.Shell = shell;
            WindowsCloseRequests.TestAccessor.Register = _ => closeAllMessage;
            WindowsCloseRequests.TestAccessor.Broadcast = broadcasts.Add;
            ApplicationForms.TestAccessor.Handle = window => ReferenceEquals(window, form) ? browseHandle : ReferenceEquals(window, dialog) ? dialogHandle : 0;
            ApplicationForms.TestAccessor.ActiveWindow = () => activeWindow;
            GitModule module = isDashboard
                ? new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory)
                : CreateRepositoryWithInitialCommit();
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            if (isDashboard)
            {
                string directory = Path.TrimEndingDirectorySeparator(module.WorkingDir);
                CommandLog.Commands.Should().NotContain(command =>
                    Path.TrimEndingDirectorySeparator(command.WorkingDir) == directory
                    && command.Arguments.Contains("rev-parse --git-common-dir", StringComparison.Ordinal));
                form.RevisionGrid.ColumnProviders.OfType<BuildStatusColumnProvider>().Single().Column.IsVisible.Should().BeFalse();
            }

            form.Show();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            await form.JoinLoadOperationsForTestAsync(timeout.Token);
            form.Activate();
            Dispatcher.UIThread.RunJobs();

            await WaitUntilAsync(() => shell.AddedButtons.Count == 4);
            shell.AddedWindow.Should().Be(browseHandle);
            // The original passes Push into the pull slot and Pull into the push slot, so the taskbar shows Commit, Push, Pull.
            // The texts are the toolbar captions when the buttons are created, before the commit count is appended.
            shell.AddedButtons.Select(button => button.Tooltip).Should().Equal("Commit", "Push", "Pull", "Close all windows");
            // The close-all handler is the original's inline broadcast; its click is asserted below.
            shell.AddedButtons.Take(3).Select(HandlerName).Should().Equal(
                "CommitToolStripMenuItemClick",
                "PushToolStripMenuItemClick",
                "PullToolStripMenuItemClick");
            shell.AddedButtons.Select(button => button.Enabled).Should().Equal(!isDashboard, !isDashboard, !isDashboard, true);

            string recentDirectory = Path.Join(AppSettings.ApplicationDataPath.Value!, "Recent");
            if (isDashboard)
            {
                shell.RecentPaths.Should().BeEmpty();
            }
            else
            {
                string recentFile = shell.RecentPaths.Should().ContainSingle().Subject;
                Path.GetDirectoryName(recentFile).Should().Be(recentDirectory);
                File.ReadAllText(recentFile).Should().Be(module.WorkingDir);
            }

            ThumbnailToolBarButton closeAll = shell.AddedButtons[3];
            ThumbnailToolBarManager.DispatchClick(shell.AddedButtons, 0x0111, (0x1800 << 16) | (nint)closeAll.Id).Should().BeTrue();
            broadcasts.Should().Equal(closeAllMessage);

            // A dialog of the same application taking activation disables the repository actions.
            using IUserInputPrompt prompt = _serviceContainer.GetRequiredService<IFilePromptCreator>().Create();
            dialog = (FormFilePrompt)prompt;
            dialog.Show();
            activeWindow = dialogHandle;
            ApplicationForms.ActiveForm.Should().BeSameAs(dialog);
            RaiseNativeActivation(form, active: false);
            Dispatcher.UIThread.RunJobs();
            shell.AddedButtons.Select(button => button.Enabled).Should().Equal(false, false, false, true);

            // Another application taking activation keeps them available for a repository.
            activeWindow = 0x7170;
            ApplicationForms.ActiveForm.Should().BeNull();
            form.Activate();
            Dispatcher.UIThread.RunJobs();
            RaiseNativeActivation(form, active: false);
            Dispatcher.UIThread.RunJobs();
            shell.AddedButtons.Select(button => button.Enabled).Should().Equal(!isDashboard, !isDashboard, !isDashboard, true);
        }
        finally
        {
            dialog?.Close();
            form?.Close();
            TaskbarManager.TestAccessor.Shell = previousShell;
            WindowsCloseRequests.TestAccessor.Register = previousRegister;
            WindowsCloseRequests.TestAccessor.Broadcast = previousBroadcast;
            ApplicationForms.TestAccessor.Handle = previousHandle;
            ApplicationForms.TestAccessor.ActiveWindow = previousActiveWindow;
        }

        static string? HandlerName(ThumbnailToolBarButton button)
        {
            FieldInfo field = typeof(ThumbnailToolBarButton).GetField(nameof(ThumbnailToolBarButton.Click), BindingFlags.NonPublic | BindingFlags.Instance)!;
            Delegate handler = ((Delegate)field.GetValue(button)!).GetInvocationList().Single();
            return handler.Target is FormBrowse ? handler.Method.Name : null;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_should_record_the_repository_with_Linux_launchers_without_native_window_handlesAsync()
    {
        // Wayland windows, like the headless host's, have no native handle, which the original's
        // jump-list creation requires; the port's Form.Handle stand-in keeps the original path working.
        ITaskbarShell previousShell = TaskbarManager.TestAccessor.Shell;
        Func<TopLevel, nint>? previousHandle = ApplicationForms.TestAccessor.Handle;
        string directory = Path.Join(Path.GetTempPath(), $"browse-launcher-{Guid.NewGuid():N}");
        string bookmarks = Path.Join(directory, "recently-used.xbel");
        FormBrowse? form = null;
        try
        {
            WindowsJumpListManagerTests.ClearSharedIconCache();
            TaskbarManager.TestAccessor.Shell = new LinuxLauncherShell((_, _) => { }, () => bookmarks, "com.example.BrowseLauncherTest", "test browse %f", (_, _) => { });
            ApplicationForms.TestAccessor.Handle = null;
            GitModule module = CreateRepositoryWithInitialCommit();
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            await form.JoinLoadOperationsForTestAsync(timeout.Token);
            form.Activate();
            Dispatcher.UIThread.RunJobs();

            ApplicationForms.GetHandle(form).Should().NotBe(0);
            await WaitUntilAsync(() => File.Exists(bookmarks));
            System.Xml.Linq.XDocument.Load(bookmarks).Root!.Elements("bookmark").Select(bookmark => (string?)bookmark.Attribute("href"))
                .Should().Equal(new Uri(Path.TrimEndingDirectorySeparator(module.WorkingDir)).AbsoluteUri);
        }
        finally
        {
            form?.Close();
            TaskbarManager.TestAccessor.Shell = previousShell;
            ApplicationForms.TestAccessor.Handle = previousHandle;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_file_explorer_should_open_the_active_repository_directory()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        WinFormsShims.IOsShell previous = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            MenuItem explorer = form.FindControl<MenuItem>("fileExplorerToolStripMenuItem")!;
            explorer.IsEnabled.Should().BeTrue();
            explorer.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            shell.Received(1).TryLaunch(module.WorkingDir, WinFormsShims.OsShellLaunchKind.OpenDirectory);
        }
        finally
        {
            form.Close();
            WinFormsShims.ShimHost.OsShell = previous;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_edit_local_config_should_open_the_repository_config_with_the_warning()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
        string? title = null;
        bool warning = false;
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormEditor>((editor, _) =>
        {
            title = editor.Title;
            warning = editor.FindControl<Control>("panelMessage")!.IsVisible;
            Dispatcher.UIThread.Post(editor.Close);
        });

        form.FindControl<MenuItem>("editLocalGitConfigToolStripMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        title.Should().Contain(Path.Combine(".git", "config"));
        warning.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase("WorktreeToolStripMenuItem_Click")]
    [TestCase("SubmoduleToolStripButtonClick")]
    public async Task FormBrowse_tagged_directory_should_switch_the_active_repository(string handler)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using GitModuleTestHelper replacement = new("other checkout");
        replacement.Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "other" }).Should().BeTrue();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));

        MenuItem item = new() { Tag = Path.Combine(replacement.Module.WorkingDir, ".") };
        typeof(FormBrowse).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [item, EventArgs.Empty]);
        await WaitUntilAsync(() => form.UICommands.Module.WorkingDir == replacement.Module.WorkingDir);

        form.UICommands.Module.WorkingDir.Should().Be(replacement.Module.WorkingDir);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Git_status_should_mark_the_taskbar_button_like_the_originalAsync()
    {
        const nint browseHandle = 0x5151;
        ITaskbarShell previousShell = TaskbarManager.TestAccessor.Shell;
        Func<TopLevel, nint>? previousHandle = ApplicationForms.TestAccessor.Handle;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new() { HasMainWindow = true };
        FormBrowse? form = null;
        try
        {
            WindowsJumpListManagerTests.ClearSharedIconCache();
            TaskbarManager.TestAccessor.Shell = shell;
            ApplicationForms.TestAccessor.Handle = window => ReferenceEquals(window, form) ? browseHandle : 0;
            AppSettings.ShowGitStatusInBrowseToolbar.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            form.Activate();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            await form.JoinLoadOperationsForTestAsync(timeout.Token);
            IconButton commit = form.FindControl<IconButton>("toolStripButtonCommit")!;
            await WaitUntilAsync(() => commit.Content is "Commit (0)");
            await WaitUntilAsync(() => shell.AddedButtons.Count == 4);

            // The real status monitor then reports a new untracked file, which changes the status brush.
            // A finished command notifies the repository change, which requests an interactive refresh
            // instead of waiting for the monitor's 30-second minimum file-change interval.
            File.WriteAllText(Path.Combine(module.WorkingDir, "untracked.txt"), "untracked");
            form.UICommands.RepoChangedNotifier.Notify();
            await WaitUntilAsync(() => commit.Content is "Commit (1)");

            Stopwatch overlayWait = Stopwatch.StartNew();
            while (!(shell.OverlayIcons.Count > 0 && shell.UpdatedButtons.Count > 0) && overlayWait.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            shell.UpdatedButtons.Should().NotBeEmpty("the shell saw {0}", string.Join(", ", shell.Calls));
            (nint window, TaskbarIcon? icon, string description) = shell.OverlayIcons[^1];
            window.Should().Be(shell.OwnerHandle);
            description.Should().BeEmpty();
            using (Bitmap overlay = new(new MemoryStream(icon!.PngData)))
            {
                overlay.PixelSize.Should().Be(new PixelSize(32, 32));
                Pixel(overlay, 22, 22).Should().Be((0xE2, 0x2B, 0x8A, 0xFF), "the original draws the untracked-only BlueViolet dot in the corner");
                Pixel(overlay, 5, 5).A.Should().Be(0);
                Pixel(overlay, 13, 22).A.Should().Be(0);
            }

            // The commit thumbnail button follows the commit button image.
            ThumbnailToolBarButton commitThumbnail = shell.AddedButtons.Should().NotBeEmpty().And.Subject.First();
            shell.UpdatedButtons.Should().Contain(commitThumbnail);

            MethodInfo statusChanged = typeof(FormBrowse).GetMethod("GitWorkingDirectoryStatusChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
            GitWorkingDirectoryStatusEventArgs clean = new();
            statusChanged.Invoke(form, [null, clean]);
            TaskbarIcon? cleanIcon = shell.OverlayIcons[^1].Icon;
            int count = shell.OverlayIcons.Count;
            statusChanged.Invoke(form, [null, clean]);
            shell.OverlayIcons.Should().HaveCount(count + 1);
            shell.OverlayIcons[^1].Icon.Should().BeSameAs(cleanIcon);

            // Turning the status display off stops the monitor, which removes the overlay.
            int overlays = shell.OverlayIcons.Count;
            AppSettings.ShowGitStatusInBrowseToolbar.Value = false;
            AppSettings.ShowGitStatusForArtificialCommits.Value = false;
            typeof(FormBrowse).GetMethod("HandleSettingsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(form, [AppSettings.Translation.Value, AppSettings.CommitInfoPosition.Value]);
            await WaitUntilAsync(() => shell.OverlayIcons.Count > overlays);
            shell.OverlayIcons[^1].Should().Be((shell.OwnerHandle, (TaskbarIcon?)null, string.Empty));
        }
        finally
        {
            form?.Close();
            TaskbarManager.TestAccessor.Shell = previousShell;
            ApplicationForms.TestAccessor.Handle = previousHandle;
        }

        static (byte B, byte G, byte R, byte A) Pixel(Bitmap bitmap, int x, int y)
        {
            byte[] pixel = new byte[4];
            System.Runtime.InteropServices.GCHandle pinned = System.Runtime.InteropServices.GCHandle.Alloc(pixel, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                bitmap.CopyPixels(new PixelRect(x, y, 1, 1), pinned.AddrOfPinnedObject(), 4, 4);
            }
            finally
            {
                pinned.Free();
            }

            return (pixel[0], pixel[1], pixel[2], pixel[3]);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Browse_layout_commands_should_write_the_categorized_settings()
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
            Button toggle = form.FindControl<Button>("toggleSplitViewLayout")!;
            MenuItem right = form.FindControl<MenuItem>("commitInfoRightwardMenuItem")!;
            AppSettings.ShowSplitViewLayout.Value.Should().BeTrue();
            AppSettings.CommitInfoPosition.Value.Should().Be(CommitInfoPosition.BelowList);

            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AppSettings.GetBool("Detailed.ShowSplitViewLayout", true).Should().BeFalse();
            form.CommitInfoTabControl.IsVisible.Should().BeFalse();

            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            right.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            AppSettings.GetBool("Detailed.ShowSplitViewLayout", false).Should().BeTrue();
            AppSettings.SettingsContainer.GetEnum("Detailed.CommitInfoPosition", CommitInfoPosition.BelowList)
                .Should().Be(CommitInfoPosition.RightwardFromList);
            form.CommitInfoTabControl.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(true, 96, 300, 300)]
    [TestCase(false, 144, 522, 348)]
    public async Task Browse_should_font_scale_only_the_unsaved_file_pane_when_first_shown(bool restoreDiff, int dpi, int distance, int restoredWidth)
    {
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettingsPath settings = new("FormBrowse.Avalonia");
        string prefix = restoreDiff ? "revisionDiff.DiffSplitContainer" : "fileTree.DiffSplitContainer";
        string[] suffixes = ["Size", "Distance", "Dpi", "FontSize", "Panel1Collapsed", "Panel2Collapsed"];
        foreach (string panePrefix in new[] { "revisionDiff.DiffSplitContainer", "fileTree.DiffSplitContainer" })
        {
            foreach (string suffix in suffixes)
            {
                settings.SetValue(panePrefix + "_" + suffix, null);
            }
        }

        settings.SetInt(prefix + "_Size", 1200);
        settings.SetInt(prefix + "_Dpi", dpi);
        settings.SetInt(prefix + "_Distance", distance);

        using FormBrowse form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
        form.Show();
        try
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(30));
            form.CommitInfoTabControl.SelectedItem = form.CommitInfoTabPage;
            foreach (double scale in new[] { 1.5, 1.0, 1.5 })
            {
                form.SetRenderScaling(scale);
                form.Width = 1200;
                form.Height = 800;
                CheckPane(form.revisionDiff, form.DiffTabPage, restoreDiff);
                CheckPane(form.fileTree, form.TreeTabPage, !restoreDiff);
                CheckPane(form.revisionDiff, form.DiffTabPage, restoreDiff);

                void CheckPane(RevisionDiffControl pane, TabItem page, bool restored)
                {
                    form.CommitInfoTabControl.SelectedItem = page;
                    Dispatcher.UIThread.RunJobs();
                    form.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    form.UpdateLayout();
                    Grid split = pane.HorizontalSplitter;
                    int fontUnit = WinFormsTextMeasurer.GetFontAutoScaleWidth(split, scale);
                    double expected = restored ? restoredWidth * scale : Math.Round(300d * fontUnit / 7);
                    (split.ColumnDefinitions[0].ActualWidth * scale).Should().BeApproximately(expected, 0.01);
                    (pane.FileStatusList.Bounds.Width * scale).Should().BeApproximately(expected, 0.01);
                    split.ColumnDefinitions[1].ActualWidth.Should().Be(6);
                }
            }
        }
        finally
        {
            form.Close();
        }

        settings.GetInt(prefix + "_Distance").Should().Be(restoredWidth);
        settings.GetInt(prefix + "_Dpi").Should().Be(96);
    }

    [AvaloniaTest]
    [TestCase(CommitInfoPosition.LeftwardFromList)]
    [TestCase(CommitInfoPosition.RightwardFromList)]
    public async Task Browse_splitter_settings_should_migrate_legacy_native_distances_and_keep_the_restored_ratio(CommitInfoPosition position)
    {
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalSplitView = AppSettings.ShowSplitViewLayout;
        AppSettingsPath settings = new("FormBrowse.Avalonia");
        string[] names = ["MainSplitContainer", "RevisionsSplitContainer", "RightSplitContainer"];
        string[] suffixes = ["Size", "Distance", "Dpi", "FontSize", "Panel1Collapsed", "Panel2Collapsed"];
        Dictionary<string, string?> previousInput = names.SelectMany(name => suffixes.Select(suffix => name + "_" + suffix)).ToDictionary(key => key, settings.GetValue);
        try
        {
            AppSettings.CommitInfoPosition.Value = position;
            AppSettings.ShowSplitViewLayout.Value = true;
            foreach (string key in previousInput.Keys)
            {
                settings.SetValue(key, null);
            }

            foreach (string name in names)
            {
                settings.SetValue(name + "_Size", "6");
                settings.SetValue(name + "_Panel1Collapsed", "false");
                settings.SetValue(name + "_Panel2Collapsed", "false");
            }

            settings.SetValue("MainSplitContainer_Distance", "275");
            settings.SetValue("RevisionsSplitContainer_Distance", "240");
            settings.SetValue("RightSplitContainer_Distance", "210");
            using FormBrowse form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithInitialCommit()), new BrowseArguments());
            Dictionary<string, string?> previous = form.GetTestAccessor().SplitterManager.GetTestAccessor().Splitters
                .SelectMany(splitter => suffixes.Select(suffix => splitter.DistanceSettingsKey[..^"Distance".Length] + suffix))
                .ToDictionary(key => key, settings.GetValue);
            foreach ((string key, string? value) in previousInput)
            {
                previous[key] = value;
            }

            try
            {
                form.Show();
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(30));
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Grid main = form.FindControl<Grid>("MainSplitContainer")!;
                Grid revisions = form.FindControl<Grid>("RevisionsSplitContainer")!;
                Grid right = form.FindControl<Grid>("RightSplitContainer")!;
                int infoColumn = position == CommitInfoPosition.LeftwardFromList ? 0 : 4;
                main.ColumnDefinitions[0].ActualWidth.Should().Be(275);
                revisions.ColumnDefinitions[infoColumn].ActualWidth.Should().Be(240);
                right.RowDefinitions[0].ActualHeight.Should().Be(210);
                form.GetTestAccessor().SplitterManager.SaveSplitters();
                settings.GetValue("RevisionsSplitContainer_Distance").Should().Be(Convert.ToInt32(position == CommitInfoPosition.LeftwardFromList
                    ? 240 : revisions.Bounds.Width - 240).ToString(System.Globalization.CultureInfo.InvariantCulture));
                settings.GetValue("MainSplitContainer_Dpi").Should().Be("96");
                double previousSize = right.Bounds.Height;
                form.Width += 150;
                form.Height += 100;
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                right.Bounds.Height.Should().BeGreaterThan(previousSize);
                main.ColumnDefinitions[0].ActualWidth.Should().Be(275);
                revisions.ColumnDefinitions[infoColumn].ActualWidth.Should().Be(240);
                right.RowDefinitions[0].ActualHeight.Should().Be(Math.Floor(210 * right.Bounds.Height / previousSize));
            }
            finally
            {
                form.Close();
                foreach ((string key, string? value) in previous)
                {
                    settings.SetValue(key, value);
                }
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalSplitView;
            foreach ((string key, string? value) in previousInput)
            {
                settings.SetValue(key, value);
            }
        }
    }

    [AvaloniaTest]
    public async Task Browse_splitter_settings_should_use_the_real_container_bounds()
    {
        bool originalTab = AppSettings.ShowOutputHistoryAsTab;
        try
        {
            AppSettings.ShowOutputHistoryAsTab.Value = false;
            GitModule module = CreateRepositoryWithInitialCommit();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            GitCommands.AppSettingsPath settings = new("FormBrowse.Avalonia");
            string[] suffixes = ["Size", "Distance", "Dpi", "FontSize", "Panel1Collapsed", "Panel2Collapsed"];
            Dictionary<string, string?> previous = form.GetTestAccessor().SplitterManager.GetTestAccessor().Splitters
                .SelectMany(splitter => suffixes.Select(suffix => splitter.DistanceSettingsKey[..^"Distance".Length] + suffix))
                .ToDictionary(key => key, settings.GetValue);
            form.Show();
            try
            {
                await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(30));
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                form.GetTestAccessor().SplitterManager.SaveSplitters();
                foreach ((string name, string container, bool horizontal) in new[]
                {
                    ("MainSplitContainer", "MainSplitContainer", false),
                    ("RevisionsSplitContainer", "RevisionsSplitContainer", false),
                    ("RightSplitContainer", "RightSplitContainer", true),
                    ("LeftSplitContainer", "mainContentGrid", true),
                })
                {
                    Grid grid = form.FindControl<Grid>(container)!;
                    int actualSize = Convert.ToInt32(horizontal ? grid.Bounds.Height : grid.Bounds.Width);
                    actualSize.Should().BeGreaterThan(6);
                    settings.GetValue(name + "_Size").Should().Be(actualSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            finally
            {
                form.Close();
                foreach ((string key, string? value) in previous)
                {
                    settings.SetValue(key, value);
                }
            }
        }
        finally
        {
            AppSettings.ShowOutputHistoryAsTab.Value = originalTab;
        }
    }

    [AvaloniaTest]
    public void FormBrowse_notification_bars_should_preserve_the_height_needed_by_enlarged_buttons()
    {
        WinFormsShims.Font originalFont = AppSettings.Font;
        try
        {
            AppSettings.Font = new WinFormsShims.Font("Arial", 18);
            using FormBrowse form = new();
            InteractiveGitActionControl standalone = new();
            foreach (string name in new[] { "notificationBarGitActionInProgress", "notificationBarBisectInProgress" })
            {
                InteractiveGitActionControl bar = form.FindControl<InteractiveGitActionControl>(name)!;
                bar.MinHeight.Should().Be(standalone.MinHeight);
                bar.MinHeight.Should().BeGreaterThan(33);
            }
        }
        finally
        {
            AppSettings.Font = originalFont;
        }
    }

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _settingsScope = new AppSettingsTestScope();
        _revisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        _serviceContainer.AddService<IAppTitleGenerator>(new AppTitleGenerator(repositoryDescriptionProvider));
        _serviceContainer.AddService<ILinkFactory>(new LinkFactory());
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = _revisionGraphShowArtificialCommits;
            _serviceContainer.Dispose();
            TestDirectory.Delete(_workingDirectory);
        }
        finally
        {
            _settingsScope.Dispose();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Dashboard_should_discover_owner_history_and_refresh_after_detach_and_reattach()
    {
        GitModule first = CreateRepositoryWithInitialCommit();
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        string secondPath = Path.Join(_workingDirectory, "second-repository");
        string thirdPath = Path.Join(_workingDirectory, "third-repository");
        foreach (string path in new[] { secondPath, thirdPath })
        {
            Directory.CreateDirectory(path);
            GitModule repository = new(executors, path);
            repository.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--initial-branch=selection" })
                .Should().BeTrue();
        }

        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(first.WorkingDir)]);
        await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync([]);
        string invalidPath = Path.Join(Path.GetTempPath(), $"GitExtensions.DashboardDiscovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(invalidPath);
        FormBrowse? form = null;
        try
        {
            form = new FormBrowse(new GitUICommands(_serviceContainer, new GitModule(executors, invalidPath)), new BrowseArguments());
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Dashboard dashboard = form.GetLogicalDescendants().OfType<Dashboard>().Single();
            UserRepositoriesList list = dashboard.userRepositoriesList;
            IRepositoryHistoryUIService history = form.UICommands.GetRequiredService<IRepositoryHistoryUIService>();
            await WaitUntilAsync(() => Paths().SequenceEqual([Path.TrimEndingDirectorySeparator(first.WorkingDir)]));

            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(secondPath)]);
            history.Invalidate();
            await WaitUntilAsync(() => Paths().SequenceEqual([secondPath]));
            Panel parent = (Panel)dashboard.Parent!;
            int position = parent.Children.IndexOf(dashboard);
            parent.Children.Remove(dashboard);
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(thirdPath)]);
            history.Invalidate();
            Dispatcher.UIThread.RunJobs();
            Paths().Should().Equal([secondPath], "detached controls must release their history subscription");

            parent.Children.Insert(position, dashboard);
            await WaitUntilAsync(() => Paths().SequenceEqual([thirdPath]));
            int transitions = 0;
            GitModuleEventArgs? transition = null;
            dashboard.GitModuleChanged += (_, e) =>
            {
                transitions++;
                transition = e;
            };
            form.UpdateLayout();
            ListBoxItem item = list.GetVisualDescendants().OfType<ListBoxItem>().Single(container =>
                container.Content is UserRepositoriesList.RepositoryListItem repository
                && Path.TrimEndingDirectorySeparator(repository.Repository.Repo.Path) == thirdPath);
            Click(form, item, MouseButton.Left);
            await WaitUntilAsync(() => Path.TrimEndingDirectorySeparator(form.Module.WorkingDir) == thirdPath);
            transitions.Should().Be(1);
            transition.Should().NotBeNull();
            Path.TrimEndingDirectorySeparator(transition!.GitModule.WorkingDir).Should().Be(thirdPath);
            return;

            string[] Paths() => list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()
                .Select(repository => Path.TrimEndingDirectorySeparator(repository.Repository.Repo.Path)).ToArray();
        }
        finally
        {
            form?.Close();
            ((IDisposable?)form)?.Dispose();
            TestDirectory.Delete(invalidPath);
        }
    }

    [AvaloniaTest]
    [TestCase("categorize")]
    [TestCase("recategorize")]
    [TestCase("remove")]
    [TestCase("uncategorize")]
    public async Task Dashboard_should_update_only_the_selected_favourite_repository(string action)
    {
        DirectoryInfo upper = Directory.CreateDirectory(Path.Combine(_workingDirectory, "WorkingCopy"));
        string lowerName = OperatingSystem.IsWindows() ? "AnotherCopy" : "workingcopy";
        DirectoryInfo lower = Directory.CreateDirectory(Path.Combine(_workingDirectory, lowerName));
        if (!OperatingSystem.IsWindows() && Directory.EnumerateDirectories(_workingDirectory).Count() != 2)
        {
            Assert.Ignore("This test needs a case-sensitive workspace volume.");
        }

        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        string upperPath = upper.FullName.EnsureTrailingPathSeparator();
        string lowerPath = lower.FullName.EnsureTrailingPathSeparator();
        foreach (string path in new[] { upperPath, lowerPath })
        {
            GitModule module = new(executors, path);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        }

        const string team = "Team";
        const string personal = "Personal";
        bool isFavourite = action != "categorize";
        Repository first = new(upperPath) { Category = team, Anchor = Repository.RepositoryAnchor.AnchoredInTop };
        Repository second = new(lowerPath) { Category = personal };
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync(isFavourite ? [] : [new Repository(lowerPath)]);
        await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync(isFavourite ? [first, second] : [first]);

        AppSettings.ShowRepoCurrentBranch.Value = false;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, new GitModule(executors, _workingDirectory)), new BrowseArguments());
        ContextMenu? menu = null;
        try
        {
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            UserRepositoriesList list = form.GetLogicalDescendants().OfType<Dashboard>().Single().userRepositoriesList;
            await WaitUntilAsync(() => list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()
                .Any(item => item.Repository.Repo.Path == lowerPath && item.IsFavourite == isFavourite));
            form.UpdateLayout();
            ListBoxItem selected = list.GetVisualDescendants().OfType<ListBoxItem>().Single(item =>
                item.Content is UserRepositoriesList.RepositoryListItem repository
                && repository.Repository.Repo.Path == lowerPath && repository.IsFavourite == isFavourite);
            Click(form, selected, MouseButton.Right);
            menu = list.contextMenuStripRepository;
            menu.IsOpen.Should().BeTrue();

            if (action == "remove")
            {
                list.FindControl<MenuItem>("tsmiRemoveFromList")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            else
            {
                list.tsmiCategories.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                MenuItem category = list.tsmiCategories.Items.OfType<MenuItem>().Single(item => action == "uncategorize"
                    ? item.Name == "tsmiCategoryNone"
                    : Equals(item.Tag, team));
                category.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }

            IList<Repository> saved = await RepositoryHistoryManager.Locals.LoadFavouriteHistoryAsync();
            if (action is "remove" or "uncategorize")
            {
                saved.Select(repository => (repository.Path, repository.Category, repository.Anchor)).Should()
                    .Equal((upperPath, team, Repository.RepositoryAnchor.AnchoredInTop));
            }
            else
            {
                saved.Select(repository => (repository.Path, repository.Category, repository.Anchor)).Should()
                    .Equal((upperPath, team, Repository.RepositoryAnchor.AnchoredInTop),
                        (lowerPath, team, Repository.RepositoryAnchor.None));
            }
        }
        finally
        {
            menu?.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(true)]
    [TestCase(false)]
    public async Task Dashboard_should_publish_real_MEF_hosters_before_loading_other_plugins(bool isDashboard)
    {
        System.Reflection.FieldInfo providerField = typeof(ManagedExtensibility).GetField("_exportProvider", BindingFlags.NonPublic | BindingFlags.Static)!;
        System.Reflection.FieldInfo loadedField = typeof(PluginRegistry).GetField("_isLoaded", BindingFlags.NonPublic | BindingFlags.Static)!;
        System.Reflection.PropertyInfo registeredProperty = typeof(PluginRegistry).GetProperty(nameof(PluginRegistry.PluginsRegistered))!;
        object? previousProvider = providerField.GetValue(null);
        object? previousLoaded = loadedField.GetValue(null);
        bool previousRegistered = PluginRegistry.PluginsRegistered;
        IGitPlugin[] previousPlugins = [.. PluginRegistry.Plugins];
        IRepositoryHostPlugin[] previousHosts = [.. PluginRegistry.GitHosters];
        Microsoft.VisualStudio.Composition.AttributedPartDiscoveryV1 discovery = new(Microsoft.VisualStudio.Composition.Resolver.DefaultInstance);
        Microsoft.VisualStudio.Composition.DiscoveredParts parts = await discovery.CreatePartsAsync([typeof(StartupPhaseExports)]);
        Microsoft.VisualStudio.Composition.ComposableCatalog catalog = Microsoft.VisualStudio.Composition.ComposableCatalog.Create(Microsoft.VisualStudio.Composition.Resolver.DefaultInstance).AddParts(parts);
        Microsoft.VisualStudio.Composition.CompositionConfiguration configuration = Microsoft.VisualStudio.Composition.CompositionConfiguration.Create(catalog);
        configuration.ThrowOnErrors();
        using Microsoft.VisualStudio.Composition.ExportProvider provider = Microsoft.VisualStudio.Composition.RuntimeComposition.CreateRuntimeComposition(configuration).CreateExportProviderFactory().CreateExportProvider();
        FormBrowse? form = null;
        bool hostLinkBeforeOtherPlugin = false;
        bool hostMenuBeforeOtherPlugin = false;
        try
        {
            PluginRegistry.Plugins.Clear();
            PluginRegistry.GitHosters.Clear();
            loadedField.SetValue(null, false);
            registeredProperty.SetValue(null, false);
            StartupPhaseExports.Hoster = Substitute.For<IRepositoryHostPlugin>();
            StartupPhaseExports.Hoster.Name.Returns("Startup host_plugin");
            StartupPhaseExports.Hoster.Description.Returns("Startup host plugin");
            StartupPhaseExports.Hoster.Id.Returns(Guid.Parse("0561fb5a-aeb0-4c51-a650-246f89175ff8"));
            StartupPhaseExports.Other = Substitute.For<IGitPlugin>();
            StartupPhaseExports.Other.Name.Returns("Plugin Manager");
            StartupPhaseExports.Other.Description.Returns("Startup other plugin");
            StartupPhaseExports.Other.Icon.Returns(new WinFormsShims.Image { PlatformImage = Images.Plugin });
            StartupPhaseExports.Other.Id.Returns(Guid.Parse("0561fb5a-aeb0-4c51-a650-246f89175ff9"));
            ManagedExtensibility.SetTestExportProvider(provider);
            form = new FormBrowse(new GitUICommands(_serviceContainer, isDashboard ? new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory) : CreateRepositoryWithInitialCommit()), new BrowseArguments());
            StartupPhaseExports.BeforeOther = () =>
            {
                if (Dispatcher.UIThread.CheckAccess())
                {
                    ReadStartupState();
                }
                else
                {
                    Dispatcher.UIThread.Invoke(ReadStartupState);
                }
            };

            void ReadStartupState()
            {
                hostMenuBeforeOtherPlugin = form.FindControl<MenuItem>("_repositoryHostsToolStripMenuItem") is { IsVisible: true, Header: "Startup host__plugin" };
                hostLinkBeforeOtherPlugin = form.GetLogicalDescendants().OfType<DashboardLinkLabel>()
                    .Any(link => link.Text.Contains("Startup host", StringComparison.Ordinal));
            }

            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(30));
            hostMenuBeforeOtherPlugin.Should().Be(isDashboard);
            hostLinkBeforeOtherPlugin.Should().Be(isDashboard);
            MenuItem pluginsMenu = form.FindControl<MenuItem>("pluginsToolStripMenuItem")!;
            pluginsMenu.Items.Should().NotContain(form.FindControl<MenuItem>("pluginsLoadingToolStripMenuItem"));
            object[] entries = [.. pluginsMenu.Items.Cast<object>()];
            int separatorIndex = Array.FindIndex(entries, item => item is Separator { Name: "toolStripSeparator15" });
            int settingsIndex = Array.FindIndex(entries, item => item is MenuItem { Name: "pluginSettingsToolStripMenuItem" });
            int managerIndex = Array.FindIndex(entries, item => item is MenuItem menu && ReferenceEquals(menu.Tag, StartupPhaseExports.Other));
            int hostIndex = Array.FindIndex(entries, item => item is MenuItem menu && ReferenceEquals(menu.Tag, StartupPhaseExports.Hoster));
            hostIndex.Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(separatorIndex);
            ((MenuItem)entries[hostIndex]).Header.Should().Be("Startup host__plugin");
            managerIndex.Should().Be(separatorIndex + 1).And.BeLessThan(settingsIndex);
            MenuItem managerItem = (MenuItem)entries[managerIndex];
            managerItem.Header.Should().Be(StartupPhaseExports.Other.Name);
            managerItem.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(Images.Plugin);
            managerItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            StartupPhaseExports.Other.Received(1).Execute(Arg.Is<GitUIEventArgs>(args => ReferenceEquals(args.OwnerForm, form)));
            PluginRegistry.GitHosters.Should().ContainSingle().Which.Should().BeSameAs(StartupPhaseExports.Hoster);
            StartupPhaseExports.Hoster.Received(1).Register(form.UICommands);
            StartupPhaseExports.Other.Received(1).Register(form.UICommands);
        }
        finally
        {
            try
            {
                if (form is not null)
                {
                    try
                    {
                        await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    }
                    finally
                    {
                        form.Close();
                        ((IDisposable)form).Dispose();
                    }
                }
            }
            finally
            {
                StartupPhaseExports.BeforeOther = null;
                StartupPhaseExports.Hoster = null!;
                StartupPhaseExports.Other = null!;
                providerField.SetValue(null, previousProvider);
                loadedField.SetValue(null, previousLoaded);
                registeredProperty.SetValue(null, previousRegistered);
                PluginRegistry.Plugins.Clear();
                PluginRegistry.Plugins.AddRange(previousPlugins);
                PluginRegistry.GitHosters.Clear();
                PluginRegistry.GitHosters.AddRange(previousHosts);
            }
        }
    }

    [System.ComponentModel.Composition.PartCreationPolicy(System.ComponentModel.Composition.CreationPolicy.Shared)]
    public sealed class StartupPhaseExports
    {
        public static IRepositoryHostPlugin Hoster { get; set; } = null!;
        public static IGitPlugin Other { get; set; } = null!;
        public static Action? BeforeOther { get; set; }

        [System.ComponentModel.Composition.Export(typeof(IRepositoryHostPlugin))]
        [System.ComponentModel.Composition.Export(typeof(IGitPlugin))]
        public IRepositoryHostPlugin Host => Hoster;

        [System.ComponentModel.Composition.Export(typeof(IGitPlugin))]
        public IGitPlugin General
        {
            get
            {
                BeforeOther?.Invoke();
                return Other;
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_should_register_all_source_splitter_boundaries()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());

        SplitterManager manager = form.GetTestAccessor().SplitterManager;

        manager.GetTestAccessor().Splitters
            .Select(splitter => splitter.DistanceSettingsKey)
            .Should().Contain(
                "MainSplitContainer_Distance",
                "RevisionsSplitContainer_Distance",
                "RightSplitContainer_Distance",
                "LeftSplitContainer_Distance");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_commit_info_side_width_should_include_the_source_scrollbar_allowance()
    {
        using FormBrowse form = new();

        FieldInfo width = typeof(FormBrowse).GetField("_commitInfoWidth", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(FormBrowse), "_commitInfoWidth");
        GridLength commitInfoWidth = (GridLength)width.GetValue(form)!;

        commitInfoWidth.Value.Should().Be(507,
            "the source uses 490 content pixels plus the 17-pixel 96-DPI system scrollbar width");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Browse_revision_fill_column_should_use_the_full_viewport_without_vertical_overflow()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments())
        {
            Width = 923,
            Height = 573,
        };
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision is not null);
            CaptureNode root = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root;
            CaptureNode grid = Descendants(root).Single(node => node.FieldName == "_gridView");

            grid.Columns.Where(column => column.Visible).Sum(column => column.WidthDip)
                .Should().Be(grid.ClientSizeDip.Width,
                    "the source fill column uses the scrollbar-free viewport when one row does not overflow");
        }
        finally
        {
            form.Close();
        }

        static IEnumerable<CaptureNode> Descendants(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_tree_should_report_source_toolbar_colors_and_logical_visibility()
    {
        foreach ((string ownerType, string designer, string field, string sourceType) in new[]
        {
            ("GitUI.CommandsDialogs.FormBrowse", "src/app/GitUI/CommandsDialogs/FormBrowse.Designer.cs", "toolStripSplitStash", "ToolStripSplitButton"),
            ("GitUI.FileStatusList", "src/app/GitUI/UserControls/FileStatusList.Designer.cs", "sepRefresh", "ToolStripSeparator"),
        })
        {
            WinFormsInputMetadata.SourceByType[ownerType].Single(control => control.FieldName == field).SourceType.Should().Be(sourceType);
            ReadOriginalDesigner(designer).Should().NotMatchRegex($@"(?m)^\s*(?:this\.)?{field}\.BackColor\s*=",
                "the shared paint-default mapping requires evidence that the original item has no authored BackColor");
        }

        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            SourceControls.ToolStripContainer toolPanel = form.FindControl<SourceControls.ToolStripContainer>("toolPanel")!;
            toolPanel.Children.Should().HaveCount(5);
            SourceControls.ToolStripPanel topPanel = form.FindControl<SourceControls.ToolStripPanel>("_topPanel")!;
            topPanel.Parent.Should().BeSameAs(toolPanel);
            topPanel.Children.Select(child => child.Name).Should().Equal(
                "toolStripMainHost", "toolStripFiltersHost", "ToolStripScripts");

            Button overflow = form.FindControl<Button>("toolStripMainOverflow")!;
            overflow.IsVisible.Should().BeTrue();
            overflow.Bounds.Width.Should().Be(16, "the actual source ToolStripOverflowButton reserves its sixteen-pixel maximum width");

            foreach ((ThemeVariant theme, string background, string foreground, string sourceForeground, string windowText) in
                     new[]
                     {
                         (ThemeVariant.Light, "#FFF0F0F0", "#FF000000", "#FF000000", "#FF000000"),
                         (ThemeVariant.Dark, "#FF202020", "#FFFFFFFF", "#FFF0F0F0", "#FFF0F0F0"),
                     })
            {
                form.RequestedThemeVariant = theme;
                form.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                CaptureNode root = new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root;
                CaptureNode[] nodes = [.. Flatten(root)];
                foreach (string field in new[] { "txtCommitGpgInfo", "txtTagGpgInfo" })
                {
                    nodes.Single(node => node.FieldName == field)
                        .Colors.Background.Should().Be(
                            theme == ThemeVariant.Light ? "#FFF0F0F0" : "#FF2E2E2E",
                            "the native GPG view uses the system edit surface for its read-only fields");
                }

                CaptureNode container = nodes.Single(node => node.FieldName == "toolPanel");
                container.Children.Should().HaveCount(5);
                container.Children.Should().OnlyContain(node => node.FieldName == null);
                container.Children.Select(node => node.Type).Should().Equal(
                    "System.Windows.Forms.ToolStripContentPanel",
                    "System.Windows.Forms.ToolStripPanel",
                    "System.Windows.Forms.ToolStripPanel",
                    "System.Windows.Forms.ToolStripPanel",
                    "System.Windows.Forms.ToolStripPanel");
                container.Children[3].Children.Select(node => node.FieldName).Should().Equal(
                    "ToolStripScripts", "ToolStripFilters", "ToolStripMain");
                foreach (string name in new[]
                         {
                             "toolStripFileExplorer", "userShell",
                         })
                {
                    CaptureNode item = nodes.Single(node => node.FieldName == name);
                    item.Colors.Background.Should().Be("#00FFFFFF", $"{name} retains the source transparent toolbar background");
                    item.Colors.DisabledBackground.Should().Be("#00FFFFFF");
                    item.Colors.Foreground.Should().Be(sourceForeground);
                }

                foreach (string name in new[] { "toolStripButtonCommit", "toolStripButtonPush" })
                {
                    CaptureNode item = nodes.Single(node => node.FieldName == name);
                    item.Colors.Background.Should().Be("#00FFFFFF");
                    item.Colors.DisabledBackground.Should().Be("#00FFFFFF");
                    item.Colors.Foreground.Should().Be(sourceForeground);
                }

                CaptureNode stash = nodes.Single(node => node.FieldName == "toolStripSplitStash");
                stash.Colors.Background.Should().Be(stash.Visible == true ? "#00FFFFFF" : background);
                stash.Colors.DisabledBackground.Should().Be(stash.Visible == true ? "#00FFFFFF" : background);
                stash.Colors.Foreground.Should().Be(stash.Visible == true ? sourceForeground : foreground);
                IconSplitButton actualStash = form.FindControl<IconSplitButton>("toolStripSplitStash")!;
                IBrush? originalStashPaint = actualStash.Background;
                try
                {
                    foreach (Color authored in new[] { Colors.CornflowerBlue, Color.Parse("#00FFFFFF") })
                    {
                        actualStash.Background = new SolidColorBrush(authored);
                        CaptureNode authoredStash = Flatten(new AvaloniaControlTreeReader(form, renderScale: 1)
                            .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root)
                            .Single(node => node.FieldName == "toolStripSplitStash");
                        authoredStash.Colors.Background.Should().Be($"#{authored.A:X2}{authored.R:X2}{authored.G:X2}{authored.B:X2}",
                            "an authored stash BackColor is distinct from its shared renderer-only default brush");
                        authoredStash.Colors.DisabledBackground.Should().Be(authoredStash.Colors.Background);
                    }
                }
                finally
                {
                    actualStash.Background = originalStashPaint;
                }

                CaptureNode restoredStash = Flatten(new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root)
                    .Single(node => node.FieldName == "toolStripSplitStash");
                restoredStash.Colors.Background.Should().Be(restoredStash.Visible == true ? "#00FFFFFF" : background);
                CaptureNode stashSeparator = nodes.Single(node => node.FieldName == "toolStripSeparator2");
                stashSeparator.Colors.Background.Should().Be(stashSeparator.Visible == true ? "#00FFFFFF" : background);
                stashSeparator.Colors.DisabledBackground.Should().Be(stashSeparator.Visible == true ? "#00FFFFFF" : background);
                foreach (Control item in form.ToolStripMain.Items)
                {
                    if (item.Name is not null && nodes.SingleOrDefault(node => node.FieldName == item.Name) is CaptureNode node)
                    {
                        node.Visible.Should().Be(item.IsVisible
                            && form.ToolStripMain.GetItemPlacement(item) == NativeToolStripItemPlacement.Main,
                            $"{item.Name} remains a logical source item, but a closed overflow does not paint it in the main surface");
                    }
                }

                nodes.Single(node => node.FieldName == "_gridView").Colors.Foreground.Should().Be(windowText);
                nodes.Where(node => node.FieldName == "sepRefresh")
                    .Should().HaveCount(2).And.OnlyContain(node => node.Colors.Background == background);

                form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
                Dispatcher.UIThread.RunJobs();
                CaptureNode[] selectedDiffNodes = [.. Flatten(new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root)];
                selectedDiffNodes.Where(node => node.FieldName == "sepRefresh")
                    .Select(node => node.Colors.Background)
                    .Should().Contain(theme == ThemeVariant.Light ? "#FFFFFFFF" : "#FF323232");
                form.CommitInfoTabControl.SelectedItem = form.TreeTabPage;
                Dispatcher.UIThread.RunJobs();
                CaptureNode[] selectedTreeNodes = [.. Flatten(new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root)];
                foreach (string name in new[] { "btnCollapseGroups", "btnRefresh" })
                {
                    CaptureNode item = selectedTreeNodes.Where(node => node.FieldName == name).Last();
                    item.Colors.Background.Should().Be(theme == ThemeVariant.Light ? "#FFFFFFFF" : "#FF323232");
                    item.Colors.Foreground.Should().Be(windowText);
                }

                selectedTreeNodes.Where(node => node.FieldName == "sepRefresh").Last()
                    .Colors.Background.Should().Be(background);
                form.CommitInfoTabControl.SelectedItem = form.CommitInfoTabPage;
                Dispatcher.UIThread.RunJobs();

                form.Width = 760;
                form.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                CaptureNode[] narrowNodes = [.. Flatten(new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root)];
                foreach (string name in new[] { "toolStripSplitStash", "toolStripSeparator2" })
                {
                    CaptureNode item = narrowNodes.Single(node => node.FieldName == name);
                    item.Visible.Should().BeFalse();
                    item.Colors.Background.Should().Be(background);
                    item.Colors.DisabledBackground.Should().Be(background);
                    if (name == "toolStripSplitStash")
                    {
                        item.Colors.Foreground.Should().Be(foreground);
                    }
                }

                form.Width = 923;
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            form.Close();
        }

        static string ReadOriginalDesigner(string relativePath)
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GitExtensions.Avalonia.slnx")))
            {
                directory = directory.Parent;
            }

            string sourceRoot = directory?.FullName
                ?? throw new InvalidOperationException("The original Designer source root is unavailable.");
            return File.ReadAllText(Path.Combine(sourceRoot, relativePath));
        }

        static IEnumerable<CaptureNode> Flatten(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Flatten(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Browse_custom_panel_color_should_not_replace_the_grid_window_color()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments())
        {
            RequestedThemeVariant = ThemeVariant.Dark,
        };
        Color panelColor = Color.Parse("#2B2D3A");
        form.Resources["GitExtensionsPanelBackgroundBrush"] = new SolidColorBrush(panelColor);
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision is not null
                && form.RevisionGrid.FindControl<ListBox>("_gridView")?.Background is ISolidColorBrush
                && form.RevisionInfo.Background is ISolidColorBrush);
            ListBox grid = form.RevisionGrid.FindControl<ListBox>("_gridView")
                ?? throw new AssertionException("The revision grid was not materialized.");
            grid.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(panelColor,
                "the original DataGridView BackColor follows AppColor.PanelBackground");
            ScrollViewer viewport = grid.GetVisualDescendants().OfType<ScrollViewer>()
                .Single(control => control.Name == "PART_ScrollViewer");
            viewport.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse("#323232"),
                "the original DataGridView BackgroundColor paints its empty viewport with SystemColors.Window");
            form.RevisionInfo.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(panelColor,
                "FormBrowse explicitly overrides the original CommitInfo control's background");
            form.FindControl<Panel>("LeftSplitContainer")!.Background.Should().BeAssignableTo<ISolidColorBrush>()
                .Which.Color.Should().Be(panelColor, "the source restores the configured pane background after initial invalidation");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_capture_should_open_the_main_navigate_and_view_menus()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            foreach (string name in new[] { "navigateToolStripMenuItem", "viewToolStripMenuItem" })
            {
                MenuItem mainMenuItem = GetMainMenuItem(form, name);
                mainMenuItem.Should().BeOfType<SourceControls.ToolStripMenuItem>();
                MenuItem gridContextItem = name == "navigateToolStripMenuItem"
                    ? form.RevisionGrid.NavigateMenuItem
                    : form.RevisionGrid.ViewMenuItem;
                using (AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(form, new CaptureStatePlan
                       {
                           Id = name,
                           Kind = CaptureStateKind.MenuOpen,
                           TargetField = name,
                           WidthDip = name == "viewToolStripMenuItem" ? 923 : null,
                           HeightDip = name == "viewToolStripMenuItem" ? 866 : null,
                       }))
                {
                    mainMenuItem.IsSubMenuOpen.Should().BeTrue();
                    gridContextItem.IsSubMenuOpen.Should().BeFalse();
                    if (name == "viewToolStripMenuItem")
                    {
                        MenuItem toolbars = mainMenuItem.Items.OfType<MenuItem>()
                            .Single(item => item.Name == "toolbarsMenuItem");
                        MenuItem standard = toolbars.Items.OfType<MenuItem>().First();
                        MenuItem worktrees = standard.Items.OfType<MenuItem>()
                            .Single(item => item.Header?.ToString() == "Worktrees");
                        worktrees.IsChecked.Should().Be(
                            AppSettings.GetBool("formbrowse_toolbar_visibility_toolStripWorktrees", true));
                    }

                    CaptureNode primary = new AvaloniaControlTreeReader(form, renderScale: 1)
                        .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root;
                    CaptureNode mainMenu = Flatten(primary).Single(node => node.FieldName == "mainMenuStrip");
                    CaptureNode openedMenu = mainMenu.Children.Single(node => node.Name == name);
                    openedMenu.Expanded.Should().BeFalse("the source primary tree tracks the popup on a separate surface");
                    openedMenu.Children
                        .Should().OnlyContain(node => node.Visible == false,
                            "submenu rows are captured separately on their popup surface");
                    Control popupRoot = driver.PopupSurfaceRoots.Should().ContainSingle().Subject;
                    CaptureNode popup = new AvaloniaControlTreeReader(form, renderScale: 1)
                        .ReadSurface(
                            popupRoot,
                            "popup:0",
                            new PixelRect(0, 0, (int)popupRoot.Bounds.Width, (int)popupRoot.Bounds.Height))
                        .Root;
                    popup.Children.Where(node => node.Type == typeof(Separator).FullName)
                        .Should().NotBeEmpty()
                        .And.OnlyContain(node => node.BoundsDip.Width == popup.BoundsDip.Width - 4);
                    if (name == "viewToolStripMenuItem")
                    {
                        popup.BoundsDip.Height.Should().Be(866);
                        popup.Children.Should().HaveCount(45,
                            "the two logical Toolbars rows lie below the rendered native viewport");
                        popup.Children.Last().Name.Should().Be("SaveAsDefault");
                    }
                }
            }

            const string staticMenuName = "repositoryToolStripMenuItem";
            using (AvaloniaControlStateDriver.Apply(form, new CaptureStatePlan
                   {
                       Id = staticMenuName,
                       Kind = CaptureStateKind.MenuOpen,
                       TargetField = staticMenuName,
                   }))
            {
                CaptureNode primary = new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height)).Root;
                CaptureNode mainMenu = Flatten(primary).Single(node => node.FieldName == "mainMenuStrip");
                mainMenu.Children.Single(node => node.Name == staticMenuName).Children
                    .Should().Contain(node => node.Visible == true,
                        "the source primary tree retains visible rows for static Browse menus");
            }
        }
        finally
        {
            form.Close();
        }

        static IEnumerable<CaptureNode> Flatten(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Flatten(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_working_directory_capture_should_emit_the_hosted_filter_before_its_separator()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 923, Height = 573 };
        form.Show();
        try
        {
            CaptureNode closedPrimary = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadPrimary(form, new PixelSize(923, 573)).Root;
            CaptureNode closedWorkingDirectory = Flatten(closedPrimary)
                .Single(node => node.FieldName == "_NO_TRANSLATE_WorkingDir");
            closedWorkingDirectory.Children.Should().BeEmpty(
                "the source does not add its hosted filter until the working-directory drop-down opens");

            using AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(form, new CaptureStatePlan
            {
                Id = "working-directory.open",
                Kind = CaptureStateKind.MenuOpen,
                TargetField = "_NO_TRANSLATE_WorkingDir",
            });

            CaptureNode primary = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadPrimary(form, new PixelSize(923, 573)).Root;
            CaptureNode workingDirectory = Flatten(primary)
                .Single(node => node.FieldName == "_NO_TRANSLATE_WorkingDir");
            Control popupRoot = driver.PopupSurfaceRoots.Should().ContainSingle().Subject;
            WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")!;
            TextBox filter = selector.GetTestAccessor().Filter;
            Point filterOrigin = filter.TranslatePoint(default, popupRoot)!.Value;
            Rect actualFilterBounds = new(filterOrigin, filter.Bounds.Size);
            AssertHostedFilterOrder(workingDirectory.Children, actualFilterBounds);

            CaptureNode popup = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadSurface(
                    popupRoot,
                    "popup:0",
                    new PixelRect(0, 0, (int)popupRoot.Bounds.Width, (int)popupRoot.Bounds.Height))
                .Root;
            AssertHostedFilterOrder(popup.Children, actualFilterBounds);
        }
        finally
        {
            form.Close();
        }

        static void AssertHostedFilterOrder(IReadOnlyList<CaptureNode> nodes, Rect actualBounds)
        {
            nodes.Should().HaveCountGreaterThan(1);
            nodes[0].Type.Should().Be("System.Windows.Forms.ToolStripTextBox");
            nodes[0].ControlKind.Should().Be("menuItem");
            nodes[0].Text.Should().BeEmpty();
            nodes[0].BoundsDip.X.Should().Be(decimal.Round((decimal)actualBounds.X, 4));
            nodes[0].BoundsDip.Y.Should().Be(decimal.Round((decimal)actualBounds.Y, 4));
            nodes[0].BoundsDip.Width.Should().Be(decimal.Round((decimal)actualBounds.Width, 4));
            nodes[0].BoundsDip.Height.Should().Be(decimal.Round((decimal)actualBounds.Height, 4));
            nodes[1].Type.Should().Be(typeof(NativeToolStripDropDownSeparator).FullName);
        }

        static IEnumerable<CaptureNode> Flatten(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Flatten(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_filter_toolbar_should_use_remaining_width_without_clipping_commands()
    {
        using FormBrowse form = new() { Width = 1200, Height = 573 };
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            FilterToolBar filters = form.FindControl<FilterToolBar>("ToolStripFilters")!;
            Control advancedFilter = filters.FindControl<Control>("tsbtnAdvancedFilter")!;
            Control showReflog = filters.FindControl<Control>("tsbShowReflog")!;
            Control showBranches = filters.FindControl<Control>("tssbtnShowBranches")!;
            form.toolStripFiltersHost.Bounds.Width.Should().BeGreaterThan(200);
            advancedFilter.Opacity.Should().Be(1);
            showBranches.Opacity.Should().Be(1);
            showReflog.Margin.Should().Be(new Thickness(0, 1, 0, 2));
            showBranches.Margin.Should().Be(new Thickness(0, 1, 0, 2));
            NativeToolStrip items = filters.Strip;
            Control[] originalItems = items.Items.ToArray();
            form.toolStripFiltersOverflow.IsVisible.Should().Be(items.HasOverflow);

            form.Width = 923;
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            form.toolStripFiltersOverflow.IsVisible.Should().BeTrue();
            items.Items.Should().Equal(originalItems);
            items.Items.Should().OnlyContain(item => item.Opacity == 1 && item.IsHitTestVisible);
            items.OverflowItems.Should().NotBeEmpty();
            foreach (Control item in items.Items.Where(item => items.GetItemPlacement(item) == NativeToolStripItemPlacement.Main))
            {
                item.Bounds.Right.Should().BeLessThanOrEqualTo(items.Bounds.Width);
            }
        }
        finally
        {
            form.Close();
        }

        using FormBrowse narrow = new() { Width = 600, Height = 573 };
        narrow.Show();
        try
        {
            narrow.SizeToContent = SizeToContent.Manual;
            narrow.Width = 600;
            Dispatcher.UIThread.RunJobs();
            narrow.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            narrow.toolStripFiltersHost.Bounds.Width.Should().Be(50);
            FilterToolBar filters = narrow.FindControl<FilterToolBar>("ToolStripFilters")!;
            Control advanced = filters.FindControl<Control>("tsbtnAdvancedFilter")!;
            advanced.Opacity.Should().Be(1);
            filters.Strip.GetItemPlacement(advanced).Should().Be(NativeToolStripItemPlacement.Overflow,
                "even the first item cannot fit beside the overflow button");
        }
        finally
        {
            narrow.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_toolbar_overflow_should_present_the_same_source_commands_in_a_wrapped_popup()
    {
        using FormBrowse form = new() { Width = 360, Height = 573 };
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            NativeToolStrip toolbar = form.ToolStripMain;
            Button overflow = form.toolStripMainOverflow;
            Control[] sourceItems = toolbar.Items.ToArray();
            toolbar.PreferredSize.Width.Should().BeGreaterThan(toolbar.Bounds.Width);
            overflow.IsVisible.Should().BeTrue();

            overflow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            toolbar.IsOverflowOpen.Should().BeTrue();
            toolbar.Items.Should().Equal(sourceItems);
            toolbar.OverflowItems.Should().Contain(form.EditSettings);
            foreach (Control command in toolbar.OverflowItems)
            {
                command.Parent.Should().BeSameAs(toolbar, "visual popup reparenting must retain the command owner");
                if (NativeToolStrip.GetItemIsSeparator(command))
                {
                    command.GetVisualParent().Should().BeNull("the native overflow omits separators from DisplayedItems");
                }
                else
                {
                    command.GetVisualParent().Should().BeSameAs(toolbar.OverflowContent);
                }

                command.Opacity.Should().Be(1);
                command.IsHitTestVisible.Should().BeTrue();
            }

            overflow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            toolbar.IsOverflowOpen.Should().BeFalse();
            toolbar.Items.Should().Equal(sourceItems);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_toolbar_should_move_whole_long_repository_and_later_commands_to_source_overflow()
    {
        using FormBrowse form = new() { Width = 760, Height = 573 };
        form.Show();
        try
        {
            WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>(
                "_NO_TRANSLATE_WorkingDir")!;
            selector.Width = double.NaN;
            selector.Content = new string('x', 200);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            NativeToolStrip toolbar = form.ToolStripMain;
            toolbar.GetItemPlacement(selector).Should().Be(NativeToolStripItemPlacement.Overflow);
            toolbar.GetItemPlacement(form.branchSelect).Should().Be(NativeToolStripItemPlacement.Overflow);
            toolbar.GetItemPlacement(form.toolStripButtonCommit).Should().Be(NativeToolStripItemPlacement.Overflow);
            selector.MaxWidth.Should().Be(double.PositiveInfinity, "native AsNeeded moves whole items instead of squeezing the repository selector");
            toolbar.ShowOverflow();
            Dispatcher.UIThread.RunJobs();
            selector.Bounds.Width.Should().BeGreaterThan(toolbar.Bounds.Width);
            const int sourceBorder = 2;
            const int sourceImageWidth = 16;
            const int sourceDropDownWidth = 11;
            const int sourceSplitterWidth = 1;
            const int sourceChromeWidth = sourceImageWidth + (sourceBorder * 2) + sourceDropDownWidth + sourceSplitterWidth;
            double sourceCaptionWidth = Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(selector, (string)selector.Content!).Width);
            double sourceWidth = sourceCaptionWidth + sourceChromeWidth;
            sourceWidth.Should().BeGreaterThan(toolbar.Bounds.Width, "the source caption and fixed item chrome are already wider than the toolbar");
            TextBlock caption = selector.GetVisualDescendants().OfType<NativeToolStripSplitContent>().Single()
                .Children.OfType<TextBlock>().Single();
            double paintedCaptionWidth = Math.Ceiling(caption.Padding.Left + caption.TextLayout.WidthIncludingTrailingWhitespace);
            double preferredCaptionWidth = Math.Max(sourceCaptionWidth, paintedCaptionWidth);
            caption.Bounds.Width.Should().Be(preferredCaptionWidth, "the overflow item retains its complete caption allocation");
            selector.Bounds.Width.Should().Be(preferredCaptionWidth + sourceChromeWidth,
                "the overflow item preserves its source chrome and takes the whole preferred width even when its popup host is narrower");
            toolbar.IsOverflowOpen.Should().BeTrue();
            toolbar.OverflowContent.Bounds.Width.Should().BeGreaterThan(0);
            TestContext.Out.WriteLine($"Source item width={sourceWidth}; actual popup viewport width={toolbar.OverflowContent.Bounds.Width}; "
                + $"actual host chain={string.Join(", ", toolbar.OverflowContent.GetVisualAncestors().Select(parent => parent.GetType().Name))}; "
                + "full accessibility of an item wider than the available popup viewport is unverified.");
            form.branchSelect.GetVisualParent().Should().BeSameAs(toolbar.OverflowContent);
            form.toolStripButtonCommit.GetVisualParent().Should().BeSameAs(toolbar.OverflowContent);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(0, 70)]
    [TestCase(2, 86)]
    [TestCase(10, 92)]
    public void Browse_commit_status_width_should_measure_current_source_text_while_the_overflow_is_closed(int count, int expectedWidth)
    {
        using FormBrowse form = new() { Width = 360, Height = 573 };
        form.Show();
        try
        {
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            IconButton command = form.toolStripButtonCommit;
            form.ToolStripMain.GetItemPlacement(command).Should().Be(NativeToolStripItemPlacement.Overflow);
            command.GetVisualParent().Should().BeNull();
            MethodInfo update = typeof(FormBrowse).GetMethod("UpdateCommitButtonAndGetBrush", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("The original commit-status sizing boundary must remain available.");
            GitItemStatus[] statuses = Enumerable.Range(0, count)
                .Select(index => new GitItemStatus($"file-{index}.txt") { Staged = StagedStatus.WorkTree, IsChanged = true }).ToArray();
            update.Invoke(form, [statuses, count > 0]);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            string caption = count > 0 ? $"Commit ({count})" : "Commit";
            command.Content.Should().Be(caption);
            double preferred = Math.Max(23, Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(command, caption).Width) + 20);
            command.Width.Should().Be(preferred);
            command.Width.Should().Be(expectedWidth, "the default Open Sans button includes the current caption and image");

            update.Invoke(form, [null, true]);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            command.Content.Should().Be("Commit");
            command.Width.Should().Be(preferred, "the source retains the counted width while loading, even before the closed overflow has arranged the item");

            form.ToolStripMain.ShowOverflow();
            Dispatcher.UIThread.RunJobs();
            command.Bounds.Width.Should().Be(preferred);
            command.GetVisualParent().Should().BeSameAs(form.ToolStripMain.OverflowContent);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_toolbar_should_keep_the_stash_icon_visible_at_the_source_width()
    {
        using FormBrowse form = new() { Width = 923, Height = 573 };
        form.Show();
        try
        {
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            IconSplitButton stash = form.FindControl<IconSplitButton>("toolStripSplitStash")!;
            IconButton settings = form.FindControl<IconButton>("EditSettings")!;
            Point stashPosition = stash.TranslatePoint(default, form.ToolStripMain)!.Value;
            Point settingsPosition = settings.TranslatePoint(default, form.ToolStripMain)!.Value;
            stash.Icon.Should().NotBeNull();
            stash.Content.Should().Be(string.Empty);
            stash.Classes.Should().Contain("gitextensions-icon-only");
            (stashPosition.X + stash.Bounds.Width)
                .Should().BeLessThanOrEqualTo(form.ToolStripMain.Bounds.Width);
            settings.Opacity.Should().Be(1);
            settings.IsHitTestVisible.Should().BeTrue();
            settingsPosition.X.Should().BeGreaterThanOrEqualTo(0);
            (settingsPosition.X + settings.Bounds.Width)
                .Should().BeLessThanOrEqualTo(form.ToolStripMain.Bounds.Width);
            foreach (Control ancestor in stash.GetVisualAncestors().OfType<Control>().Where(control => control.ClipToBounds))
            {
                Point position = stash.TranslatePoint(default, ancestor)!.Value;
                (position.X + stash.Bounds.Width).Should().BeLessThanOrEqualTo(
                    ancestor.Bounds.Width,
                    $"{ancestor.Name ?? ancestor.GetType().Name} must not clip the Stash button");
            }

            CaptureSurface surface = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadPrimary(form, new PixelSize(923, 573));
            FindStashOrNull(surface.Root)!.Visible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }

        static CaptureNode? FindStashOrNull(CaptureNode node)
            => node.FieldName == "toolStripSplitStash"
                ? node
                : node.Children.Select(FindStashOrNull).FirstOrDefault(child => child is not null);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_shell_should_use_native_menu_and_toolbar_device_pixel_heights()
    {
        using FormBrowse form = new() { Width = 1184, Height = 713 };
        form.Show();
        try
        {
            foreach ((double scale, int menuHeight, int toolbarHeight) in new[]
            {
                (1.0, 27, 27), (1.5, 41, 34), (1.0, 27, 27),
            })
            {
                form.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                double nativeTextHeight = WinFormsTextMeasurer.GetSystemMenuTextHeight(scale) * scale;
                (form.mainMenuStrip.Bounds.Height * scale).Should().BeApproximately(menuHeight, 0.01,
                    "the default native menu text is {0} device pixels and the row also contains its borders and padding", nativeTextHeight);
                double expectedToolbarHeight = scale == 1 || OperatingSystem.IsWindows() ? toolbarHeight
                    : Math.Max(Math.Round(16 * scale), nativeTextHeight) + 4 + Math.Round(scale) + Math.Round(2 * scale);
                (form.FindControl<SourceControls.ToolStripPanel>("_topPanel")!.Bounds.Height * scale).Should().BeApproximately(expectedToolbarHeight, 0.01,
                    "the native tool strip text is {0} device pixels plus its borders and margins", nativeTextHeight);
                NativeToolStrip filters = form.ToolStripFilters.Strip;
                foreach (ToolbarComboBox combo in filters.Items.OfType<ToolbarComboBox>())
                {
                    (filters.GetItemPreferredSize(combo).Height * scale).Should().BeApproximately(nativeTextHeight + 8, 0.01);
                    if (filters.GetItemPlacement(combo) == NativeToolStripItemPlacement.Main)
                    {
                        (combo.Bounds.Height * scale).Should().BeApproximately(nativeTextHeight + 8, 0.01);
                    }
                }
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_diff_tab_should_use_the_source_file_list_and_splitter_widths()
    {
        using FormBrowse form = new();
        form.Show();
        try
        {
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Grid split = form.revisionDiff.FindControl<Grid>("DiffSplitContainer")!;
            split.Bounds.Width.Should().Be(643);

            // Closed overflow gives the source combo hosts their current two-pixel margins,
            // so the AutoSize row is 27, not its initial 25. The 573-DIP client leaves 507
            // after its 27-DIP menu, 27-DIP toolbar and 12-DIP content padding. The split
            // takes floor(209 * 507 / 502) = 211; splitter6 and tab insets30 leave260.
            form.toolStripFiltersHost.Bounds.Height.Should().Be(27);
            split.Bounds.Height.Should().Be(260);
            split.ColumnDefinitions[0].ActualWidth.Should().Be(300);
            split.ColumnDefinitions[1].ActualWidth.Should().Be(6);
            split.ColumnDefinitions[2].ActualWidth.Should().BeGreaterThan(300);
            form.revisionDiff.FindControl<FileStatusList>("DiffFiles")!.Bounds.Width.Should().Be(300);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Browse_diff_tab_should_keep_the_original_refresh_and_find_toolbar_commands()
    {
        AppSettings.ShowDiffForAllParents.Value = true;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
            Click(form, form.DiffTabPage, MouseButton.Left);
            FileStatusList files = form.revisionDiff.FindControl<FileStatusList>("DiffFiles")!;
            IconDropDownButton settings = files.FindControl<IconDropDownButton>("btnSettings")!;
            await WaitUntilAsync(() =>
                form.CommitInfoTabControl.SelectedItem == form.DiffTabPage
                && files.GitItemStatuses.Count > 0
                && settings.IsEffectivelyVisible);
            form.UpdateLayout();

            files.CanUseFindInCommitFilesGitGrep.Should().BeTrue();
            files.FindControl<Button>("btnRefresh")!.IsVisible.Should().BeTrue();
            files.FindControl<Separator>("sepRefresh")!.IsVisible.Should().BeTrue();
            files.FindControl<IconSplitButton>("btnFindInFilesGitGrep")!.IsVisible.Should().BeTrue();
            files.FindControl<Separator>("sepOptions")!.IsVisible.Should().BeTrue();

            Click(form, settings, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            WinFormsMenuFlyout menu = settings.Flyout.Should().BeOfType<WinFormsMenuFlyout>().Which;
            menu.IsOpen.Should().BeTrue();
            MenuItem showAllParents = files.FindControl<MenuItem>("tsmiShowDiffForAllParents")!;
            showAllParents.IsVisible.Should().BeTrue();
            showAllParents.IsChecked.Should().BeTrue();
            menu.Hide();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Browse_diff_tab_should_persist_git_grep_toolbar_mode_and_options()
    {
        AppSettings.GitGrepIgnoreCase.Value = false;
        AppSettings.GitGrepMatchWholeWord.Value = true;
        AppSettings.GitGrepUserArguments.Value = "--extended-regexp";
        AppSettings.FileStatusFindInFilesGitGrepTypeIndex.Value = 1;
        AppSettings.ShowFindInCommitFilesGitGrep.Value = false;

        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");
            Click(form, form.DiffTabPage, MouseButton.Left);
            form.UpdateLayout();

            FileStatusList files = form.revisionDiff.FindControl<FileStatusList>("DiffFiles")!;
            Grid grepPanel = files.FindControl<Grid>("FindInCommitFilesGitGrepPanel")!;
            IconSplitButton find = files.FindControl<IconSplitButton>("btnFindInFilesGitGrep")!;
            MenuFlyout flyout = (MenuFlyout)find.Flyout!;
            Button primaryButton = find.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_PrimaryButton");
            Button secondaryButton = find.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_SecondaryButton");
            MenuItem matchCase = files.FindControl<MenuItem>("tsmiFindUsingMatchCase")!;
            MenuItem matchWholeWord = files.FindControl<MenuItem>("tsmiFindUsingWholeWord")!;
            MenuItem options = files.FindControl<MenuItem>("tsmiFindUsingOptions")!;
            MenuItem basic = files.FindControl<MenuItem>("_NO_TRANSLATE_tsmiFindUsingBasic")!;
            MenuItem inputBox = files.FindControl<MenuItem>("tsmiFindUsingInputBox")!;

            OpenOptions();
            matchCase.IsChecked.Should().BeTrue();
            matchWholeWord.IsChecked.Should().BeTrue();
            options.Header.Should().Be("_Options: --extended-regexp");

            ClickItem(matchCase);
            AppSettings.GitGrepIgnoreCase.Value.Should().BeTrue();

            OpenOptions();
            ClickItem(matchWholeWord);
            AppSettings.GitGrepMatchWholeWord.Value.Should().BeFalse();

            OpenOptions();
            ClickItem(options);
            options.IsSubMenuOpen.Should().BeTrue();
            ClickItem(basic);
            AppSettings.GitGrepUserArguments.Value.Should().Be("--basic-regexp");

            OpenOptions();
            ClickItem(inputBox);
            AppSettings.FileStatusFindInFilesGitGrepTypeIndex.Value.Should().Be(1);
            AppSettings.ShowFindInCommitFilesGitGrep.Value.Should().BeTrue();
            grepPanel.IsVisible.Should().BeTrue();

            Click(form, primaryButton, MouseButton.Left);
            AppSettings.ShowFindInCommitFilesGitGrep.Value.Should().BeFalse();
            grepPanel.IsVisible.Should().BeFalse();

            void OpenOptions()
            {
                Click(form, secondaryButton, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                flyout.IsOpen.Should().BeTrue();
            }

            static void ClickItem(MenuItem item)
            {
                TopLevel popup = TopLevel.GetTopLevel(item)
                    ?? throw new InvalidOperationException("The git-grep menu item has no open popup.");
                Click(popup, item, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_shell_split_button_should_expose_only_launchable_platform_choices()
    {
        using FormBrowse form = new();
        IconSplitButton userShell = form.FindControl<IconSplitButton>("userShell")!;
        MenuFlyout menu = (MenuFlyout)userShell.Flyout!;
        string[] actual = menu.Items.OfType<MenuItem>()
            .Select(item => item.Header?.ToString() ?? string.Empty)
            .ToArray();

        if (OperatingSystem.IsWindows())
        {
            string[] expected = new ShellProvider().GetShells()
                .Where(shell => shell.HasExecutable)
                .Select(shell => shell.Name)
                .ToArray();
            actual.Should().Equal(expected);
            userShell.Tag.Should().BeAssignableTo<IShellDescriptor>();
        }
        else
        {
            actual.Should().Equal("System terminal");
        }
    }

    [AvaloniaTest]
    public void FormBrowse_should_show_dashboard_only_when_the_repository_is_invalid()
    {
        string previousWorkingDir = Path.Join(_workingDirectory, "previous");
        AppSettings.RecentWorkingDir.Value = previousWorkingDir;
        GitModule invalidModule = new(
            _serviceContainer.GetRequiredService<IGitExecutorProvider>(),
            _workingDirectory);
        using (FormBrowse dashboardForm = new(new GitUICommands(_serviceContainer, invalidModule), new BrowseArguments()))
        {
            dashboardForm.Show();
            Dispatcher.UIThread.RunJobs();

            AppSettings.RecentWorkingDir.Value.Should().Be(previousWorkingDir);
            Dashboard dashboard = dashboardForm.GetVisualDescendants().OfType<Dashboard>()
                .Should().ContainSingle(dashboard => dashboard.Name == "dashboard" && dashboard.IsVisible)
                .Which;
            dashboardForm.FindControl<Grid>("mainContentGrid")!.IsVisible.Should().BeFalse();
            dashboardForm.FindControl<SourceControls.ToolStripContainer>("toolPanel")!.IsVisible.Should().BeTrue();
            MenuItem dashboardMenu = dashboardForm.FindControl<MenuItem>("dashboardToolStripMenuItem")!;
            dashboardMenu.IsVisible.Should().BeTrue();
            dashboardMenu.Items.OfType<MenuItem>()
                .Should().ContainSingle(item => item.Name == "mnuConfigure");
            dashboard.GetVisualDescendants().OfType<Button>()
                .Should().NotContain(button => button.Name == "mnuConfigure");
            dashboard.GetTestAccessor().Repositories.textBoxSearch.IsFocused.Should().BeTrue();
            dashboardForm.FindControl<MenuItem>("repositoryToolStripMenuItem")!.IsVisible.Should().BeFalse();

            invalidModule.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
            dashboardForm.SetWorkingDir(_workingDirectory);
            Dispatcher.UIThread.RunJobs();

            AppSettings.RecentWorkingDir.Value.Should().Be(dashboardForm.Module.WorkingDir);
            dashboard.IsVisible.Should().BeFalse();
            dashboardForm.FindControl<Grid>("mainContentGrid")!.IsVisible.Should().BeTrue();
            dashboardForm.FindControl<MenuItem>("repositoryToolStripMenuItem")!.IsVisible.Should().BeTrue();
            dashboardForm.FindControl<Menu>("mainMenuStrip")!.Items
                .OfType<MenuItem>()
                .Select(item => item.Name)
                .Should().Contain(["navigateToolStripMenuItem", "viewToolStripMenuItem"]);
        }

        invalidModule.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        AppSettings.RecentWorkingDir.Value = previousWorkingDir;
        using FormBrowse repositoryForm = new(new GitUICommands(_serviceContainer, invalidModule), new BrowseArguments());
        repositoryForm.Show();
        Dispatcher.UIThread.RunJobs();

        AppSettings.RecentWorkingDir.Value.Should().Be(repositoryForm.Module.WorkingDir);
        repositoryForm.GetVisualDescendants().OfType<Dashboard>().Should().BeEmpty();
        repositoryForm.FindControl<Grid>("mainContentGrid")!.IsVisible.Should().BeTrue();
        repositoryForm.FindControl<SourceControls.ToolStripContainer>("toolPanel")!.IsVisible.Should().BeTrue();
        repositoryForm.FindControl<MenuItem>("dashboardToolStripMenuItem")!.IsVisible.Should().BeFalse();
        repositoryForm.FindControl<MenuItem>("repositoryToolStripMenuItem")!.IsVisible.Should().BeTrue();
        repositoryForm.FindControl<MenuItem>("editgitignoreToolStripMenuItem1").Should().NotBeNull();
        repositoryForm.FindControl<MenuItem>("editGitAttributesToolStripMenuItem").Should().NotBeNull();
        repositoryForm.FindControl<MenuItem>("cleanupToolStripMenuItem").Should().NotBeNull();
        repositoryForm.FindControl<MenuItem>("checkoutToolStripMenuItem").Should().NotBeNull();
        repositoryForm.FindControl<MenuItem>("bisectToolStripMenuItem").Should().NotBeNull();
        repositoryForm.FindControl<MenuItem>("formatPatchToolStripMenuItem").Should().NotBeNull();
    }

    [AvaloniaTest]
    public async Task FormBrowse_should_show_the_empty_repository_surface_when_no_revision_exists()
    {
        GitModule module = new(
            _serviceContainer.GetRequiredService<IGitExecutorProvider>(),
            _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());

        form.Show();

        TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
        await WaitUntilAsync(() => loadingStatus.Text == "0 revisions");
        form.RevisionGrid.revisionPage.Content.Should().BeOfType<EmptyRepoControl>();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Empty_repository_input_should_open_both_owned_actions_and_show_the_first_commit_after_refresh()
    {
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitModule uninitialised = new(executors, _workingDirectory);
        uninitialised.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        GitModule module = new(executors, _workingDirectory);
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        AppSettings.ShowAuthorAvatarColumn.Value = false;

        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1180, Height = 850 };
        browse.Show();
        await WaitUntilAsync(() => browse.RevisionGrid.revisionPage.Content is EmptyRepoControl { IsEffectivelyVisible: true });
        EmptyRepoControl empty = (EmptyRepoControl)browse.RevisionGrid.revisionPage.Content!;
        Button editIgnore = empty.FindControl<Button>("btnEditGitIgnore")!;
        Button commit = empty.FindControl<Button>("btnOpenCommitForm")!;
        await VerifyDialogAsync<FormGitIgnore>(() => Click(browse, editIgnore, MouseButton.Left), "btnCancel");
        browse.PressKey(Key.Tab, PhysicalKey.Tab);
        commit.IsFocused.Should().BeTrue();
        await VerifyDialogAsync<FormCommit>(() => browse.PressKey(Key.Space, PhysicalKey.Space), cancelName: null);

        await VerifyDialogAsync<FormCommit>(() => Click(browse, commit, MouseButton.Left), cancelName: null);
        browse.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        editIgnore.IsFocused.Should().BeTrue();
        await VerifyDialogAsync<FormGitIgnore>(() => browse.PressKey(Key.Space, PhysicalKey.Space), "btnCancel");

        File.Exists(Path.Combine(module.WorkingDir, ".gitignore")).Should().BeFalse();
        module.GetCurrentCheckout().IsZero.Should().BeTrue();
        File.WriteAllText(Path.Combine(module.WorkingDir, "first.txt"), "first");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "first.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "first commit".Quote() }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        head.IsZero.Should().BeFalse();

        Click(browse, browse.FindControl<Button>("RefreshButton")!, MouseButton.Left);
        await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == head);
        browse.RevisionGrid.revisionPage.Content.Should().NotBeOfType<EmptyRepoControl>();
        return;

        async Task VerifyDialogAsync<T>(Action open, string? cancelName)
            where T : GitModuleForm
        {
            TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable observed = Window.WindowOpenedEvent.AddClassHandler<T>((dialog, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        dialog.Owner.Should().BeSameAs(browse);
                        dialog.Module.WorkingDir.Should().Be(module.WorkingDir);
                        if (cancelName is null)
                        {
                            dialog.Close();
                        }
                        else
                        {
                            Click(dialog, dialog.FindControl<Button>(cancelName)!, MouseButton.Left);
                        }

                        dialog.IsVisible.Should().BeFalse();
                        completion.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        completion.TrySetException(exception);
                        dialog.Close();
                    }
                }));
            open();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [AvaloniaTest]
    [TestCase(1)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    [TestCase(2)]
    public void FormBrowse_should_measure_tab_headers_with_source_padding(double scale)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        try
        {
            form.Show();
            form.SetRenderScaling(scale);
            // The headless scaling helper preserves its physical window size. Give every
            // case the same client space after scaling instead of testing a clipped pane.
            form.Width = 1400;
            form.Height = 850;
            Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("GITEXT_TAB_HEADER_EVIDENCE") is { Length: > 0 } evidenceDirectory)
            {
                Directory.CreateDirectory(evidenceDirectory);
                using WriteableBitmap? frame = form.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidenceDirectory, $"tab-headers-{scale}.png"), PngBitmapEncoderOptions.Default);
            }

            TabControl tabs = form.FindControl<TabControl>("CommitInfoTabControl")!;
            TabItem[] pages = tabs.Items.OfType<TabItem>().Where(page => page.IsVisible).ToArray();
            pages.Should().NotBeEmpty();
            foreach (TabItem page in pages)
            {
                page.Padding.Should().Be(new Avalonia.Thickness(8, 6));
                double.IsNaN(page.Height).Should().BeTrue();
                page.Bounds.Height.Should().BeGreaterThanOrEqualTo(28, $"tab {page.Name}, window {form.Bounds}, tabs {tabs.Bounds}");
                Border layoutRoot = page.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Name == "PART_LayoutRoot");
                TextBlock caption = page.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => text.Text == page.Header?.ToString());
                Avalonia.Point origin = Avalonia.VisualExtensions.TranslatePoint(caption, default, layoutRoot)!.Value;
                origin.X.Should().BeGreaterThanOrEqualTo(layoutRoot.Padding.Left + 16);
                (origin.X + caption.Bounds.Width).Should().BeLessThanOrEqualTo(
                    layoutRoot.Bounds.Width - layoutRoot.Padding.Right + 1);
            }

            double previousHeight = pages[0].Bounds.Height;
            pages[0].FontSize = 20;
            Dispatcher.UIThread.RunJobs();
            pages[0].Bounds.Height.Should().BeGreaterThan(previousHeight);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FormBrowse_should_paint_source_tab_overflow_and_toolbar_surfaces_with_the_shared_scrollbar()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments())
        {
            Width = 923,
            Height = 573,
        };
        form.Show();
        TreeView tree = form.repoObjectsTree.FindControl<TreeView>("treeMain")!;
        tree.ItemsSource = new object[]
        {
            new TreeViewItem { Header = new string('W', 80) },
        };

        foreach ((ThemeVariant theme, string tab, string overflow, string scrollThumb) in
                 new[]
                 {
                     (ThemeVariant.Light, "#FFF3F3F3", "#FFFFFFFF", "#33000000"),
                     (ThemeVariant.Dark, "#FF202020", "#FF232323", "#33FFFFFF"),
                 })
        {
            form.RequestedThemeVariant = theme;
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Border unselectedTabSurface = form.DiffTabPage.GetVisualDescendants()
                .OfType<Border>()
                .Single(border => border.Name == "PART_LayoutRoot");
            GetColor(unselectedTabSurface.Background).Should().Be(Color.Parse(tab));
            GetColor(form.FindControl<Button>("toolStripMainOverflow")!.Background).Should().Be(Color.Parse(overflow));
            Avalonia.Controls.Primitives.ScrollBar horizontal = tree.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .Single(scrollBar => scrollBar.Orientation == Avalonia.Layout.Orientation.Horizontal);
            Avalonia.Controls.Primitives.Thumb position = horizontal.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.Thumb>()
                .Single();
            horizontal.Bounds.Height.Should().Be(17);
            GetColor(position.Background).Should().Be(Color.Parse(scrollThumb));
            position.GetVisualDescendants().Should().NotContain(
                visual => visual.Name == "PART_NativeIndicator",
                "the repository tree uses the same unmodified scrollbar template as other views");

            foreach (string name in new[]
                     {
                         "toolStripSeparator0",
                         "toolStripSeparator17",
                         "toolStripSeparator1",
                         "toolStripSeparator2",
                     })
            {
                Border separator = form.FindControl<Border>(name)!;
                NativeToolStripSeparatorChrome line = (NativeToolStripSeparatorChrome)separator.Child!;
                separator.Bounds.Width.Should().Be(6);
                GetColor(separator.Background).Should().Be(Colors.Transparent);
                separator.Bounds.Height.Should().Be(25);
                line.Bounds.Size.Should().Be(separator.Bounds.Size);
                line.IsHitTestVisible.Should().BeFalse();
                line.Focusable.Should().BeFalse();
                line.UseSystemVisualStyle.Should().Be(theme == ThemeVariant.Light);
            }

            Button toggleLeftPanel = form.FindControl<Button>("toggleLeftPanel")!;
            toggleLeftPanel.Classes.Should().Contain("checked");
            Avalonia.Controls.Primitives.ToggleButton showSubmodules =
                form.repoObjectsTree.FindControl<Avalonia.Controls.Primitives.ToggleButton>("tsbShowSubmodules")!;
            showSubmodules.IsChecked = true;
            form.MouseMove(new Avalonia.Point(form.ClientSize.Width - 1, form.ClientSize.Height - 1));
            Dispatcher.UIThread.RunJobs();

            using (WriteableBitmap frame = form.CaptureRenderedFrame()
                       ?? throw new InvalidOperationException("The Browse toolbar frame is unavailable."))
            {
                using MemoryStream stream = new();
                frame.Save(stream, PngBitmapEncoderOptions.Default);
                stream.Position = 0;
                using SKBitmap bitmap = SKBitmap.Decode(stream);
                string? evidence = Environment.GetEnvironmentVariable("GITEXT_TOOLBAR_STATE_EVIDENCE");
                string? evidencePath = null;
                if (!string.IsNullOrWhiteSpace(evidence))
                {
                    string directory = Path.Combine(evidence, TestContext.CurrentContext.Test.ID);
                    Directory.CreateDirectory(directory);
                    evidencePath = Path.Combine(directory, theme.ToString().ToLowerInvariant());
                    File.Exists(evidencePath + ".png").Should().BeFalse("a retained toolbar frame must not overwrite another run");
                    frame.Save(evidencePath + ".png", PngBitmapEncoderOptions.Default);
                }

                Border separator = form.FindControl<Border>("toolStripSeparator0")!;
                Avalonia.Point origin = separator.TranslatePoint(default, form)!.Value;
                Color backdrop = GetColor(form.Background);
                for (int y = 0; y < 25; y++)
                {
                    for (int x = 0; x < 6; x++)
                    {
                        Color expected = theme == ThemeVariant.Light
                            ? x == 2 && y >= 2 && y <= 22 ? Color.Parse("#8C8C8C") : backdrop
                            : x == 3 && y >= 5 && y <= 19 ? Color.Parse("#404040")
                                : x == 4 && y >= 6 && y <= 20 ? Color.Parse("#101010") : backdrop;
                        bitmap.GetPixel((int)origin.X + x, (int)origin.Y + y).Should().Be(
                            new SKColor(expected.R, expected.G, expected.B, expected.A),
                            $"the actual named toolbar owner paints source chrome at {x},{y} in {theme}");
                    }
                }

                List<(string Name, Avalonia.Point Origin, int Row, SKColor[] Actual, SKColor[] Expected)> rows = [];
                foreach (Button owner in new Button[] { toggleLeftPanel, showSubmodules })
                {
                    // The original renderer paints state separately from the content presenter.
                    GetColor(owner.Background).Should().Be(Colors.Transparent);
                    GetColor(GetPresenter(owner).Background).Should().Be(Colors.Transparent);
                    NativeToolStripButtonChrome chrome = owner.GetVisualDescendants().OfType<NativeToolStripButtonChrome>().Single();
                    chrome.IsChecked.Should().BeTrue();
                    chrome.IsSelected.Should().BeFalse();
                    chrome.IsPressed.Should().BeFalse();
                    chrome.UseSystemVisualStyle.Should().Be(theme == ThemeVariant.Light);
                    GetColor(chrome.CheckedBrush).Should().Be(Color.Parse(theme == ThemeVariant.Light ? "#CCE8FF" : "#00000000"));
                    chrome.Bounds.Size.Should().Be(owner.Bounds.Size);
                    Image icon = owner.GetVisualDescendants().OfType<Image>().Single();
                    icon.TranslatePoint(default, chrome)!.Value.Y.Should().BeGreaterThanOrEqualTo(2,
                        "the sampled source chrome rows must not include the actual icon");
                    Avalonia.Point chromeOrigin = chrome.TranslatePoint(default, form)!.Value;
                    int width = (int)chrome.Bounds.Width;
                    Color border = Color.Parse(theme == ThemeVariant.Light ? "#0078D4" : "#2864B4");
                    Color fill = theme == ThemeVariant.Light ? Color.Parse("#CCE8FF") : GetAmbientBackdrop(owner);
                    for (int y = 0; y <= 1; y++)
                    {
                        SKColor[] actual = new SKColor[width];
                        SKColor[] expected = new SKColor[width];
                        for (int x = 0; x < width; x++)
                        {
                            Color color = y == 0 || x == 0 || x == width - 1 ? border
                                : theme != ThemeVariant.Light ? fill
                                : x == 1 || x == width - 2 ? Color.Parse("#AAD9FF")
                                : x == 2 || x == width - 3 ? Color.Parse("#C8E6FF") : fill;
                            actual[x] = bitmap.GetPixel((int)chromeOrigin.X + x, (int)chromeOrigin.Y + y);
                            expected[x] = new SKColor(color.R, color.G, color.B, color.A);
                        }

                        rows.Add((owner.Name!, chromeOrigin, y, actual, expected));
                    }
                }

                if (evidencePath is not null)
                {
                    File.WriteAllText(evidencePath + ".json", JsonSerializer.Serialize(new
                    {
                        test = TestContext.CurrentContext.Test.FullName,
                        theme = theme.ToString(),
                        captureMethod = "actualAvaloniaHeadlessFormBrowseToolbarFrame",
                        PixelSize = new { bitmap.Width, bitmap.Height },
                        rows = rows.Select(row => new
                        {
                            row.Name,
                            row.Origin,
                            width = row.Actual.Length,
                            row.Row,
                            actual = row.Actual.Select(color => color.ToString()).ToArray(),
                            expected = row.Expected.Select(color => color.ToString()).ToArray(),
                        }),
                        scope = "Source-backed checked chrome regression; not a new paired native or full-parity claim.",
                    }, new JsonSerializerOptions { WriteIndented = true }));
                }

                foreach ((string name, Avalonia.Point _, int row, SKColor[] actual, SKColor[] expected) in rows)
                {
                    actual.Should().Equal(expected,
                        $"{name} must paint original checked chrome at row {row} in {theme}, without a platform accent");
                }
            }
        }

        static Avalonia.Controls.Presenters.ContentPresenter GetPresenter(Control control)
            => control.GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ContentPresenter");

        static Color GetColor(IBrush? brush)
            => brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;

        static Color GetAmbientBackdrop(Control owner)
        {
            foreach (Control ancestor in owner.GetVisualAncestors().OfType<Control>())
            {
                IBrush? background = ancestor switch
                {
                    Border border => border.Background,
                    Panel panel => panel.Background,
                    Avalonia.Controls.Primitives.TemplatedControl templated => templated.Background,
                    _ => null,
                };
                if (background is null || background.Opacity == 0)
                {
                    continue;
                }

                Color color = GetColor(background);
                if (color.A == 0)
                {
                    continue;
                }

                background.Opacity.Should().Be(1, "this source backdrop is an opaque ancestor, not another state overlay");
                color.A.Should().Be(byte.MaxValue);
                return color;
            }

            throw new AssertionException("The actual toolbar must have an opaque background owner.");
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_should_focus_the_revision_list_after_loading_and_when_commanded()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());

        form.Show();
        TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
        await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");
        ListBox revisions = form.RevisionGrid._gridView;
        object? focused = TopLevel.GetTopLevel(revisions)?.FocusManager?.GetFocusedElement();
        revisions.IsKeyboardFocusWithin.Should().BeTrue($"the focused element was {focused}");

        // A long temporary repository path can legitimately push both editors into
        // source overflow. Exercise the visible focus route using owner preferred sizes.
        form.Width = form.ToolStripMain.PreferredSize.Width + form.ToolStripFilters.Strip.PreferredSize.Width + 100;
        form.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        ComboBox revisionFilter = form.ToolStripFilters.GetTestAccessor().tstxtRevisionFilter;
        form.ToolStripFilters.Strip.GetItemPlacement(revisionFilter).Should().Be(NativeToolStripItemPlacement.Main,
            "the actual source focus route does not open closed overflow controls");
        form.ToolStripFilters.SetFocus();
        revisionFilter.IsKeyboardFocusWithin.Should().BeTrue();

        form.ExecuteCommand(FormBrowse.Command.FocusRevisionGrid).Should().BeTrue();
        revisions.IsKeyboardFocusWithin.Should().BeTrue();
        revisionFilter.IsKeyboardFocusWithin.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_control_A_should_select_only_the_first_diff_group(bool focusFiles)
    {
        bool previousParents = AppSettings.ShowDiffForAllParents;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.ShowDiffForAllParents.Value = true;
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithMerge();
            ObjectId head = module.GetCurrentCheckout();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            try
            {
                RevisionGridControl grid = form.RevisionGrid;
                await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == head);
                Click(form, form.DiffTabPage, MouseButton.Left);
                FileStatusList files = form.revisionDiff.FileStatusList;
                TreeView tree = files.FindControl<TreeView>("tvDiffFiles")!;
                await WaitUntilAsync(() => files.GitItemStatuses.Count == 4 && tree.ItemCount == 2);
                form.UpdateLayout();
                Control target;
                if (focusFiles)
                {
                    TreeViewItem group = (TreeViewItem)tree.ContainerFromIndex(0)!;
                    TreeViewItem file = group.GetVisualDescendants().OfType<TreeViewItem>()
                        .First(item => item.DataContext is DiffTreeNode { Item: not null });
                    target = file.GetVisualDescendants().OfType<Control>().First(control => control.Name == "PART_HeaderPresenter");
                }
                else
                {
                    target = (ListBoxItem)grid._gridView.ContainerFromIndex(0)!;
                }

                Click(form, target, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                files.IsKeyboardFocusWithin.Should().Be(focusFiles);
                grid._gridView.IsKeyboardFocusWithin.Should().Be(!focusFiles);
                grid.GetSelectedRevisions().Should().ContainSingle().Which.ObjectId.Should().Be(head);

                form.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, keySymbol: "a");
                form.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, keySymbol: "a");
                Dispatcher.UIThread.RunJobs();

                grid.GetSelectedRevisions().Should().ContainSingle().Which.ObjectId.Should().Be(head);
                files.SelectedItems.Select(item => item.Item.Name).Should().BeEquivalentTo(["left-a.txt", "left-b.txt"]);
                files.IsKeyboardFocusWithin.Should().BeTrue();

                TextBox filter = files.GetTestAccessor().FilterComboBox.GetVisualDescendants().OfType<TextBox>().Single();
                Click(form, filter, MouseButton.Left);
                form.KeyTextInput("left");
                filter.Text.Should().Be("left");
                form.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, keySymbol: "a");
                form.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, keySymbol: "a");
                filter.SelectedText.Should().Be("left", "Ctrl+A in a text field must remain a text selection");
                filter.IsKeyboardFocusWithin.Should().BeTrue();
                grid.GetSelectedRevisions().Should().ContainSingle().Which.ObjectId.Should().Be(head);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.ShowDiffForAllParents.Value = previousParents;
            DiffListSortService.Instance.DiffListSorting = previousSort;
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_plain_R_should_open_the_real_reset_dialog_from_the_diff_file(bool treeMode)
    {
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            DiffListSortService.Instance.DiffListSorting = treeMode ? DiffListSortType.FilePath : DiffListSortType.FilePathFlat;
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second revision\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" }).Should().BeTrue();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == module.GetCurrentCheckout());
                Click(form, form.DiffTabPage, MouseButton.Left);
                FileStatusList files = form.revisionDiff.FileStatusList;
                await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "tracked.txt"
                    && form.fileViewer.TextEditor.Text.Contains("+second revision", StringComparison.Ordinal));
                form.UpdateLayout();
                Control target = (TreeViewItem)files.FindControl<TreeView>("tvDiffFiles")!.ContainerFromIndex(0)!;
                target.IsEffectivelyVisible.Should().BeTrue();
                Click(form, target, MouseButton.Left);
                files.IsKeyboardFocusWithin.Should().BeTrue();

                int openedCount = 0;
                Exception? observationFailure = null;
                using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<FormResetChanges>((dialog, _) =>
                {
                    openedCount++;
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            Click(dialog, dialog.FindControl<Button>("btnCancel")!, MouseButton.Left);
                        }
                        catch (Exception exception)
                        {
                            observationFailure = exception;
                            dialog.Close();
                        }
                    });
                });

                form.KeyPress(Key.R, RawInputModifiers.None, PhysicalKey.R, keySymbol: "r");
                form.KeyRelease(Key.R, RawInputModifiers.None, PhysicalKey.R, keySymbol: "r");
                Dispatcher.UIThread.RunJobs();

                observationFailure.Should().BeNull();
                openedCount.Should().Be(1, "the default BrowseDiff R shortcut must invoke the production reset confirmation");
                File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt")).Should().Be("second revision\n",
                    "the actual Cancel button must leave the working file unchanged");
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = previousSort;
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_default_artificial_commit_shortcut_should_use_the_live_staged_only_status()
    {
        bool previousArtificial = AppSettings.RevisionGraphShowArtificialCommits;
        bool previousStatus = AppSettings.ShowGitStatusForArtificialCommits;
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            AppSettings.ShowGitStatusForArtificialCommits.Value = true;
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "staged-only\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
            ObjectId head = module.GetCurrentCheckout();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            try
            {
                RevisionGridControl grid = form.RevisionGrid;
                ListBox revisions = grid._gridView;
                await WaitUntilAsync(() => revisions.ItemCount == 3
                    && grid.GetChangeCount(ObjectId.WorkTreeId) is { DataValid: true, HasChanges: false }
                    && grid.GetChangeCount(ObjectId.IndexId) is { DataValid: true, HasChanges: true });
                form.UpdateLayout();
                ListBoxItem headRow = (ListBoxItem)revisions.ContainerFromIndex(2)!;
                headRow.DataContext.Should().BeOfType<GitRevision>().Which.ObjectId.Should().Be(head);
                Point point = headRow.TranslatePoint(new Point(100, headRow.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, RawInputModifiers.None);
                form.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == head);

                int toggled = 0;
                grid.ToggledBetweenArtificialAndHeadCommits += (_, _) => toggled++;
                ObjectId[] expected = [ObjectId.IndexId, head, ObjectId.IndexId, head];
                foreach (ObjectId revision in expected)
                {
                    form.KeyPress(Key.OemBackslash, RawInputModifiers.Control, PhysicalKey.IntlBackslash, keySymbol: "<");
                    form.KeyRelease(Key.OemBackslash, RawInputModifiers.Control, PhysicalKey.IntlBackslash, keySymbol: "<");
                    await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == revision);
                    form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.DiffTabPage);
                    await WaitUntilAsync(() => form.revisionDiff.FileStatusList.IsKeyboardFocusWithin);
                    form.revisionDiff.FileStatusList.IsKeyboardFocusWithin.Should().BeTrue("the source toggle moves focus to the file list, where the next shortcut must still work");
                    grid.GetChangeCount(ObjectId.WorkTreeId)!.HasChanges.Should().BeFalse();
                    grid.GetChangeCount(ObjectId.IndexId)!.HasChanges.Should().BeTrue();
                }

                toggled.Should().Be(expected.Length);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = previousArtificial;
            AppSettings.ShowGitStatusForArtificialCommits.Value = previousStatus;
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_diff_groups_should_select_their_files_and_support_arrow_navigation()
    {
        bool previousParents = AppSettings.ShowDiffForAllParents;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.ShowDiffForAllParents.Value = true;
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithMerge();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == module.GetCurrentCheckout());
                Click(form, form.DiffTabPage, MouseButton.Left);
                FileStatusList files = form.revisionDiff.FileStatusList;
                TreeView tree = files.FindControl<TreeView>("tvDiffFiles")!;
                await WaitUntilAsync(() => files.GitItemStatuses.Count == 4 && tree.ItemCount == 2);
                for (int groupIndex = 0; groupIndex < 2; groupIndex++)
                {
                    form.UpdateLayout();
                    TreeViewItem group = (TreeViewItem)tree.ContainerFromIndex(groupIndex)!;
                    Control header = group.GetVisualDescendants().OfType<Control>()
                        .First(control => control.Name == "PART_HeaderPresenter"
                            && ReferenceEquals(control.GetVisualAncestors().OfType<TreeViewItem>().FirstOrDefault(), group));
                    Click(form, header, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    tree.SelectedItem.Should().BeSameAs(tree.Items[groupIndex]);
                    group.IsKeyboardFocusWithin.Should().BeTrue();
                    Control? focused = form.FocusManager!.GetFocusedElement() as Control;
                    TreeViewItem? focusedItem = focused as TreeViewItem
                        ?? focused?.GetVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();
                    focusedItem.Should().BeSameAs(group, "the focused header must belong to this group rather than a child file");
                    string prefix = groupIndex == 0 ? "left" : "right";
                    files.SelectedItems.Select(item => item.Item.Name).Should().BeEquivalentTo([$"{prefix}-a.txt", $"{prefix}-b.txt"]);
                    files.SelectedItem.Should().BeNull("a source group has descendants but is not itself a file");
                    files.HasSelection.Should().BeTrue();
                    files.SelectedFolder.Should().Be(RelativePath.From(string.Empty));
                    await WaitUntilAsync(() => form.fileViewer.TextEditor.Text.Contains("(2) /", StringComparison.Ordinal)
                        && form.fileViewer.TextEditor.Text.Contains($"{prefix}-a.txt", StringComparison.Ordinal)
                        && form.fileViewer.TextEditor.Text.Contains($"{prefix}-b.txt", StringComparison.Ordinal));

                    form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
                    form.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
                    await WaitUntilAsync(() => files.SelectedItem is not null);
                    files.SelectedItems.Should().ContainSingle().Which.Item.Name.Should().Be($"{prefix}-a.txt");
                    files.SelectedFolder.Should().BeNull("a file leaf is not a folder summary");

                    form.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, keySymbol: null);
                    form.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, keySymbol: null);
                    Dispatcher.UIThread.RunJobs();
                    tree.SelectedItem.Should().BeSameAs(tree.Items[groupIndex]);
                    files.SelectedItems.Select(item => item.Item.Name).Should().BeEquivalentTo([$"{prefix}-a.txt", $"{prefix}-b.txt"]);
                }

                Click(form, form.TreeTabPage, MouseButton.Left);
                Click(form, form.DiffTabPage, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                tree.SelectedItem.Should().BeSameAs(tree.Items[1], "returning to Diff must retain its selected group");
                files.HasSelection.Should().BeTrue();

                TreeViewItem firstGroup = (TreeViewItem)tree.ContainerFromIndex(0)!;
                Control firstHeader = firstGroup.GetVisualDescendants().OfType<Control>()
                    .First(control => control.Name == "PART_HeaderPresenter"
                        && ReferenceEquals(control.GetVisualAncestors().OfType<TreeViewItem>().FirstOrDefault(), firstGroup));
                Point point = firstHeader.TranslatePoint(new Point(firstHeader.Bounds.Width / 2, firstHeader.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, RawInputModifiers.Control);
                form.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
                form.MouseUp(point, MouseButton.Left, RawInputModifiers.Control);
                (tree.SelectedItems?.Count ?? 0).Should().Be(2);
                files.HasSelection.Should().BeTrue("logical group selections remain selections even without directly selected file leaves");
                files.SelectedFolder.Should().BeNull("the original summarizes a folder only when one node is selected");
                files.SelectedItems.Should().BeEmpty("multiple group tags are not direct file tags in the original");
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.ShowDiffForAllParents.Value = previousParents;
            DiffListSortService.Instance.DiffListSorting = previousSort;
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_revision_arrow_navigation_should_keep_focus_while_the_diff_loads()
    {
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            for (int index = 1; index <= 2; index++)
            {
                File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), $"revision-{index}\n");
                module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", $"revision-{index}" }).Should().BeTrue();
            }

            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            try
            {
                RevisionGridControl grid = form.RevisionGrid;
                ListBox revisions = grid._gridView;
                await WaitUntilAsync(() => revisions.ItemCount == 3);
                Click(form, form.TreeTabPage, MouseButton.Left);
                Click(form, form.DiffTabPage, MouseButton.Left);
                await WaitUntilAsync(() => form.fileViewer.TextEditor.Text.Contains("+revision-2", StringComparison.Ordinal));
                form.revisionDiff.FileStatusList.IsKeyboardFocusWithin.Should().BeTrue("a real Diff tab change should focus its file list");
                form.UpdateLayout();
                ListBoxItem row = (ListBoxItem)revisions.ContainerFromIndex(1)!;
                Point point = row.TranslatePoint(new Point(100, row.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, RawInputModifiers.None);
                form.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                await AssertDiffAndFocusAsync(1);

                foreach ((Key key, PhysicalKey physicalKey, int index) in new[]
                {
                    (Key.Up, PhysicalKey.ArrowUp, 0),
                    (Key.Down, PhysicalKey.ArrowDown, 1),
                    (Key.Down, PhysicalKey.ArrowDown, 2),
                    (Key.Up, PhysicalKey.ArrowUp, 1),
                })
                {
                    form.KeyPress(key, RawInputModifiers.None, physicalKey, keySymbol: null);
                    form.KeyRelease(key, RawInputModifiers.None, physicalKey, keySymbol: null);
                    await AssertDiffAndFocusAsync(index);
                }

                return;

                async Task AssertDiffAndFocusAsync(int index)
                {
                    GitRevision expected = (GitRevision)revisions.Items[index]!;
                    string text = index == 2 ? "content" : $"revision-{2 - index}";
                    await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == expected.ObjectId
                        && form.revisionDiff.FileStatusList.SelectedItem?.SecondRevision.ObjectId == expected.ObjectId
                        && (index == 2
                            ? form.fileViewer.TextEditor.Text == text
                            : form.fileViewer.TextEditor.Text.Contains("+" + text, StringComparison.Ordinal)));
                    revisions.IsKeyboardFocusWithin.Should().BeTrue("loading a diff must not move focus away from revision navigation");
                    form.revisionDiff.FileStatusList.IsKeyboardFocusWithin.Should().BeFalse();
                }
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    [TestCase(2)]
    [TestCase(3)]
    public async Task FormBrowse_control_click_revisions_should_display_the_actual_endpoint_diff(int selectedCount)
    {
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            ObjectId oldest = module.GetCurrentCheckout();
            for (int index = 1; index <= 2; index++)
            {
                File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), $"revision-{index}\n");
                module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", $"revision-{index}" }).Should().BeTrue();
            }

            ObjectId newest = module.GetCurrentCheckout();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            try
            {
                RevisionGridControl grid = form.RevisionGrid;
                await WaitUntilAsync(() => grid._gridView.ItemCount == 3);
                Click(form, form.DiffTabPage, MouseButton.Left);
                await WaitUntilAsync(() => form.revisionDiff.FileStatusList.SelectedItem?.SecondRevision.ObjectId == newest
                    && form.fileViewer.TextEditor.Text.Contains("+revision-2", StringComparison.Ordinal));

                ClickRow(2, RawInputModifiers.None);
                if (selectedCount == 3)
                {
                    ClickRow(1, RawInputModifiers.Control);
                }

                ClickRow(0, RawInputModifiers.Control);
                IReadOnlyList<GitRevision> selected = grid.GetSelectedRevisions();
                selected.Should().HaveCount(selectedCount);
                selected[0].ObjectId.Should().Be(newest);
                selected[^1].ObjectId.Should().Be(oldest);
                await WaitUntilAsync(() => form.revisionDiff.FileStatusList.SelectedItem?.FirstRevision?.ObjectId == oldest
                    && form.revisionDiff.FileStatusList.SelectedItem?.SecondRevision.ObjectId == newest
                    && form.fileViewer.TextEditor.Text.Contains("-content", StringComparison.Ordinal)
                    && form.fileViewer.TextEditor.Text.Contains("+revision-2", StringComparison.Ordinal));

                IReadOnlyList<FileStatusWithDescription> groups = (IReadOnlyList<FileStatusWithDescription>)typeof(FileStatusList)
                    .GetProperty("GitItemStatusesWithDescription", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(form.revisionDiff.FileStatusList)!;
                ObjectId[] expectedBases = selectedCount == 3 ? [oldest, module.RevParse("HEAD~1")] : [oldest];
                groups.Select(group => group.FirstRev!.ObjectId).Should().Equal(expectedBases);
                groups.Select(group => group.SecondRev.ObjectId).Should().OnlyContain(revision => revision == newest);
                form.revisionDiff.FileStatusList.GitItemStatuses.Should().HaveCount(selectedCount - 1)
                    .And.OnlyContain(item => item.Name == "tracked.txt");
                form.revisionDiff.FileStatusList.FirstGroupItems.Should().ContainSingle().Which.FirstRevision!.ObjectId.Should().Be(oldest);
                form.fileViewer.TextEditor.Text.Should().NotContain("-revision-1");

                void ClickRow(int index, RawInputModifiers modifiers)
                {
                    form.UpdateLayout();
                    ListBoxItem row = (ListBoxItem)grid._gridView.ContainerFromIndex(index)!;
                    Point point = row.TranslatePoint(new Point(100, row.Bounds.Height / 2), form)!.Value;
                    form.MouseMove(point, modifiers);
                    form.MouseDown(point, MouseButton.Left, modifiers);
                    form.MouseUp(point, MouseButton.Left, modifiers);
                    Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    public async Task Browse_compare_to_branch_should_discard_a_draft_and_open_the_chosen_range()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId common = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("checkout -q -b comparison-branch").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --allow-empty -q -m comparison").Should().BeTrue();
        ObjectId branch = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("checkout -q -b current-branch HEAD~1").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --allow-empty -q -m current").Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        FormDiff? comparison = null;
        Exception? failure = null;
        int opened = 0;
        using IDisposable diffs = Window.WindowOpenedEvent.AddClassHandler<FormDiff>((diff, _) => comparison = diff);
        using IDisposable pickers = Window.WindowOpenedEvent.AddClassHandler<FormCompareToBranch>((picker, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    opened++;
                    BranchSelector selector = picker.FindControl<BranchSelector>("branchSelector")!;
                    Click(picker, selector.FindControl<RadioButton>("LocalBranch")!, MouseButton.Left);
                    ComboBox branches = selector.FindControl<ComboBox>("Branches")!;
                    branches.Items.OfType<string>().Should().Contain("comparison-branch");
                    TextBox edit = branches.GetVisualDescendants().OfType<TextBox>().Single();
                    Click(picker, edit, MouseButton.Left);
                    picker.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    picker.KeyTextInput(opened == 1 ? "discard-me" : "comparison-branch");
                    if (opened == 1)
                    {
                        picker.PressKey(Key.Escape, PhysicalKey.Escape);
                    }
                    else
                    {
                        branches.Text.Should().Be("comparison-branch");
                        Click(picker, picker.FindControl<Button>("btnCompare")!, MouseButton.Left);
                        picker.BranchCommit.Should().Be(branch);
                    }

                    picker.IsVisible.Should().BeFalse();
                }
                catch (Exception ex)
                {
                    failure = ex;
                    picker.Close();
                }
            }));

        browse.Show();
        try
        {
            await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == head);
            browse.RevisionGrid.ExecuteCommand(RevisionGridControl.Command.CompareToBranch).Should().BeTrue();
            failure.Should().BeNull();
            opened.Should().Be(1);
            comparison.Should().BeNull();
            browse.RevisionGrid.ExecuteCommand(RevisionGridControl.Command.CompareToBranch).Should().BeTrue();
            failure.Should().BeNull();
            opened.Should().Be(2);
            comparison.Should().NotBeNull();
            comparison!.GetTestAccessor().FirstId.Should().Be(branch);
            comparison.GetTestAccessor().SecondId.Should().Be(head);
            CheckBox merge = comparison.FindControl<CheckBox>("ckCompareToMergeBase")!;
            merge.IsEnabled.Should().BeTrue();
            merge.Content!.ToString().Should().Contain(common.ToShortString());
        }
        finally
        {
            comparison?.Close();
            browse.Close();
        }
    }

    [AvaloniaTest]
    public async Task Browse_compare_to_branch_should_ignore_an_accepted_result_after_switching_repositories()
    {
        GitModule first = CreateRepositoryWithInitialCommit();
        first.GitExecutable.RunCommand("branch comparison-branch").Should().BeTrue();
        using GitModuleTestHelper replacement = new("comparison-new-repository");
        replacement.Module.GitExecutable.RunCommand("commit --allow-empty -m replacement").Should().BeTrue();
        using FormBrowse browse = new(new GitUICommands(_serviceContainer, first), new BrowseArguments());
        int comparisons = 0;
        int accepted = 0;
        Exception? failure = null;
        using IDisposable diffs = Window.WindowOpenedEvent.AddClassHandler<FormDiff>((diff, _) =>
        {
            comparisons++;
            Dispatcher.UIThread.Post(diff.Close);
        });
        using IDisposable branchPicker = Window.WindowOpenedEvent.AddClassHandler<FormCompareToBranch>((picker, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    BranchSelector selector = picker.FindControl<BranchSelector>("branchSelector")!;
                    selector.FindControl<RadioButton>("LocalBranch")!.IsChecked = true;
                    ComboBox branches = selector.FindControl<ComboBox>("Branches")!;
                    branches.SelectedItem = "comparison-branch";
                    browse.SetWorkingDir(replacement.Module.WorkingDir);
                    picker.FindControl<Button>("btnCompare")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    picker.BranchCommit.Should().Be(first.GetCurrentCheckout());
                    accepted++;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    if (picker.IsVisible)
                    {
                        picker.Close();
                    }
                }
            }));

        browse.Show();
        try
        {
            await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == first.GetCurrentCheckout());
            browse.RevisionGrid.ExecuteCommand(RevisionGridControl.Command.CompareToBranch).Should().BeTrue();
            await browse.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));

            failure.Should().BeNull();
            accepted.Should().Be(1);
            comparisons.Should().Be(0);
            browse.UICommands.Module.WorkingDir.Should().Be(replacement.Module.WorkingDir);
        }
        finally
        {
            browse.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_F5_should_reload_the_actual_graph_and_preserve_the_pointer_selection(bool multiple)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        for (int index = 0; index < 2; index++)
        {
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), $"\nrevision {index}");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", $"revision-{index}" }).Should().BeTrue();
        }

        GitUICommands commands = new(_serviceContainer, module);
        using FormBrowse form = new(commands, new BrowseArguments()) { Width = 1200, Height = 700 };
        RevisionGridControl grid = form.RevisionGrid;
        RevisionGraph graph = (RevisionGraph)typeof(RevisionGridControl).GetField("_revisionGraph", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grid)!;
        int loaded = 0;
        int notified = 0;
        grid.RevisionsLoaded += (_, _) => loaded++;
        commands.PostRepositoryChanged += (_, _) => notified++;
        form.Show();
        try
        {
            await WaitUntilAsync(() => loaded > 0 && grid._gridView.ItemCount == 3 && graph.GetCachedCount() == 3);
            ClickRow(2, RawInputModifiers.None);
            if (multiple)
            {
                ClickRow(0, RawInputModifiers.Control);
            }

            ObjectId[] selected = [.. grid.GetSelectedRevisions().Select(revision => revision.ObjectId)];
            selected.Should().HaveCount(multiple ? 2 : 1);
            SaveGraphFrame("initial");
            for (int refresh = 0; refresh < 2; refresh++)
            {
                int previousLoaded = loaded;
                int previousNotified = notified;

                form.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
                form.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
                Dispatcher.UIThread.RunJobs();

                notified.Should().Be(previousNotified + 1, "the original F5 shortcut broadcasts a repository refresh");
                await WaitUntilAsync(() => loaded > previousLoaded && graph.GetCachedCount() == 3);
                grid.GetSelectedRevisions().Select(revision => revision.ObjectId).Should().Equal(selected);
                SaveGraphFrame($"refresh-{refresh}");
            }
        }
        finally
        {
            form.Close();
        }

        void ClickRow(int index, RawInputModifiers modifiers)
        {
            form.UpdateLayout();
            ListBoxItem row = (ListBoxItem)grid._gridView.ContainerFromIndex(index)!;
            Point point = row.TranslatePoint(new Point(100, row.Bounds.Height / 2), form)!.Value;
            form.MouseMove(point, modifiers);
            form.MouseDown(point, MouseButton.Left, modifiers);
            form.MouseUp(point, MouseButton.Left, modifiers);
            Dispatcher.UIThread.RunJobs();
        }

        void SaveGraphFrame(string state)
        {
            form.UpdateLayout();
            Control[] cells = [.. grid.GetVisualDescendants().OfType<Control>().Where(control => control.Classes.Contains("revision-graph-cell") && control.IsEffectivelyVisible)];
            cells.Should().HaveCount(3);
            cells.Should().OnlyContain(cell => cell.Bounds.Width > 0 && cell.Bounds.Height > 0);
            graph.Count.Should().Be(3);
            graph.GetCachedCount().Should().Be(3);
            using WriteableBitmap? frame = form.CaptureRenderedFrame();
            frame.Should().NotBeNull();
            string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "TestResults", "Browse-refresh", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"Browse-F5-{multiple}-{state}.png");
            frame!.Save(path, PngBitmapEncoderOptions.Default);
            TestContext.AddTestAttachment(path, $"Browse graph after {state}");
        }
    }

    [AvaloniaTest]
    public async Task Browse_should_ignore_a_repository_notification_left_on_the_previous_subscription()
    {
        GitModule first = CreateRepositoryWithInitialCommit();
        first.GitExecutable.RunCommand("branch -M previous-notifier").Should().BeTrue();
        using GitModuleTestHelper replacement = new("new-notifier-repository");
        replacement.Module.GitExecutable.RunCommand("commit --allow-empty -m replacement").Should().BeTrue();
        replacement.Module.GitExecutable.RunCommand("branch -M active-notifier").Should().BeTrue();
        ObjectId wanted = replacement.Module.GetCurrentCheckout();
        GitUICommands commands = new(_serviceContainer, first);
        bool replaceOnNotification = false;
        FormBrowse? owner = null;
        commands.PostRepositoryChanged += (_, _) =>
        {
            if (replaceOnNotification)
            {
                replaceOnNotification = false;
                owner!.SetWorkingDir(replacement.Module.WorkingDir);
            }
        };

        using FormBrowse form = new(commands, new BrowseArguments());
        owner = form;
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == first.GetCurrentCheckout());
            List<string[]> receivedRefs = [];
            form.RevisionGrid.RevisionsLoading += (_, e) =>
                receivedRefs.Add([.. e.GetRefs(RefsFilter.Heads).Select(reference => reference.Name)]);
            replaceOnNotification = true;
            commands.RepoChangedNotifier.Notify();
            await WaitUntilAsync(() => !replaceOnNotification && form.RevisionGrid.SelectedRevision?.ObjectId == wanted);

            receivedRefs.Should().NotBeEmpty();
            receivedRefs.Should().OnlyContain(refs =>
                refs.Contains("active-notifier") && !refs.Contains("previous-notifier"));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_F5_should_refresh_the_dashboard_without_notifying_a_repository()
    {
        using GitModuleTestHelper recent = new("dashboard-refresh");
        await LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([]);
        await LocalRepositoryHistory.Manager.SaveFavouriteHistoryAsync([]);
        GitUICommands commands = new(_serviceContainer, new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory));
        using FormBrowse form = new(commands, new BrowseArguments());
        int clicked = 0;
        int notified = 0;
        form.refreshDashboardToolStripMenuItem.Click += (_, e) =>
        {
            if (ReferenceEquals(e.Source, form.refreshDashboardToolStripMenuItem))
            {
                clicked++;
            }
        };
        commands.PostRepositoryChanged += (_, _) => notified++;
        form.Show();
        try
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Dispatcher.UIThread.RunJobs();
            UserRepositoriesList list = form.GetLogicalDescendants().OfType<Dashboard>().Single().userRepositoriesList;
            list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Should().BeEmpty();
            await LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([new Repository(recent.Module.WorkingDir)]);

            form.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
            form.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            clicked.Should().Be(1);
            notified.Should().Be(0);
            list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Should().ContainSingle()
                .Which.Repository.Repo.Path.Should().Be(recent.Module.WorkingDir);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void QuickFetch_should_stop_when_the_before_fetch_script_cancels()
    {
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        scriptEvents.CancelledEvents.Add(ScriptEvent.BeforeFetch);
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());

        form.ExecuteCommand(FormBrowse.Command.QuickFetch).Should().BeTrue();

        scriptEvents.Events.Should().Equal(ScriptEvent.BeforeFetch);
    }

    [AvaloniaTest]
    public void AddNotes_should_ignore_a_missing_revision_selection()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());

        form.ExecuteCommand(FormBrowse.Command.AddNotes).Should().BeTrue();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_branch_selector_should_open_and_checkout_the_selected_branch()
    {
        bool originalAlwaysShowCheckout = AppSettings.AlwaysShowCheckoutBranchDlg;
        bool originalCheckForUncommittedChanges = AppSettings.CheckForUncommittedChangesInCheckoutBranch;
        bool originalCloseProcessDialog = AppSettings.CloseProcessDialog;
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" });
        try
        {
            AppSettings.AlwaysShowCheckoutBranchDlg.Value = false;
            AppSettings.CheckForUncommittedChangesInCheckoutBranch.Value = true;
            AppSettings.CloseProcessDialog.Value = true;
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");

            IconSplitButton branchSelector = form.FindControl<IconSplitButton>("branchSelect")!;
            Button[] templateButtons = branchSelector.GetVisualDescendants()
                .OfType<Button>()
                .Where(button => button.Name is "PART_PrimaryButton" or "PART_SecondaryButton")
                .ToArray();
            Button primaryButton = templateButtons.Single(button => button.Name == "PART_PrimaryButton");
            Button secondaryButton = templateButtons.Single(button => button.Name == "PART_SecondaryButton");
            MenuFlyout flyout = (MenuFlyout)branchSelector.Flyout!;

            Click(form, primaryButton, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            flyout.IsOpen.Should().BeTrue();
            MenuItem[] branchItems = flyout.Items.OfType<MenuItem>().Skip(1).ToArray();
            branchItems.Select(item => item.Header as string).Should().Contain("feature");
            branchItems.Should().OnlyContain(item => item.Icon is Image);
            MenuItem checkoutItem = flyout.Items.OfType<MenuItem>().First();
            checkoutItem.Width.Should().BeGreaterThan(200,
                "the branch menu must reserve the complete checkout shortcut column");
            checkoutItem.Width.Should().Be(279, "the Open Sans branch menu reserves the checkout shortcut at 96 DPI");

            flyout.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft,
                "WinForms aligns the branch menu with the selector's leading edge");

            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Click(form, secondaryButton, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            flyout.IsOpen.Should().BeTrue("the arrow retains Avalonia's native split-button behavior");
            MenuItem feature = flyout.Items
                .OfType<MenuItem>()
                .Single(item => item.Header as string == "feature");
            TopLevel popup = TopLevel.GetTopLevel(feature)
                ?? throw new InvalidOperationException("The branch flyout did not render.");
            Click(popup, feature, MouseButton.Left);
            flyout.IsOpen.Should().BeFalse();

            await WaitUntilAsync(() => module.GetSelectedBranch() == "feature");
            await WaitUntilAsync(() => branchSelector.Content as string == "feature");
        }
        finally
        {
            AppSettings.AlwaysShowCheckoutBranchDlg.Value = originalAlwaysShowCheckout;
            AppSettings.CheckForUncommittedChangesInCheckoutBranch.Value = originalCheckForUncommittedChanges;
            AppSettings.CloseProcessDialog.Value = originalCloseProcessDialog;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_branch_selector_should_discard_a_checkout_after_its_window_or_repository_changes(bool close)
    {
        AppSettings.AlwaysShowCheckoutBranchDlg.Value = false;
        AppSettings.CheckForUncommittedChangesInCheckoutBranch.Value = false;
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand("branch feature").Should().BeTrue();
        using GitModuleTestHelper replacement = new(nameof(FormBrowseTests));
        replacement.Module.GitExecutable.RunCommand("commit --allow-empty -m replacement").Should().BeTrue();
        replacement.Module.GitExecutable.RunCommand("branch feature").Should().BeTrue();
        string originalBranch = module.GetSelectedBranch();
        string replacementBranch = replacement.Module.GetSelectedBranch();

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        try
        {
            form.Show();
            ObjectId originalHead = module.GetCurrentCheckout();
            await WaitUntilAsync(() => form.RevisionGrid.GetRevision(originalHead) is not null);
            IconSplitButton branchSelector = form.FindControl<IconSplitButton>("branchSelect")!;
            MenuFlyout flyout = (MenuFlyout)branchSelector.Flyout!;
            branchSelector.ShowDropDown();
            Dispatcher.UIThread.RunJobs();
            flyout.IsOpen.Should().BeTrue();
            MenuItem feature = flyout.Items.OfType<MenuItem>().Single(item => item.Header as string == "feature");
            feature.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, feature));

            if (close)
            {
                form.Close();
            }
            else
            {
                form.SetWorkingDir(replacement.Module.WorkingDir);
                form.UICommands.Module.WorkingDir.Should().Be(replacement.Module.WorkingDir);
            }

            Dispatcher.UIThread.RunJobs();

            module.GetSelectedBranch().Should().Be(originalBranch);
            replacement.Module.GetSelectedBranch().Should().Be(replacementBranch);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_should_show_artificial_revisions_and_live_toolbar_status()
    {
        bool originalShowArtificial = AppSettings.RevisionGraphShowArtificialCommits;
        bool originalShowArtificialStatus = AppSettings.ShowGitStatusForArtificialCommits;
        bool originalShowToolbarStatus = AppSettings.ShowGitStatusInBrowseToolbar;
        bool originalShowAheadBehind = AppSettings.ShowAheadBehindData;
        string remoteDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.Remote-{Guid.NewGuid():N}");
        Directory.CreateDirectory(remoteDirectory);

        try
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            AppSettings.ShowGitStatusForArtificialCommits.Value = true;
            AppSettings.ShowGitStatusInBrowseToolbar.Value = true;
            AppSettings.ShowAheadBehindData.Value = true;

            GitModule module = CreateRepositoryWithInitialCommit();
            GitModule remote = new(
                _serviceContainer.GetRequiredService<IGitExecutorProvider>(),
                remoteDirectory);
            remote.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare" });
            module.GitExecutable.RunCommand(
                new GitArgumentBuilder("remote") { "add", "origin", remoteDirectory });
            module.GitExecutable.RunCommand(
                new GitArgumentBuilder("push") { "--quiet", "--set-upstream", "origin", "HEAD" });

            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second commit");
            module.GitExecutable.RunCommand(
                new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "unstaged");
            File.WriteAllText(Path.Combine(_workingDirectory, "staged.txt"), "staged");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "staged.txt" });

            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();

            TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            IconButton commitButton = form.FindControl<IconButton>("toolStripButtonCommit")!;
            ToolStripPushButton pushButton = form.FindControl<ToolStripPushButton>("toolStripButtonPush")!;

            await WaitUntilAsync(() =>
                loadingStatus.Text == "4 revisions"
                && commitButton.Content?.ToString() == "Commit (2)"
                && pushButton.GetTestAccessor().GetButtonText() == "1↑");
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            CaptureNode captureRoot = new AvaloniaControlTreeReader(form, 1)
                .ReadPrimary(form, new PixelSize(900, 600)).Root;
            Stack<CaptureNode> captureNodes = new([captureRoot]);
            CaptureNode? capturedPush = null;
            while (captureNodes.TryPop(out CaptureNode? node))
            {
                if (node.FieldName == "toolStripButtonPush")
                {
                    capturedPush = node;
                }

                foreach (CaptureNode child in node.Children)
                {
                    captureNodes.Push(child);
                }
            }

            capturedPush.Should().NotBeNull();
            capturedPush!.Text.Should().Be("1↑");

            double sourceCommitWidth = Math.Max(23,
                Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(commitButton, "Commit (2)").Width) + 20);
            commitButton.Width.Should().Be(sourceCommitWidth);
            commitButton.Width.Should().Be(Math.Ceiling(commitButton.Width));
            commitButton.Width.Should().Be(86);

            if (form.ToolStripMain.GetItemPlacement(commitButton) == NativeToolStripItemPlacement.Overflow)
            {
                form.ToolStripMain.ShowOverflow();
                Dispatcher.UIThread.RunJobs();
                commitButton.GetVisualParent().Should().BeSameAs(form.ToolStripMain.OverflowContent);
            }

            commitButton.Bounds.Width.Should().Be(sourceCommitWidth);
            form.ToolStripMain.CloseOverflow();
            form.RevisionGrid.ShowUncommittedChangesIfPossible.Should().BeTrue();
            form.RevisionGrid.GetChangeCount(ObjectId.WorkTreeId)!.Changed.Should().ContainSingle();
            form.RevisionGrid.GetChangeCount(ObjectId.IndexId)!.New.Should().ContainSingle();
            commitButton.Icon.Should().BeSameAs(Images.RepoStateMixed);
            form.RevisionGrid.GetVisualDescendants()
                .OfType<RevisionGridRefRenderer.RefLabelControl>()
                .Select(label => label.Label)
                .Should()
                .Contain([ResourceManager.TranslatedStrings.Workspace, ResourceManager.TranslatedStrings.Index]);
            RevisionGridTestSupport.Accessor revisionGrid = form.RevisionGrid.GetNativeTestAccessor();
            revisionGrid.HasGraphParent(ObjectId.WorkTreeId, ObjectId.IndexId).Should().BeTrue();
            revisionGrid.HasGraphParent(ObjectId.IndexId, module.GetCurrentCheckout()).Should().BeTrue();
        }
        finally
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = originalShowArtificial;
            AppSettings.ShowGitStatusForArtificialCommits.Value = originalShowArtificialStatus;
            AppSettings.ShowGitStatusInBrowseToolbar.Value = originalShowToolbarStatus;
            AppSettings.ShowAheadBehindData.Value = originalShowAheadBehind;
            TestDirectory.Delete(remoteDirectory);
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_should_reload_after_repository_changed_notification()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "content");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });

        GitUICommands commands = new(_serviceContainer, module);
        FormBrowse form = new(commands, new BrowseArguments());
        try
        {
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                ?? throw new InvalidOperationException("Revision grid was not created.");
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")
                ?? throw new InvalidOperationException("Revision loading status was not created.");

            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");

            RevisionGridRefRenderer.RefLabelControl currentBranch =
                revisionGrid.GetVisualDescendants()
                    .OfType<RevisionGridRefRenderer.RefLabelControl>()
                    .Single();
            currentBranch.Icon.Should().Be(RefLabelIcon.Head);
            currentBranch.FontWeight.Should().Be(Avalonia.Media.FontWeight.Bold);
            TextBlock currentCommitSubject = revisionGrid.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(textBlock => textBlock.Classes.Contains("revision-subject"));
            currentCommitSubject.FontWeight.Should().Be(Avalonia.Media.FontWeight.Bold);

            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "updated");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });
            ObjectId remoteCommit = module.GetCurrentCheckout();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("reset") { "--quiet", "--hard", "HEAD~" });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/origin/main", remoteCommit });

            bool reloadStarted = false;
            loadingStatus.PropertyChanged += (_, e) =>
                reloadStarted |= e.Property == TextBlock.TextProperty && loadingStatus.Text == "Loading";
            commands.RepoChangedNotifier.Notify();

            await WaitUntilAsync(() => reloadStarted && loadingStatus.Text == "2 revisions");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_should_load_stashes_into_the_left_panel_and_select_their_revision()
    {
        bool originalShowStashes = AppSettings.ShowStashes;
        bool originalShowStashTree = AppSettings.RepoObjectsTreeShowStashes;
        FormBrowse? form = null;
        try
        {
            AppSettings.ShowStashes.Value = true;
            AppSettings.RepoObjectsTreeShowStashes.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "stashed");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("stash") { "push", "-m", "older left panel".Quote() });
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "stashed again");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("stash") { "push", "-m", "latest left panel".Quote() });
            IReadOnlyCollection<GitRevision> stashes = new RevisionReader(module).GetStashes(CancellationToken.None);
            GitRevision olderStash = stashes.Last();
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            RepoObjectsTree repoObjectsTree = form.FindControl<RepoObjectsTree>("repoObjectsTree")!;
            RepoObjectsTree.TestAccessor accessor = repoObjectsTree.GetTestAccessor();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;

            await WaitUntilAsync(() => accessor.TreeView.Items.Count == 6);
            TreeViewItem stashRoot = accessor.TreeView.Items.Cast<TreeViewItem>().Last();
            await WaitUntilAsync(() => stashRoot.Items.Count == 2);
            TreeViewItem stashItem = stashRoot.Items.Cast<TreeViewItem>().Last();

            accessor.TreeView.SelectedItem = stashItem;

            await WaitUntilAsync(() => revisionGrid.SelectedRevision?.ObjectId == olderStash.ObjectId);
            repoObjectsTree.SelectedRevisionObjectId.Should().Be(olderStash.ObjectId);
            revisionGrid.SelectedRevision!.ReflogSelector.Should().Be("refs/stash@{1}");
            revisionGrid._gridView.Items
                .Cast<GitRevision>()
                .Select(revision => revision.ObjectId)
                .Should().OnlyHaveUniqueItems();
        }
        finally
        {
            form?.Close();
            AppSettings.ShowStashes.Value = originalShowStashes;
            AppSettings.RepoObjectsTreeShowStashes.Value = originalShowStashTree;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6h.3b.2b.2b.2b.4")]
    public async Task Revision_grid_should_publish_the_final_graph_order_with_stash_and_artificial_rows()
    {
        bool originalShowStashes = AppSettings.ShowStashes;
        bool originalShowArtificial = AppSettings.RevisionGraphShowArtificialCommits;
        FormBrowse? form = null;
        try
        {
            AppSettings.ShowStashes.Value = true;
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });
            ObjectId head = module.GetCurrentCheckout();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "stashed");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("stash") { "push", "-m", "row order".Quote() });
            ObjectId stash = module.RevParse("refs/stash");
            ObjectId stashIndex = module.RevParse("refs/stash^2");
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "working");

            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            RevisionGridControl revisionGrid = form.RevisionGrid;
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() => loadingStatus.Text == "6 revisions");
            ObjectId initial = module.RevParse("HEAD~1");
            ObjectId[] revisionOrder = [.. revisionGrid._gridView.Items
                .Cast<GitRevision>()
                .Select(revision => revision.ObjectId)];

            revisionOrder.Should().BeEquivalentTo([stash, stashIndex, ObjectId.WorkTreeId, ObjectId.IndexId, head, initial]);
            revisionOrder.Should().OnlyHaveUniqueItems();
            Array.IndexOf(revisionOrder, stash).Should().BeLessThan(Array.IndexOf(revisionOrder, stashIndex));
            int artificialIndex = Array.IndexOf(revisionOrder, ObjectId.WorkTreeId);
            revisionOrder.Skip(artificialIndex).Take(2).Should().Equal(ObjectId.WorkTreeId, ObjectId.IndexId);
            artificialIndex.Should().BeLessThan(Array.IndexOf(revisionOrder, head));

            revisionGrid.SetSelectedRevision(head).Should().BeTrue();
            ContextMenu contextMenu = revisionGrid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("Revision context menu was not created.");
            MenuItem deleteBranch = revisionGrid.FindControl<MenuItem>("deleteBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Delete-branch menu item was not created.");
            revisionGrid.OpenSelectedRevisionContextMenu(form);
            deleteBranch.IsVisible.Should().BeTrue();
            deleteBranch.IsEnabled.Should().BeFalse();
            deleteBranch.Bounds.Height.Should().BeGreaterThan(0);
            contextMenu.Close();
        }
        finally
        {
            form?.Close();
            AppSettings.ShowStashes.Value = originalShowStashes;
            AppSettings.RevisionGraphShowArtificialCommits.Value = originalShowArtificial;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_should_expose_loaded_worktrees_in_the_left_panel_and_toolbar()
    {
        bool originalShowWorktrees = AppSettings.RepoObjectsTreeShowWorktrees;
        string linkedPath = $"{_workingDirectory}-linked";
        FormBrowse? form = null;
        try
        {
            AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature_test" });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--quiet", linkedPath.Quote(), "feature_test" });
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            RepoObjectsTree repoObjectsTree = form.FindControl<RepoObjectsTree>("repoObjectsTree")!;
            RepoObjectsTree.TestAccessor accessor = repoObjectsTree.GetTestAccessor();
            IconSplitButton worktreeButton = form.GetTestAccessor().ToolStripWorktrees;

            await WaitUntilAsync(() => accessor.TreeView.Items.OfType<TreeViewItem>()
                .Any(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal) && item.Items.Count == 2));
            worktreeButton.IsVisible.Should().BeTrue();

            TreeViewItem root = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal));
            HeaderText(root).Should().Be("Worktrees");
            root.Items.Cast<TreeViewItem>().Should().HaveCount(2);

            MenuFlyout flyout = (MenuFlyout)worktreeButton.Flyout!;

            // Read the original image before the disabled menu template replaces it for painting.
            IImage? currentIcon = null;
            flyout.Opening += (_, _) => currentIcon = (flyout.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsChecked)?.Icon as Image)?.Source;
            flyout.ShowAt(worktreeButton);
            Dispatcher.UIThread.RunJobs();
            MenuItem[] worktreeItems = flyout.Items.OfType<MenuItem>().Take(2).ToArray();
            worktreeItems.Should().HaveCount(2);
            worktreeItems[0].IsChecked.Should().BeTrue();
            worktreeItems[0].IsEnabled.Should().BeFalse();
            currentIcon.Should().BeSameAs(Images.WorkTree);
            worktreeItems[1].Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(Images.WorkTree);
            worktreeItems[1].Header!.ToString().Should().Contain("feature__test");
            AccessText caption = worktreeItems[1].GetVisualDescendants().OfType<AccessText>().Single();
            caption.Measure(Avalonia.Size.Infinity);
            string rendered = string.Concat(caption.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .OfType<Avalonia.Media.TextFormatting.ShapedTextRun>().Select(run => run.Text.ToString()));
            rendered.Should().Contain("feature_test");
            worktreeItems[1].IsEnabled.Should().BeTrue();
            MenuItem[] commands = flyout.Items.OfType<MenuItem>().Skip(2).ToArray();
            commands.Select(item => item.Header!.ToString()).Should().Equal(
                GitUI.TranslatedStrings.CreateWorktree,
                GitUI.TranslatedStrings.PruneWorktrees,
                GitUI.TranslatedStrings.ManageWorktrees);
            commands[0].Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(Images.WorkTree);
            commands[1].Icon.Should().BeNull();
            commands[2].Icon.Should().BeNull();
            flyout.Hide();

            module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "remove", linkedPath.Quote() }).Should().BeTrue();
            flyout.ShowAt(worktreeButton);
            await WaitUntilAsync(() => flyout.Items.OfType<MenuItem>().Count() == 4);
            flyout.IsOpen.Should().BeTrue();
            flyout.Items.OfType<MenuItem>().First().IsChecked.Should().BeTrue();
            flyout.Hide();
        }
        finally
        {
            form?.Close();
            AppSettings.RepoObjectsTreeShowWorktrees.Value = originalShowWorktrees;
            TestDirectory.Delete(linkedPath);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_worktree_prune_should_refresh_the_list_without_broadcasting_a_repository_change()
    {
        using GitModuleTestHelper repository = new("worktree-prune");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "initial" }).Should().BeTrue();
        string linked = Path.Combine(repository.TemporaryPath, "missing checkout");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--quiet", "-b", "topic", "--", linked.Quote() }).Should().BeTrue();
        TestDirectory.Delete(linked);
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        GitUICommands commands = new(_serviceContainer, module);
        using FormBrowse form = new(commands, new BrowseArguments()) { Width = 1400 };
        form.Show();
        await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
        RepoObjectsTree.TestAccessor tree = form.repoObjectsTree.GetTestAccessor();
        await WaitUntilAsync(() => Checkouts().Any(worktree => worktree.Path == linked && worktree.IsDeleted));

        IconSplitButton button = form.GetTestAccessor().ToolStripWorktrees;
        Button arrow = button.GetVisualDescendants().OfType<Button>().Single(child => child.Name == "PART_SecondaryButton");
        MenuFlyout flyout = (MenuFlyout)button.Flyout!;
        Click(form, arrow, MouseButton.Left);
        await WaitUntilAsync(() => flyout.IsOpen);
        flyout.Items.OfType<MenuItem>().Single(item => item.Tag as string == linked).IsEnabled.Should().BeFalse();
        MenuItem prune = flyout.Items.OfType<MenuItem>().Single(item => item.Header?.ToString() == GitUI.TranslatedStrings.PruneWorktrees);
        bool reloaded = false;
        form.RevisionGrid.RevisionsLoaded += (_, _) => reloaded = true;
        int notifications = 0;
        commands.PostRepositoryChanged += (_, _) => notifications++;
        Click(TopLevel.GetTopLevel(prune)!, prune, MouseButton.Left);

        await WaitUntilAsync(() => reloaded && !flyout.IsOpen && Checkouts().Count() == 1);
        Checkouts().Single().IsMain.Should().BeTrue();
        module.GetWorktrees().Should().ContainSingle().Subject.IsMain.Should().BeTrue();
        notifications.Should().Be(0);

        Click(form, arrow, MouseButton.Left);
        flyout.IsOpen.Should().BeTrue();
        flyout.Items.OfType<MenuItem>().Where(item => item.Tag is string).Should().ContainSingle().Subject.IsChecked.Should().BeTrue();
        flyout.Hide();
        return;

        IEnumerable<GitWorktree> Checkouts()
            => tree.TreeView.Items.OfType<TreeViewItem>().Where(item => item.Tag is WorktreeTree)
                .SelectMany(root => root.Items.OfType<TreeViewItem>()).Select(item => item.Tag)
                .OfType<WorktreeNode>().Select(node => node.Worktree);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormBrowse_should_share_one_submodule_provider_between_its_surfaces_and_isolate_other_windows()
    {
        AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
        GitModule firstModule = CreateRepositoryWithInitialCommit();
        string secondPath = Path.Combine(_workingDirectory, "second repository");
        Directory.CreateDirectory(secondPath);
        GitModule secondModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), secondPath.EnsureTrailingPathSeparator());
        secondModule.GitExecutable.RunCommand("init --quiet").Should().BeTrue();
        List<ISubmoduleStatusProvider> providers = [];
        _serviceContainer.AddService<Func<ISubmoduleStatusProvider>>(() =>
        {
            ISubmoduleStatusProvider provider = Substitute.For<ISubmoduleStatusProvider>();
            providers.Add(provider);
            return provider;
        });

        using FormBrowse first = new(new GitUICommands(_serviceContainer, firstModule), new BrowseArguments());
        using FormBrowse second = new(new GitUICommands(_serviceContainer, secondModule), new BrowseArguments());
        first.Show();
        second.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            providers.Should().HaveCount(2);
            ISubmoduleStatusProvider firstProvider = providers[0];
            ISubmoduleStatusProvider secondProvider = providers[1];
            MenuFlyout firstFlyout = (MenuFlyout)first.FindControl<IconSplitButton>("toolStripButtonLevelUp")!.Flyout!;
            MenuFlyout secondFlyout = (MenuFlyout)second.FindControl<IconSplitButton>("toolStripButtonLevelUp")!.Flyout!;

            Publish(firstProvider, firstModule, "first-child");
            Publish(secondProvider, secondModule, "second-child");
            Dispatcher.UIThread.RunJobs();
            CheckSurfaces(first, firstFlyout, "first-child");
            CheckSurfaces(second, secondFlyout, "second-child");

            Publish(secondProvider, firstModule, "stale-child");
            Dispatcher.UIThread.RunJobs();
            CheckSurfaces(second, secondFlyout, "second-child");

            firstProvider.StatusUpdating += Raise.Event<EventHandler>(firstProvider, EventArgs.Empty);
            first.Close();
            Dispatcher.UIThread.RunJobs();
            firstProvider.Received(1).Dispose();
            secondProvider.DidNotReceive().Dispose();
            CheckSurfaces(first, firstFlyout, "first-child", checkTree: false);
            CheckSurfaces(second, secondFlyout, "second-child");
        }
        finally
        {
            first.Close();
            second.Close();
        }

        static void Publish(ISubmoduleStatusProvider provider, GitModule module, string name)
        {
            string childPath = Path.Combine(module.WorkingDir, name).EnsureTrailingPathSeparator();
            Directory.CreateDirectory(childPath);
            SubmoduleInfo child = new(name, childPath, bold: false);
            SubmoduleInfoResult result = new()
            {
                Module = module,
                TopProject = new SubmoduleInfo("top", module.WorkingDir, bold: true),
            };
            result.OurSubmodules.Add(child);
            result.AllSubmodules.Add(child);
            provider.StatusUpdated += Raise.Event<EventHandler<SubmoduleStatusEventArgs>>(
                provider, new SubmoduleStatusEventArgs(result, structureUpdated: true, CancellationToken.None));
        }

        static void CheckSurfaces(FormBrowse form, MenuFlyout flyout, string childName, bool checkTree = true)
        {
            flyout.Items.OfType<MenuItem>().Select(item => item.Header?.ToString()).Should().Contain(childName);
            if (checkTree)
            {
                RepoObjectsTreeTestExtensions.WaitForLoading(form.repoObjectsTree);
                form.repoObjectsTree.GetTestAccessor().TreeView.Items
                    .Cast<TreeViewItem>().Select(item => item.Tag).OfType<SubmoduleTree>().Single()
                    .DescendantsAndSelf().OfType<SubmoduleNode>()
                    .Should().ContainSingle(node => !node.IsCurrent && node.Info.Text == childName);
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [NonParallelizable]
    [TestCase(Key.F12, PhysicalKey.F12, WinFormsShims.Keys.F12)]
    [TestCase(Key.F5, PhysicalKey.F5, WinFormsShims.Keys.F5)]
    public void FormBrowse_should_publish_submodule_provider_updates_in_the_source_toolbar_menu(Key key, PhysicalKey physicalKey, WinFormsShims.Keys shortcut)
    {
        GetOpenCommandLog()?.Close();
        IHotkeySettingsManager hotkeys = _serviceContainer.GetRequiredService<IHotkeySettingsManager>();
        hotkeys.SaveSettings([new HotkeySettings(
            FormBrowse.HotkeySettingsName,
            new HotkeyCommand((int)FormBrowse.Command.GoToSubmodule, nameof(FormBrowse.Command.GoToSubmodule)) { KeyData = shortcut })]);
        GitModule module = CreateRepositoryWithInitialCommit();
        string childPath = Path.Combine(_workingDirectory, "child");
        Directory.CreateDirectory(childPath);
        ISubmoduleStatusProvider provider = Substitute.For<ISubmoduleStatusProvider>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
        commands.GetService(Arg.Any<Type>()).Returns(call =>
            call.Arg<Type>() == typeof(ISubmoduleStatusProvider)
                ? provider
                : _serviceContainer.GetService(call.Arg<Type>()));

        using FormBrowse form = new(commands, new BrowseArguments());
        form.Show();
        Dispatcher.UIThread.RunJobs();
        IconSplitButton levelUp = form.FindControl<IconSplitButton>("toolStripButtonLevelUp")!;
        MenuFlyout flyout = (MenuFlyout)levelUp.Flyout!;

        provider.StatusUpdating += Raise.Event<EventHandler>(provider, EventArgs.Empty);
        Dispatcher.UIThread.RunJobs();
        flyout.Items.OfType<MenuItem>().Should().ContainSingle()
            .Which.Should().Match<MenuItem>(item => item.Header!.ToString() == "Loading..." && item.IsEnabled);

        SubmoduleInfo top = new("top", module.WorkingDir, bold: true);
        SubmoduleInfo child = new("child", childPath.EnsureTrailingPathSeparator(), bold: false);
        SubmoduleInfoResult result = new()
        {
            Module = module,
            TopProject = top,
        };
        result.OurSubmodules.Add(child);
        result.AllSubmodules.Add(child);
        provider.StatusUpdated += Raise.Event<EventHandler<SubmoduleStatusEventArgs>>(
            provider,
            new SubmoduleStatusEventArgs(result, structureUpdated: true, CancellationToken.None));
        Dispatcher.UIThread.RunJobs();

        RepoObjectsTreeTestExtensions.WaitForLoading(form.repoObjectsTree);
        SubmoduleTree submoduleTree = form.repoObjectsTree.GetTestAccessor().TreeView.Items
            .Cast<TreeViewItem>()
            .Select(item => item.Tag)
            .OfType<SubmoduleTree>()
            .Single();
        SubmoduleNode childNode = submoduleTree.DescendantsAndSelf().OfType<SubmoduleNode>()
            .Should().ContainSingle(node => !node.IsCurrent)
            .Which;
        childNode.Info.Should().BeSameAs(child);
        childNode.Parent.Should().BeOfType<SubmoduleNode>(
            "a direct submodule must not be nested beneath a duplicate same-named folder");

        MenuItem[] menuItems = flyout.Items.OfType<MenuItem>().ToArray();
        menuItems.Select(item => item.Header!.ToString()).Should().Equal("child", "_Update all submodules");
        menuItems[0].Tag.Should().Be(child.Path);
        menuItems[0].Icon.Should().BeOfType<Image>();
        flyout.Items.OfType<Separator>().Should().ContainSingle();
        ToolTip.GetTip(levelUp).Should().Be(string.Empty);

        form.ExecuteCommand(FormBrowse.Command.GoToSubmodule).Should().BeTrue();
        flyout.IsOpen.Should().BeTrue();
        flyout.Hide();
        Dispatcher.UIThread.RunJobs();

        form.PressKey(key, physicalKey);
        Dispatcher.UIThread.RunJobs();
        try
        {
            flyout.IsOpen.Should().BeTrue("the configured command precedes the static menu accelerator");
            GetOpenCommandLog().Should().BeNull();
        }
        finally
        {
            GetOpenCommandLog()?.Close();
            flyout.Hide();
        }
    }

    [AvaloniaTest]
    public void FormBrowse_worktree_surfaces_should_reuse_the_existing_translation_keys()
    {
        FormBrowse form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        MenuItem maintenance = form.FindControl<MenuItem>("gitMaintenanceToolStripMenuItem")!;
        maintenance.Items.OfType<MenuItem>().Should().ContainSingle(item => item.Name == "recoverLostObjectsToolStripMenuItem");

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "manageWorktreeToolStripMenuItem", "Text", "Manage &worktrees...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "toolStripMenuItemReflog", "Text", "Show reflo&g...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "toolStripWorktrees", "ToolTipText", "Worktrees");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "toolStripButtonLevelUp", "ToolTipText", "Submodules");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "archiveToolStripMenuItem", "Text", "Archi&ve revision...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "gitMaintenanceToolStripMenuItem", "Text", "&Git maintenance");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "compressGitDatabaseToolStripMenuItem", "Text", "&Compress git database");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "recoverLostObjectsToolStripMenuItem", "Text", "&Recover lost objects...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "deleteIndexLockToolStripMenuItem", "Text", "&Delete index.lock");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "editLocalGitConfigToolStripMenuItem", "Text", "&Edit .git/config");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "repoSettingsToolStripMenuItem", "Text", "Rep&ository settings...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "editgitignoreToolStripMenuItem1", "Text", "Edit .git&ignore");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "editgitinfoexcludeToolStripMenuItem", "Text", "Edit .git/info/&exclude");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "editGitAttributesToolStripMenuItem", "Text", "Edit .git&attributes");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "editmailmapToolStripMenuItem", "Text", "Edit .&mailmap");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "menuitemSparse", "Text", "Sparse Wor&king Copy");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "closeToolStripMenuItem", "Text", "&Close (go to Dashboard)");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "refreshDashboardToolStripMenuItem", "Text", "&Refresh");
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void FormBrowse_and_RevisionGrid_should_preserve_source_control_identities_on_native_Avalonia_controls()
    {
        using FormBrowse form = new();

        form.FindControl<SourceControls.MenuStripEx>("mainMenuStrip").Should().NotBeNull();
        form.FindControl<SourceControls.ToolStripMenuItem>("repositoryToolStripMenuItem").Should().NotBeNull();
        form.FindControl<SourceControls.ToolStripContainer>("toolPanel").Should().NotBeNull();
        form.FindControl<SourceControls.SplitContainer>("RightSplitContainer").Should().NotBeNull();
        form.FindControl<SourceControls.SplitContainer>("RevisionsSplitContainer").Should().NotBeNull();
        form.FindControl<SourceControls.Panel>("RevisionGridContainer").Should().NotBeNull();
        form.FindControl<SourceControls.TabPage>("CommitInfoTabPage").Should().NotBeNull();
        form.FindControl<SourceControls.TabPage>("DiffTabPage").Should().NotBeNull();
        form.FindControl<SourceControls.TabPage>("TreeTabPage").Should().NotBeNull();
        form.FindControl<SourceControls.TabPage>("GpgInfoTabPage").Should().NotBeNull();
        form.RevisionGrid.FindControl<SourceControls.ContextMenuStrip>("mainContextMenu").Should().NotBeNull();
        form.RevisionGrid.FindControl<SourceControls.ToolStripMenuItem>("commitToolStripMenuItem").Should().NotBeNull();
        form.RevisionGrid.FindControl<SourceControls.ToolStripSeparator>("sepCommit").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormBrowse_repository_menu_should_match_the_current_supported_WinForms_inventory()
    {
        using FormBrowse form = new();

        string[] actualItems = form.repositoryToolStripMenuItem.Items
            .Select(item => item switch
            {
                Separator => "|",
                MenuItem menuItem => menuItem.Name ?? throw new InvalidOperationException("A repository menu item has no name."),
                _ => throw new InvalidOperationException($"Unexpected repository menu entry: {item?.GetType().Name}"),
            })
            .ToArray();
        actualItems.Should().Equal(
            "refreshToolStripMenuItem",
            "fileExplorerToolStripMenuItem",
            "|",
            "manageRemoteRepositoriesToolStripMenuItem1",
            "|",
            "manageSubmodulesToolStripMenuItem",
            "updateAllSubmodulesToolStripMenuItem",
            "synchronizeAllSubmodulesToolStripMenuItem",
            "|",
            "manageWorktreeToolStripMenuItem",
            "|",
            "editgitignoreToolStripMenuItem1",
            "editgitinfoexcludeToolStripMenuItem",
            "editGitAttributesToolStripMenuItem",
            "editmailmapToolStripMenuItem",
            "menuitemSparse",
            "|",
            "gitMaintenanceToolStripMenuItem",
            "repoSettingsToolStripMenuItem",
            "|",
            "closeToolStripMenuItem");

        KeyGesture fileExplorerShortcut = new(Key.O, KeyModifiers.Control | KeyModifiers.Shift);
        form.fileExplorerToolStripMenuItem.HotKey.Should().BeEquivalentTo(fileExplorerShortcut);
        form.fileExplorerToolStripMenuItem.InputGesture.Should().BeEquivalentTo(fileExplorerShortcut);

        MenuItem maintenance = form.gitMaintenanceToolStripMenuItem;
        maintenance.Items.OfType<MenuItem>().Select(item => item.Name).Should().Equal(
            "compressGitDatabaseToolStripMenuItem",
            "recoverLostObjectsToolStripMenuItem",
            "deleteIndexLockToolStripMenuItem",
            "editLocalGitConfigToolStripMenuItem");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FormBrowse_refresh_shortcut_should_follow_the_visible_repository_or_dashboard_menu()
    {
        GitModule repository = CreateRepositoryWithInitialCommit();
        using FormBrowse repositoryForm = new(new GitUICommands(_serviceContainer, repository), new BrowseArguments());

        repositoryForm.refreshToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.F5));
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(repositoryForm.refreshToolStripMenuItem).Should().Be("F5");
        repositoryForm.refreshDashboardToolStripMenuItem.InputGesture.Should().BeNull();
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(repositoryForm.refreshDashboardToolStripMenuItem).Should().BeNull();

        string nonRepositoryPath = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.Dashboard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(nonRepositoryPath);
        try
        {
            GitModule dashboard = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), nonRepositoryPath);
            using FormBrowse dashboardForm = new(new GitUICommands(_serviceContainer, dashboard), new BrowseArguments());

            dashboardForm.refreshToolStripMenuItem.InputGesture.Should().BeNull();
            WinFormsToolStripMenuSizer.GetShortcutDisplayString(dashboardForm.refreshToolStripMenuItem).Should().BeNull();
            dashboardForm.refreshDashboardToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.F5));
            WinFormsToolStripMenuSizer.GetShortcutDisplayString(dashboardForm.refreshDashboardToolStripMenuItem).Should().Be("F5");
        }
        finally
        {
            TestDirectory.Delete(nonRepositoryPath);
        }
    }

    [AvaloniaTest]
    public void FormBrowse_repository_menu_should_route_ported_dialog_commands_and_preserve_bare_repository_state()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare" });
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>())
            .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        using FormBrowse form = new(commands, new BrowseArguments());

        form.manageRemoteRepositoriesToolStripMenuItem1.IsEnabled.Should().BeTrue();
        form.menuitemSparse.IsEnabled.Should().BeTrue();
        form.manageSubmodulesToolStripMenuItem.IsEnabled.Should().BeFalse();
        form.updateAllSubmodulesToolStripMenuItem.IsEnabled.Should().BeFalse();
        form.synchronizeAllSubmodulesToolStripMenuItem.IsEnabled.Should().BeFalse();
        form.gitMaintenanceToolStripMenuItem.IsEnabled.Should().BeTrue();
        form.repoSettingsToolStripMenuItem.IsEnabled.Should().BeTrue();

        form.manageRemoteRepositoriesToolStripMenuItem1.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.manageSubmodulesToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.updateAllSubmodulesToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.synchronizeAllSubmodulesToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.recoverLostObjectsToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.repoSettingsToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.editgitignoreToolStripMenuItem1.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.editgitinfoexcludeToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.editGitAttributesToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.editmailmapToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.menuitemSparse.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        commands.Received(1).StartRemotesDialog(form);
        commands.Received(1).StartSubmodulesDialog(form);
        commands.Received(1).StartUpdateSubmodulesDialog(form);
        commands.Received(1).StartSyncSubmodulesDialog(form);
        commands.Received(1).StartVerifyDatabaseDialog(form);
        commands.Received(1).StartRepoSettingsDialog(form);
        commands.Received(1).StartEditGitIgnoreDialog(form, false);
        commands.Received(1).StartEditGitIgnoreDialog(form, true);
        commands.Received(1).StartEditGitAttributesDialog(form);
        commands.Received(1).StartMailMapDialog(form);
        commands.Received(1).StartSparseWorkingCopyDialog(form);
    }

    [AvaloniaTest]
    public void FormBrowse_start_tools_and_help_menus_should_match_the_current_supported_WinForms_inventory()
    {
        using FormBrowse form = new();

        GetItemNames(form.fileToolStripMenuItem).Should().Equal(
            "initNewRepositoryToolStripMenuItem",
            "openToolStripMenuItem",
            "tsmiFavouriteRepositories",
            "tsmiRecentRepositories",
            "|",
            "cloneToolStripMenuItem",
            "|",
            "exitToolStripMenuItem");
        GetItemNames(form.toolsToolStripMenuItem).Should().Equal(
            "gitBashToolStripMenuItem",
            "gitGUIToolStripMenuItem",
            "kGitToolStripMenuItem",
            "|",
            "PuTTYToolStripMenuItem",
            "|",
            "gitcommandLogToolStripMenuItem",
            "|",
            "settingsToolStripMenuItem");
        GetItemNames(form.helpToolStripMenuItem).Should().Equal(
            "userManualToolStripMenuItem",
            "changelogToolStripMenuItem",
            "|",
            "translateToolStripMenuItem",
            "|",
            "donateToolStripMenuItem",
            "tsmiTelemetryEnabled",
            "reportAnIssueToolStripMenuItem",
            "checkForUpdatesToolStripMenuItem",
            "aboutToolStripMenuItem");

        form.toolsToolStripMenuItem.GetTestAccessor().PuTTYMenuItem.IsVisible.Should().Be(OperatingSystem.IsWindows());

        return;

        static string[] GetItemNames(MenuItem parent)
            => parent.Items
                .Select(item => item switch
                {
                    Separator => "|",
                    MenuItem menuItem => menuItem.Name
                        ?? throw new InvalidOperationException($"A {parent.Name} child has no name."),
                    _ => throw new InvalidOperationException(
                        $"Unexpected {parent.Name} entry: {item?.GetType().Name}"),
                })
                .ToArray();
    }

    [AvaloniaTest]
    public void FormBrowse_start_tools_and_help_menus_should_preserve_translation_identities()
    {
        using FormBrowse form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "fileToolStripMenuItem", "Text", "&Start");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "initNewRepositoryToolStripMenuItem", "Text", "&Create new repository...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "openToolStripMenuItem", "Text", "&Open...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "cloneToolStripMenuItem", "Text", "C&lone repository...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "gitBashToolStripMenuItem", "Text", "Git &bash");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "gitGUIToolStripMenuItem", "Text", "Git &GUI");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "kGitToolStripMenuItem", "Text", "Git&K");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "PuTTYToolStripMenuItem", "Text", "&PuTTY");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "startAuthenticationAgentToolStripMenuItem", "Text", "Start authentication agent");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "generateOrImportKeyToolStripMenuItem", "Text", "Generate or import key");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "gitcommandLogToolStripMenuItem", "Text", "Git &command log");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "settingsToolStripMenuItem", "Text", "&Settings...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "userManualToolStripMenuItem", "Text", "User &manual");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "translateToolStripMenuItem", "Text", "&Translate");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "tsmiTelemetryEnabled", "Text", "&Yes, I allow telemetry");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "reportAnIssueToolStripMenuItem", "Text", "&Report an issue");
    }

    [AvaloniaTest]
    public void FormBrowse_start_tools_and_help_menu_roots_should_not_receive_the_host_title_translation()
    {
        using FormBrowse form = new();
        ITranslation translation = Substitute.For<ITranslation>();
        translation.TranslateItem(nameof(FormBrowse), "$this", "Text", Arg.Any<Func<string>>())
            .Returns("Git Extensions");
        translation.TranslateItem(nameof(FormBrowse), "fileToolStripMenuItem", "Text", Arg.Any<Func<string>>())
            .Returns("&Start translated");
        translation.TranslateItem(nameof(FormBrowse), "toolsToolStripMenuItem", "Text", Arg.Any<Func<string>>())
            .Returns("&Tools translated");
        translation.TranslateItem(nameof(FormBrowse), "helpToolStripMenuItem", "Text", Arg.Any<Func<string>>())
            .Returns("&Help translated");

        form.TranslateItems(translation);

        form.fileToolStripMenuItem.Header.Should().Be("_Start translated");
        form.toolsToolStripMenuItem.Header.Should().Be("_Tools translated");
        form.helpToolStripMenuItem.Header.Should().Be("_Help translated");
    }

    [AvaloniaTest]
    public void FormBrowse_start_tools_and_help_menus_should_route_commands_and_refresh_state()
    {
        bool isBare = false;
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.IsValidGitWorkingDir().Returns(false);
        module.IsBareRepository().Returns(_ => isBare);
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>())
            .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        using FormBrowse form = new(commands, new BrowseArguments());
        StartToolStripMenuItemTestSupport.Accessor start = form.fileToolStripMenuItem.GetTestAccessor();
        ToolsToolStripMenuItemTestSupport.Accessor tools = form.toolsToolStripMenuItem.GetTestAccessor();
        HelpToolStripMenuItemTestSupport.Accessor help = form.helpToolStripMenuItem.GetTestAccessor();

        start.InitNewRepositoryMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        start.CloneMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        tools.GitGuiMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        tools.GitKMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        tools.SettingsMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        help.TelemetryMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        commands.Received(1).StartInitializeDialog(
            null,
            null,
            Arg.Any<EventHandler<GitModuleEventArgs>>());
        commands.Received(1).StartCloneDialog(
            null,
            string.Empty,
            false,
            Arg.Any<EventHandler<GitModuleEventArgs>>());
        module.Received(1).RunGui();
        module.Received(1).RunGitK();
        commands.Received(1).StartSettingsDialog(null, null);
        commands.Received(1).StartGeneralSettingsDialog(null);

        form.toolsToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        tools.GitGuiMenuItem.IsEnabled.Should().BeTrue();
        isBare = true;
        form.toolsToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        tools.GitGuiMenuItem.IsEnabled.Should().BeFalse();

        bool? originalTelemetry = AppSettings.TelemetryEnabled;
        try
        {
            AppSettings.TelemetryEnabled.Value = true;
            form.helpToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            help.TelemetryMenuItem.IsChecked.Should().BeTrue();
        }
        finally
        {
            AppSettings.TelemetryEnabled.Value = originalTelemetry;
        }
    }

    [AvaloniaTest]
    public void FormBrowse_should_execute_the_git_command_log_shortcut_while_the_tools_menu_is_closed()
    {
        GetOpenCommandLog()?.Close();
        Dispatcher.UIThread.RunJobs();
        using FormBrowse form = new();
        KeyEventArgs keyEvent = new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.F12,
        };

        form.RaiseEvent(keyEvent);
        Dispatcher.UIThread.RunJobs();

        keyEvent.Handled.Should().BeTrue();
        FormGitCommandLog commandLog = GetOpenCommandLog()
            ?? throw new AssertionException("F12 did not open the Git command log.");
        commandLog.IsVisible.Should().BeTrue();
        form.toolsToolStripMenuItem.IsSubMenuOpen.Should().BeFalse();

        commandLog.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void FormBrowse_navigate_and_view_menus_should_match_the_supported_revision_grid_inventory()
    {
        using FormBrowse form = new();
        MenuItem navigate = GetMainMenuItem(form, "navigateToolStripMenuItem");
        MenuItem view = GetMainMenuItem(form, "viewToolStripMenuItem");

        form.mainMenuStrip.Items.OfType<MenuItem>().Select(item => item.Name).Should().Equal(
            "fileToolStripMenuItem",
            "dashboardToolStripMenuItem",
            "repositoryToolStripMenuItem",
            "navigateToolStripMenuItem",
            "viewToolStripMenuItem",
            "commandsToolStripMenuItem",
            "_repositoryHostsToolStripMenuItem",
            "pluginsToolStripMenuItem",
            "toolsToolStripMenuItem",
            "helpToolStripMenuItem");
        GetTaggedItemNames(navigate).Should().Equal(
            "ToggleBetweenArtificialAndHeadCommits",
            "GotoCurrentRevision",
            "GotoCommit",
            "|",
            "GotoChildCommit",
            "GotoParentCommit",
            "GotoFirstParentCommit",
            "GotoLastParentCommit",
            "GotoMergeBaseCommit",
            "|",
            "NavigateBackward",
            "NavigateForward",
            "|",
            "QuickSearch",
            "PrevQuickSearch",
            "NextQuickSearch");
        GetTaggedItemNames(view).Should().Equal(
            "BranchesToolStripMenuItem",
            "ShowAllBranches",
            "ShowCurrentBranchOnly",
            "ShowFilteredBranches",
            "ShowReflogReferences",
            "|",
            "filterToolStripMenuItem",
            "|",
            "drawNonrelativesGrayToolStripMenuItem",
            "HighlightSelectedBranch",
            "|",
            "CommitsToolStripMenuItem",
            "ShowArtificialCommits",
            "ShowStashes",
            "showGitNotesToolStripMenuItem",
            "ShowSessionRefs",
            "|",
            "Grid_labelsToolStripMenuItem",
            "ShowRemoteBranches",
            "showTagsToolStripMenuItem",
            "ShowSuperprojectTags",
            "ShowSuperprojectRemoteBranches",
            "ShowSuperprojectBranches",
            "|",
            "Grid_infoToolStripMenuItem",
            "showBuildStatusIconToolStripMenuItem",
            "showBuildStatusTextToolStripMenuItem",
            "showCommitMessageBodyToolStripMenuItem",
            "showAuthorDateToolStripMenuItem",
            "showRelativeDateToolStripMenuItem",
            "|",
            "ColumnsToolStripMenuItem",
            "showRevisionGraphColumnToolStripMenuItem",
            "showGitNotesColumnToolStripMenuItem",
            "showAuthorAvatarColumnToolStripMenuItem",
            "showAuthorNameColumnToolStripMenuItem",
            "showDateColumnToolStripMenuItem",
            "showIdColumnToolStripMenuItem",
            "|",
            "SortingToolStripMenuItem",
            "AuthorDateSort",
            "TopoOrder",
            "|",
            "Settings_persistenceToolStripMenuItem",
            "SaveAsDefault",
            "|",
            "toolbarsMenuItem");

        foreach (string captionTag in new[]
        {
            "BranchesToolStripMenuItem",
            "CommitsToolStripMenuItem",
            "Grid_labelsToolStripMenuItem",
            "Grid_infoToolStripMenuItem",
            "ColumnsToolStripMenuItem",
            "SortingToolStripMenuItem",
            "Settings_persistenceToolStripMenuItem",
        })
        {
            MenuItem caption = GetTaggedMenuItem(view, captionTag);
            caption.IsEnabled.Should().BeFalse();
            caption.IsHitTestVisible.Should().BeFalse();
            caption.Classes.Should().Contain("gitextensions-menu-caption");
        }

        MenuItem toolbars = GetTaggedMenuItem(view, "toolbarsMenuItem");
        toolbars.Items.OfType<MenuItem>().Select(item => item.Header).Should().Equal("Standard", "Filters", "Scripts");
        MenuItem[] toolbarItems = [.. toolbars.Items.OfType<MenuItem>()];
        toolbarItems[0].Items.Should().HaveCount(25);
        toolbarItems[1].Items.Should().HaveCount(7);
        toolbarItems[2].Items.Should().BeEmpty();
        MenuItem scripts = toolbars.Items.OfType<MenuItem>().Last();
        NativeToolStrip scriptsToolbar = form.FindControl<NativeToolStrip>("ToolStripScripts")!;
        scriptsToolbar.IsVisible.Should().BeTrue();
        scripts.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        scriptsToolbar.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormBrowse_navigate_and_view_menus_should_preserve_translation_ownership()
    {
        using FormBrowse form = new();
        ITranslation translation = Substitute.For<ITranslation>();
        translation.TranslateItem(
                nameof(FormBrowse),
                "navigateToolStripMenuItem",
                "Text",
                Arg.Any<Func<string?>>())
            .Returns("&Navigate translated");
        translation.TranslateItem(
                "RevisionGrid",
                "ShowRemoteBranches",
                "Text",
                Arg.Any<Func<string?>>())
            .Returns("Translated remote &branches");

        form.RevisionGrid.AddTranslationItems(translation);
        form.AddTranslationItems(translation);
        form.RevisionGrid.TranslateItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse), "navigateToolStripMenuItem", "Text", "&Navigate");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse), "viewToolStripMenuItem", "Text", "&View");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse), "toolbarsMenuItem", "Text", "Toolbars");
        translation.Received(1).AddTranslationItem(
            "RevisionGrid", "BranchesToolStripMenuItem", "Text", "Branches");
        translation.Received(1).AddTranslationItem(
            "RevisionGrid", "ShowRemoteBranches", "Text", "Show remote &branches");
        translation.DidNotReceive().AddTranslationItem(
            nameof(FormBrowse), "ShowRemoteBranches", "Text", Arg.Any<string>());

        MenuItem navigate = GetMainMenuItem(form, "navigateToolStripMenuItem");
        MenuItem view = GetMainMenuItem(form, "viewToolStripMenuItem");
        navigate.Header.Should().Be("_Navigate translated");
        GetTaggedMenuItem(view, "ShowRemoteBranches").Header.Should().Be("Translated remote _branches");
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void FormBrowse_view_menu_should_share_revision_grid_command_state_and_routing()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.IsValidGitWorkingDir().Returns(true);
        GitModuleTestStub.ConfigureEmptyRepositoryReads(module);
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>())
            .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        bool originalShowRemoteBranches = AppSettings.ShowRemoteBranches;
        try
        {
            AppSettings.ShowRemoteBranches.Value = false;
            using FormBrowse form = new(commands, new BrowseArguments());
            MenuItem view = GetMainMenuItem(form, "viewToolStripMenuItem");
            MenuItem mainRemote = GetTaggedMenuItem(view, "ShowRemoteBranches");
            MenuItem contextRemote = GetTaggedMenuItem(form.RevisionGrid.ViewMenuItem, "ShowRemoteBranches");

            view.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            mainRemote.IsChecked.Should().BeFalse();
            contextRemote.IsChecked.Should().BeFalse();
            mainRemote.InputGesture.Should().Be(new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Shift));

            mainRemote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            AppSettings.ShowRemoteBranches.Value.Should().BeTrue();
            mainRemote.IsChecked.Should().BeTrue();
            contextRemote.IsChecked.Should().BeTrue();

            AppSettings.ShowRemoteBranches.Value = false;
            view.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            mainRemote.IsChecked.Should().BeFalse();
            contextRemote.IsChecked.Should().BeFalse();
        }
        finally
        {
            AppSettings.ShowRemoteBranches.Value = originalShowRemoteBranches;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_navigate_menu_should_route_through_the_revision_grid_selection()
    {
        bool originalShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;
        bool originalShowGitStatus = AppSettings.ShowGitStatusForArtificialCommits;
        try
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            // This fixture tests navigation, not the asynchronously populated change-count
            // filter. A saved status setting must not skip its artificial destination.
            AppSettings.ShowGitStatusForArtificialCommits.Value = false;
            GitModule module = CreateRepositoryWithInitialCommit();
            ObjectId head = module.GetCurrentCheckout();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "dirty");
            ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.RepoChangedNotifier.Returns(notifier);
            commands.GetService(Arg.Any<Type>())
                .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
            commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
            using FormBrowse form = new(commands, new BrowseArguments());
            form.Show();
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head
                && form.RevisionGrid._gridView.Items.OfType<GitRevision>()
                    .Any(revision => revision.ObjectId == ObjectId.WorkTreeId));

            // The source starts on HEAD; explicitly establish the artificial-row navigation precondition.
            form.RevisionGrid.SetSelectedRevision(ObjectId.WorkTreeId).Should().BeTrue();
            form.RevisionGrid.SelectedRevision!.IsArtificial.Should().BeTrue();

            MenuItem navigate = GetMainMenuItem(form, "navigateToolStripMenuItem");
            MenuItem goToCurrent = GetTaggedMenuItem(navigate, "GotoCurrentRevision");
            MenuItem toggleArtificial = GetTaggedMenuItem(navigate, "ToggleBetweenArtificialAndHeadCommits");
            navigate.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            goToCurrent.IsEnabled.Should().BeTrue();

            goToCurrent.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            form.RevisionGrid.SelectedRevision!.ObjectId.Should().Be(module.GetCurrentCheckout());

            navigate.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            toggleArtificial.IsEnabled.Should().BeTrue();
            toggleArtificial.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            form.RevisionGrid.SelectedRevision!.IsArtificial.Should().BeTrue();
        }
        finally
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = originalShowArtificialCommits;
            AppSettings.ShowGitStatusForArtificialCommits.Value = originalShowGitStatus;
        }
    }

    [AvaloniaTest]
    public void FormBrowse_commands_menu_should_match_the_current_supported_WinForms_inventory()
    {
        using FormBrowse form = new();

        string[] actualItems = form.commandsToolStripMenuItem.Items
            .Select(item => item switch
            {
                Separator => "|",
                MenuItem menuItem => menuItem.Name ?? throw new InvalidOperationException("A Commands menu item has no name."),
                _ => throw new InvalidOperationException($"Unexpected Commands menu entry: {item?.GetType().Name}"),
            })
            .ToArray();
        actualItems.Should().Equal(
            "commitToolStripMenuItem",
            "undoLastCommitToolStripMenuItem",
            "pullToolStripMenuItem",
            "pushToolStripMenuItem",
            "|",
            "stashToolStripMenuItem",
            "resetToolStripMenuItem",
            "cleanupToolStripMenuItem",
            "|",
            "branchToolStripMenuItem",
            "deleteBranchToolStripMenuItem",
            "checkoutBranchToolStripMenuItem",
            "mergeBranchToolStripMenuItem",
            "rebaseToolStripMenuItem",
            "runMergetoolToolStripMenuItem",
            "|",
            "tagToolStripMenuItem",
            "deleteTagToolStripMenuItem",
            "|",
            "cherryPickToolStripMenuItem",
            "archiveToolStripMenuItem",
            "checkoutToolStripMenuItem",
            "bisectToolStripMenuItem",
            "toolStripMenuItemReflog",
            "|",
            "formatPatchToolStripMenuItem",
            "applyPatchToolStripMenuItem",
            "patchToolStripMenuItem");

        MenuFlyout pullFlyout = (MenuFlyout)form.toolStripButtonPull.Flyout!;
        pullFlyout.Items.Should().Contain(form.fetchAllToolStripMenuItem);
    }

    [AvaloniaTest]
    public void FormBrowse_pull_toolbar_shortcuts_should_preserve_the_original_action_order()
    {
        using FormBrowse form = new();

        string[] shortcutNames = form.ToolStripMain.Children
            .OfType<IconButton>()
            .Where(button => button.Name?.StartsWith(FormBrowse.FetchPullToolbarShortcutsPrefix, StringComparison.Ordinal) is true)
            .Select(button => button.Name!)
            .ToArray();

        shortcutNames.Should().Equal(
            "pull_shortcut_fetchToolStripMenuItem",
            "pull_shortcut_fetchAllToolStripMenuItem",
            "pull_shortcut_fetchPruneAllToolStripMenuItem",
            "pull_shortcut_mergeToolStripMenuItem",
            "pull_shortcut_rebaseToolStripMenuItem1",
            "pull_shortcut_pullToolStripMenuItem1");
        MenuItem[] defaultPullItems = form.setDefaultPullButtonActionToolStripMenuItem.Items
            .OfType<MenuItem>()
            .ToArray();
        defaultPullItems.Select(item => item.Name).Should().Equal(
            "pullToolStripMenuItem1SetDefault",
            "mergeToolStripMenuItemSetDefault",
            "rebaseToolStripMenuItem1SetDefault",
            "fetchToolStripMenuItemSetDefault",
            "fetchAllToolStripMenuItemSetDefault",
            "fetchPruneAllToolStripMenuItemSetDefault");
        defaultPullItems.Select(item => item.Tag).Should().Equal(
            GitPullAction.None,
            GitPullAction.Merge,
            GitPullAction.Rebase,
            GitPullAction.Fetch,
            GitPullAction.FetchAll,
            GitPullAction.FetchPruneAll);
    }

    [AvaloniaTest]
    public void FormBrowse_commands_menu_should_preserve_translation_identities()
    {
        using FormBrowse form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "undoLastCommitToolStripMenuItem", "Text", "&Undo last commit...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "pushToolStripMenuItem", "Text", "&Push...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "resetToolStripMenuItem", "Text", "&Reset changes...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "runMergetoolToolStripMenuItem", "Text", "&Solve merge conflicts...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "cherryPickToolStripMenuItem", "Text", "Cherr&y pick...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "cleanupToolStripMenuItem", "Text", "Clean &working directory...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "checkoutToolStripMenuItem", "Text", "Check&out revision...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "bisectToolStripMenuItem", "Text", "B&isect...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "formatPatchToolStripMenuItem", "Text", "&Format patch...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "applyPatchToolStripMenuItem", "Text", "&Apply patch...");
        translation.Received(1).AddTranslationItem(nameof(FormBrowse), "fetchAllToolStripMenuItem", "Text", "Fetch &all");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task WorkspaceTab_signature_should_return_to_the_commit_page_when_an_artificial_revision_hides_it()
    {
        AppSettings.ShowGpgInformation.Value = true;
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(module.WorkingDir, "tracked.txt"), "working tree change\n");
        GitUICommands commands = new(_serviceContainer, module);

        using (FormBrowse form = Open())
        {
            try
            {
                await SelectRevisionAsync(form, head);
                form.CommitInfoTabControl.Items.Should().Contain(form.GpgInfoTabPage);
                await SelectGpgWithKeyboardAsync(form);

                await SelectRevisionAsync(form, ObjectId.WorkTreeId);
                await WaitUntilAsync(() => !form.CommitInfoTabControl.Items.Contains(form.GpgInfoTabPage));
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.CommitInfoTabPage);
                form.RevisionGrid._gridView.IsKeyboardFocusWithin.Should().BeTrue();
                form.revisionGpgInfo1.IsKeyboardFocusWithin.Should().BeFalse();
                form.PressKey(Key.D5, PhysicalKey.Digit5, RawInputModifiers.Control);
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.CommitInfoTabPage);
            }
            finally
            {
                form.Close();
            }
        }

        using FormBrowse reopened = Open();
        try
        {
            await SelectRevisionAsync(reopened, head);
            reopened.CommitInfoTabControl.Items.Should().Contain(reopened.GpgInfoTabPage);
            reopened.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(head);
            await SelectGpgWithKeyboardAsync(reopened);
        }
        finally
        {
            reopened.Close();
        }

        FormBrowse Open()
        {
            FormBrowse form = new(commands, new BrowseArguments()) { Width = 850, Height = 720 };
            form.Show();
            return form;
        }

        async Task SelectGpgWithKeyboardAsync(FormBrowse form)
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() =>
            {
                using IDisposable? frame = form.CaptureRenderedFrame();
                return form.RevisionGrid.SelectedRevision?.ObjectId == head
                    && form.GpgInfoTabPage.IsEffectivelyVisible
                    && form.RevisionGrid._gridView.IsKeyboardFocusWithin;
            }, () => "the loaded Browse should show the signature tab and focus the selected revision");
            form.PressKey(Key.D5, PhysicalKey.Digit5, RawInputModifiers.Control);
            await WaitUntilAsync(
                () => form.CommitInfoTabControl.SelectedItem == form.GpgInfoTabPage && form.revisionGpgInfo1.IsKeyboardFocusWithin,
                () => $"Ctrl+5 should select and focus the GPG page. Selected tab {((Control?)form.CommitInfoTabControl.SelectedItem)?.Name}, focused control {(form.FocusManager?.GetFocusedElement() as Control)?.Name}, GPG visible {form.revisionGpgInfo1.IsEffectivelyVisible}");
        }

        async Task SelectRevisionAsync(FormBrowse form, ObjectId id)
        {
            ListBox grid = form.RevisionGrid._gridView;
            await WaitUntilAsync(() => grid.Items.OfType<GitRevision>().Any(revision => revision.ObjectId == id));
            GitRevision revision = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == id);
            grid.ScrollIntoView(revision);
            Point hit = default;
            await WaitUntilAsync(() =>
            {
                using IDisposable? frame = form.CaptureRenderedFrame();
                return grid.ContainerFromItem(revision) is { IsEffectivelyVisible: true } row
                    && row.TranslatePoint(new Point(20, row.Bounds.Height / 2), form) is Point point
                    && form.InputHitTest(hit = point) is Visual target
                    && (ReferenceEquals(target, row) || row.IsVisualAncestorOf(target));
            });
            form.MouseDown(hit, MouseButton.Left);
            form.MouseUp(hit, MouseButton.Left);
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == id && grid.IsKeyboardFocusWithin);
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_commands_menu_should_route_functional_commands_and_update_selection_state()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>())
            .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        using FormBrowse form = new(commands, new BrowseArguments());

        form.Show();
        TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
        await WaitUntilAsync(() => loadingStatus.Text == "1 revisions" && form.RevisionGrid.SelectedRevision is not null);
        form.commandsToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

        form.commitToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.Space, KeyModifiers.Control));
        form.pullToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.Down, KeyModifiers.Control));
        form.pushToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.Up, KeyModifiers.Control));
        form.branchToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.B, KeyModifiers.Control));
        form.checkoutBranchToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.OemPeriod, KeyModifiers.Control));
        form.mergeBranchToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.M, KeyModifiers.Control));
        form.rebaseToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.E, KeyModifiers.Control | KeyModifiers.Shift));
        form.tagToolStripMenuItem.InputGesture.Should().Be(new KeyGesture(Key.T, KeyModifiers.Control));

        new[]
        {
            form.commitToolStripMenuItem,
            form.undoLastCommitToolStripMenuItem,
            form.pushToolStripMenuItem,
            form.resetToolStripMenuItem,
            form.cleanupToolStripMenuItem,
            form.branchToolStripMenuItem,
            form.deleteBranchToolStripMenuItem,
            form.checkoutBranchToolStripMenuItem,
            form.mergeBranchToolStripMenuItem,
            form.rebaseToolStripMenuItem,
            form.runMergetoolToolStripMenuItem,
            form.tagToolStripMenuItem,
            form.deleteTagToolStripMenuItem,
            form.cherryPickToolStripMenuItem,
            form.archiveToolStripMenuItem,
            form.checkoutToolStripMenuItem,
            form.bisectToolStripMenuItem,
            form.toolStripMenuItemReflog,
            form.formatPatchToolStripMenuItem,
            form.applyPatchToolStripMenuItem,
        }.Should().OnlyContain(item => item.IsEnabled);

        form.pushToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.resetToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.runMergetoolToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.cherryPickToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.cleanupToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.checkoutToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.formatPatchToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        form.applyPatchToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        commands.Received(1).StartPushDialog(form, pushOnShow: false);
        commands.Received(1).StartResetChangesDialog(
            form,
            Arg.Any<IReadOnlyCollection<GitItemStatus>>(),
            onlyWorkTree: false);
        commands.Received(1).StartResolveConflictsDialog(form, offerCommit: true);
        commands.Received(1).StartCherryPickDialog(
            form,
            Arg.Is<IEnumerable<GitRevision>>(revisions => revisions.Single().ObjectId == module.GetCurrentCheckout()));
        commands.Received(1).StartCleanupRepositoryDialog(form);
        commands.Received(1).StartCheckoutRevisionDialog(form);
        commands.Received(1).StartFormatPatchDialog(form);
        commands.Received(1).StartApplyPatchDialog(form, patchFile: null);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FormBrowse_commands_menu_should_follow_invalid_and_bare_repository_state()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>())
            .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        using (FormBrowse invalidForm = new(commands, new BrowseArguments()))
        {
            invalidForm.repositoryToolStripMenuItem.IsVisible.Should().BeFalse();
            invalidForm.commandsToolStripMenuItem.IsVisible.Should().BeFalse();
            invalidForm.FindControl<IconSplitButton>("toolStripButtonLevelUp")!.IsEnabled.Should().BeTrue(
                "WinForms enables navigation whenever a non-empty working directory exists");
            invalidForm.checkoutBranchToolStripMenuItem.IsEnabled.Should().BeFalse();
            invalidForm.cleanupToolStripMenuItem.IsEnabled.Should().BeFalse();
            invalidForm.applyPatchToolStripMenuItem.IsEnabled.Should().BeFalse();
            invalidForm.FindControl<Button>("toolStripFileExplorer")!.IsEnabled.Should().BeFalse();
            invalidForm.FindControl<MenuItem>("_viewPullRequestsToolStripMenuItem")!.IsEnabled.Should().BeFalse();
            invalidForm.FindControl<MenuItem>("_createPullRequestsToolStripMenuItem")!.IsEnabled.Should().BeFalse();
            invalidForm.FindControl<MenuItem>("_addUpstreamRemoteToolStripMenuItem")!.IsEnabled.Should().BeFalse();
        }

        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare" });
        using FormBrowse bareForm = new(commands, new BrowseArguments());
        bareForm.repositoryToolStripMenuItem.IsVisible.Should().BeTrue();
        bareForm.commandsToolStripMenuItem.IsVisible.Should().BeTrue();
        bareForm.FindControl<IconSplitButton>("toolStripButtonLevelUp")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("_viewPullRequestsToolStripMenuItem")!.IsEnabled.Should().BeTrue();
        bareForm.FindControl<MenuItem>("_createPullRequestsToolStripMenuItem")!.IsEnabled.Should().BeTrue();
        bareForm.FindControl<MenuItem>("_addUpstreamRemoteToolStripMenuItem")!.IsEnabled.Should().BeTrue();
        bareForm.FindControl<MenuItem>("pullToolStripMenuItem1")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("mergeToolStripMenuItem")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("rebaseToolStripMenuItem1")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("stashChangesToolStripMenuItem")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("cleanupToolStripMenuItem")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("applyPatchToolStripMenuItem")!.IsEnabled.Should().BeFalse();
        bareForm.FindControl<MenuItem>("stashPopToolStripMenuItem")!.IsEnabled.Should().BeTrue(
            "WinForms disables the owning stash split button but leaves this child state unchanged");
        bareForm.FindControl<MenuItem>("manageStashesToolStripMenuItem")!.IsEnabled.Should().BeTrue(
            "WinForms disables the owning stash split button but leaves this child state unchanged");
        bareForm.commandsToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

        new[]
        {
            bareForm.commitToolStripMenuItem,
            bareForm.undoLastCommitToolStripMenuItem,
            bareForm.stashToolStripMenuItem,
            bareForm.resetToolStripMenuItem,
            bareForm.cleanupToolStripMenuItem,
            bareForm.branchToolStripMenuItem,
            bareForm.deleteBranchToolStripMenuItem,
            bareForm.checkoutBranchToolStripMenuItem,
            bareForm.mergeBranchToolStripMenuItem,
            bareForm.rebaseToolStripMenuItem,
            bareForm.runMergetoolToolStripMenuItem,
            bareForm.cherryPickToolStripMenuItem,
            bareForm.checkoutToolStripMenuItem,
            bareForm.bisectToolStripMenuItem,
            bareForm.toolStripMenuItemReflog,
            bareForm.applyPatchToolStripMenuItem,
        }.Should().OnlyContain(item => !item.IsEnabled);

        bareForm.pullToolStripMenuItem.IsEnabled.Should().BeTrue();
        bareForm.pushToolStripMenuItem.IsEnabled.Should().BeTrue();
        bareForm.patchToolStripMenuItem.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormBrowse_undo_last_commit_should_preserve_changes_in_the_index()
    {
        bool originalDontConfirm = AppSettings.DontConfirmUndoLastCommit.Value;
        FormBrowse? form = null;
        try
        {
            AppSettings.DontConfirmUndoLastCommit.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            ObjectId initialCommit = module.GetCurrentCheckout();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() => loadingStatus.Text == "2 revisions");
            bool reloadStarted = false;
            loadingStatus.PropertyChanged += (_, e) =>
                reloadStarted |= e.Property == TextBlock.TextProperty && loadingStatus.Text == "Loading";

            form.undoLastCommitToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            await WaitUntilAsync(() => reloadStarted && loadingStatus.Text == "1 revisions");
            module.GetCurrentCheckout().Should().Be(initialCommit);
            module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached", "--name-only" })
                .Should().Contain("tracked.txt");
        }
        finally
        {
            form?.Close();
            AppSettings.DontConfirmUndoLastCommit.Value = originalDontConfirm;
        }
    }

    [AvaloniaTest]
    public void FormBrowse_repository_host_menu_should_preserve_translation_identities()
    {
        using FormBrowse form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_repositoryHostsToolStripMenuItem",
            "Text",
            "(Repository hosts)");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_forkCloneRepositoryToolStripMenuItem",
            "Text",
            "&Fork/Clone repository...");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_viewPullRequestsToolStripMenuItem",
            "Text",
            "View &pull requests...");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_createPullRequestsToolStripMenuItem",
            "Text",
            "&Create pull requests...");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_addUpstreamRemoteToolStripMenuItem",
            "Text",
            "&Add upstream remote");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_noReposHostPluginLoaded",
            "Text",
            "No repository host plugin loaded.");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse),
            "_noReposHostFound",
            "Text",
            "Could not find any relevant repository hosts for the currently open repository.");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormBrowse_repository_host_menu_should_route_all_functional_contributions()
    {
        IRepositoryHostPlugin[] originalHosts = [.. PluginRegistry.GitHosters];
        GitModule module = CreateRepositoryWithInitialCommit();
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>())
            .Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        IRepositoryHostPlugin host = Substitute.For<IRepositoryHostPlugin>();
        host.Name.Returns("TestHost");
        host.GitModuleIsRelevantToMe().Returns(true);
        PluginRegistry.GitHosters.Clear();
        PluginRegistry.GitHosters.Add(host);
        FormBrowse? form = null;

        try
        {
            form = new FormBrowse(commands, new BrowseArguments());
            form.Show();
            form.UpdateRepositoryHostsMenuForTest();
            MenuItem hostMenu = form.FindControl<MenuItem>("_repositoryHostsToolStripMenuItem")!;
            MenuItem forkClone = form.FindControl<MenuItem>("_forkCloneRepositoryToolStripMenuItem")!;
            MenuItem viewPullRequests = form.FindControl<MenuItem>("_viewPullRequestsToolStripMenuItem")!;
            MenuItem createPullRequest = form.FindControl<MenuItem>("_createPullRequestsToolStripMenuItem")!;
            MenuItem addUpstream = form.FindControl<MenuItem>("_addUpstreamRemoteToolStripMenuItem")!;

            hostMenu.IsVisible.Should().BeTrue();
            hostMenu.Header.Should().Be("TestHost");
            forkClone.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            viewPullRequests.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            createPullRequest.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            addUpstream.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            commands.Received(1).StartCloneForkFromHoster(
                form,
                host,
                Arg.Any<EventHandler<GitModuleEventArgs>>());
            commands.Received(1).StartPullRequestsDialog(form, host);
            commands.Received(1).StartCreatePullRequest(form, host);
            commands.Received(1).AddUpstreamRemote(form, host);
        }
        finally
        {
            form?.Close();
            PluginRegistry.GitHosters.Clear();
            PluginRegistry.GitHosters.AddRange(originalHosts);
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_quick_revision_filter_should_reload_the_revision_grid()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });

        FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        try
        {
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() => loadingStatus.Text == "2 revisions");

            FilterToolBar filters = form.FindControl<FilterToolBar>("ToolStripFilters")!;
            ComboBox revisionFilter = filters.FindControl<ComboBox>("tstxtRevisionFilter")!;
            revisionFilter.Text = "initial";
            revisionFilter.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyUpEvent,
                Key = Key.Enter,
            });

            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");
            revisionGrid.SelectedRevision!.Subject.Should().Be("initial");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Browse_revision_refresh_should_restore_the_source_graph_draw_style(bool drawNonRelativesGray)
    {
        AppSettings.RevisionGraphDrawNonRelativesGray.Value = drawNonRelativesGray;
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == module.GetCurrentCheckout()
                && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "1 revisions");
            RevisionGraphColumnProvider provider = form.RevisionGrid.ColumnProviders.OfType<RevisionGraphColumnProvider>().Single();
            MenuItem highlight = form.RevisionGrid.ViewMenuItem.Items.OfType<MenuItem>()
                .Single(item => item.Name == "HighlightSelectedBranch");
            highlight.IsEnabled.Should().BeTrue();
            highlight.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            provider.RevisionGraphDrawStyle.Should().Be(RevisionGraphDrawStyle.HighlightSelected);

            RevisionGraphDrawStyle? menuStyle = null;
            RevisionGraphDrawStyle? filterStyle = null;
            form.RevisionGrid.MenuCommands.MenuChanged += (_, _) => menuStyle ??= provider.RevisionGraphDrawStyle;
            form.RevisionGrid.FilterChanged += (_, _) => filterStyle ??= provider.RevisionGraphDrawStyle;

            form.RevisionGrid.PerformRefreshRevisions(forceRefreshRefs: true);

            menuStyle.Should().Be(drawNonRelativesGray
                ? RevisionGraphDrawStyle.DrawNonRelativesGray
                : RevisionGraphDrawStyle.Normal);
            filterStyle.Should().Be(drawNonRelativesGray
                ? RevisionGraphDrawStyle.DrawNonRelativesGray
                : RevisionGraphDrawStyle.Normal);
            provider.RevisionGraphDrawStyle.Should().Be(drawNonRelativesGray
                ? RevisionGraphDrawStyle.DrawNonRelativesGray
                : RevisionGraphDrawStyle.Normal);
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == module.GetCurrentCheckout()
                && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "1 revisions");
            provider.RevisionGraphDrawStyle.Should().Be(drawNonRelativesGray
                ? RevisionGraphDrawStyle.DrawNonRelativesGray
                : RevisionGraphDrawStyle.Normal);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Browse_submodule_node_should_open_through_its_real_owner()
    {
        AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
        AppSettings.ShowSubmoduleStatus.Value = false;
        GitModule parent = CreateRepositoryWithInitialCommit();
        string sourceDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.SubmoduleSource-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sourceDirectory);
        FormBrowse? form = null;
        try
        {
            IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
            GitModule seed = new(executors, sourceDirectory);
            seed.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
            seed.SetSetting("user.name", "Avalonia Test");
            seed.SetSetting("user.email", "avalonia@example.com");
            File.WriteAllText(Path.Combine(sourceDirectory, "child.txt"), "submodule content");
            seed.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "child.txt" }).Should().BeTrue();
            seed.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "child" }).Should().BeTrue();
            parent.GitExecutable.RunCommand(new GitArgumentBuilder("-c")
            {
                "protocol.file.allow=always", "submodule", "add", "--quiet", sourceDirectory.Quote(), "nested",
            }).Should().BeTrue();
            parent.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "add-nested" }).Should().BeTrue();
            GitModule nested = new(executors, Path.Combine(_workingDirectory, "nested"));
            ObjectId expected = seed.GetCurrentCheckout();
            form = new FormBrowse(new GitUICommands(_serviceContainer, parent), new BrowseArguments());
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == parent.GetCurrentCheckout()
                && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "2 revisions");
            TreeView tree = form.repoObjectsTree.FindControl<TreeView>("treeMain")!;
            SubmoduleNode? node = null;
            await WaitUntilAsync(() =>
            {
                node = GetSubmodules(tree.Items.OfType<TreeViewItem>()).SingleOrDefault(candidate =>
                    string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Info.Path)),
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(nested.WorkingDir)),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
                return node is not null;
            });
            form.UICommands.BrowseRepo.Should().BeSameAs(form);
            (node!.Info.Detailed?.RawStatus).Should().BeNull();
            node.Open();
            form.UICommands.Module.WorkingDir.Should().Be(nested.WorkingDir);
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == expected
                    && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "1 revisions");
            }
            finally
            {
                await TestContext.Out.WriteLineAsync($"Submodule open: module={form.Module.WorkingDir}, selected={form.RevisionGrid.SelectedRevision?.ObjectId}, expected={expected}, status={form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text}");
            }
        }
        finally
        {
            form?.Close();
            (form as IDisposable)?.Dispose();
            TestDirectory.Delete(sourceDirectory);
        }

        static IEnumerable<SubmoduleNode> GetSubmodules(IEnumerable<TreeViewItem> items)
        {
            foreach (TreeViewItem item in items)
            {
                if (item.Tag is SubmoduleNode submodule)
                {
                    yield return submodule;
                }

                foreach (SubmoduleNode child in GetSubmodules(item.Items.OfType<TreeViewItem>()))
                {
                    yield return child;
                }
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false, Key.Apps, RawInputModifiers.None)]
    [TestCase(true, Key.Apps, RawInputModifiers.None)]
    [TestCase(true, Key.F10, RawInputModifiers.Shift)]
    public async Task Recent_repository_settings_should_remove_the_focused_list_selection_by_keyboard(bool firstOpenByPointer, Key key, RawInputModifiers modifiers)
    {
        AppSettings.MaxTopRepositories.Value = 1;
        AppSettings.HideTopRepositoriesFromRecentList.Value = true;
        DirectoryInfo topPath = Directory.CreateDirectory(Path.Combine(_workingDirectory, "pinned"));
        DirectoryInfo recentPath = Directory.CreateDirectory(Path.Combine(_workingDirectory, "recent"));
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync(
        [
            new Repository(topPath.FullName) { Anchor = Repository.RepositoryAnchor.AnchoredInTop },
            new Repository(recentPath.FullName) { Anchor = Repository.RepositoryAnchor.AnchoredInRecent },
        ]);

        using FormRecentReposSettings form = new();
        ListBox top = form.FindControl<ListBox>("TopLB")!;
        ListBox recent = form.FindControl<ListBox>("RecentLB")!;
        ContextMenu menu = top.ContextMenu!;
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            top.Items.OfType<RecentRepoInfo>().Should().ContainSingle().Which.Repo.Path.Should().Be(topPath.FullName);
            recent.Items.OfType<RecentRepoInfo>().Should().ContainSingle().Which.Repo.Path.Should().Be(recentPath.FullName);
            top.SelectedIndex = 0;
            recent.SelectedIndex = 0;
            if (firstOpenByPointer)
            {
                ListBoxItem topRow = (ListBoxItem)top.ContainerFromIndex(0)!;
                Point point = topRow.TranslatePoint(new Point(topRow.Bounds.Width / 2, topRow.Bounds.Height / 2), form)!.Value;
                form.MouseDown(point, MouseButton.Right);
                form.MouseUp(point, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().BeTrue();
                menu.Close();
            }

            ListBoxItem recentRow = (ListBoxItem)recent.ContainerFromIndex(0)!;
            recentRow.Focus().Should().BeTrue();
            PhysicalKey physicalKey = key == Key.Apps ? PhysicalKey.ContextMenu : PhysicalKey.F10;
            form.KeyPress(key, modifiers, physicalKey, keySymbol: null);
            form.KeyRelease(key, modifiers, physicalKey, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            MenuItem remove = menu.Items.OfType<MenuItem>().Single(item => item.Name == "removeRecentToolStripMenuItem");
            remove.IsEnabled.Should().BeTrue();
            remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
                .Should().Equal(topPath.FullName);
        }
        finally
        {
            menu.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Recent_repository_history_should_keep_case_distinct_opened_paths_and_remove_only_the_selected_entry(bool useSavedHistory)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("The Windows application keeps case-insensitive repository history.");
        }

        AppSettings.MaxTopRepositories.Value = 1;
        AppSettings.HideTopRepositoriesFromRecentList.Value = true;
        DirectoryInfo upper = Directory.CreateDirectory(Path.Combine(_workingDirectory, "WorkingCopy"));
        DirectoryInfo lower = Directory.CreateDirectory(Path.Combine(_workingDirectory, "workingcopy"));
        if (Directory.EnumerateDirectories(_workingDirectory).Count(path =>
                string.Equals(Path.GetFileName(path), lower.Name, StringComparison.OrdinalIgnoreCase)) != 2)
        {
            Assert.Ignore("This test needs a case-sensitive workspace volume.");
        }

        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        string upperPath = upper.FullName.EnsureTrailingPathSeparator();
        string lowerPath = lower.FullName.EnsureTrailingPathSeparator();
        Initialize(upperPath);
        Initialize(lowerPath);
        Repository pinned = new(upperPath) { Anchor = Repository.RepositoryAnchor.AnchoredInTop };
        if (useSavedHistory)
        {
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([pinned, new Repository(lowerPath)]);
        }
        else
        {
            Open(upperPath);
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
                .Should().Equal(upperPath);
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([pinned]);
            Open(lowerPath);

            IList<Repository> opened = await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync();
            opened.Select(repository => (repository.Path, repository.Anchor)).Should().Equal(
                (lowerPath, Repository.RepositoryAnchor.None),
                (upperPath, Repository.RepositoryAnchor.AnchoredInTop));

            Open(upperPath);
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync())
                .Select(repository => (repository.Path, repository.Anchor)).Should().Equal(
                    (upperPath, Repository.RepositoryAnchor.AnchoredInTop),
                    (lowerPath, Repository.RepositoryAnchor.None));
        }

        using FormRecentReposSettings form = new();
        ListBox recent = form.FindControl<ListBox>("RecentLB")!;
        ContextMenu menu = recent.ContextMenu!;
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            recent.Items.OfType<RecentRepoInfo>().Should().ContainSingle().Which.Repo.Path.Should().Be(lowerPath);
            recent.SelectedIndex = 0;
            ((ListBoxItem)recent.ContainerFromIndex(0)!).Focus().Should().BeTrue();
            form.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, keySymbol: null);
            form.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            MenuItem remove = menu.Items.OfType<MenuItem>().Single(item => item.Name == "removeRecentToolStripMenuItem");
            remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => (repository.Path, repository.Anchor))
                .Should().Equal((upperPath, Repository.RepositoryAnchor.AnchoredInTop));
        }
        finally
        {
            menu.Close();
            form.Close();
        }

        void Initialize(string path)
        {
            GitModule module = new(executors, path);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        }

        void Open(string path)
        {
            using FormOpenDirectory open = new(executors, currentModule: null);
            try
            {
                open.Show();
                Dispatcher.UIThread.RunJobs();
                open.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!.Text = path;
                open.FindControl<Button>("Load")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                open.IsVisible.Should().BeFalse();
            }
            finally
            {
                open.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase("plain")]
    [TestCase("padded input")]
    [TestCase("trailing input padding")]
    [TestCase("relative leading space")]
    [TestCase("literal trailing space")]
    [NonParallelizable]
    public async Task Browse_open_repository_should_load_the_module_chosen_in_the_real_dialog(string input)
    {
        bool relativeLeadingSpace = input == "relative leading space";
        bool literalTrailingSpace = input == "literal trailing space";
        if (literalTrailingSpace && OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows normalizes trailing spaces in ordinary directory names.");
        }

        GitModule first = CreateRepositoryWithInitialCommit();
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("GitExtensions.BrowseSwitch-");
        string trimmedDirectory = Path.Combine(temporary.FullName, "repository");
        string directory = input switch
        {
            "relative leading space" => Path.Combine(temporary.FullName, " repository"),
            "literal trailing space" => trimmedDirectory + " ",
            _ => trimmedDirectory,
        };
        string originalWorkingDirectory = Environment.CurrentDirectory;
        Directory.CreateDirectory(directory);
        using FormBrowse form = new(new GitUICommands(_serviceContainer, first), new BrowseArguments());
        Window? openedDialog = null;
        bool deadlineExpired = false;
        Exception? inputFailure = null;
        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };
        deadline.Tick += (_, _) =>
        {
            deadline.Stop();
            deadlineExpired = true;
            openedDialog?.Close();
        };
        try
        {
            IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
            if (relativeLeadingSpace)
            {
                Environment.CurrentDirectory = temporary.FullName;
            }

            if (relativeLeadingSpace || literalTrailingSpace)
            {
                Directory.CreateDirectory(trimmedDirectory);
                GitModule sibling = new(executors, trimmedDirectory);
                sibling.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
            }

            GitModule second = new(executors, directory.EnsureTrailingPathSeparator());
            second.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
            second.SetSetting("user.name", "Avalonia Test");
            second.SetSetting("user.email", "avalonia@example.com");
            File.WriteAllText(Path.Combine(directory, "other.txt"), "second repository\n");
            second.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "other.txt" }).Should().BeTrue();
            second.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "other repository".Quote() }).Should().BeTrue();
            ObjectId expected = second.GetCurrentCheckout();
            expected.Should().NotBe(first.GetCurrentCheckout());
            form.Show();
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == first.GetCurrentCheckout()
                && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "1 revisions");
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, args) =>
            {
                if (dialog is not FormOpenDirectory)
                {
                    return;
                }

                openedDialog = dialog;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        dialog.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!.Text = input switch
                        {
                            "padded input" => $"  {directory}  ",
                            "trailing input padding" => directory + "  ",
                            "relative leading space" => " repository",
                            _ => directory,
                        };
                        dialog.FindControl<Button>("Load")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex)
                    {
                        inputFailure = ex;
                        dialog.Close();
                    }
                });
            });
            deadline.Start();
            form.ExecuteCommand(FormBrowse.Command.OpenRepo).Should().BeTrue();
            deadline.Stop();
            deadlineExpired.Should().BeFalse();
            inputFailure.Should().BeNull();
            openedDialog.Should().NotBeNull();
            form.UICommands.Module.WorkingDir.Should().Be(second.WorkingDir);
            // Wait for the selected repository to render while the dispatcher services its posted work.
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == expected
                && form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text == "1 revisions");
            form.RevisionGrid.GetSelectedRevisions().Should().ContainSingle().Which.ObjectId.Should().Be(expected);
        }
        finally
        {
            deadline.Stop();
            Environment.CurrentDirectory = originalWorkingDirectory;
            openedDialog?.Close();
            form.Close();
            TestDirectory.Delete(temporary.FullName);
        }
    }

    [AvaloniaTest]
    public async Task Browse_open_repository_should_ignore_a_choice_after_the_owner_switched()
    {
        GitModule first = CreateRepositoryWithInitialCommit();
        using GitModuleTestHelper offered = new("obsolete-approval");
        using GitModuleTestHelper replacement = new("current-repository");
        using FormBrowse form = new(new GitUICommands(_serviceContainer, first), new BrowseArguments());
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == first.GetCurrentCheckout());
            bool enteredChoice = false;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormOpenDirectory>((dialog, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        form.SetWorkingDir(replacement.Module.WorkingDir);
                        ComboBox path = dialog.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
                        path.Text = offered.Module.WorkingDir;
                        dialog.FindControl<Button>("Load")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        enteredChoice = true;
                    }
                    finally
                    {
                        if (dialog.IsVisible)
                        {
                            dialog.Close();
                        }
                    }
                }));

            form.ExecuteCommand(FormBrowse.Command.OpenRepo).Should().BeTrue();

            enteredChoice.Should().BeTrue();
            form.UICommands.Module.WorkingDir.Should().Be(replacement.Module.WorkingDir);
            IList<Repository> recent = await LocalRepositoryHistory.Manager.LoadRecentHistoryAsync();
            recent.Should().NotContain(repository => repository.Path == offered.Module.WorkingDir);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_should_apply_command_line_browse_arguments_before_loading()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId selectedId = module.GetCurrentCheckout();
        File.WriteAllText(Path.Combine(_workingDirectory, "other.txt"), "other");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "other.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial other".Quote() });
        BrowseArguments args = new()
        {
            RevFilter = "initial",
            PathFilter = "tracked.txt",
            SelectedId = selectedId,
            IsFileHistoryMode = true,
        };

        FormBrowse form = new(new GitUICommands(_serviceContainer, module), args);
        try
        {
            form.Show();
            TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions" && form.RevisionGrid.SelectedRevision is not null);

            form.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(selectedId);
            form.Title.Should().StartWith("\"tracked.txt\" ");
            form.FindControl<FilterToolBar>("ToolStripFilters")!
                .FindControl<ComboBox>("tstxtRevisionFilter")!.Text.Should().Be("initial");
            form.FindControl<Control>("leftPanel")!.IsVisible.Should().BeFalse();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task File_history_browse_should_restore_the_saved_left_panel_state_on_close(bool startsCollapsed, bool reopenPanel)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        AppSettingsPath settings = new("FormBrowse.Avalonia");
        const string collapsedKey = "MainSplitContainer_Panel1Collapsed";
        settings.SetBool(collapsedKey, startsCollapsed);
        BrowseArguments arguments = new() { PathFilter = "tracked.txt", IsFileHistoryMode = true };
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), arguments);
        Control leftPanel = form.FindControl<Control>("leftPanel")!;
        try
        {
            form.Show();
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            leftPanel.IsVisible.Should().BeFalse("file history opens with the repository pane collapsed");

            if (reopenPanel)
            {
                form.ExecuteCommand(FormBrowse.Command.ToggleLeftPanel).Should().BeTrue();
                leftPanel.IsVisible.Should().BeTrue("the original pane toggle remains available in file history");
            }
        }
        finally
        {
            form.Close();
        }

        settings.GetBool(collapsedKey, defaultValue: !startsCollapsed).Should().Be(startsCollapsed,
            "the file history window must restore the saved state before persisting its splitters");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task File_status_list_should_keep_the_end_caret_after_filter_text_is_processed(bool historyPrefix)
    {
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "changed");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "filter-fixture" }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
            Click(form, form.DiffTabPage, MouseButton.Left);
            FileStatusList files = form.fileStatusList;
            ComboBox filter = files.FindControl<ComboBox>("cboFilterComboBox")!;
            await WaitUntilAsync(() =>
                form.CommitInfoTabControl.SelectedItem == form.DiffTabPage
                && files.GitItemStatuses.Any(item => item.Name == "tracked.txt")
                && filter.IsEffectivelyVisible
                && filter.GetVisualDescendants().OfType<TextBox>().Any(control => control.Name == "PART_EditableTextBox"));
            files.TryGetUICommandsDirect(out IGitUICommands? commands).Should().BeTrue();
            commands!.Module.Should().BeSameAs(module);

            TextBox editor = filter.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();

            const string HistoryItem = "^(?!.*NotThisWord)";
            string expected = historyPrefix ? HistoryItem[..^1] : "tracked";
            if (historyPrefix)
            {
                filter.Items.Cast<string>().Should().Equal(HistoryItem, @"^(?!.*\bg?tests?/)");
            }

            string input = historyPrefix ? expected : Path.Combine(module.WorkingDir, expected);
            form.KeyTextInput(input);
            Dispatcher.UIThread.RunJobs();
            filter.Text.Should().Be(expected);
            editor.IsFocused.Should().BeTrue();
            editor.Text.Should().Be(expected);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((expected.Length, expected.Length));

            string suffix = historyPrefix ? ")" : ".txt";
            form.KeyTextInput(suffix);
            Dispatcher.UIThread.RunJobs();
            filter.Text.Should().Be(expected + suffix);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((expected.Length + suffix.Length, expected.Length + suffix.Length));

            if (!historyPrefix)
            {
                await WaitUntilAsync(() => filter.Items.Cast<string>().Contains(expected + suffix));
                filter.Items.Cast<string>().Should().ContainInOrder(expected + suffix, HistoryItem, @"^(?!.*\bg?tests?/)");
                (editor.SelectionStart, editor.SelectionEnd).Should().Be((expected.Length + suffix.Length, expected.Length + suffix.Length));
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_diff_should_render_the_original_default_git_background_colors()
    {
        const string Before = "public string value = \"before-value\";\n";
        const string After = "public string value = \"after-value\";\n";
        CommitInfoPosition previousPosition = AppSettings.CommitInfoPosition;
        bool previousSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.UseGitColoring.Value.Should().BeTrue("the original appearance settings enable Git coloring by default");
            AppSettings.ReverseGitColoring.Value.Should().BeTrue("the original defaults request themed background colors");
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            module.SetSetting("color.diff.old", string.Empty);
            module.SetSetting("color.diff.new", string.Empty);
            File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), Before);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "baseline-line" }).Should().BeTrue();
            File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), After);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "replace-content" }).Should().BeTrue();
            ObjectId head = module.GetCurrentCheckout();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
            form.Show();
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
                Click(form, form.DiffTabPage, MouseButton.Left);
                GitUI.Editor.FileViewer viewer = form.revisionDiff.FileViewer;
                await WaitUntilAsync(() => form.fileStatusList.SelectedItem?.Item.Name == "tracked.txt"
                    && viewer.TextEditor.Text.Contains("+" + After.TrimEnd('\n'), StringComparison.Ordinal));
                GitUI.Editor.FileViewerInternal native = viewer.FindControl<GitUI.Editor.FileViewerInternal>("internalFileViewer")
                    ?? throw new InvalidOperationException("The production internal diff viewer was not created.");
                GitUI.Editor.Diff.DiffHighlightService service = native.DiffHighlightService
                    ?? throw new InvalidOperationException("The production diff did not create its highlight service.");
                service.Should().BeOfType<GitUI.Editor.Diff.PatchHighlightService>();
                service.IsUsingGitColoring().Should().BeTrue();
                service.UseBackgroundColoring.Should().BeTrue();
                System.Drawing.Color removed = GitExtUtils.GitUI.Theming.AppColor.AnsiTerminalRedBackNormal.GetThemeColor();
                System.Drawing.Color added = GitExtUtils.GitUI.Theming.AppColor.AnsiTerminalGreenBackNormal.GetThemeColor();
                int removedOffset = viewer.TextEditor.Text.IndexOf("-" + Before.TrimEnd('\n'), StringComparison.Ordinal) + 1;
                int addedOffset = viewer.TextEditor.Text.IndexOf("+" + After.TrimEnd('\n'), StringComparison.Ordinal) + 1;
                removedOffset.Should().BeGreaterThan(0);
                addedOffset.Should().BeGreaterThan(0);
                service.TextMarkers.Should().Contain(marker => marker.Offset <= removedOffset && marker.EndOffset > removedOffset
                    && marker.BackColor.HasValue && marker.BackColor.Value.ToArgb() == removed.ToArgb());
                service.TextMarkers.Should().Contain(marker => marker.Offset <= addedOffset && marker.EndOffset > addedOffset
                    && marker.BackColor.HasValue && marker.BackColor.Value.ToArgb() == added.ToArgb());
                service.InlineMarkers.Should().Contain(marker => marker.IsRemoved && marker.Length > 0);
                service.InlineMarkers.Should().Contain(marker => !marker.IsRemoved && marker.Length > 0);
                viewer.TextEditor.Text.Should().NotContain("\u001b");
                form.UpdateLayout();
                using WriteableBitmap frame = form.CaptureRenderedFrame()
                    ?? throw new AssertionException("The real Browse diff must render headlessly.");
                if (Environment.GetEnvironmentVariable("GITEXT_DIFF_EVIDENCE") is { Length: > 0 } evidence)
                {
                    Directory.CreateDirectory(evidence);
                    frame.Save(Path.Combine(evidence, "browse-git-colors.png"), PngBitmapEncoderOptions.Default);
                }

                using MemoryStream encoded = new();
                frame.Save(encoded, PngBitmapEncoderOptions.Default);
                encoded.Position = 0;
                using SKBitmap pixels = SKBitmap.Decode(encoded)
                    ?? throw new AssertionException("The actual diff frame must decode.");
                AvaloniaEdit.Rendering.TextView textView = viewer.TextEditor.TextArea.TextView;
                Point origin = textView.TranslatePoint(default, form)
                    ?? throw new InvalidOperationException("The diff viewport must belong to Browse.");
                Rect viewport = new(origin, textView.Bounds.Size);
                viewport.Width.Should().BeGreaterThan(0);
                viewport.Height.Should().BeGreaterThan(0);
                AvaloniaEdit.Rendering.VisualLine header = textView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == 1);
                SKColor editorBackground = ReadPixel(new Point(viewport.Right - 2,
                    origin.Y + header.VisualTop - textView.ScrollOffset.Y + (header.Height / 2)));
                foreach ((int offset, System.Drawing.Color sourceColor) in new[] { (removedOffset, removed), (addedOffset, added) })
                {
                    int lineNumber = viewer.TextEditor.Document.GetLineByOffset(offset).LineNumber;
                    AvaloniaEdit.Rendering.VisualLine line = textView.VisualLines.Single(line =>
                        line.FirstDocumentLine.LineNumber <= lineNumber && line.LastDocumentLine.LineNumber >= lineNumber);
                    Point blank = new(viewport.Right - 2, origin.Y + line.VisualTop - textView.ScrollOffset.Y + (line.Height / 2));
                    blank.Y.Should().BeGreaterThanOrEqualTo(viewport.Top);
                    blank.Y.Should().BeLessThan(viewport.Bottom);
                    int endColumn = viewer.TextEditor.Document.GetLineByNumber(lineNumber).Length + 1;
                    Point textEnd = textView.GetVisualPosition(new AvaloniaEdit.TextViewPosition(lineNumber, endColumn), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle);
                    double visibleTextRight = Math.Min(viewport.Right, origin.X + textEnd.X - textView.ScrollOffset.X);
                    int firstPixel = (int)Math.Ceiling(viewport.Left * form.RenderScaling);
                    int lastPixel = (int)Math.Floor(visibleTextRight * form.RenderScaling);
                    int rowPixel = (int)Math.Floor(blank.Y * form.RenderScaling);
                    SKColor expected = new(sourceColor.R, sourceColor.G, sourceColor.B, sourceColor.A);
                    Enumerable.Range(firstPixel, lastPixel - firstPixel).Select(x => pixels.GetPixel(x, rowPixel))
                        .Should().Contain(expected, "the original paints the base Git color within the changed text alongside dimmed common spans");
                    ReadPixel(blank).Should().Be(editorBackground, "the WinForms comparison leaves blank editor space beyond the changed text uncolored");
                }

                SKColor ReadPixel(Point point)
                    => pixels.GetPixel((int)Math.Floor(point.X * form.RenderScaling), (int)Math.Floor(point.Y * form.RenderScaling));
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = previousPosition;
            AppSettings.ShowSplitViewLayout.Value = previousSplitView;
        }
    }

    [AvaloniaTest]
    public async Task Settings_refresh_should_preserve_the_index_child_of_HEAD()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettings.ShowSplitViewLayout.Value = true;
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        try
        {
            form.Show();
            XhtmlTextBlock header = form.RevisionInfo.GetNativeTestSupport().Header.GetRevisionHeader();
            await WaitUntilAsync(() => header.GetPlainText().Contains("Commit index", StringComparison.Ordinal));
            typeof(FormBrowse).GetMethod("HandleSettingsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(form, [AppSettings.Translation.Value, AppSettings.CommitInfoPosition.Value]);
            Dispatcher.UIThread.RunJobs();
            header.GetPlainText().Should().Contain("Child:").And.Contain("Commit index");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_commit_and_diff_tabs_should_follow_the_selected_revision()
    {
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "\nsecond");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            try
            {
                form.Show();
                TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
                await WaitUntilAsync(() =>
                    loadingStatus.Text == "2 revisions"
                    && form.RevisionInfo.Revision?.Subject == "second");

                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.CommitInfoTabPage);
                form.fileStatusList.GitItemStatuses.Should().BeEmpty();
                form.fileStatusList.FindControl<MenuItem>("tsmiToolbar")!.Items.Count.Should().Be(18,
                    "WinForms builds the hidden Diff toolbar menu when FileStatusList binds");
                form.revisionDiff.FileViewer.TextEditor.Text.Should().BeEmpty(
                    "the source does not load the hidden Diff tab while Commit is selected");

                Click(form, form.DiffTabPage, MouseButton.Left);
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.DiffTabPage);
                await WaitUntilAsync(() => form.fileStatusList.GitItemStatuses.Count == 1
                    && form.fileViewer.TextEditor.Text.Contains("+second", StringComparison.Ordinal));
                form.fileStatusList.Bounds.Height.Should().BeGreaterThan(0);
                form.fileStatusList.SelectedItem!.Item.Name.Should().Be("tracked.txt");
                form.fileViewer.TextEditor.Text.Should().Contain("+second");
                form.revisionDiff.FileViewer.TextEditor.TextArea.TextView.ScrollOffset.Y.Should().Be(0,
                    "a newly opened Diff tab should show the patch header before its changed lines");
                form.UpdateLayout();
                AvaloniaEdit.Rendering.TextView view = form.revisionDiff.FileViewer.TextEditor.TextArea.TextView;
                ScrollViewer scroll = view.FindAncestorOfType<ScrollViewer>()!;
                view.DocumentHeight.Should().BeLessThan(scroll.Viewport.Height);
                scroll.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical)
                    .IsEffectivelyVisible.Should().BeFalse("the source editor hides its vertical scrollbar when the short patch fits");
                double row = view.DefaultLineHeight;
                int pageLines = 1 + (int)(scroll.Viewport.Height / row);
                double range = ((view.Document.LineCount + (pageLines * 2 / 3)) * row) + 1 - scroll.Viewport.Height;
                scroll.ScrollBarMaximum.Y.Should().BeApproximately(Math.Max(0, range), 0.01,
                    "the hidden bar keeps the original two-thirds page allowance");
                Border toolbar = form.revisionDiff.FileViewer.FindControl<Border>("fileviewerToolbar")!;
                ComboBox encoding = form.revisionDiff.FileViewer.FindControl<ComboBox>("encodingToolStripComboBox")!;
                toolbar.IsVisible.Should().BeFalse();
                using (AvaloniaControlStateDriver.Apply(form, new CaptureStatePlan
                       {
                           Id = "diff-text.focused",
                           Kind = CaptureStateKind.Focus,
                           TargetField = "DiffText",
                       }))
                {
                    form.revisionDiff.FileViewer.TextEditor.TextArea.IsFocused.Should().BeTrue();
                    toolbar.IsVisible.Should().BeFalse("keyboard focus does not reveal a pointer-hover toolbar");
                    encoding.SelectedItem.Should().BeNull("the hidden source encoding selector remains unselected");
                }
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_revision_pane_should_paint_the_native_split_container_border()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments())
        {
            Width = 923,
            Height = 573,
            RequestedThemeVariant = ThemeVariant.Light,
        };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        Grid revisions = form.FindControl<Grid>("RevisionsSplitContainer")!;
        Point origin = revisions.TranslatePoint(default, form)!.Value;
        using WriteableBitmap frame = form.CaptureRenderedFrame()
            ?? throw new AssertionException("Browse revision pane did not render.");
        using MemoryStream stream = new();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        using SKBitmap bitmap = SKBitmap.Decode(stream);
        SKColor border = new(224, 224, 224);
        int left = (int)origin.X;
        int top = (int)origin.Y;
        int right = left + (int)revisions.Bounds.Width - 1;
        int bottom = top + (int)revisions.Bounds.Height - 1;
        int middleX = (left + right) / 2;
        int middleY = (top + bottom) / 2;
        bitmap.GetPixel(middleX, top).Should().Be(border, "the native splitter paints its top border");
        bitmap.GetPixel(middleX, bottom).Should().Be(border, "the native splitter paints its bottom border");
        bitmap.GetPixel(left, middleY).Should().Be(border, "the native splitter paints its left border");
        bitmap.GetPixel(right, middleY).Should().Be(border, "the native splitter paints its right border");

        Border pageHost = form.FindControl<Border>("commitInfoBelowHost")!;
        Point pageOrigin = pageHost.TranslatePoint(default, form)!.Value;
        Border pageFrame = form.CommitInfoTabControl.GetVisualDescendants()
            .OfType<Border>()
            .Single(border => border.Classes.Contains("gitextensions-workspace-page-frame"));
        GetColor(pageFrame.BorderBrush).Should().Be(Color.Parse("#FFE5E5E5"));
        pageFrame.BorderThickness.Should().Be(new Thickness(1, 0, 0, 0));
        pageHost.Child!.Bounds.Width.Should().Be(643,
            "the native TabPage retains a one-pixel side inset without an extra painted border");
        bitmap.GetPixel((int)pageOrigin.X + 10, (int)pageOrigin.Y).Should().Be(new SKColor(255, 255, 255),
            "WinForms places CommitInfo directly inside the TabPage display rectangle");
        int pageBottom = (int)(pageOrigin.Y + pageHost.Bounds.Height);
        bitmap.GetPixel((int)pageOrigin.X + 10, pageBottom).Should().Be(new SKColor(243, 243, 243),
            "the Commit page must leave the native lower frame visible like Diff and File tree");

        CaptureNode root = new AvaloniaControlTreeReader(form, renderScale: 1)
            .ReadPrimary(form, new PixelSize(bitmap.Width, bitmap.Height)).Root;
        CaptureNode splitNode = Flatten(root).Single(node => node.FieldName == "RevisionsSplitContainer");
        splitNode.Colors.Background.Should().Be("#00FFFFFF",
            "the native frame does not change the split container's transparent BackColor");
        splitNode.Children.Should().NotContain(node => node.ControlKind == "control" && node.FieldName == null,
            "the frame is renderer-only, not an extra source control");
        Flatten(root).Should().NotContain(node => node.Name == "PART_NativeIndicator"
            || node.Name == "gitextensions-workspace-page-frame"
            || node.Name == "gitextensions-toolbar-separator-line",
            "native paint helpers are not independent controls in the source tree");

        static IEnumerable<CaptureNode> Flatten(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Flatten(child))
                {
                    yield return descendant;
                }
            }
        }

        static Color GetColor(IBrush? brush)
            => brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [NonParallelizable]
    public async Task Browse_layout_toolbar_buttons_should_reflect_the_visible_panels()
    {
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments())
            {
                Width = 923,
                Height = 573,
            };
            form.Show();
            Button leftToggle = form.FindControl<Button>("toggleLeftPanel")!;
            Button splitToggle = form.FindControl<Button>("toggleSplitViewLayout")!;
            Control leftPanel = form.FindControl<Control>("leftPanel")!;

            leftPanel.IsVisible.Should().BeTrue();
            leftToggle.IsVisible.Should().BeTrue();
            leftToggle.Bounds.Width.Should().BeGreaterThan(0);
            leftToggle.Classes.Should().Contain("checked");
            splitToggle.Classes.Should().Contain("checked");

            Grid rightSplit = form.FindControl<Grid>("RightSplitContainer")!;
            rightSplit.RowDefinitions[0].ActualHeight.Should().Be(211);
            form.Height = 866;
            Dispatcher.UIThread.RunJobs();
            rightSplit.RowDefinitions[0].ActualHeight.Should().Be(333,
                "the unfixed WinForms pane scales its Designer splitter distance with the window");

            Click(form, leftToggle, MouseButton.Left);
            leftPanel.IsVisible.Should().BeFalse();
            leftToggle.Classes.Should().NotContain("checked");

            module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" });
            Click(form, leftToggle, MouseButton.Left);
            leftPanel.IsVisible.Should().BeTrue();
            leftToggle.Classes.Should().Contain("checked");
            RepoObjectsTree tree = form.FindControl<RepoObjectsTree>("repoObjectsTree")!;
            await WaitUntilAsync(() => tree.GetTestAccessor().TreeView.Items
                .Cast<TreeViewItem>()
                .Where(item => HeaderText(item).StartsWith("Branches", StringComparison.Ordinal))
                .SelectMany(item => item.Items.Cast<TreeViewItem>())
                .Any(item => HeaderText(item).Contains("feature", StringComparison.Ordinal)));

            Click(form, splitToggle, MouseButton.Left);
            AppSettings.ShowSplitViewLayout.Value.Should().BeFalse();
            splitToggle.Classes.Should().NotContain("checked");
            form.Height = 946;
            Dispatcher.UIThread.RunJobs();
            rightSplit.RowDefinitions[0].ActualHeight.Should().Be(rightSplit.Bounds.Height,
                "hiding the lower pane must let the revision graph fill the available height");

            Click(form, splitToggle, MouseButton.Left);
            AppSettings.ShowSplitViewLayout.Value.Should().BeTrue();
            splitToggle.Classes.Should().Contain("checked");
            rightSplit.RowDefinitions[0].ActualHeight.Should().Be(
                Math.Floor(209 * rightSplit.Bounds.Height / 502),
                "reopening the split view restores the source's proportional sizing after a resize");
        }
        finally
        {
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Browse_drop_should_select_an_existing_repository_path_and_reject_siblings()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        string siblingDirectory = _workingDirectory + "-sibling";
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        Directory.CreateDirectory(siblingDirectory);
        try
        {
            File.WriteAllText(Path.Combine(siblingDirectory, "tracked.txt"), "not in the repository");
            FormBrowse.GetRelativePathExistingInRepo(trackedFile, module.WorkingDir)
                .Should().Be(RelativePath.From("tracked.txt"));
            FormBrowse.GetRelativePathExistingInRepo(Path.Combine(siblingDirectory, "tracked.txt"), module.WorkingDir)
                .Should().BeNull();
            FormBrowse.GetRelativePathExistingInRepo(module.WorkingDir, module.WorkingDir)
                .Should().BeNull();

            form.Show();
            Control leftPanel = form.FindControl<Control>("leftPanel")!;
            DragDrop.GetAllowDrop(leftPanel).Should().BeTrue();
            using DataTransfer data = new();
            data.Add(DataTransferItem.CreateText(trackedFile));
            DragEventArgs over = new(DragDrop.DragOverEvent, data, leftPanel, new Avalonia.Point(10, 10), KeyModifiers.None);
            leftPanel.RaiseEvent(over);
            over.DragEffects.Should().Be(DragDropEffects.Move);
            DragEventArgs drop = new(DragDrop.DropEvent, data, leftPanel, new Avalonia.Point(10, 10), KeyModifiers.None);
            leftPanel.RaiseEvent(drop);
            form.FindControl<TabControl>("CommitInfoTabControl")!.SelectedItem
                .Should().BeSameAs(form.FindControl<TabItem>("TreeTabPage"));
            await form.JoinLoadOperationsForTestAsync();
            await WaitUntilAsync(() => form.fileTree.FileStatusList.SelectedRelativePath == RelativePath.From("tracked.txt"));

            TabControl tabs = form.FindControl<TabControl>("CommitInfoTabControl")!;
            tabs.SelectedItem = form.FindControl<TabItem>("CommitInfoTabPage");
            IStorageFile storageFile = Substitute.For<IStorageFile>();
            storageFile.Path.Returns(new Uri(trackedFile));
            using DataTransfer files = new();
            files.Add(DataTransferItem.CreateFile(storageFile));
            form.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, files, form, new Avalonia.Point(10, 10), KeyModifiers.None));
            tabs.SelectedItem.Should().BeSameAs(form.FindControl<TabItem>("TreeTabPage"));

            IStorageFile patchFile = Substitute.For<IStorageFile>();
            patchFile.Path.Returns(new Uri(Path.Combine(_workingDirectory, "sample.patch")));
            using DataTransfer patch = new();
            patch.Add(DataTransferItem.CreateFile(patchFile));
            ListBox revisions = form.RevisionGrid.FindControl<ListBox>("_gridView")!;
            DragEventArgs patchOver = new(DragDrop.DragOverEvent, patch, revisions, new Avalonia.Point(10, 10), KeyModifiers.None);
            revisions.RaiseEvent(patchOver);
            patchOver.DragEffects.Should().Be(DragDropEffects.Copy,
                "the revision grid retains its original patch-drop behavior");
        }
        finally
        {
            form.Close();
            TestDirectory.Delete(siblingDirectory);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Output_history_input_should_ignore_a_closed_repository_during_a_pending_history_read()
    {
        AppSettings.ShowOutputHistoryAsTab.Value = true;
        const string before = "output before closing";
        const string stale = "late output from the closed repository";
        const string after = "output from the reopened repository";
        string history = before;
        IOutputHistoryProvider provider = Substitute.For<IOutputHistoryProvider>();
        provider.Enabled.Returns(true);
        TaskCompletionSource pendingRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        int holdRead = 0;
        provider.History.Returns(_ =>
        {
            string snapshot = Volatile.Read(ref history);
            if (Interlocked.Exchange(ref holdRead, 0) == 1)
            {
                pendingRead.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(20)))
                {
                    throw new TimeoutException("The test did not release the queued output.");
                }
            }

            return snapshot;
        });
        _serviceContainer.RemoveService(typeof(IOutputHistoryProvider));
        _serviceContainer.AddService(typeof(IOutputHistoryProvider), provider);
        GitModule firstModule = CreateRepositoryWithInitialCommit();
        using GitModuleTestHelper fixture = new("reopened output");
        GitModule secondModule = fixture.Module;
        secondModule.GitExecutable.RunCommand("commit --quiet --allow-empty -m second").Should().BeTrue();
        using FormBrowse first = CreateBrowse(firstModule);
        OutputHistoryControl initial = await OpenOutputAsync(first);
        initial.TextBox.Text.Should().Be(before);

        Volatile.Write(ref history, stale);
        Volatile.Write(ref holdRead, 1);
        Task notification = Task.Run(() => provider.HistoryChanged += Raise.Event<EventHandler>());
        try
        {
            await pendingRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
            MenuItem start = GetMainMenuItem(first, "fileToolStripMenuItem");
            Click(first, start, MouseButton.Left);
            MenuItem exit = start.Items.OfType<MenuItem>().Single(item => item.Name == "exitToolStripMenuItem");
            Click(TopLevel.GetTopLevel(exit)!, exit, MouseButton.Left);
            first.IsVisible.Should().BeFalse();

            Volatile.Write(ref history, after);
            using FormBrowse reopened = CreateBrowse(secondModule);
            OutputHistoryControl current = await OpenOutputAsync(reopened);
            current.TextBox.Text.Should().Be(after);
            release.Set();
            await notification.WaitAsync(TimeSpan.FromSeconds(10));
            Dispatcher.UIThread.RunJobs();
            initial.TextBox.Text.Should().Be(before);
            current.TextBox.Text.Should().Be(after);
            reopened.Module.WorkingDir.Should().Be(secondModule.WorkingDir);
        }
        finally
        {
            release.Set();
            await notification.WaitAsync(TimeSpan.FromSeconds(10));
        }

        FormBrowse CreateBrowse(GitModule module)
        {
            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 850 };
            form.Show();
            return form;
        }

        async Task<OutputHistoryControl> OpenOutputAsync(FormBrowse form)
        {
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(20));
            TabItem outputTab = form.CommitInfoTabControl.Items.OfType<TabItem>().Single(tab => tab.Name == "OutputHistoryTab");
            Avalonia.Point clickPoint = default;
            await WaitUntilAsync(() =>
            {
                form.UpdateLayout();
                Avalonia.Point center = new Rect(outputTab.Bounds.Size).Center;
                if (outputTab.TranslatePoint(center, form) is not { } target)
                {
                    return false;
                }

                form.MouseMove(target);
                form.UpdateLayout();
                clickPoint = target;
                Avalonia.Visual? hit = form.InputHitTest(target) as Avalonia.Visual;
                return ReferenceEquals(hit?.GetSelfAndVisualAncestors().OfType<TabItem>().FirstOrDefault(), outputTab);
            }, () => "the rendered Output tab header should be under the pointer");

            form.MouseDown(clickPoint, MouseButton.Left);
            form.MouseUp(clickPoint, MouseButton.Left);
            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(outputTab);
            return outputTab.Content.Should().BeOfType<OutputHistoryControl>().Which;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_toolbar_should_overflow_the_whole_stash_command_without_disabling_or_hiding_it()
    {
        using FormBrowse form = new() { Width = 923, Height = 573 };
        form.Show();
        try
        {
            WorkingDirectoryToolStripSplitButton selector = form.FindControl<WorkingDirectoryToolStripSplitButton>(
                "_NO_TRANSLATE_WorkingDir")!;
            selector.Content = new string('x', 200);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            NativeToolStrip toolbar = form.ToolStripMain;
            IconSplitButton stash = form.FindControl<IconSplitButton>("toolStripSplitStash")!;
            toolbar.GetItemPlacement(stash).Should().Be(NativeToolStripItemPlacement.Overflow);
            stash.GetVisualParent().Should().BeNull("the closed popup does not paint a clipped main-row fragment");
            stash.Opacity.Should().Be(1);
            stash.IsHitTestVisible.Should().BeTrue();

            form.toolStripMainOverflow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            toolbar.IsOverflowOpen.Should().BeTrue();
            stash.GetVisualParent().Should().BeSameAs(toolbar.OverflowContent);
            stash.Bounds.Width.Should().Be(32);
            stash.Opacity.Should().Be(1, "the complete original command is available inside the actual source-shaped popup");
            stash.IsHitTestVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FormBrowse_start_menu_should_fit_its_repository_command_caption()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            form.fileToolStripMenuItem.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem[] commands = [.. form.fileToolStripMenuItem.Items.OfType<MenuItem>()
                .Where(item => item.Name is "initNewRepositoryToolStripMenuItem" or "tsmiFavouriteRepositories"
                    or "tsmiRecentRepositories" or "cloneToolStripMenuItem")];
            commands.Should().HaveCount(4);
            foreach (MenuItem command in commands)
            {
                Avalonia.Controls.Presenters.ContentPresenter presenter = command.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                    .Single(control => control.Name == "PART_HeaderPresenter");
                Avalonia.Controls.Primitives.AccessText header = command.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Primitives.AccessText>().Single();
                header.Measure(Size.Infinity);
                presenter.Bounds.Width.Should().BeGreaterThanOrEqualTo(header.DesiredSize.Width,
                    $"the {command.Name} caption must fit the source-width Start menu without clipping");
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_file_tree_should_load_lazily_and_follow_the_path_filter()
    {
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            Directory.CreateDirectory(Path.Combine(_workingDirectory, "src"));
            Directory.CreateDirectory(Path.Combine(_workingDirectory, "docs"));
            File.WriteAllText(Path.Combine(_workingDirectory, "src", "followed.txt"), "followed file");
            File.WriteAllText(Path.Combine(_workingDirectory, "docs", "other.txt"), "other file");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "src/followed.txt", "docs/other.txt" });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "add tree".Quote() });

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            try
            {
                form.Show();
                TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
                await WaitUntilAsync(() => loadingStatus.Text == "2 revisions");

                form.fileTree.DisplayedRevision.Should().BeNull("the hidden tab must not enumerate the repository tree");
                form.fileTree.FileStatusList.GitItemStatuses.Should().BeEmpty();

                form.RevisionGrid.SetAndApplyPathFilter("\"src/followed.txt\"");
                await WaitUntilAsync(() =>
                    loadingStatus.Text == "1 revisions"
                    && form.RevisionGrid.SelectedRevision?.Subject == "add tree");

                form.CommitInfoTabControl.SelectedItem = form.TreeTabPage;
                Dispatcher.UIThread.RunJobs();
                await WaitUntilAsync(() =>
                    form.fileTree.DisplayedRevision?.Subject == "add tree"
                    && form.fileTree.FileStatusList.GitItemStatuses.Count == 3
                    && form.fileTree.FileStatusList.SelectedItem?.Item.Name == "src/followed.txt"
                    && form.fileTree.FileViewer.TextEditor.Text.Contains("followed file", StringComparison.Ordinal));

                TreeView tree = form.fileTree.FileStatusList.FindControl<TreeView>("tvFiles")!;
                ListBox list = form.fileTree.FileStatusList.FindControl<ListBox>("lstFiles")!;
                tree.IsVisible.Should().BeTrue();
                list.IsVisible.Should().BeFalse();
                form.fileTree.FileStatusList.SelectedRelativePath.Should().Be(RelativePath.From("src/followed.txt"));
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_file_tree_should_clear_empty_selection_and_refill_without_retaining_the_previous_file(bool clearWhileHidden)
    {
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision is not null);
                GitRevision revision = form.RevisionGrid.GetSelectedRevisions().Single();
                form.CommitInfoTabControl.SelectedItem = form.TreeTabPage;
                await WaitUntilAsync(() =>
                    form.fileTree.DisplayedRevision?.ObjectId == revision.ObjectId
                    && form.fileTree.FileStatusList.SelectedItem?.Item.Name == "tracked.txt"
                    && form.fileTree.FileViewer.TextEditor.Text == "content");

                if (clearWhileHidden)
                {
                    form.CommitInfoTabControl.SelectedItem = form.CommitInfoTabPage;
                    Dispatcher.UIThread.RunJobs();
                }

                ListBox revisions = form.RevisionGrid._gridView;
                (revisions.SelectedItems
                    ?? throw new AssertionException("The actual revision grid must retain its selection collection.")).Clear();
                form.RevisionGrid.GetSelectedRevisions().Should().BeEmpty();
                if (clearWhileHidden)
                {
                    (form.fileTree.DisplayedRevision?.ObjectId).Should().Be(revision.ObjectId,
                        "the original defers hidden File tree updates until that tab is selected");
                    form.CommitInfoTabControl.SelectedItem = form.TreeTabPage;
                }

                await WaitUntilAsync(() =>
                    form.fileTree.DisplayedRevision is null
                    && form.fileTree.FileStatusList.GitItemStatuses.Count == 0
                    && form.fileTree.FileViewer.TextEditor.Text.Length == 0);
                form.fileTree.FileStatusList.SelectedItem.Should().BeNull();

                form.RevisionGrid.SetSelectedRevision(revision.ObjectId).Should().BeTrue();
                await WaitUntilAsync(() =>
                    form.fileTree.DisplayedRevision?.ObjectId == revision.ObjectId
                    && form.fileTree.FileStatusList.SelectedItem?.Item.Name == "tracked.txt"
                    && form.fileTree.FileViewer.TextEditor.Text == "content");
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_script_file_options_should_follow_the_effective_lower_pane_visibility(bool fileTree)
    {
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            try
            {
                await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision is not null);
                RevisionDiffControl pane = fileTree ? form.fileTree : form.revisionDiff;
                TabItem page = fileTree ? form.TreeTabPage : form.DiffTabPage;
                form.CommitInfoTabControl.SelectedItem = page;
                await WaitUntilAsync(() =>
                    pane.FileStatusList.SelectedItem?.Item.Name == "tracked.txt"
                    && pane.FileViewer.TextEditor.Text.Length > 0);
                pane.IsEffectivelyVisible.Should().BeTrue();
                TopLevel.GetTopLevel(pane).Should().BeSameAs(form);
                RevisionDiffControl inactivePane = fileTree ? form.revisionDiff : form.fileTree;
                TopLevel.GetTopLevel(inactivePane).Should().BeNull(
                    "Avalonia detaches inactive tab contents instead of setting their local visibility false");
                form.GetScriptOptionsProvider().GetValues("SelectedRelativePaths")
                    .Should().Equal("tracked.txt".EscapeForCommandLine());

                Button splitToggle = form.FindControl<Button>("toggleSplitViewLayout")
                    ?? throw new AssertionException("The source split-view command must remain available.");
                Click(form, splitToggle, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                AppSettings.ShowSplitViewLayout.Value.Should().BeFalse();
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(page,
                    "hiding the panel does not change the retained selected tab");
                pane.IsEffectivelyVisible.Should().BeFalse();
                (pane.FileStatusList.SelectedItem?.Item.Name).Should().Be("tracked.txt",
                    "source hidden panes retain their data, but do not contribute script options");
                form.GetScriptOptionsProvider().Should().BeSameAs(ScriptOptionsProviderBase.Default);

                Click(form, splitToggle, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                pane.IsEffectivelyVisible.Should().BeTrue();
                TopLevel.GetTopLevel(pane).Should().BeSameAs(form);
                form.GetScriptOptionsProvider().GetValues("SelectedRelativePaths")
                    .Should().Equal("tracked.txt".EscapeForCommandLine());
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_diff_should_toggle_blame_in_the_existing_viewer()
    {
        bool originalUseDiffViewerForBlame = AppSettings.UseDiffViewerForBlame.Value;
        try
        {
            AppSettings.UseDiffViewerForBlame.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "\nsecond");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            try
            {
                form.Show();
                TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
                await WaitUntilAsync(() =>
                    loadingStatus.Text == "2 revisions");

                form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
                Dispatcher.UIThread.RunJobs();
                await WaitUntilAsync(() =>
                    form.fileStatusList.SelectedItem?.Item.Name == "tracked.txt"
                    && form.fileViewer.TextEditor.Text.Contains("+second", StringComparison.Ordinal));
                MenuItem blameMenu = form.fileStatusList.FindControl<MenuItem>("tsmiBlame")!;
                BlameControl blame = form.revisionDiff.FindControl<BlameControl>("BlameControl")!;

                blameMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitUntilAsync(() =>
                    blame.IsVisible
                    && blame.BlameFile.TextEditor.Text.Contains("second", StringComparison.Ordinal));
                blameMenu.IsChecked.Should().BeTrue();
                form.fileViewer.IsVisible.Should().BeFalse();

                blameMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitUntilAsync(() =>
                    form.fileViewer.IsVisible
                    && form.fileViewer.TextEditor.Text.Contains("+second", StringComparison.Ordinal));
                blame.IsVisible.Should().BeFalse();
                blameMenu.IsChecked.Should().BeFalse();
            }
            finally
            {
                Stopwatch closeStopwatch = Stopwatch.StartNew();
                form.Close();
                closeStopwatch.Stop();
                closeStopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5),
                    "switching away from Blame must not leave an owner task waiting on the unpumped Avalonia dispatcher");
            }
        }
        finally
        {
            AppSettings.UseDiffViewerForBlame.Value = originalUseDiffViewerForBlame;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_diff_should_open_file_tree_in_blame_mode_when_configured()
    {
        bool originalUseDiffViewerForBlame = AppSettings.UseDiffViewerForBlame.Value;
        try
        {
            AppSettings.UseDiffViewerForBlame.Value = false;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "\nsecond");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            try
            {
                form.Show();
                TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
                await WaitUntilAsync(() =>
                    loadingStatus.Text == "2 revisions");

                form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
                Dispatcher.UIThread.RunJobs();
                await WaitUntilAsync(() =>
                    form.fileStatusList.SelectedItem?.Item.Name == "tracked.txt");
                form.fileStatusList.FindControl<MenuItem>("tsmiBlame")!
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                BlameControl blame = form.fileTree.FindControl<BlameControl>("BlameControl")!;
                await WaitUntilAsync(() =>
                    ReferenceEquals(form.CommitInfoTabControl.SelectedItem, form.TreeTabPage)
                    && form.fileTree.FileStatusList.SelectedItem?.Item.Name == "tracked.txt"
                    && blame.IsVisible
                    && blame.BlameFile.TextEditor.Text.Contains("second", StringComparison.Ordinal));
                form.fileTree.FileStatusList.FindControl<MenuItem>("tsmiBlame")!.IsChecked.Should().BeTrue();
                form.fileTree.FileViewer.IsVisible.Should().BeFalse();
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.UseDiffViewerForBlame.Value = originalUseDiffViewerForBlame;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task FormBrowse_gpg_tab_should_load_lazily_and_ignore_stale_results()
    {
        bool originalShowGpgInformation = AppSettings.ShowGpgInformation.Value;
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.ShowGpgInformation.Value = true;
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.WriteAllText(Path.Combine(_workingDirectory, "second.txt"), "second commit");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "second.txt" });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "second commit".Quote() });

            ConcurrentDictionary<ObjectId, TaskCompletionSource<GpgInfo?>> completions = [];
            IGpgInfoProvider provider = Substitute.For<IGpgInfoProvider>();
            ConcurrentDictionary<ObjectId, CancellationToken> cancellationTokens = [];
            provider.LoadGpgInfoAsync(Arg.Any<GitRevision?>(), Arg.Any<CancellationToken>()).Returns(callInfo =>
            {
                GitRevision revision = callInfo.Arg<GitRevision>();
                TaskCompletionSource<GpgInfo?> completion = new();
                completions[revision.ObjectId] = completion;
                cancellationTokens[revision.ObjectId] = callInfo.Arg<CancellationToken>();
                return completion.Task;
            });

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            SetGpgInfoProvider(form, provider);
            try
            {
                form.Show();
                TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
                await WaitUntilAsync(() => loadingStatus.Text == "2 revisions");

                GitRevision headRevision = form.RevisionGrid.SelectedRevision!;
                ObjectId parentId = headRevision.FirstParentId;
                await WaitUntilAsync(() => form.GpgInfoTabPage.IsVisible);
                form.GpgInfoTabPage.IsVisible.Should().BeTrue();
                form.CommitInfoTabControl.Items.IndexOf(form.GpgInfoTabPage)
                    .Should().Be(form.CommitInfoTabControl.Items.IndexOf(form.TreeTabPage) + 1);
                ContentPresenter pageHost = form.CommitInfoTabControl.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(presenter => presenter.Name == "PART_SelectedContentHost");
                pageHost.Margin.Should().Be(new Thickness(1, 0, 1, 1));
                _ = provider.DidNotReceive().LoadGpgInfoAsync(Arg.Any<GitRevision?>(), Arg.Any<CancellationToken>());

                Click(form, form.GpgInfoTabPage, MouseButton.Left);
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.GpgInfoTabPage);
                await WaitUntilAsync(() => completions.ContainsKey(headRevision.ObjectId));
                form.GpgInfoTabPage.IsFocused.Should().BeTrue();
                form.revisionGpgInfo1.IsKeyboardFocusWithin.Should().BeFalse();

                form.PressKey(Key.D5, PhysicalKey.Digit5, RawInputModifiers.Control);
                Dispatcher.UIThread.RunJobs();
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.GpgInfoTabPage);
                form.revisionGpgInfo1.IsKeyboardFocusWithin.Should().BeTrue();
                _ = provider.Received(1).LoadGpgInfoAsync(headRevision, Arg.Any<CancellationToken>());
                form.revisionGpgInfo1.Bounds.Should().Be(new Rect(pageHost.Bounds.Size));
                form.revisionGpgInfo1.Background.Should().BeNull("the native GPG host leaves the tab background visible");
                form.revisionGpgInfo1.FindControl<TextBox>("txtCommitGpgInfo")!.Text.Should().Be(GitUI.TranslatedStrings.LoadingData);
                cancellationTokens[headRevision.ObjectId].CanBeCanceled.Should().BeTrue();

                ListBox revisions = form.RevisionGrid._gridView;
                GitRevision parent = revisions.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == parentId);
                await WaitUntilAsync(() => revisions.ContainerFromItem(parent) is { IsEffectivelyVisible: true });
                Click(form, revisions.ContainerFromItem(parent)!, MouseButton.Left);
                form.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(parentId);
                await WaitUntilAsync(() => completions.ContainsKey(parentId));
                cancellationTokens[headRevision.ObjectId].IsCancellationRequested.Should().BeTrue();
                form.revisionGpgInfo1.FindControl<TextBox>("txtCommitGpgInfo")!.Text.Should().Be(GitUI.TranslatedStrings.LoadingData);
                form.revisionGpgInfo1.FindControl<Image>("commitSignPicture")!.IsVisible.Should().BeFalse();
                completions[parentId].SetResult(new GpgInfo(
                    CommitStatus.MissingPublicKey,
                    "current revision signature",
                    TagStatus.TagNotSigned,
                    TagVerificationMessage: null));

                TextBox commitInfo = form.revisionGpgInfo1.FindControl<TextBox>("txtCommitGpgInfo")!;
                TextBox tagInfo = form.revisionGpgInfo1.FindControl<TextBox>("txtTagGpgInfo")!;
                Image commitPicture = form.revisionGpgInfo1.FindControl<Image>("commitSignPicture")!;
                Image tagPicture = form.revisionGpgInfo1.FindControl<Image>("tagSignPicture")!;
                await WaitUntilAsync(() => commitInfo.Text == "current revision signature");
                tagInfo.Text.Should().Be("Tag is not signed");
                tagInfo.IsVisible.Should().BeTrue();
                commitPicture.Source.Should().BeSameAs(GitUI.Properties.Images.CommitSignatureWarning);
                tagPicture.IsVisible.Should().BeFalse();

                completions[headRevision.ObjectId].SetResult(new GpgInfo(
                    CommitStatus.GoodSignature,
                    "stale revision signature",
                    TagStatus.OneGood,
                    "stale tag signature"));
                Dispatcher.UIThread.RunJobs();
                commitInfo.Text.Should().Be("current revision signature");

                form.RefreshGpgInfo(new GitRevision(ObjectId.WorkTreeId));
                form.GpgInfoTabPage.IsVisible.Should().BeFalse();
                form.CommitInfoTabControl.Items.Should().NotContain(form.GpgInfoTabPage);
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.CommitInfoTabPage);

                AppSettings.ShowGpgInformation.Value = false;
                form.RefreshGpgInfo(headRevision);
                form.GpgInfoTabPage.IsVisible.Should().BeFalse();
                form.CommitInfoTabControl.Items.Should().NotContain(form.GpgInfoTabPage);

                AppSettings.ShowGpgInformation.Value = true;
                form.RefreshGpgInfo(headRevision);
                form.RefreshGpgInfo(headRevision);
                form.CommitInfoTabControl.Items.Cast<object>().Count(item => item == form.GpgInfoTabPage).Should().Be(1);
                form.CommitInfoTabControl.Items.IndexOf(form.GpgInfoTabPage)
                    .Should().Be(form.CommitInfoTabControl.Items.IndexOf(form.TreeTabPage) + 1);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.ShowGpgInformation.Value = originalShowGpgInformation;
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_should_preserve_a_later_tab_selection_when_GPG_membership_changes()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowGpgInformation.Value = true;
        AppSettings.ShowOutputHistoryAsTab.Value = true;
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head
                && form.CommitInfoTabControl.Items.Contains(form.GpgInfoTabPage));
            TabItem output = form.CommitInfoTabControl.Items.OfType<TabItem>().Single(tab => tab.Name == "OutputHistoryTab");
            form.CommitInfoTabControl.Items.IndexOf(output)
                .Should().BeGreaterThan(form.CommitInfoTabControl.Items.IndexOf(form.GpgInfoTabPage));
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            Dispatcher.UIThread.RunJobs();

            AppSettings.ShowGpgInformation.Value = false;
            form.CommitInfoTabControl.SelectedItem = output;
            await WaitUntilAsync(() => !form.CommitInfoTabControl.Items.Contains(form.GpgInfoTabPage));
            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(output);

            AppSettings.ShowGpgInformation.Value = true;
            form.CommitInfoTabControl.SelectedItem = form.TreeTabPage;
            form.CommitInfoTabControl.SelectedItem = output;
            await WaitUntilAsync(() => form.CommitInfoTabControl.Items.Contains(form.GpgInfoTabPage));
            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(output);
            form.CommitInfoTabControl.Items.IndexOf(form.GpgInfoTabPage)
                .Should().Be(form.CommitInfoTabControl.Items.IndexOf(form.TreeTabPage) + 1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(CommitInfoPosition.BelowList)]
    [TestCase(CommitInfoPosition.RightwardFromList)]
    public async Task FormBrowse_gpg_tab_should_leave_the_workspace_when_selecting_a_real_worktree_row(CommitInfoPosition position)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowGpgInformation.Value = true;
        AppSettings.CommitInfoPosition.Value = position;
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        AppSettings.ShowGitStatusForArtificialCommits.Value = false;
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "uncommitted");
        IGpgInfoProvider provider = Substitute.For<IGpgInfoProvider>();
        provider.LoadGpgInfoAsync(Arg.Any<GitRevision?>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<GpgInfo?>(null));
        FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        SetGpgInfoProvider(form, provider);
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head
                && form.GpgInfoTabPage.IsVisible
                && form.RevisionGrid._gridView.Items.OfType<GitRevision>().Any(revision => revision.ObjectId == ObjectId.WorkTreeId));
            form.CommitInfoTabControl.SelectedItem = form.GpgInfoTabPage;
            form.RevisionGrid.SetSelectedRevision(ObjectId.WorkTreeId).Should().BeTrue();
            await WaitUntilAsync(() => !form.GpgInfoTabPage.IsVisible);

            form.CommitInfoTabControl.Items.Should().NotContain(form.GpgInfoTabPage);
            TabItem expected = position == CommitInfoPosition.BelowList ? form.CommitInfoTabPage : form.DiffTabPage;
            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(expected);

            form.RevisionGrid.SetSelectedRevision(head).Should().BeTrue();
            await WaitUntilAsync(() => form.GpgInfoTabPage.IsVisible);
            form.CommitInfoTabControl.Items.IndexOf(form.GpgInfoTabPage)
                .Should().Be(form.CommitInfoTabControl.Items.IndexOf(form.TreeTabPage) + 1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormBrowse_should_cancel_an_unfinished_gpg_load_when_closed()
    {
        bool originalShowGpgInformation = AppSettings.ShowGpgInformation.Value;
        try
        {
            AppSettings.ShowGpgInformation.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            TaskCompletionSource<GpgInfo?> unfinishedLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IGpgInfoProvider provider = Substitute.For<IGpgInfoProvider>();
            CancellationToken providerCancellationToken = default;
            provider.LoadGpgInfoAsync(Arg.Any<GitRevision?>(), Arg.Any<CancellationToken>()).Returns(callInfo =>
            {
                providerCancellationToken = callInfo.Arg<CancellationToken>();
#pragma warning disable VSTHRD003 // The fake provider deliberately owns an unfinished task to prove browser cancellation does not wait for it.
                return unfinishedLoad.Task;
#pragma warning restore VSTHRD003
            });

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            SetGpgInfoProvider(form, provider);
            try
            {
                form.Show();
                TextBlock loadingStatus = form.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
                await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");

                form.CommitInfoTabControl.SelectedItem = form.GpgInfoTabPage;
                Dispatcher.UIThread.RunJobs();
                await WaitUntilAsync(() => provider.ReceivedCalls().Any());
                form.RefreshGpgInfo(new GitRevision(ObjectId.WorkTreeId));
                Dispatcher.UIThread.RunJobs();

                providerCancellationToken.IsCancellationRequested.Should().BeTrue();

                Stopwatch stopwatch = Stopwatch.StartNew();
                form.Close();
                stopwatch.Stop();

                stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5),
                    "closing the browser must cancel its pending GPG wait instead of blocking for the task-manager timeout");
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.Close();
                }
            }
        }
        finally
        {
            AppSettings.ShowGpgInformation.Value = originalShowGpgInformation;
        }
    }

    [AvaloniaTest]
    public async Task Revision_grid_notes_provider_should_load_and_render_git_notes()
    {
        bool originalShowNotesColumn = AppSettings.ShowGitNotesColumn.Value;
        bool originalShowGitNotes = AppSettings.ShowGitNotes;
        bool originalShowToolTips = AppSettings.ShowRevisionGridTooltips.Value;
        try
        {
            AppSettings.ShowGitNotesColumn.Value = true;
            AppSettings.ShowGitNotes.Value = false;
            AppSettings.ShowRevisionGridTooltips.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("notes")
            {
                "add",
                "-m",
                "First note\nSecond note".Quote(),
            }).Should().BeTrue();

            GitUICommands commands = new(_serviceContainer, module);
            FormBrowse form = new(commands, new BrowseArguments());
            try
            {
                form.Show();
                RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                    ?? throw new InvalidOperationException("Revision grid was not created.");
                TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")
                    ?? throw new InvalidOperationException("Revision loading status was not created.");

                await WaitUntilAsync(() => loadingStatus.Text == "1 revisions");

                TextBlock notesCell = revisionGrid.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Single(textBlock => textBlock.Classes.Contains("revision-notes-cell"));
                notesCell.Text.Should().Be("First note");
                ToolTip.GetTip(notesCell).Should().Be("First note\nSecond note");
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.ShowGitNotesColumn.Value = originalShowNotesColumn;
            AppSettings.ShowGitNotes.Value = originalShowGitNotes;
            AppSettings.ShowRevisionGridTooltips.Value = originalShowToolTips;
        }
    }

    [AvaloniaTest]
    public async Task Revision_grid_should_highlight_the_selected_author_and_expose_lane_tooltips()
    {
        bool originalShowAuthor = AppSettings.ShowAuthorNameColumn;
        bool originalShowToolTips = AppSettings.ShowRevisionGridTooltips.Value;
        try
        {
            AppSettings.ShowAuthorNameColumn.Value = true;
            AppSettings.ShowRevisionGridTooltips.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            ObjectId initialCommit = module.GetCurrentCheckout();
            module.SetSetting("user.name", "Second Author");
            module.SetSetting("user.email", "second@example.com");
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });
            ObjectId secondCommit = module.GetCurrentCheckout();

            FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            try
            {
                form.Show();
                RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                    ?? throw new InvalidOperationException("Revision grid was not created.");
                TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")
                    ?? throw new InvalidOperationException("Revision loading status was not created.");
                await WaitUntilAsync(() => loadingStatus.Text == "2 revisions" && revisionGrid.SelectedRevision is not null);

                TextBlock[] authorCells =
                [
                    .. revisionGrid.GetVisualDescendants()
                        .OfType<TextBlock>()
                        .Where(textBlock => textBlock.Classes.Contains("revision-author-cell")),
                ];
                authorCells.Single(cell => cell.Text == "Second Author").FontWeight
                    .Should().Be(Avalonia.Media.FontWeight.Bold);
                authorCells.Single(cell => cell.Text == "Avalonia Test").FontWeight
                    .Should().Be(Avalonia.Media.FontWeight.Normal);

                RevisionGraphColumnProvider graphProvider =
                    (RevisionGraphColumnProvider)revisionGrid.ColumnProviders[0];
                graphProvider.TryGetToolTip(x: 1, revisionGrid.SelectedRevision!, out string? graphToolTip)
                    .Should().BeTrue();
                graphToolTip.Should().Contain(revisionGrid.SelectedRevision!.Guid);

                revisionGrid.SetSelectedRevision(initialCommit).Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                authorCells.Single(cell => cell.Text == "Avalonia Test").FontWeight
                    .Should().Be(Avalonia.Media.FontWeight.Bold);
                authorCells.Single(cell => cell.Text == "Second Author").FontWeight
                    .Should().Be(Avalonia.Media.FontWeight.Normal);

                IGitRef relatedRef = Substitute.For<IGitRef>();
                relatedRef.Guid.Returns(initialCommit.ToString());
                relatedRef.ObjectId.Returns(initialCommit);
                revisionGrid.SetSelectedRevision(secondCommit).Should().BeTrue();
                revisionGrid.TryGoToRelatedRef(relatedRef).Should().BeTrue();
                revisionGrid.SelectedRevision!.ObjectId.Should().Be(initialCommit);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.ShowAuthorNameColumn.Value = originalShowAuthor;
            AppSettings.ShowRevisionGridTooltips.Value = originalShowToolTips;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public async Task RevisionGrid_rebase_menu_should_match_current_branch_state()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        try
        {
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                ?? throw new InvalidOperationException("Revision grid was not created.");
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")
                ?? throw new InvalidOperationException("Revision loading status was not created.");
            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions" && revisionGrid.SelectedRevision is not null);

            ContextMenu contextMenu = revisionGrid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("Revision context menu was not created.");
            MenuItem rebaseOn = revisionGrid.FindControl<MenuItem>("rebaseOnToolStripMenuItem")
                ?? throw new InvalidOperationException("Rebase-on menu item was not created.");
            MenuItem rebase = revisionGrid.FindControl<MenuItem>("rebaseToolStripMenuItem")
                ?? throw new InvalidOperationException("Rebase menu item was not created.");
            MenuItem rebaseInteractively = revisionGrid.FindControl<MenuItem>("rebaseInteractivelyToolStripMenuItem")
                ?? throw new InvalidOperationException("Interactive-rebase menu item was not created.");
            MenuItem rebaseWithAdvancedOptions = revisionGrid.FindControl<MenuItem>("rebaseWithAdvOptionsToolStripMenuItem")
                ?? throw new InvalidOperationException("Advanced-rebase menu item was not created.");

            revisionGrid.OpenSelectedRevisionContextMenu(form);
            rebaseOn.IsVisible.Should().BeTrue("WinForms keeps the Rebase on parent available for a regular revision");
            rebaseOn.IsEnabled.Should().BeTrue();

            rebaseOn.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            rebase.IsEnabled.Should().BeFalse("the selected HEAD has no other branch to rebase onto");
            rebaseInteractively.IsEnabled.Should().BeFalse();
            rebaseWithAdvancedOptions.IsEnabled.Should().BeFalse();
            rebaseWithAdvancedOptions.InputGesture.Should().Be(new KeyGesture(Key.E, KeyModifiers.Control | KeyModifiers.Shift));
            WinFormsToolStripMenuSizer.GetShortcutDisplayString(rebaseWithAdvancedOptions).Should().Be("Ctrl+Shift+E");
            rebaseOn.IsSubMenuOpen = false;
            contextMenu.Close();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Revision_copy_submenu_should_keep_branch_and_tag_captions_noninteractive()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowTags.Value = true;
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "v1" }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        string branch = module.GetSelectedBranch();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1000, Height = 640 };
        form.Show();
        RevisionGridControl grid = form.RevisionGrid;
        ContextMenu menu = grid.FindControl<ContextMenu>("mainContextMenu")!;
        try
        {
            await WaitUntilAsync(() => grid.SelectedRevision is { } revision && revision.ObjectId == head
                && revision.Refs.Any(gitRef => gitRef.Name == branch) && revision.Refs.Any(gitRef => gitRef.Name == "v1"));
            grid.OpenSelectedRevisionContextMenu(form);
            CopyContextMenuItem copy = grid.FindControl<CopyContextMenuItem>("copyToClipboardToolStripMenuItem")!;
            copy.IsSubMenuOpen = true;
            await WaitUntilAsync(() => copy.Items.OfType<MenuItem>().Any(item => item.Classes.Contains("gitextensions-menu-caption")));

            MenuItem[] items = [.. copy.Items.OfType<MenuItem>()];
            MenuItem[] captions = [.. items.Where(item => item.Classes.Contains("gitextensions-menu-caption"))];
            captions.Should().HaveCount(2);
            captions.Should().OnlyContain(item => !item.IsEnabled && !item.Focusable && !item.IsHitTestVisible);
            items.Should().Contain(item => item.IsEnabled && item.IsHitTestVisible
                && item.Header!.ToString()!.Contains(branch, StringComparison.Ordinal));
        }
        finally
        {
            menu.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_revision_menu_underlines_should_survive_real_pointer_reopening(bool english)
    {
        using TranslationTestScope translationScope = new(english ? "English" : "");
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        string branch = module.GetSelectedBranch();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
        ContextMenu? menu = null;
        try
        {
            form.Show();
            RevisionGridControl grid = form.RevisionGrid;
            ListBox revisions = grid._gridView;
            await WaitUntilAsync(() => grid.SelectedRevision is { } revision
                && revision.ObjectId == head && revision.Refs.Any(gitRef => gitRef.Name == branch));
            menu = grid.FindControl<ContextMenu>("mainContextMenu")!;
            CopyContextMenuItem copy = grid.FindControl<CopyContextMenuItem>("copyToClipboardToolStripMenuItem")!;
            Size doubleTapSize = form.GetPlatformSettings()?.GetDoubleTapSize(PointerType.Mouse)
                ?? throw new InvalidOperationException("The platform must define pointer gesture bounds.");
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                form.UpdateLayout();
                ListBoxItem row = (ListBoxItem)revisions.ContainerFromIndex(0)!;
                Point point = row.TranslatePoint(new Point(
                    (row.Bounds.Width / 2) + ((attempt - 1) * (doubleTapSize.Width + 1)), row.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, RawInputModifiers.None);
                form.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
                await WaitUntilAsync(() => menu.IsOpen);
                TopLevel contextPopup = TopLevel.GetTopLevel(menu)!;
                AssertUnderlines(menu, contextPopup, $"{attempt}-context");
                Point copyPoint = copy.TranslatePoint(new Point(copy.Bounds.Width / 2, copy.Bounds.Height / 2), contextPopup)!.Value;
                contextPopup.MouseMove(copyPoint, RawInputModifiers.None);
                await WaitUntilAsync(() => copy.IsSubMenuOpen && copy.Items.OfType<MenuItem>().Any(item => item.Header?.ToString()?.StartsWith("_1:", StringComparison.Ordinal) == true));
                MenuItem first = copy.Items.OfType<MenuItem>().Single(item => item.Header?.ToString()?.StartsWith("_1:", StringComparison.Ordinal) == true);
                AssertUnderlines(copy, TopLevel.GetTopLevel(first)!, $"{attempt}-copy");
                for (int escape = 0; escape < 2 && menu.IsOpen; escape++)
                {
                    contextPopup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                    contextPopup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                }

                await WaitUntilAsync(() => !menu.IsOpen);
            }
        }
        finally
        {
            menu?.Close();
            form.Close();
        }

        return;

        void AssertUnderlines(ItemsControl owner, TopLevel popup, string part)
        {
            using WriteableBitmap? frame = popup.CaptureRenderedFrame();
            frame.Should().NotBeNull();
            if (Environment.GetEnvironmentVariable("GITEXT_REF_MENU_EVIDENCE") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                frame!.Save(Path.Combine(evidence, $"underlines-{english}-{part}.png"), PngBitmapEncoderOptions.Default);
            }

            AccessText[] captions = owner.Items.OfType<MenuItem>()
                .SelectMany(item => item.GetVisualDescendants().OfType<AccessText>()).Where(text => text.AccessKey != default).ToArray();
            captions.Should().NotBeEmpty();
            captions.Should().OnlyContain(text => text.ShowAccessKey, "the original keeps menu mnemonic underlines visible on every opening");
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormBrowse_revision_copy_mnemonics_should_remain_visible_and_execute_after_reopening(bool english)
    {
        using TranslationTestScope translationScope = new(english ? "English" : "");
        FieldInfo clipboardField = typeof(WinFormsShims.ShimHost).GetField("_clipboard", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? previousClipboard = clipboardField.GetValue(null);
        WinFormsShims.IClipboard clipboard = Substitute.For<WinFormsShims.IClipboard>();
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        string branch = module.GetSelectedBranch();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
        ContextMenu? menu = null;
        try
        {
            WinFormsShims.ShimHost.Clipboard = clipboard;
            form.Show();
            RevisionGridControl grid = form.RevisionGrid;
            ListBox revisions = grid._gridView;
            await WaitUntilAsync(() => grid.SelectedRevision is { } revision
                && revision.ObjectId == head && revision.Refs.Any(gitRef => gitRef.Name == branch));
            menu = grid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("The production revision menu was not created.");
            CopyContextMenuItem copy = grid.FindControl<CopyContextMenuItem>("copyToClipboardToolStripMenuItem")
                ?? throw new InvalidOperationException("The production Copy menu was not created.");
            Size doubleTapSize = form.GetPlatformSettings()?.GetDoubleTapSize(PointerType.Mouse)
                ?? throw new InvalidOperationException("The platform must define pointer gesture bounds.");
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                form.UpdateLayout();
                ListBoxItem row = (ListBoxItem)revisions.ContainerFromIndex(0)!;
                Point point = row.TranslatePoint(new Point(
                    (row.Bounds.Width / 2) + ((attempt - 1) * (doubleTapSize.Width + 1)), row.Bounds.Height / 2), form)
                    ?? throw new InvalidOperationException("The revision row must belong to Browse.");
                form.MouseMove(point, RawInputModifiers.None);
                form.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
                await WaitUntilAsync(() => menu.IsOpen);
                TopLevel contextPopup = TopLevel.GetTopLevel(menu)
                    ?? throw new InvalidOperationException("The context menu must have a real popup root.");
                using WriteableBitmap? contextFrame = contextPopup.CaptureRenderedFrame();
                contextFrame.Should().NotBeNull();
                if (Environment.GetEnvironmentVariable("GITEXT_REF_MENU_EVIDENCE") is { Length: > 0 } contextEvidence)
                {
                    Directory.CreateDirectory(contextEvidence);
                    contextFrame!.Save(Path.Combine(contextEvidence, $"mnemonic-{english}-{attempt}-context.png"), PngBitmapEncoderOptions.Default);
                }

                AccessText copyCaption = copy.GetVisualDescendants().OfType<AccessText>().Single();
                copyCaption.ShowAccessKey.Should().BeTrue("the original keeps context-menu mnemonics visible on every opening");
                contextPopup.KeyPress(Key.C, RawInputModifiers.None, PhysicalKey.C, keySymbol: "c");
                contextPopup.KeyTextInput("c");
                contextPopup.KeyRelease(Key.C, RawInputModifiers.None, PhysicalKey.C, keySymbol: "c");
                await WaitUntilAsync(() => copy.IsSubMenuOpen);
                copy.IsSubMenuOpen.Should().BeTrue("the unique Copy mnemonic must open its submenu without Enter");
                MenuItem first = copy.Items.OfType<MenuItem>().Single(item => item.Header?.ToString()?.StartsWith("_1:", StringComparison.Ordinal) == true);
                TopLevel childPopup = TopLevel.GetTopLevel(first)
                    ?? throw new InvalidOperationException("The Copy action must belong to its actual popup.");
                using WriteableBitmap? childFrame = childPopup.CaptureRenderedFrame();
                childFrame.Should().NotBeNull();
                if (Environment.GetEnvironmentVariable("GITEXT_REF_MENU_EVIDENCE") is { Length: > 0 } childEvidence)
                {
                    Directory.CreateDirectory(childEvidence);
                    childFrame!.Save(Path.Combine(childEvidence, $"mnemonic-{english}-{attempt}-copy.png"), PngBitmapEncoderOptions.Default);
                }

                first.GetVisualDescendants().OfType<AccessText>().Single().ShowAccessKey.Should().BeTrue();
                childPopup.KeyPress(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, keySymbol: "1");
                childPopup.KeyTextInput("1");
                childPopup.KeyRelease(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, keySymbol: "1");
                await WaitUntilAsync(() => !menu.IsOpen);
                clipboard.Received(attempt).SetText(branch);
                clipboard.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(WinFormsShims.IClipboard.SetText))
                    .Should().Be(attempt, "one numeric mnemonic must copy once and dismiss the menu");
                grid.GetSelectedRevisions().Should().ContainSingle().Which.ObjectId.Should().Be(head);
            }
        }
        finally
        {
            menu?.Close();
            form.Close();
            clipboardField.SetValue(null, previousClipboard);
        }
    }

    [AvaloniaTest]
    [TestCase(Key.Apps, RawInputModifiers.None)]
    [TestCase(Key.F10, RawInputModifiers.Shift)]
    public async Task FormBrowse_context_menu_keys_should_open_the_real_revision_menu(Key key, RawInputModifiers modifiers)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId head = module.GetCurrentCheckout();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
        ContextMenu? menu = null;
        form.Show();
        try
        {
            RevisionGridControl grid = form.RevisionGrid;
            ListBox revisions = grid._gridView;
            await WaitUntilAsync(() => revisions.ItemCount == 1 && grid.SelectedRevision?.ObjectId == head);
            menu = grid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("The production revision menu was not created.");
            int doubleClickCount = 0;
            grid.DoubleClickRevision += (_, _) => doubleClickCount++;
            int openingCount = 0;
            menu.Opening += (_, _) => openingCount++;
            PhysicalKey physicalKey = key == Key.Apps ? PhysicalKey.ContextMenu : PhysicalKey.F10;
            Size doubleTapSize = form.GetPlatformSettings()?.GetDoubleTapSize(PointerType.Mouse)
                ?? throw new InvalidOperationException("The platform must define pointer gesture bounds.");
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                form.UpdateLayout();
                ListBoxItem row = (ListBoxItem)revisions.ContainerFromIndex(0)!;
                Point point = row.TranslatePoint(new Point(
                    (row.Bounds.Width / 2) + ((attempt - 1) * (doubleTapSize.Width + 1)), row.Bounds.Height / 2), form)
                    ?? throw new InvalidOperationException("The revision row must belong to Browse.");
                form.MouseMove(point, RawInputModifiers.None);
                form.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                doubleClickCount.Should().Be(0, "each row input must be a single click, not the Commit Diff command");
                revisions.IsKeyboardFocusWithin.Should().BeTrue($"a single row click must focus the grid (attempt {attempt}, double clicks {doubleClickCount})");

                form.KeyPress(key, modifiers, physicalKey, keySymbol: null);
                form.KeyRelease(key, modifiers, physicalKey, keySymbol: null);
                await WaitUntilAsync(() => menu.IsOpen);
                Dispatcher.UIThread.RunJobs();

                menu.IsOpen.Should().BeTrue("the matching key release must not dismiss the context menu");
                openingCount.Should().Be(attempt, "one real key gesture must raise Opening exactly once");
                grid.GetSelectedRevisions().Should().ContainSingle().Which.ObjectId.Should().Be(head);
                menu.Items.OfType<CopyContextMenuItem>().Should().ContainSingle().Which.IsEffectivelyEnabled.Should().BeTrue();
                TopLevel popup = TopLevel.GetTopLevel(menu)
                    ?? throw new InvalidOperationException("The real context menu must have a popup root.");
                using WriteableBitmap? frame = popup.CaptureRenderedFrame();
                frame.Should().NotBeNull("the menu must actually render, not just set IsOpen");
                popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                form.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                await WaitUntilAsync(() => !menu.IsOpen);
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            menu?.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.4")]
    public async Task RevisionGrid_context_menu_should_route_the_selected_revision()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/origin/main", "HEAD" });
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        FormBrowse form = new(commands, new BrowseArguments());
        try
        {
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                ?? throw new InvalidOperationException("Revision grid was not created.");
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")
                ?? throw new InvalidOperationException("Revision loading status was not created.");
            await WaitUntilAsync(() => loadingStatus.Text == "1 revisions" && revisionGrid.SelectedRevision is not null);

            ContextMenu contextMenu = revisionGrid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("Revision context menu was not created.");
            MenuItem checkoutBranch = revisionGrid.FindControl<MenuItem>("checkoutBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Checkout-branch menu item was not created.");
            MenuItem pushBranch = revisionGrid.FindControl<MenuItem>("tsmiPushBranch")
                ?? throw new InvalidOperationException("Push-branch menu item was not created.");
            MenuItem mergeBranch = revisionGrid.FindControl<MenuItem>("mergeBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Merge-branch menu item was not created.");
            MenuItem resetCurrentBranch = revisionGrid.FindControl<MenuItem>("resetCurrentBranchToHereToolStripMenuItem")
                ?? throw new InvalidOperationException("Reset-current-branch menu item was not created.");
            MenuItem createBranch = revisionGrid.FindControl<MenuItem>("createNewBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Create-branch menu item was not created.");
            MenuItem renameBranch = revisionGrid.FindControl<MenuItem>("renameBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Rename-branch menu item was not created.");
            MenuItem deleteBranch = revisionGrid.FindControl<MenuItem>("deleteBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Delete-branch menu item was not created.");
            MenuItem createTag = revisionGrid.FindControl<MenuItem>("createTagToolStripMenuItem")
                ?? throw new InvalidOperationException("Create-tag menu item was not created.");
            MenuItem archiveRevision = revisionGrid.FindControl<MenuItem>("archiveRevisionToolStripMenuItem")
                ?? throw new InvalidOperationException("Archive-revision menu item was not created.");
            MenuItem cherryPick = revisionGrid.FindControl<MenuItem>("cherryPickCommitToolStripMenuItem")
                ?? throw new InvalidOperationException("Cherry-pick menu item was not created.");
            MenuItem revertCommit = revisionGrid.FindControl<MenuItem>("revertCommitToolStripMenuItem")
                ?? throw new InvalidOperationException("Revert-commit menu item was not created.");
            MenuItem archive = form.FindControl<MenuItem>("archiveToolStripMenuItem")
                ?? throw new InvalidOperationException("Archive menu item was not created.");
            CopyContextMenuItem copy = revisionGrid.FindControl<CopyContextMenuItem>("copyToClipboardToolStripMenuItem")
                ?? throw new InvalidOperationException("Copy menu item was not created.");
            MenuItem rebase = revisionGrid.FindControl<MenuItem>("rebaseToolStripMenuItem")
                ?? throw new InvalidOperationException("Rebase menu item was not created.");
            MenuItem editCommit = revisionGrid.FindControl<MenuItem>("editCommitToolStripMenuItem")
                ?? throw new InvalidOperationException("Edit-commit menu item was not created.");
            MenuItem rewordCommit = revisionGrid.FindControl<MenuItem>("rewordCommitToolStripMenuItem")
                ?? throw new InvalidOperationException("Reword-commit menu item was not created.");
            MenuItem view = revisionGrid.FindControl<MenuItem>("viewToolStripMenuItem")
                ?? throw new InvalidOperationException("View menu item was not created.");
            MenuItem navigate = revisionGrid.FindControl<MenuItem>("navigateToolStripMenuItem")
                ?? throw new InvalidOperationException("Navigate menu item was not created.");
            MenuItem openCommitsWithDiffTool = revisionGrid.FindControl<MenuItem>("openCommitsWithDiffToolMenuItem")
                ?? throw new InvalidOperationException("Open-commits-with-difftool item was not created.");

            (string Name, ThemeVariant Variant)[] themes =
            [
                ("Light", ThemeVariant.Light),
                ("Dark", ThemeVariant.Dark),
            ];
            int opening = 0;
            foreach ((string themeName, ThemeVariant themeVariant) in themes)
            {
                form.RequestedThemeVariant = themeVariant;
                revisionGrid.OpenSelectedRevisionContextMenu(form, opening++);

                TopLevel contextMenuRoot = TopLevel.GetTopLevel(contextMenu)
                    ?? throw new InvalidOperationException("Revision context menu did not open in a top level.");
                WriteableBitmap? contextMenuFrame = contextMenuRoot.CaptureRenderedFrame();
                contextMenuFrame.Should().NotBeNull($"the opened context menu should render in {themeName}");
                copy.Bounds.Height.Should().BeGreaterThan(0);
                deleteBranch.IsVisible.Should().BeTrue();
                deleteBranch.IsEnabled.Should().BeTrue();
                deleteBranch.Bounds.Height.Should().BeGreaterThan(0);
                navigate.Items.OfType<MenuItem>().Should().OnlyContain(
                    item => item.IsEnabled,
                    "WinForms leaves revision navigation entries enabled and lets unavailable commands no-op");
                openCommitsWithDiffTool.IsEnabled.Should().BeFalse(
                    "WinForms requires both comparison revisions before enabling the difftool command");
                view.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                WriteableBitmap? viewMenuFrame = contextMenuRoot.CaptureRenderedFrame();
                viewMenuFrame.Should().NotBeNull($"the opened revision View menu should render in {themeName}");
                if (Environment.GetEnvironmentVariable("GITEXT_CAPTURE_REVISION_CONTEXT_MENU") == "1")
                {
                    string captureDirectory = Path.Combine(Path.GetTempPath(), "gitextensions-avalonia-revision-context");
                    Directory.CreateDirectory(captureDirectory);
                    using FileStream stream = File.Create(Path.Combine(captureDirectory, $"{themeName}.png"));
                    contextMenuFrame!.Save(stream, PngBitmapEncoderOptions.Default);
                    using FileStream viewStream = File.Create(Path.Combine(captureDirectory, $"{themeName}.View.png"));
                    viewMenuFrame!.Save(viewStream, PngBitmapEncoderOptions.Default);
                }

                view.IsSubMenuOpen = false;
                contextMenu.Close();
            }

            ObjectId selectedObjectId = revisionGrid.SelectedRevision!.ObjectId;
            checkoutBranch.IsEnabled.Should().BeTrue();
            pushBranch.IsEnabled.Should().BeTrue();
            mergeBranch.IsEnabled.Should().BeTrue();
            resetCurrentBranch.IsVisible.Should().BeTrue();
            createBranch.IsEnabled.Should().BeTrue();
            renameBranch.IsEnabled.Should().BeTrue();
            deleteBranch.IsEnabled.Should().BeTrue();
            createTag.IsEnabled.Should().BeTrue();
            archiveRevision.IsVisible.Should().BeTrue();
            cherryPick.IsVisible.Should().BeTrue();
            revertCommit.IsVisible.Should().BeTrue();
            archive.IsEnabled.Should().BeTrue();
            editCommit.IsEnabled.Should().BeTrue();
            rewordCommit.IsEnabled.Should().BeTrue();
            copy.Items.Should().NotBeEmpty();

            checkoutBranch.Items.Should().HaveCount(3);
            checkoutBranch.Items[1].Should().BeOfType<GitUI.Compat.WinFormsControls.ToolStripSeparator>();
            MenuItem checkoutRemoteMain = checkoutBranch.Items.OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "origin/main");
            MenuItem checkoutFeature = checkoutBranch.Items.OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "feature");
            MenuItem pushFeature = pushBranch.Items.Cast<MenuItem>()
                .Single(item => item.Header?.ToString() == "feature");
            MenuItem mergeFeature = mergeBranch.Items.Cast<MenuItem>()
                .Single(item => item.Header?.ToString() == "feature");
            MenuItem renameFeature = renameBranch.Items.Cast<MenuItem>()
                .Single(item => item.Header?.ToString() == "feature");
            MenuItem deleteFeature = deleteBranch.Items.OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "feature");
            MenuItem deleteRemoteMain = deleteBranch.Items.OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "origin/main");

            checkoutFeature.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            checkoutRemoteMain.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            pushFeature.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            mergeFeature.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            renameFeature.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            deleteFeature.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            deleteRemoteMain.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            createBranch.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            createTag.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            archiveRevision.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            cherryPick.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            revertCommit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            archive.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            commands.Received(1).StartCheckoutBranch(form, "feature");
            commands.Received(1).StartCheckoutRemoteBranch(form, "origin/main");
            bool pushCompleted;
            commands.Received(1).StartPushDialog(form, false, false, out pushCompleted, "feature");
            commands.Received(1).StartMergeBranchDialog(form, "feature");
            commands.Received(1).StartRenameDialog(form, "feature");
            commands.Received(1).StartDeleteBranchDialog(form, "feature");
            commands.Received(1).StartDeleteRemoteBranchDialog(form, "origin/main");
            commands.Received(1).StartCreateBranchDialog(form, selectedObjectId);
            commands.Received(1).StartCreateTagDialog(
                form,
                Arg.Is<GitRevision>(revision => revision.ObjectId == selectedObjectId));
            commands.Received(2).StartArchiveDialog(
                form,
                Arg.Is<GitRevision>(revision => revision.ObjectId == selectedObjectId),
                null,
                null);
            commands.Received(1).StartCherryPickDialog(
                form,
                Arg.Is<IEnumerable<GitRevision>>(revisions => revisions.Single().ObjectId == selectedObjectId));
            commands.Received(1).StartRevertCommitDialog(
                form,
                Arg.Is<GitRevision>(revision => revision.ObjectId == selectedObjectId));

            bool originalDontConfirmRebase = AppSettings.DontConfirmRebase.Value;
            try
            {
                AppSettings.DontConfirmRebase.Value = true;
                rebase.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                commands.Received(1).StartRebase(form, "feature");
            }
            finally
            {
                AppSettings.DontConfirmRebase.Value = originalDontConfirmRebase;
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(RawInputModifiers.None, false, true)]
    [TestCase(RawInputModifiers.Shift, false, false)]
    [TestCase(RawInputModifiers.None, true, false)]
    [TestCase(RawInputModifiers.Control, true, true)]
    [TestCase(RawInputModifiers.Control | RawInputModifiers.Shift, false, true)]
    public async Task RevisionGrid_ref_context_menu_should_filter_actions_and_restore_the_full_menu(
        RawInputModifiers modifiers,
        bool alwaysShowAdvanced,
        bool focused)
    {
        bool previousAlwaysShowAdvanced = AppSettings.AlwaysShowAdvOpt;
        AppSettings.AlwaysShowAdvOpt.Value = alwaysShowAdvanced;
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "other" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "release" }).Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        FormBrowse form = new(commands, new BrowseArguments()) { Width = 1400, Height = 850 };
        try
        {
            form.Show();
            RevisionGridControl grid = form.RevisionGrid;
            await WaitUntilAsync(() => grid.SelectedRevision is not null
                && grid.GetVisualDescendants().OfType<RevisionGridRefRenderer.RefLabelControl>()
                    .Any(label => label.GitRef?.Name == "feature" && label.Bounds.Width > 0));
            using WriteableBitmap? initialFrame = form.CaptureRenderedFrame();
            RevisionGridRefRenderer.RefLabelControl label = grid.GetVisualDescendants()
                .OfType<RevisionGridRefRenderer.RefLabelControl>()
                .First(label => label.GitRef?.Name == "feature");
            ContextMenu menu = grid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("Missing revision menu.");
            MenuItem otherActions = grid.FindControl<MenuItem>("tsmiOtherActions")
                ?? throw new InvalidOperationException("Missing other actions.");
            MenuItem rename = grid.FindControl<MenuItem>("renameBranchToolStripMenuItem")
                ?? throw new InvalidOperationException("Missing rename menu.");
            MenuItem createTag = grid.FindControl<MenuItem>("createTagToolStripMenuItem")
                ?? throw new InvalidOperationException("Missing create tag menu.");
            MenuItem deleteTag = grid.FindControl<MenuItem>("deleteTagToolStripMenuItem")
                ?? throw new InvalidOperationException("Missing delete tag menu.");
            CopyContextMenuItem copy = grid.FindControl<CopyContextMenuItem>("copyToClipboardToolStripMenuItem")
                ?? throw new InvalidOperationException("Missing copy menu.");
            Avalonia.Point point = Avalonia.VisualExtensions.TranslatePoint(label, new Avalonia.Point(label.Bounds.Width / 2, label.Bounds.Height / 2), form)
                ?? throw new InvalidOperationException("The ref label is not attached.");
            if (Environment.GetEnvironmentVariable("GITEXT_REF_MENU_EVIDENCE") is { Length: > 0 } initialEvidenceDirectory)
            {
                Directory.CreateDirectory(initialEvidenceDirectory);
                initialFrame?.Save(Path.Combine(initialEvidenceDirectory, $"ref-initial-{modifiers}-{alwaysShowAdvanced}.png"), PngBitmapEncoderOptions.Default);
            }

            Avalonia.Visual? hit = form.InputHitTest(point) as Avalonia.Visual;
            ReferenceEquals(hit?.GetSelfAndVisualAncestors()
                .OfType<RevisionGridRefRenderer.RefLabelControl>().FirstOrDefault(), label).Should().BeTrue(
                    $"the pointer at {point} must hit the ref label at {label.Bounds}, not {hit?.GetType().Name}");
            form.MouseMove(new Avalonia.Point(form.Bounds.Width - 1, form.Bounds.Height - 1));
            Dispatcher.UIThread.RunJobs();
            form.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            form.MouseDown(point, MouseButton.Right, modifiers);
            form.MouseUp(point, MouseButton.Right, modifiers);
            Dispatcher.UIThread.RunJobs();

            if (Environment.GetEnvironmentVariable("GITEXT_REF_MENU_EVIDENCE") is { Length: > 0 } evidenceDirectory)
            {
                Directory.CreateDirectory(evidenceDirectory);
                using WriteableBitmap? frame = form.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidenceDirectory, $"ref-menu-{modifiers}-{alwaysShowAdvanced}.png"), PngBitmapEncoderOptions.Default);
                if (TopLevel.GetTopLevel(menu) is { } popup)
                {
                    using WriteableBitmap? popupFrame = popup.CaptureRenderedFrame();
                    popupFrame?.Save(Path.Combine(evidenceDirectory, $"ref-popup-{modifiers}-{alwaysShowAdvanced}.png"), PngBitmapEncoderOptions.Default);
                }
            }

            menu.IsOpen.Should().BeTrue();
            GetFeatureLabel().IsHighlighted.Should().BeTrue(
                "the original keeps a hovered ref highlighted while its context menu is open");
            otherActions.IsVisible.Should().Be(focused);
            grid.RefreshRealizedRows();
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue("refreshing recycled ref labels must not detach the popup anchor");
            RevisionGridRefRenderer.RefLabelControl refreshedLabel = grid.GetVisualDescendants()
                .OfType<RevisionGridRefRenderer.RefLabelControl>()
                .First(item => item.GitRef?.Name == "feature");
            refreshedLabel.IsHighlighted.Should().BeTrue(
                "recycling the row must preserve the logical ref highlight until the context menu closes");
            otherActions.Items.Contains(createTag).Should().Be(focused);
            menu.Items.Contains(createTag).Should().Be(!focused);
            rename.Items.OfType<MenuItem>().Select(item => item.Header).Should().Equal("feature");
            deleteTag.IsVisible.Should().BeFalse("the clicked branch is not a tag");
            copy.RefreshItems();
            copy.Items.OfType<MenuItem>().Select(item => item.Header?.ToString())
                .Should().NotContain(header => header != null && (header.Contains("other") || header.Contains("release")));

            // Child clicks bubble in Avalonia; a single-ref shortcut must not execute twice.
            rename.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            commands.Received(1).StartRenameDialog(form, "feature");
            commands.ClearReceivedCalls();
            rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            commands.Received(1).StartRenameDialog(form, "feature");

            menu.Close();
            refreshedLabel.IsHighlighted.Should().BeFalse();
            grid._gridView.Focus().Should().BeTrue();
            form.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, keySymbol: null);
            form.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            otherActions.IsVisible.Should().BeFalse();
            otherActions.Items.Should().BeEmpty();
            menu.Items.Contains(createTag).Should().BeTrue();
            deleteTag.IsVisible.Should().BeTrue();
            rename.Items.OfType<MenuItem>().Select(item => item.Header).Should().Contain("other");
            copy.RefreshItems();
            copy.Items.OfType<MenuItem>().Select(item => item.Header?.ToString())
                .Should().Contain(header => header != null && header.Contains("other"));
            menu.Close();

            RevisionGridRefRenderer.RefLabelControl GetFeatureLabel()
                => grid.GetVisualDescendants()
                    .OfType<RevisionGridRefRenderer.RefLabelControl>()
                    .First(item => item.GitRef?.Name == "feature");
        }
        finally
        {
            form.RevisionGrid.FindControl<ContextMenu>("mainContextMenu")?.Close();
            form.Close();
            AppSettings.AlwaysShowAdvOpt.Value = previousAlwaysShowAdvanced;
        }
    }

    [AvaloniaTest]
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(10)]
    public async Task RevisionGrid_should_include_stashed_untracked_commits_up_to_the_configured_limit(int limit)
    {
        bool previousShowStashes = AppSettings.ShowStashes;
        bool previousShowReflog = AppSettings.ShowReflogReferences;
        const string limitSetting = "maxStashesWithUntrackedFiles";
        string? previousLimit = AppSettings.GetString(limitSetting, null);
        FormBrowse? form = null;
        try
        {
            AppSettings.ShowStashes.Value = true;
            AppSettings.ShowReflogReferences.Value = false;
            AppSettings.SetInt(limitSetting, limit);
            GitModule module = CreateRepositoryWithInitialCommit();
            for (int index = 0; index < 2; index++)
            {
                File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), $"change {index}");
                module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
                File.WriteAllText(Path.Combine(_workingDirectory, $"untracked-{index}.txt"), "untracked");
                module.GitExecutable.RunCommand(new GitArgumentBuilder("stash") { "push", "--include-untracked" }).Should().BeTrue();
            }

            GitRevision[] stashes = [.. new RevisionReader(module).GetStashes(CancellationToken.None)];
            stashes.Should().HaveCount(2);
            ObjectId olderUntracked = stashes[1].ParentIds![2];
            ObjectId olderIndex = stashes[1].ParentIds![1];
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            RevisionGridControl grid = form.RevisionGrid;
            await WaitUntilAsync(() => grid._gridView.Items.OfType<GitRevision>()
                .Any(revision => revision.ObjectId == stashes[1].ObjectId));
            GitRevision[] revisions = [.. grid._gridView.Items.OfType<GitRevision>()];
            revisions.Select(revision => revision.ObjectId).Should().OnlyHaveUniqueItems();
            GitRevision olderStash = revisions.Single(revision => revision.ObjectId == stashes[1].ObjectId);
            olderStash.ParentIds.Should().HaveCount(limit > 1 ? 2 : 1);
            revisions.Any(revision => revision.ObjectId == olderUntracked).Should().Be(limit > 1);
            revisions.Should().NotContain(revision => revision.ObjectId == olderIndex);
        }
        finally
        {
            form?.Close();
            AppSettings.ShowStashes.Value = previousShowStashes;
            AppSettings.ShowReflogReferences.Value = previousShowReflog;
            AppSettings.SettingsContainer.SetString(limitSetting, previousLimit);
        }
    }

    [AvaloniaTest]
    [TestCase(false, false, false, "WorkTree,Index,Head")]
    [TestCase(true, true, true, "WorkTree,Index,Head")]
    [TestCase(true, true, false, "WorkTree,Head,WorkTree")]
    [TestCase(true, false, true, "Index,Head,Index")]
    [TestCase(true, false, false, "Head,Head,Head")]
    public async Task RevisionGrid_should_cycle_worktree_index_and_head_using_status_visibility(
        bool showStatus,
        bool worktreeChanged,
        bool indexChanged,
        string expectedSequence)
    {
        bool previousShowArtificial = AppSettings.RevisionGraphShowArtificialCommits;
        bool previousShowStatus = AppSettings.ShowGitStatusForArtificialCommits;
        FormBrowse? form = null;
        try
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            AppSettings.ShowGitStatusForArtificialCommits.Value = showStatus;
            GitModule module = CreateRepositoryWithInitialCommit();
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments());
            form.Show();
            RevisionGridControl grid = form.RevisionGrid;
            await WaitUntilAsync(() => grid._gridView.Items.Count >= 3);
            ObjectId head = module.GetCurrentCheckout();
            grid.SetSelectedRevision(head);
            List<GitItemStatus> status = [];
            if (worktreeChanged)
            {
                status.Add(new GitItemStatus("tracked.txt") { Staged = StagedStatus.WorkTree, IsChanged = true });
            }

            if (indexChanged)
            {
                status.Add(new GitItemStatus("staged.txt") { Staged = StagedStatus.Index, IsNew = true });
            }

            int toggled = 0;
            grid.ToggledBetweenArtificialAndHeadCommits += (_, _) => toggled++;
            foreach (string expected in expectedSequence.Split(','))
            {
                grid.UpdateArtificialCommitCount(status);
                grid.ToggleBetweenArtificialAndHeadCommits();
                ObjectId expectedId = expected switch
                {
                    "WorkTree" => ObjectId.WorkTreeId,
                    "Index" => ObjectId.IndexId,
                    _ => head,
                };
                grid.SelectedRevision?.ObjectId.Should().Be(expectedId);
            }

            toggled.Should().Be(3);
        }
        finally
        {
            form?.Close();
            AppSettings.RevisionGraphShowArtificialCommits.Value = previousShowArtificial;
            AppSettings.ShowGitStatusForArtificialCommits.Value = previousShowStatus;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6i.126")]
    public async Task RevisionGrid_control_click_on_selected_artificial_row_should_add_previous_revision()
    {
        bool previousShowArtificial = AppSettings.RevisionGraphShowArtificialCommits;
        FormBrowse? form = null;
        try
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            GitModule module = CreateRepositoryWithInitialCommit();
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" })
                .Should().BeTrue();
            ObjectId previousRevision = module.RevParse("HEAD~1");
            form = new FormBrowse(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 700 };
            form.Show();
            RevisionGridControl grid = form.RevisionGrid;
            await WaitUntilAsync(() => grid._gridView.Items.Count >= 4);
            grid.SetSelectedRevision(ObjectId.WorkTreeId).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            ListBoxItem row = grid.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .Single(item => item.DataContext is GitRevision revision && revision.ObjectId == ObjectId.WorkTreeId);
            Control messageCell = row.GetVisualDescendants()
                .OfType<Control>()
                .Single(control => control.Classes.Contains("revision-message-cell"));
            Avalonia.Point point = messageCell.TranslatePoint(
                    new Avalonia.Point(messageCell.Bounds.Width / 2, messageCell.Bounds.Height / 2),
                    form)
                ?? throw new InvalidOperationException("The artificial revision cell is not attached.");

            form.MouseMove(point, RawInputModifiers.Control);
            form.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
            form.MouseUp(point, MouseButton.Left, RawInputModifiers.Control);
            await WaitUntilAsync(() => grid._gridView.SelectedItems?.Count == 2);

            grid._gridView.SelectedItems!
                .Cast<GitRevision>()
                .Select(revision => revision.ObjectId)
                .Should().BeEquivalentTo([ObjectId.WorkTreeId, previousRevision]);
        }
        finally
        {
            form?.Close();
            AppSettings.RevisionGraphShowArtificialCommits.Value = previousShowArtificial;
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FormBrowse_Copy_paths_should_resolve_commands_through_the_owning_pane(bool fileTree, bool fullPath)
    {
        FieldInfo clipboardField = typeof(WinFormsShims.ShimHost).GetField("_clipboard", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? previousClipboard = clipboardField.GetValue(null);
        WinFormsShims.IClipboard clipboard = Substitute.For<WinFormsShims.IClipboard>();
        WinFormsShims.ShimHost.Clipboard = clipboard;
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1400, Height = 850 };
        FileStatusList files = fileTree ? form.fileTree.FileStatusList : form.revisionDiff.FileStatusList;
        ContextMenu menu = files.FindControl<ContextMenu>("ItemContextMenu")!;
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = fileTree ? form.TreeTabPage : form.DiffTabPage;
            await form.JoinLoadOperationsForTestAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "tracked.txt");
            form.UpdateLayout();
            Control presenter = files.GetVisualDescendants().OfType<Control>()
                .Single(control => control.IsEffectivelyVisible && ReferenceEquals(control.ContextMenu, menu));
            TextBlock row = presenter.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "tracked.txt");
            Click(form, row, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            CopyPathsToolStripMenuItem copy = files.FindControl<CopyPathsToolStripMenuItem>("tsmiCopyPaths")!;
            copy.IsEnabled.Should().BeTrue();
            copy.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem action = fullPath ? copy.GetTestAccessor().FullNativeMenuItem : copy.GetTestAccessor().RelativeNativeMenuItem;
            TopLevel popup = TopLevel.GetTopLevel(action) ?? throw new AssertionException("The copy action must be in its open popup.");
            Click(popup, action, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            clipboard.Received(1).SetText(fullPath ? Path.Combine(module.WorkingDir, "tracked.txt") : "tracked.txt");
            clipboard.ReceivedCalls().Should().HaveCount(1);
        }
        finally
        {
            menu.Close();
            form.Close();
            clipboardField.SetValue(null, previousClipboard);
        }
    }

    [AvaloniaTest]
    public async Task Browse_file_list_focus_should_follow_the_visible_presenter_while_a_diff_is_loading()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId first = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second revision\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" }).Should().BeTrue();
        ObjectId second = module.GetCurrentCheckout();
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == second);
            form.UpdateLayout();

            FileStatusList files = form.revisionDiff.FileStatusList;
            TreeView tree = files.FindControl<TreeView>("tvDiffFiles")!;
            tree.IsEffectivelyVisible.Should().BeTrue();
            tree.ItemsSource.Should().NotBeNull();
            form.RevisionGrid._gridView.Focus().Should().BeTrue();

            Control loading = files.FindControl<Control>("LoadingFiles")!;
            bool? focusedDuringLoad = null;
            tree.PropertyChanged += OnTreeChanged;
            try
            {
                form.RevisionGrid.SetSelectedRevision(first).Should().BeTrue();
                await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == first);
            }
            finally
            {
                tree.PropertyChanged -= OnTreeChanged;
            }

            focusedDuringLoad.Should().BeTrue("the active tree remains the focus target while its items are being replaced");
            files.IsKeyboardFocusWithin.Should().BeTrue();

            void OnTreeChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == ItemsControl.ItemsSourceProperty && tree.ItemsSource is null && loading.IsVisible)
                {
                    form.ExecuteCommand(FormBrowse.Command.FocusDiff).Should().BeTrue();
                    focusedDuringLoad = tree.IsKeyboardFocusWithin;
                }
            }
        }
        finally
        {
            form.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public async Task Browse_folder_history_should_start_at_checkout_when_viewing_an_older_diff()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        string folder = Directory.CreateDirectory(Path.Combine(_workingDirectory, "folder")).FullName;
        string firstFile = Path.Combine(folder, "first.txt");
        File.WriteAllText(firstFile, "first");
        File.WriteAllText(Path.Combine(folder, "second.txt"), "second");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "folder" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "folder-added" }).Should().BeTrue();
        ObjectId older = module.GetCurrentCheckout();
        File.WriteAllText(firstFile, "updated");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "folder-updated" }).Should().BeTrue();
        ObjectId checkout = module.GetCurrentCheckout();
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        AppSettings.UseBrowseForFileHistory.Value = false;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        FormFileHistory? history = null;
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == checkout);
            form.RevisionGrid.SetSelectedRevision(older).Should().BeTrue();
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == older);

            FileStatusList files = form.revisionDiff.FileStatusList;
            files.SelectFileOrFolder(RelativePath.From("folder")).Should().BeTrue();
            files.SelectedFolder.Should().Be(RelativePath.From("folder"));
            files.ExecuteCommand(RevisionDiffControl.Command.ShowHistory).Should().BeTrue();

            history = form.OwnedWindows.OfType<FormFileHistory>().Should().ContainSingle().Which;
            RevisionGridControl historyGrid = history.FindControl<RevisionGridControl>("RevisionGrid")!;
            await WaitUntilAsync(() => historyGrid.GetSelectedRevisions().Count == 1);
            historyGrid.GetSelectedRevisions().Single().ObjectId.Should().Be(checkout);
        }
        finally
        {
            history?.Close();
            form.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [TestCase("\"needle\"", false)]
    [TestCase("needle", true)]
    [TestCase("-e needle", true)]
    [TestCase(@"path\\leaf", false)]
    public async Task Browse_git_grep_should_preserve_quotes_and_backslashes_in_an_ordinary_pattern(string search, bool includeUnquoted)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        File.WriteAllText(Path.Combine(_workingDirectory, "quoted.txt"), "value is \"needle\" and path\\leaf");
        File.WriteAllText(Path.Combine(_workingDirectory, "unquoted.txt"), "value is needle");
        module.GitExecutable.RunCommand("add -- quoted.txt unquoted.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m grep").Should().BeTrue();
        ObjectId revision = module.GetCurrentCheckout();
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        AppSettings.GitGrepUserArguments.Value = string.Empty;

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == revision);
            FileStatusList files = form.revisionDiff.FileStatusList;
            ComboBox grep = files.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            grep.IsEffectivelyVisible.Should().BeTrue();

            grep.Text = search;
            await WaitUntilAsync(() => grep.Items.OfType<string>().FirstOrDefault() == search);

            files.GitItemStatuses.Count(item => item.Name == "quoted.txt").Should().Be(2);
            files.GitItemStatuses.Count(item => item.Name == "unquoted.txt").Should().Be(includeUnquoted ? 2 : 1);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            TextBox editor = grep.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");
            grep.TryFindResource("GitExtensionsValidFilterBackgroundBrush", grep.ActualThemeVariant, out object? brush).Should().BeTrue();
            editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color
                .Should().Be(brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color);

            grep.Text = string.Empty;
            await WaitUntilAsync(() => !grep.Classes.Contains("file-filter-active"));
            editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color
                .Should().NotBe(((ISolidColorBrush)brush!).Color);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Browse_git_grep_should_publish_results_for_the_current_revision_after_the_diff()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "first commit content");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "first" }).Should().BeTrue();
        ObjectId first = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("rm") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "remove" }).Should().BeTrue();
        const string laterPath = "folder/later.txt";
        Directory.CreateDirectory(Path.Combine(_workingDirectory, "folder"));
        File.WriteAllText(Path.Combine(_workingDirectory, laterPath), "content in a different file");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", laterPath }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "later" }).Should().BeTrue();
        ObjectId second = module.GetCurrentCheckout();
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == second);
            RevisionGridControl grid = form.RevisionGrid;
            grid.SetSelectedRevision(first).Should().BeTrue();
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == first);

            FileStatusList files = form.revisionDiff.FileStatusList;
            ComboBox grep = files.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            grep.IsEffectivelyVisible.Should().BeTrue();
            TaskCompletionSource searched = new(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler recordSearch = (_, _) => searched.TrySetResult();
            files.DataSourceChanged += recordSearch;
            try
            {
                grep.Text = "content";
                await searched.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
            finally
            {
                files.DataSourceChanged -= recordSearch;
            }

            files.GitItemStatuses.Count(item => item.Name == "tracked.txt").Should().Be(2,
                "the original publishes both the ordinary diff and the git-grep group");

            List<int> published = [];
            files.DataSourceChanged += (_, _) =>
            {
                int matchingPaths = files.GitItemStatuses.Count(item => item.Name == laterPath);
                published.Add(matchingPaths);
                if (matchingPaths == 1)
                {
                    files.SelectFileOrFolder(RelativePath.From(laterPath), firstGroupOnly: true, notify: false).Should().BeTrue();
                }
            };
            grid.SetSelectedRevision(second).Should().BeTrue();
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == second);
            published.Where(count => count > 0).Should().Equal(1, 2);
            grep.Text.Should().Be("content");

            form.UpdateLayout();
            TreeView tree = files.FindControl<TreeView>("tvDiffFiles")!;
            TreeViewItem diffGroup = tree.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            diffGroup.IsExpanded.Should().BeFalse();
            tree.ContainerFromIndex(tree.ItemCount - 1).Should().BeOfType<TreeViewItem>().Which.IsExpanded.Should().BeTrue();

            diffGroup.Focus().Should().BeTrue();
            form.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            form.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            diffGroup.IsExpanded.Should().BeTrue();
            diffGroup.GetVisualDescendants().OfType<TreeViewItem>().Single(item => item.Level == 1)
                .IsExpanded.Should().BeTrue("the original expands child folders before showing a collapsed diff group");
        }
        finally
        {
            form.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Browse_git_grep_should_use_the_source_active_input_color_and_restore_the_window_color(bool dark)
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments())
        {
            Width = 1200,
            Height = 800,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision is not null);
            form.UpdateLayout();

            FileStatusList files = form.revisionDiff.FileStatusList;
            ComboBox grep = files.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            TextBox editor = grep.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");
            Color idleColor = editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
            grep.TryFindResource("GitExtensionsValidFilterBackgroundBrush", grep.ActualThemeVariant, out object? resource).Should().BeTrue();
            Color activeColor = resource.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
            idleColor.Should().NotBe(activeColor);

            await SearchAsync(() => grep.Text = "content");
            editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(activeColor);

            Button clear = files.FindControl<Button>("DeleteSearchButton")!;
            await SearchAsync(() => clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            grep.Text.Should().BeNullOrEmpty();
            editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(idleColor);

            async Task SearchAsync(Action action)
            {
                TaskCompletionSource published = new(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler record = (_, _) => published.TrySetResult();
                files.DataSourceChanged += record;
                try
                {
                    action();
                    await published.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    Dispatcher.UIThread.RunJobs();
                }
                finally
                {
                    files.DataSourceChanged -= record;
                }
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Git_grep_dialog_input_should_reopen_options_and_publish_the_matching_file_in_the_selected_commit()
    {
        AppSettings.ShowSplitViewLayout.Value = true;
        AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
        AppSettings.ShowFindInCommitFilesGitGrep.Value = false;
        AppSettings.GitGrepIgnoreCase.Value = true;
        AppSettings.GitGrepMatchWholeWord.Value = false;
        AppSettings.GitGrepUserArguments.Value = string.Empty;
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
        GitModule module = CreateRepositoryWithInitialCommit();
        File.WriteAllText(Path.Combine(_workingDirectory, "match.txt"), "Needle in target file\n");
        File.WriteAllText(Path.Combine(_workingDirectory, "longer.txt"), "NeedleWord\n");
        File.WriteAllText(Path.Combine(_workingDirectory, "lower.txt"), "needle\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "match.txt", "longer.txt", "lower.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "grep input".Quote() }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();

        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 850 };
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.RevisionGrid.SelectedRevision?.ObjectId == head);
            Click(form, form.DiffTabPage, MouseButton.Left);
            FileStatusList files = form.revisionDiff.FileStatusList;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision?.ObjectId == head
                && files.GetTestAccessor().FileStatusListView.IsEffectivelyVisible);

            FormFindInCommitFilesGitGrep dialog = await OpenSearchAsync();
            ComboBox query = dialog.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            CheckBox matchCase = dialog.FindControl<CheckBox>("chkMatchCase")!;
            CheckBox wholeWord = dialog.FindControl<CheckBox>("chkMatchWholeWord")!;
            CheckBox expanded = dialog.FindControl<CheckBox>("chkShowSearchBox")!;
            query.IsKeyboardFocusWithin.Should().BeTrue();
            Click(dialog, matchCase, MouseButton.Left);
            Click(dialog, wholeWord, MouseButton.Left);
            if (expanded.IsChecked != true)
            {
                Click(dialog, expanded, MouseButton.Left);
            }

            TextBox input = query.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
            dialog.TypeText(input, "Needle");
            dialog.PressKey(Key.Enter, PhysicalKey.Enter);
            await WaitUntilAsync(() => files.GitItemStatuses.Count(item => item.Name == "match.txt") == 2);
            files.GitItemStatuses.Count(item => item.Name == "longer.txt").Should().Be(1);
            files.GitItemStatuses.Count(item => item.Name == "lower.txt").Should().Be(1);
            dialog.PressKey(Key.Escape, PhysicalKey.Escape);
            dialog.IsVisible.Should().BeFalse();
            await WaitUntilAsync(() => files.GetTestAccessor().FileStatusListView.GetVisualDescendants().OfType<TreeViewItem>()
                .Any(row => row.DataContext is DiffTreeNode { Item.Item.Name: "match.txt" } && row.IsEffectivelyVisible));
            TreeViewItem match = files.GetTestAccessor().FileStatusListView.GetVisualDescendants().OfType<TreeViewItem>()
                .Last(row => row.DataContext is DiffTreeNode { Item.Item.Name: "match.txt" } && row.IsEffectivelyVisible);
            Click(form, match, MouseButton.Left);
            await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "match.txt"
                && form.revisionDiff.FileViewer.GetText().Contains("Needle in target file", StringComparison.Ordinal));
            form.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(head);

            FormFindInCommitFilesGitGrep reopened = await OpenSearchAsync();
            try
            {
                reopened.FindControl<CheckBox>("chkMatchCase")!.IsChecked.Should().BeTrue();
                reopened.FindControl<CheckBox>("chkMatchWholeWord")!.IsChecked.Should().BeTrue();
                reopened.FindControl<CheckBox>("chkShowSearchBox")!.IsChecked.Should().BeTrue();
                ComboBox history = reopened.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
                history.Items.Cast<string>().Should().Contain("Needle");
                TextBox queryEditor = history.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
                reopened.ClickControl(queryEditor);
                reopened.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                reopened.KeyTextInput("NeedleWord");
                Click(reopened, reopened.FindControl<Button>("btnSearch")!, MouseButton.Left);
                await WaitUntilAsync(() => files.GitItemStatuses.Count(item => item.Name == "longer.txt") == 2);
                files.GitItemStatuses.Count(item => item.Name == "match.txt").Should().Be(1);
                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                reopened.IsVisible.Should().BeFalse();
                TreeView tree = files.FindControl<TreeView>("tvDiffFiles")!;
                await WaitUntilAsync(() => tree.ContainerFromIndex(0) is TreeViewItem { IsEffectivelyVisible: true });
                TreeViewItem diffGroup = (TreeViewItem)tree.ContainerFromIndex(0)!;
                diffGroup.IsExpanded.Should().BeFalse("the previous match now appears only in the ordinary diff group");
                diffGroup.Focus().Should().BeTrue();
                form.PressKey(Key.Right, PhysicalKey.ArrowRight);
                await WaitUntilAsync(() => diffGroup.IsExpanded && FindVisibleRow("match.txt") is not null,
                    () => "Right should expand the ordinary diff group and reveal its matching file");
                Click(form, FindVisibleRow("match.txt")!, MouseButton.Left);
                files.SelectedItem?.Item.Name.Should().Be("match.txt");
                for (int step = 0; step < 12 && files.SelectedItem?.Item.Name != "longer.txt"; step++)
                {
                    form.PressKey(Key.Up, PhysicalKey.ArrowUp);
                }

                await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "longer.txt"
                    && form.revisionDiff.FileViewer.GetText().Contains("NeedleWord", StringComparison.Ordinal));
                form.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(head);
            }
            finally
            {
                reopened.Close();
            }

            async Task<FormFindInCommitFilesGitGrep> OpenSearchAsync()
            {
                Control list = files.GetTestAccessor().FileStatusListView;
                Click(form, list, MouseButton.Left);
                form.PressKey(Key.F, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
                await WaitUntilAsync(() => form.OwnedWindows.OfType<FormFindInCommitFilesGitGrep>().Any(window => window.IsVisible));
                return form.OwnedWindows.OfType<FormFindInCommitFilesGitGrep>().Single(window => window.IsVisible);
            }

            TreeViewItem? FindVisibleRow(string path)
                => files.GetTestAccessor().FileStatusListView.GetVisualDescendants().OfType<TreeViewItem>()
                    .FirstOrDefault(row => row.IsEffectivelyVisible && row.DataContext is DiffTreeNode node && node.Item?.Item.Name == path);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Browse_git_grep_should_reuse_and_promote_the_same_history_in_the_editor_and_dialog()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision is not null);

            FileStatusList files = form.revisionDiff.FileStatusList;
            ComboBox grep = files.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            grep.IsEffectivelyVisible.Should().BeTrue();
            await SearchAsync(() => grep.Text = "first");
            await SearchAsync(() => grep.Text = "second");
            grep.Items.Cast<string>().Should().Equal("second", "first");

            await SearchAsync(() => grep.SelectedIndex = 1);
            grep.Text.Should().Be("first");
            grep.Items.Cast<string>().Should().Equal("first", "second");

            files.ExecuteCommand(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_DiffTab).Should().BeTrue();
            FormFindInCommitFilesGitGrep dialog = form.OwnedWindows.OfType<FormFindInCommitFilesGitGrep>().Single();
            try
            {
                ComboBox dialogGrep = dialog.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
                dialogGrep.Items.Cast<string>().Should().Equal("first", "second");
            }
            finally
            {
                dialog.Close();
            }

            async Task SearchAsync(Action action)
            {
                TaskCompletionSource published = new(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler record = (_, _) => published.TrySetResult();
                files.DataSourceChanged += record;
                try
                {
                    action();
                    await published.Task.WaitAsync(TimeSpan.FromSeconds(15));
                }
                finally
                {
                    files.DataSourceChanged -= record;
                }
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Disposing_file_status_should_close_its_git_grep_dialog_and_release_pending_input()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using AppSettingsTestScope settings = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision is not null);
            FileStatusList files = form.revisionDiff.FileStatusList;
            files.ExecuteCommand(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_DiffTab).Should().BeTrue();
            FormFindInCommitFilesGitGrep dialog = form.OwnedWindows.OfType<FormFindInCommitFilesGitGrep>().Single();
            Button search = dialog.FindControl<Button>("btnSearch")!;
            TextBox options = dialog.FindControl<TextBox>("txtOptions")!;
            int searches = 0;
            dialog.FilesGitGrepLocator = _ => searches++;
            options.Text = "--max-count=2";
            Dispatcher.UIThread.RunJobs();
            AppSettings.GitGrepUserArguments.Value.Should().Be("--max-count=2");

            ((IDisposable)files).Dispose();
            dialog.IsVisible.Should().BeFalse();
            form.IsVisible.Should().BeTrue();
            form.OwnedWindows.OfType<FormFindInCommitFilesGitGrep>().Should().BeEmpty();
            search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, search));
            options.Text = "--max-count=9";
            Dispatcher.UIThread.RunJobs();

            searches.Should().Be(0);
            AppSettings.GitGrepUserArguments.Value.Should().Be("--max-count=2");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Browse_git_grep_dialog_should_open_at_the_original_owner_offset()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments()) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            await WaitUntilAsync(() => form.revisionDiff.DisplayedRevision is not null);
            form.UpdateLayout();
            form.Position = new PixelPoint(160, 120);
            form.revisionDiff.FileStatusList.ExecuteCommand(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_DiffTab)
                .Should().BeTrue();
            FormFindInCommitFilesGitGrep dialog = form.OwnedWindows.OfType<FormFindInCommitFilesGitGrep>().Single();
            dialog.Position.Should().Be(form.Position + new PixelPoint(90, 110));
            dialog.Close();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("local", false)]
    [TestCase("remote", false)]
    [TestCase("typed expression", false)]
    [TestCase("local", true)]
    [TestCase("local pointer", true)]
    [TestCase("cancel", true)]
    [TestCase("long local", false)]
    [TestCase("missing expression", false)]
    [TestCase("merge base moves", false)]
    [TestCase("merge base clears", false)]
    [TestCase("new comparison commit", false)]
    public async Task Compare_to_branch_should_resolve_the_requested_revision(string input, bool fromRevisionGrid)
    {
        bool longLocal = input == "long local";
        bool missing = input == "missing expression";
        bool mergeBaseClears = input == "merge base clears";
        bool chooseCommit = input == "new comparison commit";
        bool cancelled = input == "cancel";
        bool useMergeBase = mergeBaseClears || chooseCommit || input == "merge base moves";
        GitModule module = CreateRepositoryWithInitialCommit();
        string selectedName = input switch
        {
            "remote" => "origin/collision",
            "typed expression" => "HEAD~1",
            "missing expression" => "missing-compare-target",
            "long local" => $"{new string('a', 125)}/{new string('b', 125)}",
            "merge base moves" => "new-base",
            "merge base clears" => "selected-head",
            "new comparison commit" => "branch.txt",
            _ => "collision",
        };
        if (longLocal && OperatingSystem.IsWindows())
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("config") { "--local", "core.longpaths", "true" })
                .Should().BeTrue();
        }

        ObjectId first = module.GetCurrentCheckout();
        CommitFile("branch.txt");
        ObjectId branch = module.GetCurrentCheckout();
        string localBranch = longLocal || input == "merge base moves" ? selectedName : "collision";
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { localBranch }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/origin/collision", branch.ToString() })
            .Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "collision", first.ToString() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "origin/collision", first.ToString() }).Should().BeTrue();
        CommitFile("review.txt");
        ObjectId head = module.GetCurrentCheckout();
        if (mergeBaseClears)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { selectedName }).Should().BeTrue();
        }

        WinFormsShims.IMessageBoxHost? previousHost;
        try
        {
            previousHost = WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            previousHost = null;
        }

        WinFormsShims.IMessageBoxHost messageBoxes = Substitute.For<WinFormsShims.IMessageBoxHost>();
        GitUICommands commands = new(_serviceContainer, module);
        using FormBrowse? browse = fromRevisionGrid ? new(commands, new BrowseArguments()) : null;
        using FormDiff? initialDiff = fromRevisionGrid ? null : new(commands, first, head, "Base", "Compare");
        FormDiff? openedDiff = null;
        Window? openedPicker = null;
        Exception? pickerFailure = null;
        TaskCompletionSource<string[]> diffPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, args) =>
        {
            if (window is FormCompareToBranch picker)
            {
                openedPicker = picker;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        BranchSelector selector = picker.FindControl<BranchSelector>("branchSelector")!;
                        picker.UpdateLayout();
                        RadioButton targetKind = selector.FindControl<RadioButton>(input == "remote" ? "Remotebranch" : "LocalBranch")!;
                        if (targetKind.IsChecked != true)
                        {
                            picker.ClickControl(targetKind);
                        }

                        ComboBox branches = selector.FindControl<ComboBox>("Branches")!;
                        if (input == "local pointer")
                        {
                            Point arrow = branches.TranslatePoint(new Point(branches.Bounds.Width - 9, branches.Bounds.Height / 2), picker)!.Value;
                            picker.MouseDown(arrow, MouseButton.Left);
                            picker.MouseUp(arrow, MouseButton.Left);
                            branches.IsDropDownOpen.Should().BeTrue();
                            ComboBoxItem choice = branches.ContainerFromItem(selectedName) as ComboBoxItem
                                ?? throw new InvalidOperationException("The requested branch did not have a visible row.");
                            Click(TopLevel.GetTopLevel(choice)!, choice, MouseButton.Left);
                        }
                        else if (input is "local" or "typed expression" or "missing expression" or "cancel")
                        {
                            TextBox editor = branches.GetVisualDescendants().OfType<TextBox>().Single();
                            picker.ClickControl(editor);
                            picker.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                            picker.KeyTextInput(selectedName);
                        }
                        else
                        {
                            branches.Items.Cast<string>().Should().Contain(selectedName);
                            branches.SelectedItem = selectedName;
                        }

                        Button compare = picker.FindControl<Button>("btnCompare")!;
                        compare.IsDefault.Should().BeTrue();
                        if (cancelled || input == "local")
                        {
                            picker.PressKey(cancelled ? Key.Escape : Key.Enter, cancelled ? PhysicalKey.Escape : PhysicalKey.Enter);
                        }
                        else
                        {
                            picker.ClickControl(compare);
                        }
                    }
                    catch (Exception ex)
                    {
                        pickerFailure = ex;
                        picker.Close();
                    }
                });
            }
            else if (window is FormChooseCommit commitPicker)
            {
                openedPicker = commitPicker;
                _ = Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    try
                    {
                        RevisionGridControl grid = commitPicker.FindControl<RevisionGridControl>("revisionGrid")!;
                        await WaitUntilAsync(() => grid.SetSelectedRevision(branch));
                        commitPicker.FindControl<Button>("btnOK")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex)
                    {
                        pickerFailure = ex;
                        commitPicker.Close();
                    }
                });
            }
            else if (window is FormDiff diff && !ReferenceEquals(diff, initialDiff))
            {
                openedDiff = diff;
                diff.FindControl<FileStatusList>("DiffFiles")!.DataSourceChanged += RecordDiff;
            }
        });

        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(15) };
        deadline.Tick += (_, _) =>
        {
            deadline.Stop();
            pickerFailure ??= new TimeoutException("Compare to Branch did not accept the selected branch.");
            openedPicker?.Close();
        };

        WinFormsShims.ShimHost.MessageBoxHost = messageBoxes;
        try
        {
            if (browse is not null)
            {
                browse.Show();
                await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == head);
                deadline.Start();
                browse.RevisionGrid._gridView.Focus().Should().BeTrue();
                browse.PressKey(Key.Apps, PhysicalKey.ContextMenu);
                MenuItem compareMenu = browse.RevisionGrid.FindControl<MenuItem>("compareToolStripMenuItem")!;
                Click(TopLevel.GetTopLevel(compareMenu)!, compareMenu, MouseButton.Left);
                MenuItem compare = compareMenu.Items.OfType<MenuItem>().Single(item => item.Name == "compareToBranchToolStripMenuItem");
                Click(TopLevel.GetTopLevel(compare)!, compare, MouseButton.Left);
                deadline.Stop();
            }
            else
            {
                if (useMergeBase)
                {
                    initialDiff!.FindControl<CheckBox>("ckCompareToMergeBase")!.IsChecked = true;
                }

                initialDiff!.Show();
                FileStatusList initialFiles = initialDiff.FindControl<FileStatusList>("DiffFiles")!;
                await WaitUntilAsync(() => initialFiles.GitItemStatuses.Count() == 2);
                initialFiles.DataSourceChanged += RecordDiff;
                deadline.Start();
                string pickerButton = chooseCommit ? "btnAnotherFirstCommit" : "btnAnotherFirstBranch";
                initialDiff.FindControl<Button>(pickerButton)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                deadline.Stop();
            }

            pickerFailure.Should().BeNull();
            openedPicker.Should().NotBeNull();
            openedPicker!.GetType().Should().Be(chooseCommit ? typeof(FormChooseCommit) : typeof(FormCompareToBranch));
            if (cancelled)
            {
                openedDiff.Should().BeNull();
                browse!.RevisionGrid.SelectedRevision?.ObjectId.Should().Be(head);
                return;
            }

            FormDiff? result = initialDiff ?? openedDiff;
            result.Should().NotBeNull();
            if (missing)
            {
                result!.FindControl<Label>("lblFirstCommit")!.Content.Should().Be("Base");
                result.FindControl<FileStatusList>("DiffFiles")!.GitItemStatuses.Select(item => item.Name)
                    .Should().BeEquivalentTo(["branch.txt", "review.txt"]);
                messageBoxes.Received(1).Show(
                    result,
                    "No revision found.",
                    "Cannot find revision",
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error,
                    Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
                return;
            }

            string[] paths = await diffPublished.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (mergeBaseClears)
            {
                paths.Should().BeEmpty();
                CheckBox option = result!.FindControl<CheckBox>("ckCompareToMergeBase")!;
                option.IsEnabled.Should().BeFalse();
                option.IsChecked.Should().BeFalse();
                return;
            }

            paths.Should().Equal("review.txt");
            result!.FindControl<Label>("lblFirstCommit")!.Content.Should().Be(selectedName);
            if (useMergeBase)
            {
                CheckBox option = result.FindControl<CheckBox>("ckCompareToMergeBase")!;
                option.IsChecked.Should().BeTrue();
                option.Content.Should().Be($"Compare to merge _base ({branch.ToShortString()})");
            }
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
            deadline.Stop();
            openedPicker?.Close();
            openedDiff?.Close();
            initialDiff?.Close();
            browse?.Close();
        }

        void RecordDiff(object? sender, EventArgs e)
        {
            if (sender is FileStatusList files)
            {
                string[] paths = [.. files.GitItemStatuses.Select(item => item.Name)];
                if (paths.Length > 0 || mergeBaseClears)
                {
                    diffPublished.TrySetResult(paths);
                }
            }
        }

        void CommitFile(string fileName)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, fileName), fileName);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", fileName }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", fileName }).Should().BeTrue();
        }
    }

    [AvaloniaTest]
    public async Task FormDiff_should_publish_its_ordinary_diff_through_the_file_list()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId first = module.GetCurrentCheckout();
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "changed content");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "change" }).Should().BeTrue();
        ObjectId second = module.GetCurrentCheckout();

        using FormDiff form = new(new GitUICommands(_serviceContainer, module), first, second, "Base", "Compare");
        FileStatusList files = form.FindControl<FileStatusList>("DiffFiles")!;
        GitUI.Editor.FileViewer viewer = form.FindControl<GitUI.Editor.FileViewer>("DiffText")!;
        List<string[]> publications = [];
        files.DataSourceChanged += (_, _) => publications.Add([.. files.GitItemStatuses.Select(item => item.Name)]);
        try
        {
            form.Show();
            await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "tracked.txt");
            publications.Should().ContainSingle().Which.Should().Equal("tracked.txt");
            files.FindInCommitFilesGitGrepActive.Should().BeFalse();
            await WaitUntilAsync(() => viewer.GetText().Contains("changed content", StringComparison.Ordinal));

            files.SetFilter("^different");
            files.GitItemFilteredStatuses.Should().BeEmpty();
            await WaitUntilAsync(() => !viewer.GetText().Contains("changed content", StringComparison.Ordinal));
            files.SetFilter("^tracked");
            files.GitItemFilteredStatuses.Should().ContainSingle().Which.Name.Should().Be("tracked.txt");
            await WaitUntilAsync(() => viewer.GetText().Contains("changed content", StringComparison.Ordinal));
        }
        finally
        {
            form.Close();
        }
    }

    private GitModule CreateRepositoryWithMerge()
    {
        GitModule module = CreateRepositoryWithInitialCommit();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "-b", "issue-merge-left" }).Should().BeTrue();
        CommitFiles("left");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "-b", "issue-merge-right", "HEAD~1" }).Should().BeTrue();
        CommitFiles("right");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("merge") { "--quiet", "--no-ff", "issue-merge-left", "-m", "merge" }).Should().BeTrue();
        return module;

        void CommitFiles(string prefix)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, $"{prefix}-a.txt"), $"{prefix} a\n");
            File.WriteAllText(Path.Combine(_workingDirectory, $"{prefix}-b.txt"), $"{prefix} b\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", $"{prefix}-a.txt", $"{prefix}-b.txt" }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", prefix }).Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Refresh_should_replace_an_active_revision_load(bool switchRepository)
    {
        // Regression test for #12792: switching the repository while the revision grid was still loading
        // silently dropped the refresh for the new repository, so the grid kept displaying the revisions of
        // the previous one. This is a latch state, not a race: with a refresh flagged as running at the time
        // of the switch, the refresh was dropped in 100% of the cases, so the flag can be set artificially.
        GitModule module = CreateRepositoryWithInitialCommit();
        ObjectId originalCommit = module.GetCurrentCheckout();
        using ReferenceRepository otherRepository = new();
        using FormBrowse form = new(new GitUICommands(_serviceContainer, module), new BrowseArguments());
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.RevisionGrid;
            RevisionGridControl.TestAccessor accessor = revisionGrid.GetTestAccessor();
            await WaitUntilAsync(() => accessor.IsDataLoadComplete && revisionGrid.GetRevision(originalCommit) is not null);

            ObjectId nextCommit;
            if (switchRepository)
            {
                nextCommit = ObjectId.Parse(otherRepository.CreateCommit("Switched repository commit", "other repository"));
            }
            else
            {
                File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "\nnew revision\n");
                module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "new revision".Quote() }).Should().BeTrue();
                nextCommit = module.GetCurrentCheckout();
            }

            revisionGrid.GetRevision(nextCommit).Should().BeNull();
            // Pretend that the revisions are still being loaded - the refresh must supersede that load
            accessor.IsRefreshingRevisions = true;

            if (switchRepository)
            {
                form.SetWorkingDir(otherRepository.Module.WorkingDir);
            }
            else
            {
                form.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
                form.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
            }

            await WaitUntilAsync(() => accessor.IsDataLoadComplete && revisionGrid.GetRevision(nextCommit) is not null);
            if (switchRepository)
            {
                revisionGrid.GetRevision(originalCommit).Should().BeNull();
            }
        }
        finally
        {
            form.Close();
        }
    }

    private GitModule CreateRepositoryWithInitialCommit()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "content");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        return module;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? timeoutReason = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue(timeoutReason?.Invoke() ?? "the repository reload should complete before the timeout");
    }

    // The form creates its own GPG provider, as the original does; the test replaces it before the first selection.
    private static void SetGpgInfoProvider(FormBrowse form, IGpgInfoProvider provider)
        => (typeof(FormBrowse).GetField("_controller", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(FormBrowse), "_controller")).SetValue(form, provider);

    private static void Click(TopLevel topLevel, Control control, MouseButton button)
    {
        using WriteableBitmap? frame = topLevel.CaptureRenderedFrame();
        Avalonia.Point clickPoint = Avalonia.VisualExtensions.TranslatePoint(
            control,
            new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2),
            topLevel) ?? throw new InvalidOperationException("The control position was not available.");
        topLevel.MouseDown(clickPoint, button, RawInputModifiers.None);
        topLevel.MouseUp(clickPoint, button, RawInputModifiers.None);
    }

    private static string HeaderText(TreeViewItem item)
        => ((TextBlock)((StackPanel)item.Header!).Children[1]).Text!;

    private static MenuItem GetMainMenuItem(FormBrowse form, string name)
        => form.mainMenuStrip.Items
            .OfType<MenuItem>()
            .Single(item => item.Name == name);

    private static MenuItem GetTaggedMenuItem(MenuItem parent, string tag)
        => parent.Items
            .OfType<MenuItem>()
            .Single(item => item.Tag as string == tag || item.Name == tag);

    private static void ChooseMenuItemWithKeys(MenuItem menu, MenuItem item)
    {
        TopLevel popup = TopLevel.GetTopLevel(item)!;
        for (int index = 0; index <= menu.Items.Count && !item.IsFocused; index++)
        {
            popup.PressKey(Key.Down, PhysicalKey.ArrowDown);
        }

        item.IsFocused.Should().BeTrue();
        popup.PressKey(Key.Enter, PhysicalKey.Enter);
    }

    private static string[] GetTaggedItemNames(MenuItem parent)
        => parent.Items
            .Select(item => item switch
            {
                Separator => "|",
                MenuItem menuItem => menuItem.Tag as string ?? menuItem.Name
                    ?? throw new InvalidOperationException("A shared menu command has no tag."),
                _ => throw new InvalidOperationException($"Unexpected shared menu entry: {item?.GetType().Name}"),
            })
            .ToArray();

    // parity-scaffolding: Inspect the original single-instance field without adding a product accessor.
    private static FormGitCommandLog? GetOpenCommandLog()
        => (FormGitCommandLog?)typeof(FormGitCommandLog)
            .GetField("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(null);
}
