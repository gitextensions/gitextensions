using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class UpstreamDialogSyncTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void TaskDialog_should_keep_the_system_palette_and_separate_its_actions()
    {
        TaskDialogPage page = new()
        {
            Heading = "Operation failed",
            Expander = new TaskDialogExpander { CollapsedButtonText = "Show", ExpandedButtonText = "Hide", Text = "Details" },
            Buttons = { new TaskDialogCommandLinkButton("Inspect"), TaskDialogButton.Cancel },
            Verification = new TaskDialogVerificationCheckBox { Text = "Remember" },
        };
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.ActualThemeVariant.Should().Be(ThemeVariant.Light);
            window.TryFindResource("GitExtensionsWindowBackgroundBrush", ThemeVariant.Light, out object? body).Should().BeTrue();
            window.Background.Should().BeSameAs(body);
            window.TryFindResource("GitExtensionsControlBackgroundBrush", ThemeVariant.Light, out object? background).Should().BeTrue();
            Border footer = window.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("gitextensions-task-footer"));
            footer.Background.Should().BeSameAs(background);
            footer.GetVisualDescendants().OfType<CheckBox>().Should().ContainSingle();
            Button command = window.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("gitextensions-command-link"));
            window.TryFindResource("GitExtensionsXhtmlLinkForegroundBrush", ThemeVariant.Light, out object? link).Should().BeTrue();
            command.Foreground.Should().BeSameAs(link);
            command.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(path => path.Name == "CommandArrow")
                .Stroke.Should().BeSameAs(link);
            Expander details = footer.GetVisualDescendants().OfType<Expander>().Single();
            ToggleButton toggle = details.GetVisualDescendants().OfType<ToggleButton>().Single();
            toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Should().ContainSingle(path => path.Name == "TaskChevron");
            toggle.IsChecked = true;
            details.IsExpanded.Should().BeTrue();
            details.Header.Should().Be("Hide");
            toggle.IsChecked = false;
            details.IsExpanded.Should().BeFalse();
            details.Header.Should().Be("Show");
            window.Close();
        });

        TaskDialog.ShowDialog(owner: null, page).Should().BeSameAs(TaskDialogButton.Cancel);
        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void TaskDialog_size_to_content_should_keep_the_natural_width_until_the_dialog_limit(bool longText)
    {
        string text = longText ? "Working directory: " + new string('x', 200) : "Operation complete.";
        TaskDialogPage page = new()
        {
            Caption = "Result",
            Text = text,
            SizeToContent = true,
            Buttons = { TaskDialogButton.OK },
        };
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            if (longText)
            {
                window.MinWidth.Should().Be(window.MaxWidth);
                window.ClientSize.Width.Should().BeApproximately(window.MaxWidth, 3);
            }
            else
            {
                window.ClientSize.Width.Should().BeLessThan(window.MaxWidth);
            }

            SelectableTextBlock body = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(control => control.Text == text);
            body.Text.Should().Be(text);
            body.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.WrapWithOverflow);
            body.TextTrimming.Should().Be(Avalonia.Media.TextTrimming.CharacterEllipsis);
            window.PressKey(Key.Enter, PhysicalKey.Enter);
        });

        TaskDialogButton result = TaskDialog.ShowDialog(owner: null, page);
        observer.Failure.Should().BeNull();
        observer.Count.Should().Be(1);
        result.Should().BeSameAs(TaskDialogButton.OK);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void TaskDialog_should_start_on_its_default_command_link_and_leave_other_links_open_ended(bool allowCancel)
    {
        TaskDialogCommandLinkButton first = new("Ignore", "Continue without resolving the error");
        TaskDialogCommandLinkButton second = new("View details");
        TaskDialogPage page = new()
        {
            Caption = "Error",
            Heading = "Operation failed",
            Text = "The operation could not complete.",
            AllowCancel = allowCancel,
            Buttons = { first, second },
        };
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.Icon.Should().BeNull();
            window.CanResize.Should().BeFalse();
            window.CanMinimize.Should().BeFalse();
            window.CanMaximize.Should().BeFalse();
            window.Classes.Contains(SystemDialogChrome.HiddenCloseClass).Should().Be(!allowCancel);
            Button[] commands = window.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("gitextensions-command-link")).ToArray();
            commands.Should().HaveCount(2);
            commands[0].IsFocused.Should().BeTrue();
            commands[0].IsDefault.Should().BeTrue();
            Border idle = commands[1].GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
            idle.BorderBrush.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.Should().Be(Avalonia.Media.Colors.Transparent);
            window.PressKey(Key.Tab, PhysicalKey.Tab);
            commands[1].IsFocused.Should().BeTrue();
            window.PressKey(Key.Enter, PhysicalKey.Enter);
            window.IsVisible.Should().BeFalse();
        });

        TaskDialog.ShowDialog(owner: null, page).Should().BeSameAs(second);
        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
    }

    [AvaloniaTest]
    [TestCase("escape")]
    [TestCase("close")]
    public void TaskDialog_AllowCancel_should_return_Cancel_without_turning_a_checked_verification_into_No(string dismissal)
    {
        TaskDialogPage page = new()
        {
            Caption = "Cancelable source confirmation",
            AllowCancel = true,
            DefaultButton = TaskDialogButton.Yes,
            Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
            Verification = new TaskDialogVerificationCheckBox { Text = "Do not ask again" },
        };
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            Button[] buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
            buttons.Single(button => button.IsDefault).Content.Should().BeOfType<AccessText>()
                .Which.Text.Should().Be(TaskDialogButton.Yes.Text);
            buttons.Should().OnlyContain(button => !button.IsCancel);
            CheckBox verification = window.GetVisualDescendants().OfType<CheckBox>().Single();
            Button yes = buttons.Single(button => button.IsDefault);
            StackPanel actions = yes.Parent.Should().BeOfType<StackPanel>().Which;
            verification.Parent.Should().BeSameAs(actions.Parent);
            verification.Bounds.Bottom.Should().BeGreaterThan(actions.Bounds.Top);
            verification.Bounds.Right.Should().BeLessThanOrEqualTo(actions.Bounds.Left);
            verification.IsChecked = true;
            if (dismissal == "escape")
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            }
            else
            {
                window.Close();
            }
        });

        TaskDialog.ShowDialog(owner: null, page).Should().BeSameAs(TaskDialogButton.Cancel);
        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        page.Verification.Checked.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void TaskDialog_Escape_should_close_only_with_an_explicit_Cancel_when_AllowCancel_is_false(bool explicitCancel)
    {
        TaskDialogPage page = new() { Caption = "Existing source confirmation", AllowCancel = false };
        page.Buttons.Add(TaskDialogButton.Yes);
        page.Buttons.Add(explicitCancel ? TaskDialogButton.Cancel : TaskDialogButton.No);
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.PressKey(Key.Escape, PhysicalKey.Escape);
            if (!explicitCancel)
            {
                window.IsVisible.Should().BeTrue();
                Button no = window.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Content is AccessText accessText && accessText.Text == "No");
                window.ClickControl(no);
            }

            window.IsVisible.Should().BeFalse();
        });

        TaskDialog.ShowDialog(owner: null, page).Should().BeSameAs(explicitCancel ? TaskDialogButton.Cancel : TaskDialogButton.No);
        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void TaskDialog_AllowCancel_should_keep_the_actual_Yes_or_No_button_identity(bool answerYes)
    {
        TaskDialogPage page = new()
        {
            Caption = "Source yes/no confirmation",
            AllowCancel = true,
            Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
        };
        using UpstreamTaskDialogObserver observer = new(window => UpstreamTaskDialogObserver.Click(window, answerYes ? "Yes" : "No"));

        TaskDialog.ShowDialog(owner: null, page).Should().BeSameAs(answerYes ? TaskDialogButton.Yes : TaskDialogButton.No);
        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
    }

    [AvaloniaTest]
    public void TaskDialog_should_return_Cancel_after_a_nonclosing_command_and_window_dismissal()
    {
        TaskDialogCommandLinkButton inspect = new("Inspect", allowCloseDialog: false);
        int inspected = 0;
        inspect.Click += (_, _) => inspected++;
        TaskDialogPage page = new()
        {
            Caption = "Inspect before choosing",
            Buttons = { inspect, TaskDialogButton.Cancel },
            AllowCancel = true,
        };
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            UpstreamTaskDialogObserver.Click(window, "Inspect");
            window.IsVisible.Should().BeTrue();
            window.Close();
        });

        TaskDialog.ShowDialog(owner: null, page).Should().BeSameAs(TaskDialogButton.Cancel);
        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        inspected.Should().Be(1);
    }

    [AvaloniaTest]
    public void WorktreeDelete_should_refuse_a_main_worktree_before_scripts_notifications_or_directory_deletion()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.MainWorktreeProtection-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(directory, ".git"));
        string marker = Path.Combine(directory, "repository-sentinel.txt");
        File.WriteAllText(marker, "must survive");
        try
        {
            IGitModule module = Substitute.For<IGitModule>();
            GitUICommands commands = new(Substitute.For<IServiceProvider>(), module);
            int notifications = 0;
            commands.PostRepositoryChanged += (_, _) => notifications++;
            using UpstreamTaskDialogObserver observer = new(window =>
            {
                window.Title.Should().Be(TranslatedStrings.DeleteWorktreeCaption);
                window.GetVisualDescendants().OfType<SelectableTextBlock>().Should()
                    .Contain(block => block.Text == string.Format(TranslatedStrings.DeleteMainWorktreeRefused, directory));
                window.Close();
            });

            commands.WorktreeDelete(owner: null, directory).Should().BeFalse();

            observer.Count.Should().Be(1);
            observer.Failure.Should().BeNull();
            Directory.Exists(Path.Combine(directory, ".git")).Should().BeTrue();
            File.ReadAllText(marker).Should().Be("must survive");
            notifications.Should().Be(0);
            module.ReceivedCalls().Should().BeEmpty();
        }
        finally
        {
            TestDirectory.Delete(directory);
        }
    }

    [AvaloniaTest]
    [TestCase(0)]
    [TestCase(1)]
    public void WorktreeDelete_should_let_git_remove_the_translated_path_before_using_the_fallback(int removeExitCode)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using ServiceContainer services = new();
        TestConsoleCommandRecorder console = TestConsoleCommandRecorder.Install(services);
        using GitModuleTestHelper repository = new(nameof(UpstreamDialogSyncTests));
        repository.Module.GitExecutable.RunCommand("commit --allow-empty --quiet -m remove-worktree-fixture").Should().BeTrue();
        string worktreePath = Path.Combine(repository.TemporaryPath, "linked");
        repository.Module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--quiet", "-b", "linked", worktreePath.Quote() })
            .Should().BeTrue();
        const string gitPath = "converted path/worktree";
        const string removeArguments = "worktree remove --force \"converted path/worktree\"";
        const string pruneArguments = "worktree prune";
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(repository.Module.WorkingDir);
        module.WorkingDirGitDir.Returns(repository.Module.WorkingDirGitDir);
        module.GitCommonDirectory.Returns(repository.Module.GitCommonDirectory);
        module.IsValidGitWorkingDir().Returns(true);
        module.GetPathForGitExecution(worktreePath).Returns(gitPath);
        MockExecutable executable = new();
        module.GitExecutable.Returns(executable);
        using IDisposable remove = executable.StageOutput(removeArguments, "", exitCode: removeExitCode);
        using IDisposable? prune = removeExitCode == 0 ? null : executable.StageOutput(pruneArguments, "");
        GitUICommands commands = new(services, module);
        InitializedTestForm owner = new();
        using UpstreamTaskDialogObserver observer = new(window => UpstreamTaskDialogObserver.Click(window, "Yes"));
        owner.Show();
        try
        {
            commands.WorktreeDelete(owner, worktreePath).Should().BeTrue();

            observer.Count.Should().Be(1);
            observer.Failure.Should().BeNull();
            console.Arguments.Should().BeEmpty("the shared Git removal path handles its own fallback prune");
            executable.Verify();
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("comboBoxTags", "_selectedTag")]
    [TestCase("comboBoxBranches", "_selectedBranch")]
    public void FormGoToCommit_should_use_the_entering_revision_supplier_before_framework_focus_is_published(string controlName, string selectionField)
    {
        const string revisionId = "1111111111111111111111111111111111111111";
        IGitModule module = Substitute.For<IGitModule>();
        module.RevParse(revisionId).Returns(ObjectId.Parse(revisionId));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitRef selectedRef = Substitute.For<IGitRef>();
        selectedRef.Guid.Returns(revisionId);
        FormGoToCommit form = new(commands);
        try
        {
            FieldInfo field = typeof(FormGoToCommit).GetField(selectionField, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("The source selected-ref field is absent.");
            field.SetValue(form, selectedRef);
            ComboBox control = form.FindControl<ComboBox>(controlName)
                ?? throw new InvalidOperationException("The source revision selector is absent.");
            control.IsKeyboardFocusWithin.Should().BeFalse();

            control.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));

            form.ValidateAndGetSelectedObjectId().Should().Be(ObjectId.Parse(revisionId));
            module.Received(1).RevParse(revisionId);
        }
        finally
        {
            form.Close();
        }
    }
}

internal sealed class UpstreamTaskDialogObserver : IDisposable
{
    private readonly IDisposable _subscription;

    public UpstreamTaskDialogObserver(Action<Window> onOpened)
    {
        _subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (!window.Classes.Contains("gitextensions-task-dialog"))
            {
                return;
            }

            Count++;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    onOpened(window);
                }
                catch (Exception ex)
                {
                    Failure = ex;
                    window.Close();
                }
            });
        });
    }

    public int Count { get; private set; }

    public Exception? Failure { get; private set; }

    public static void Click(Window window, string caption)
    {
        Button button = window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Content is AccessText accessText && accessText.Text == caption);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public void Dispose() => _subscription.Dispose();
}
