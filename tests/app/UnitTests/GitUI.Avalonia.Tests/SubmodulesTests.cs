using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SubmodulesDialog;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SubmodulesTests
{
    private static readonly ObjectId CommitId = ObjectId.Parse("1111111111111111111111111111111111111111");

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormSubmodules_should_construct_and_display_the_selected_submodule()
    {
        FormSubmodules form = new();
        GitSubmoduleInfo first = new(
            "first",
            "externals/first",
            "https://example.com/first.git",
            CommitId,
            "main",
            isInitialized: true,
            isUpToDate: true);
        GitSubmoduleInfo second = new(
            "second",
            "externals/second",
            "https://example.com/second.git",
            CommitId,
            "stable",
            isInitialized: true,
            isUpToDate: false);

        FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetModules([first, second], second.LocalPath);

        accessor.Submodules.ItemCount.Should().Be(2);
        accessor.Submodules.SelectedItem.Should().BeSameAs(second);
        accessor.Name.Text.Should().Be(second.Name);
        accessor.RemotePath.Text.Should().Be(second.RemotePath);
        accessor.LocalPath.Text.Should().Be(second.LocalPath);
        accessor.Commit.Text.Should().Be(CommitId.ToString());
        accessor.Branch.Text.Should().Be(second.Branch);
        accessor.Status.Text.Should().Be("Modified");
        accessor.Remove.IsEnabled.Should().BeTrue();
        accessor.Pull.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormAddSubmodule_should_derive_the_local_path_from_the_remote()
    {
        FormAddSubmodule form = new();
        ComboBox directory = form.FindControl<ComboBox>("Directory")!;

        directory.Text = "https://github.com/AvaloniaUI/Avalonia.git";

        form.FindControl<TextBox>("LocalPath")!.Text.Should().Be("Avalonia");
    }

    [AvaloniaTest]
    public void FormAddSubmodule_should_update_the_local_path_when_editing_a_selected_remote()
    {
        FormAddSubmodule form = new();
        ComboBox directory = form.FindControl<ComboBox>("Directory")!;
        directory.ItemsSource = new[] { "https://example.invalid/previous.git" };
        form.Show();
        try
        {
            directory.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            TextBox localPath = form.FindControl<TextBox>("LocalPath")!;
            localPath.Text.Should().Be("previous");
            TextBox editor = directory.GetVisualDescendants().OfType<TextBox>()
                .Single(control => control.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            form.KeyTextInput("https://example.invalid/replacement.git");
            Dispatcher.UIThread.RunJobs();

            editor.Text.Should().Be("https://example.invalid/replacement.git");
            localPath.Text.Should().Be("replacement");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormSubmodules_should_restore_before_opened_and_save_before_close_is_cancelled()
    {
        using AppSettingsTestScope settings = new();
        AppSettingsPath splitterSettings = new("FormSubmodules");
        splitterSettings.SetInt("splitContainer1_Dpi", 96);
        splitterSettings.SetInt("splitContainer1_Size", 600);
        splitterSettings.SetInt("splitContainer1_Distance", 247);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormSubmodules form = new(commands);
        Grid splitContainer = form.FindControl<Grid>("splitContainer1")!;
        double? distanceWhenOpened = null;
        int? distanceWhenClosing = null;
        bool cancel = true;
        form.Opened += (_, _) => distanceWhenOpened = splitContainer.ColumnDefinitions[0].Width.Value;
        form.Closing += (_, e) =>
        {
            distanceWhenClosing = splitterSettings.GetInt("splitContainer1_Distance");
            e.Cancel = cancel;
        };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            splitContainer.ColumnDefinitions[0].Width = new GridLength(281);
            form.UpdateLayout();
            form.Close();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            distanceWhenOpened.Should().Be(247, "the original restores its splitter in Load before Shown");
            distanceWhenClosing.Should().Be(281, "the source saves before the close event can cancel");
            form.IsVisible.Should().BeTrue("cancelling the close leaves the dialog open");
        }
        finally
        {
            cancel = false;
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormSubmodules_should_load_submodules_without_blocking_the_UI_thread()
    {
        GitSubmoduleInfo submodule = new(
            "first",
            "externals/first",
            "https://example.com/first.git",
            CommitId,
            "main",
            isInitialized: true,
            isUpToDate: true);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns([submodule]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormSubmodules form = new(commands);
        form.Show();
        try
        {
            FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.Submodules.ItemCount == 1);

            accessor.Submodules.SelectedItem.Should().BeSameAs(submodule);
            accessor.Name.Text.Should().Be(submodule.Name);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormSubmodules_should_publish_completed_rows_while_remaining_modules_load()
    {
        GitSubmoduleInfo first = new("first", "externals/first", "https://example.invalid/first.git",
            CommitId, "main", isInitialized: true, isUpToDate: true);
        GitSubmoduleInfo second = new("second", "externals/second", "https://example.invalid/second.git",
            CommitId, "main", isInitialized: true, isUpToDate: false);
        using ManualResetEventSlim releaseSecond = new();
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns(_ => Enumerate());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormSubmodules form = new(commands);
        form.Show();
        try
        {
            FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.Submodules.ItemCount == 1);
            accessor.Submodules.SelectedItem.Should().BeSameAs(first);
            accessor.Name.Text.Should().Be(first.Name);

            releaseSecond.Set();
            await WaitUntilAsync(() => accessor.Submodules.ItemCount == 2);
            accessor.Submodules.SelectedItem.Should().BeSameAs(first);
        }
        finally
        {
            releaseSecond.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            form.Close();
        }

        IEnumerable<IGitSubmoduleInfo?> Enumerate()
        {
            try
            {
                yield return first;
                releaseSecond.Wait();
                yield return second;
            }
            finally
            {
                finished.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    public void Submodule_forms_should_use_the_existing_translation_keys_once()
    {
        FormSubmodules manager = new();
        FormAddSubmodule add = new();
        ITranslation translation = Substitute.For<ITranslation>();

        manager.AddTranslationItems(translation);
        manager.TranslateItems(translation);
        add.AddTranslationItems(translation);
        add.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "$this", "Text", "Submodules");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "AddSubmodule", "Text", "Add submodule");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "nameDataGridViewTextBoxColumn", "HeaderText", "Name");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "Status", "HeaderText", "Status");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "groupBox1", "Text", "Details");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "_removeSelectedSubmodule", "Text", "Are you sure you want remove the selected submodule?");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "$this", "Text", "Add submodule");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "Add", "Text", "Add");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "Browse", "Text", "Browse");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "chkForce", "Text", "Force");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "_remoteAndLocalPathRequired", "Text", "A remote path and local path are required");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each field must be routed through exactly one translation path");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        predicate().Should().BeTrue("the asynchronous submodule load should complete");
    }
}
