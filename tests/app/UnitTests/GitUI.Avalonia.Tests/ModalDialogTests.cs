using System.ComponentModel.Design;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Desktop;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using NSubstitute;
using ResourceManager;
using MessageButtons = GitExtensions.Shims.WinForms.MessageBoxButtons;
using MessageResult = GitExtensions.Shims.WinForms.DialogResult;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ModalDialogTests
{
    [AvaloniaTest]
    [TestCase("window")]
    [TestCase("control")]
    [TestCase("none")]
    [TestCase("hidden")]
    public void ShowDialog_should_block_other_windows_and_restore_their_input(string ownerKind)
    {
        using TestForm owner = new();
        using TestForm other = new();
        using TestForm dialog = new();
        int ownerClicks = 0;
        Button ownerAction = new() { Content = "Owner action" };
        ownerAction.Click += (_, _) => ownerClicks++;
        OwnerControl ownerControl = new() { Child = ownerAction };
        owner.Content = ownerControl;
        int otherClicks = 0;
        Button otherAction = AddAction(other, () => otherClicks++);
        owner.Show();
        other.Show();
        if (ownerKind == "hidden")
        {
            owner.Hide();
        }

        WinFormsShims.IWin32Window? requestedOwner = ownerKind switch
        {
            "control" => ownerControl,
            "none" => null,
            _ => owner,
        };
        Click(otherAction);
        int clicksWhileModal = -1;
        WindowBase? actualOwner = null;
        Dispatcher.UIThread.Post(() =>
        {
            actualOwner = dialog.Owner;
            if (owner.IsVisible)
            {
                Click(ownerAction);
            }

            Click(otherAction);
            clicksWhileModal = otherClicks;
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(requestedOwner).Should().Be(WinFormsShims.DialogResult.OK);
        if (ownerKind is "window" or "control")
        {
            actualOwner.Should().BeSameAs(owner);
        }
        else if (ownerKind == "hidden")
        {
            actualOwner.Should().BeNull();
        }

        ownerClicks.Should().Be(0);
        clicksWhileModal.Should().Be(1);
        Click(otherAction);
        otherClicks.Should().Be(2);
    }

    [AvaloniaTest]
    public void ShowDialog_should_release_the_opening_buttons_capture_before_the_first_modal_click()
    {
        using TestForm owner = new();
        using TestForm dialog = new();
        Button opener = AddAction(owner, () => dialog.ShowDialog(owner));
        int dialogClicks = 0;
        Button action = AddAction(dialog, () =>
        {
            dialogClicks++;
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });
        IPointer? openingPointer = null;
        opener.AddHandler(InputElement.PointerPressedEvent, (_, e) => openingPointer = e.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        IInputElement? captureInModal = null;
        bool openerPressed = false;
        dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            captureInModal = openingPointer?.Captured;
            openerPressed = opener.IsPressed;
            Click(action);
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        });
        owner.Show();

        Click(opener);

        openingPointer.Should().NotBeNull();
        captureInModal.Should().BeNull();
        openerPressed.Should().BeFalse();
        dialogClicks.Should().Be(1);
    }

    [AvaloniaTest]
    public void Nested_dialog_should_block_a_new_modeless_window_only_while_the_nested_dialog_is_open()
    {
        using TestForm owner = new();
        using TestForm outer = new();
        using TestForm inner = new();
        using TestForm modeless = new();
        int ownerClicks = 0;
        int outerClicks = 0;
        int innerClicks = 0;
        int modelessClicks = 0;
        Button ownerAction = AddAction(owner, () => ownerClicks++);
        Button outerAction = AddAction(outer, () => outerClicks++);
        Button innerAction = AddAction(inner, () => innerClicks++);
        Button modelessAction = AddAction(modeless, () => modelessClicks++);
        owner.Show();
        int[] clicksWhileNested = [];
        int[] clicksAfterNested = [];
        Window? firstModal = null;
        Dispatcher.UIThread.Post(() =>
        {
            modeless.Show(owner);
            Click(modelessAction);
            Click(outerAction);
            Dispatcher.UIThread.Post(() =>
            {
                Click(ownerAction);
                Click(outerAction);
                Click(innerAction);
                Click(modelessAction);
                firstModal = WindowsCloseRequests.FindModalForm();
                clicksWhileNested = [ownerClicks, outerClicks, innerClicks, modelessClicks];
                inner.DialogResult = WinFormsShims.DialogResult.OK;
            });
            inner.ShowDialog(outer);
            Click(ownerAction);
            Click(outerAction);
            Click(modelessAction);
            clicksAfterNested = [ownerClicks, outerClicks, modelessClicks];
            outer.DialogResult = WinFormsShims.DialogResult.OK;
        });

        outer.ShowDialog(owner);

        firstModal.Should().BeSameAs(outer);
        clicksWhileNested.Should().Equal(0, 1, 1, 1);
        clicksAfterNested.Should().Equal(0, 2, 2);
        modeless.IsVisible.Should().BeTrue();
        Click(ownerAction);
        Click(modelessAction);
        ownerClicks.Should().Be(1);
        modelessClicks.Should().Be(3);
    }

    [AvaloniaTest]
    [TestCase(MessageButtons.OK, false)]
    [TestCase(MessageButtons.OKCancel, false)]
    [TestCase(MessageButtons.YesNo, true)]
    [TestCase(MessageButtons.AbortRetryIgnore, true)]
    public void Message_box_should_size_to_its_content_and_restrict_native_close(MessageButtons buttons, bool restricted)
    {
        using TestForm owner = new();
        owner.Show();
        double width = 0;
        bool? cancelled = null;
        Exception? inputError = null;
        using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            try
            {
                width = dialog.ClientSize.Width;
                dialog.Icon.Should().BeNull();
                dialog.Classes.Contains(SystemDialogChrome.DisabledCloseClass).Should().Be(restricted);
                Button[] actions = dialog.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("gitextensions-dialog-action")).ToArray();
                actions.Should().NotBeEmpty();
                foreach (Button button in actions)
                {
                    button.MinWidth.Should().Be(75);
                    button.MinHeight.Should().Be(23);
                }

                WinFormsTextMeasurer.GetSystemDialogFontHeight(1).Should().Be(13);
                int scaledFontHeight = OperatingSystem.IsWindows() ? 23 : 20;
                WinFormsTextMeasurer.GetSystemDialogFontHeight(1.5).Should().Be(scaledFontHeight);
                dialog.SetRenderScaling(1.5);
                Dispatcher.UIThread.RunJobs();
                foreach (Button button in actions)
                {
                    (button.MinHeight * 1.5).Should().Be(Math.Round(14d * scaledFontHeight / 8, MidpointRounding.AwayFromZero));
                }

                dialog.SetRenderScaling(1);
                cancelled = FindAndReplaceTestSupport.HandleClosing(dialog, WindowCloseReason.WindowClosing);
            }
            catch (Exception exception)
            {
                inputError = exception;
            }
            finally
            {
                if (dialog.IsVisible)
                {
                    dialog.Close();
                }
            }
        });

        AvaloniaMessageBoxHost host = new(new ClassicDesktopStyleApplicationLifetime());
        host.Show(owner, "Continue?", "Confirmation", buttons, WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1);
        inputError.Should().BeNull();
        width.Should().BeLessThan(320);
        cancelled.Should().Be(restricted);
    }

    [AvaloniaTest]
    public void Message_box_should_center_on_the_owners_screen_and_keep_the_modal_owner()
    {
        using TestForm owner = new()
        {
            Width = 240,
            Height = 180,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(60, 75),
        };
        owner.Show();
        Exception? failure = null;
        using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            try
            {
                dialog.Owner.Should().BeSameAs(owner);
                dialog.WindowStartupLocation.Should().Be(WindowStartupLocation.CenterScreen);
                Screen screen = owner.Screens.ScreenFromWindow(owner)!;
                PixelSize size = PixelSize.FromSize(dialog.FrameSize ?? dialog.ClientSize, dialog.RenderScaling);
                SystemDialogChrome.GetCenteredPosition(screen.Bounds, size)
                    .Should().Be(dialog.Position);
                dialog.Position.Should().NotBe(owner.Position);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                dialog.AnswerMessageBox(accept: true);
            }
        });

        AvaloniaMessageBoxHost host = new(new ClassicDesktopStyleApplicationLifetime());
        host.Show(owner, "Continue?", "Confirmation", MessageButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1).Should().Be(MessageResult.Yes);
        failure.Should().BeNull();
        owner.IsVisible.Should().BeTrue();
    }

    [Test]
    public void System_dialog_placement_should_center_the_portable_frame_in_the_screen_bounds()
    {
        PixelRect monitor = new(100, 200, 1000, 800);
        SystemDialogChrome.GetCenteredPosition(monitor, new PixelSize(284, 180)).Should().Be(new PixelPoint(458, 510));
    }

    [TestCase(267, 120, 23, 1, 3, 827, 527)]
    [TestCase(396, 204, 34, 1, 3, 763, 480)]
    [TestCase(248, 120, 23, 1, 3, 836, 527)]
    [TestCase(371, 204, 34, 1, 3, 774, 480)]
    public void System_dialog_placement_should_follow_the_native_template_center(
        int width, int height, int caption, int border, int fixedFrame, int x, int y)
    {
        PixelPoint actual = SystemDialogChrome.GetNativeMessageBoxPosition(new PixelRect(0, 0, 1920, 1200),
            new PixelSize(width, height), caption, border, fixedFrame);
        actual.X.Should().BeInRange(x - 1, x + 1);
        actual.Y.Should().Be(y);
    }

    [AvaloniaTest]
    public void Message_box_placement_should_defer_to_the_wayland_transient_owner()
    {
        LinuxDesktopBackend.Backend? previous = LinuxDesktopBackend.Selected;
        LinuxDesktopBackend.Selected = LinuxDesktopBackend.Backend.Wayland;
        try
        {
            using TestForm owner = new();
            Window owned = new();
            Window ownerless = new();
            SystemDialogChrome.ConfigureMessageBoxPlacement(owned, owner);
            SystemDialogChrome.ConfigureMessageBoxPlacement(ownerless, null);
            owned.WindowStartupLocation.Should().Be(WindowStartupLocation.CenterOwner);
            ownerless.WindowStartupLocation.Should().Be(WindowStartupLocation.CenterScreen);
            owned.Close();
            ownerless.Close();
        }
        finally
        {
            LinuxDesktopBackend.Selected = previous;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Message_box_initial_focus_cue_should_follow_the_portable_owners_last_input(bool keyboard)
    {
        Button origin = new() { Content = "Open" };
        using TestForm owner = new() { Content = origin };
        owner.Show();
        origin.Focus();
        owner.PressKey(Key.Tab, PhysicalKey.Tab);
        if (!keyboard)
        {
            owner.ClickControl(origin);
        }

        bool focused = false;
        bool cue = false;
        using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            Button action = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault);
            focused = action.IsFocused;
            cue = HasDialogActionFocusCue(action);
            dialog.AnswerMessageBox(accept: true);
        });
        AvaloniaMessageBoxHost host = new(new ClassicDesktopStyleApplicationLifetime());
        host.Show(owner, "Continue?", "Confirmation", MessageButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1).Should().Be(MessageResult.Yes);
        focused.Should().BeTrue();
        cue.Should().Be(keyboard);
    }

    [AvaloniaTest]
    [TestCase(MessageButtons.OK, "enter", MessageResult.OK)]
    [TestCase(MessageButtons.OK, "escape", MessageResult.OK)]
    [TestCase(MessageButtons.OK, "tab", MessageResult.OK)]
    [TestCase(MessageButtons.OKCancel, "enter", MessageResult.Cancel)]
    [TestCase(MessageButtons.OKCancel, "escape", MessageResult.Cancel)]
    [TestCase(MessageButtons.OKCancel, "tab", MessageResult.OK)]
    [TestCase(MessageButtons.YesNo, "enter", MessageResult.Yes)]
    [TestCase(MessageButtons.YesNo, "escape", MessageResult.None)]
    [TestCase(MessageButtons.YesNo, "tab", MessageResult.No)]
    public void Message_box_should_focus_the_requested_action_and_answer_the_actual_key(
        MessageButtons buttons, string route, MessageResult expected)
    {
        using TestForm owner = new();
        owner.Show();
        WinFormsShims.MessageBoxDefaultButton requested = buttons == MessageButtons.OKCancel
            ? WinFormsShims.MessageBoxDefaultButton.Button2
            : WinFormsShims.MessageBoxDefaultButton.Button1;
        string first = buttons switch
        {
            MessageButtons.OKCancel => "Cancel",
            MessageButtons.YesNo => "Yes",
            _ => "OK",
        };
        string? initial = null;
        string? afterTab = null;
        bool keyboardCue = false;
        bool cueAfterTab = false;
        bool secondaryCue = false;
        bool titleRestricted = false;
        bool stillOpen = false;
        Exception? inputError = null;
        using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            try
            {
                Button[] actions = dialog.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.Classes.Contains("gitextensions-dialog-action")).ToArray();
                Button configured = actions.Single(button => button.IsDefault);
                configured.Content.Should().Be(first);
                initial = actions.SingleOrDefault(button => button.IsFocused)?.Content as string;
                keyboardCue = HasDialogActionFocusCue(configured);
                titleRestricted = !dialog.CanMinimize && !dialog.CanMaximize && !dialog.CanResize;
                if (route == "tab")
                {
                    dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                    Dispatcher.UIThread.RunJobs();
                    afterTab = actions.SingleOrDefault(button => button.IsFocused)?.Content as string;
                    cueAfterTab = actions.SingleOrDefault(button => button.IsFocused) is Button focused && HasDialogActionFocusCue(focused);
                    secondaryCue = dialog.Classes.Contains("gitextensions-secondary-action-focused");
                    configured.IsDefault.Should().BeTrue();
                }

                if (route == "escape")
                {
                    dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                }
                else
                {
                    dialog.PressKey(Key.Enter, PhysicalKey.Enter);
                }

                stillOpen = dialog.IsVisible;
            }
            catch (Exception exception)
            {
                inputError = exception;
            }
            finally
            {
                if (dialog.IsVisible)
                {
                    dialog.Close();
                }
            }
        });

        AvaloniaMessageBoxHost host = new(new ClassicDesktopStyleApplicationLifetime());
        MessageResult result = host.Show(owner, "Continue?", "Confirmation", buttons,
            buttons == MessageButtons.OK ? WinFormsShims.MessageBoxIcon.Error : WinFormsShims.MessageBoxIcon.Question, requested);
        inputError.Should().BeNull();
        stillOpen.Should().Be(expected == MessageResult.None);
        if (expected != MessageResult.None)
        {
            result.Should().Be(expected);
        }

        initial.Should().Be(first);
        keyboardCue.Should().BeFalse();
        titleRestricted.Should().BeTrue();
        if (route == "tab")
        {
            afterTab.Should().Be(expected.ToString());
            cueAfterTab.Should().BeTrue();
            secondaryCue.Should().Be(buttons != MessageButtons.OK);
        }
    }

    private static bool HasDialogActionFocusCue(Button action)
        => action.Classes.Contains(":focus-visible") || AdornerLayer.GetAdorner(action) is WinFormsFocusAdorner { IsEffectivelyVisible: true };

    [AvaloniaTest]
    public void Message_box_should_cancel_accepted_reply_when_its_owner_closes()
    {
        using TestForm owner = new();
        owner.Show();
        Window? closeTarget = null;
        Window? messageBox = null;
        Border? footer = null;
        using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            if (messageBox is not null)
            {
                dialog.AnswerMessageBox(accept: false);
                return;
            }

            messageBox = dialog;
            footer = dialog.GetVisualDescendants().OfType<Border>().SingleOrDefault(border => border.Classes.Contains("gitextensions-task-footer"));
            closeTarget = WindowsCloseRequests.FindModalForm();
            dialog.AnswerMessageBox(accept: true);
            owner.Close();
        });
        AvaloniaMessageBoxHost host = new(new ClassicDesktopStyleApplicationLifetime());

        host.Show(owner, "Continue?", "Confirmation", WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button2)
            .Should().Be(WinFormsShims.DialogResult.No);
        messageBox.Should().NotBeNull();
        closeTarget.Should().BeSameAs(messageBox);
        messageBox!.RequestedThemeVariant.Should().Be(Avalonia.Styling.ThemeVariant.Light);
        footer.Should().NotBeNull();
        footer!.Background.Should().NotBeSameAs(messageBox.Background);
        owner.IsVisible.Should().BeFalse();

        int followUps = 0;
        using IDisposable followUp = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            followUps++;
            dialog.AnswerMessageBox(accept: false);
        });
        host.Show(owner, "Try again?", "Confirmation", WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button2)
            .Should().Be(WinFormsShims.DialogResult.No);
        followUps.Should().Be(0);
    }

    [AvaloniaTest]
    public void Task_dialog_should_discard_verification_and_skip_a_follow_up_after_owner_close()
    {
        using TestForm owner = new();
        owner.Show();
        TaskDialogPage page = new()
        {
            Caption = "Confirmation",
            Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
            Verification = new TaskDialogVerificationCheckBox { Text = "Remember choice" },
        };
        WindowBase? promptOwner = null;
        TaskDialogButton result = TaskDialog.ShowDialog(owner, page, dialog =>
        {
            dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                promptOwner = dialog.Owner;
                dialog.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                owner.Close();
            });
        });

        promptOwner.Should().BeSameAs(owner);
        result.Should().BeSameAs(TaskDialogButton.Cancel);
        page.Verification.Checked.Should().BeFalse();

        bool followUpCreated = false;
        TaskDialog.ShowDialog(owner, page, dialog =>
        {
            followUpCreated = true;
            dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() => dialog.Close());
        }).Should().BeSameAs(TaskDialogButton.Cancel);
        followUpCreated.Should().BeFalse();
    }

    [AvaloniaTest]
    public async Task Modal_dialog_should_close_the_owner_menu_before_blocking_input()
    {
        MenuItem tools = new() { Header = "_Tools", Items = { new MenuItem { Header = "_Settings" } } };
        GitUI.Compat.WinFormsControls.MenuStrip menu = new() { Items = { tools } };
        using TestForm owner = new() { Content = menu };
        using TestForm dialog = new();
        owner.Show();
        Click(tools);
        Dispatcher.UIThread.RunJobs();
        tools.IsSubMenuOpen.Should().BeTrue();

        Task<object?> closed = ModalDialog.ShowAsync<object>(dialog, owner);
        dialog.IsVisible.Should().BeTrue();
        tools.IsSubMenuOpen.Should().BeFalse();
        menu.IsOpen.Should().BeFalse();
        dialog.Close();
        await closed;
    }

    [AvaloniaTest]
    public async Task Out_of_order_modal_close_should_keep_the_remaining_snapshot_blocked()
    {
        using TestForm owner = new();
        using TestForm outer = new();
        using TestForm modeless = new();
        using TestForm inner = new();
        int ownerClicks = 0;
        int modelessClicks = 0;
        Button ownerAction = AddAction(owner, () => ownerClicks++);
        Button modelessAction = AddAction(modeless, () => modelessClicks++);
        owner.Show();
        Task<object?> outerClosed = ModalDialog.ShowAsync<object>(outer, owner);
        modeless.Show();
        Click(modelessAction);

        Task<object?> innerClosed = ModalDialog.ShowAsync<object>(inner, modeless);
        outer.Close();
        await outerClosed;
        Click(ownerAction);
        Click(modelessAction);
        ownerClicks.Should().Be(0);
        modelessClicks.Should().Be(1);
        inner.IsVisible.Should().BeTrue();

        inner.Close();
        await innerClosed;
        Click(ownerAction);
        Click(modelessAction);
        ownerClicks.Should().Be(1);
        modelessClicks.Should().Be(2);
    }

    [AvaloniaTest]
    public void ShowDialog_should_restore_owner_focus_and_block_keyboard_and_text_input()
    {
        TextBox editor = new() { Text = "initial" };
        TextBox dialogEditor = new();
        using TestForm owner = new() { Content = editor };
        using TestForm dialog = new() { Content = dialogEditor };
        int keys = 0;
        owner.KeyDown += (_, _) => keys++;
        owner.Show();
        owner.Activate();
        Dispatcher.UIThread.RunJobs();
        editor.Focus().Should().BeTrue();
        owner.KeyTextInput("!");
        string? initialText = editor.Text;
        initialText.Should().Contain("!");
        string? textWhileModal = null;
        int keysWhileModal = -1;
        bool dialogHadFocus = false;
        Dispatcher.UIThread.Post(() =>
        {
            dialogEditor.Focus();
            owner.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            owner.KeyTextInput("blocked");
            textWhileModal = editor.Text;
            keysWhileModal = keys;
            dialogHadFocus = dialogEditor.IsFocused;
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();

        textWhileModal.Should().Be(initialText);
        keysWhileModal.Should().Be(0);
        dialogHadFocus.Should().BeTrue();
        owner.FocusManager!.GetFocusedElement().Should().BeSameAs(editor);
        owner.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
        owner.KeyTextInput("restored");
        keys.Should().Be(1);
        editor.Text.Should().Contain("restored");
    }

    [AvaloniaTest]
    public void ShowDialog_should_block_access_keys_in_its_owner()
    {
        int clicks = 0;
        Button action = new() { Content = new AccessText { Text = "_Open" } };
        action.Click += (_, _) => clicks++;
        using TestForm owner = new() { Content = action };
        using TestForm dialog = new();
        owner.Show();
        owner.Activate();
        Dispatcher.UIThread.RunJobs();
        action.Focus().Should().BeTrue();
        owner.KeyPress(Key.O, RawInputModifiers.Alt, PhysicalKey.O, "o");
        clicks.Should().Be(1);
        Dispatcher.UIThread.Post(() =>
        {
            owner.KeyPress(Key.O, RawInputModifiers.Alt, PhysicalKey.O, "o");
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(owner);

        clicks.Should().Be(1);
        owner.KeyPress(Key.O, RawInputModifiers.Alt, PhysicalKey.O, "o");
        clicks.Should().Be(2);
    }

    [AvaloniaTest]
    public void AvaloniaModalInput_should_reject_drag_effects_without_delivering_a_drop()
    {
        int drops = 0;
        Border target = new() { Background = Brushes.Transparent, MinWidth = 100, MinHeight = 100 };
        DragDrop.SetAllowDrop(target, true);
        target.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        target.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            e.DragEffects = DragDropEffects.Copy;
            drops++;
        });
        using TestForm owner = new() { Content = target };
        using TestForm dialog = new();
        owner.Show();
        using WriteableBitmap? frame = owner.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        Drop(owner, target).Should().Be(DragDropEffects.Copy);
        DragDropEffects during = DragDropEffects.Copy;
        Dispatcher.UIThread.Post(() =>
        {
            during = Drop(owner, target);
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(owner);

        during.Should().Be(DragDropEffects.None);
        drops.Should().Be(1);
        Drop(owner, target).Should().Be(DragDropEffects.Copy);
        drops.Should().Be(2);
    }

    [Test]
    public void AvaloniaModalInput_should_bind_the_pinned_backend_contract()
    {
        typeof(ITopLevelImpl).GetProperty("Input").Should().NotBeNull("the shared modal input gate wraps the presentation callback");
        typeof(IWindowImpl).GetMethod("SetEnabled").Should().NotBeNull("the shared modal input gate disables native window input");
        typeof(IWindowImpl).GetProperty("GotInputWhenDisabled").Should().NotBeNull("the shared modal input gate redirects native activation");
        typeof(RawInputEventArgs).GetProperty("Handled").Should().NotBeNull("the shared modal input gate suppresses native fallback");
        typeof(RawDragEvent).GetProperty("Effects").Should().NotBeNull("the shared modal input gate rejects the native drop effect");

        Type wayland = Type.GetType("Avalonia.Wayland.WindowBaseImpl, Avalonia.Wayland", throwOnError: true)!;
        Type? inputSink = wayland.GetNestedType("Sink", BindingFlags.NonPublic);
        inputSink.Should().NotBeNull();
        wayland.GetProperty("CurrentSink", BindingFlags.Instance | BindingFlags.NonPublic)?.PropertyType.Should().Be(inputSink);
        inputSink!.GetMethod("StopKeyRepeat", BindingFlags.Instance | BindingFlags.NonPublic).Should().NotBeNull();
    }

    [AvaloniaTest]
    public void ShowDialog_should_leave_child_disabled_states_and_owner_rendering_unchanged()
    {
        Button normal = new() { Content = "Enabled" };
        Button disabled = new() { Content = "Disabled", IsEnabled = false };
        using TestForm owner = new() { Content = new StackPanel { Children = { normal, disabled } } };
        using TestForm dialog = new() { ShowActivated = false };
        owner.Show();
        byte[] before = CaptureFrame(owner);
        byte[]? during = null;
        bool[] states = [];
        Dispatcher.UIThread.Post(() =>
        {
            states = [normal.IsEffectivelyEnabled, normal.Classes.Contains(":disabled"), disabled.IsEffectivelyEnabled, disabled.Classes.Contains(":disabled")];
            during = CaptureFrame(owner);
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(owner);

        states.Should().Equal(true, false, false, true);
        during.Should().Equal(before);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void ShowDialog_should_block_input_to_an_already_open_popup(bool nativePopup)
    {
        int clicks = 0;
        Button action = new() { Content = "Popup action" };
        action.Click += (_, _) => clicks++;
        OwnerControl popupOwner = new() { Child = action };
        Popup popup = new() { Child = popupOwner, IsLightDismissEnabled = false };
        using TestForm owner = new() { Content = new StackPanel { Children = { popup } } };
        using TestForm dialog = new() { ShowActivated = false };
        owner.Show();
        popup.PlacementTarget = (Control)owner.Content;
        IWindowImpl platform = owner.PlatformImpl!;
        AvaloniaHeadlessPlatformOptions options = (AvaloniaHeadlessPlatformOptions)platform.GetType()
            .GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(platform)!;
        bool previousOverlayPopups = options.OverlayPopups;
        try
        {
            options.OverlayPopups = !nativePopup;
            popup.IsOpen = true;
        }
        finally
        {
            options.OverlayPopups = previousOverlayPopups;
        }

        Dispatcher.UIThread.RunJobs();
        (TopLevel.GetTopLevel(action) is PopupRoot).Should().Be(nativePopup);
        Click(action);
        int clicksWhileModal = -1;
        bool popupWasOpen = false;
        WindowBase? assignedOwner = null;
        Dispatcher.UIThread.Post(() =>
        {
            assignedOwner = dialog.Owner;
            popupWasOpen = popup.IsOpen;
            if (popup.IsOpen)
            {
                Click(action);
            }

            clicksWhileModal = clicks;
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(popupOwner);

        assignedOwner.Should().BeSameAs(owner);
        popupWasOpen.Should().BeTrue();
        clicksWhileModal.Should().Be(1);
        popup.IsOpen = true;
        Click(action);
        clicks.Should().Be(2);
        popup.IsOpen = false;
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Shim_dialog_should_block_visible_windows_until_dismissed(bool taskDialog)
    {
        const string title = "Modal test";
        using TestForm other = new();
        int clicks = 0;
        Button action = AddAction(other, () => clicks++);
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window.Title == title)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Click(action);
                    window.Close();
                });
            }
        });
        other.Show();
        if (taskDialog)
        {
            AvaloniaTaskDialogHost host = new();
            _ = DispatcherPump.Wait(() => host.ShowDialogAsync(new() { Caption = title, AllowCancel = true }));
        }
        else
        {
            AvaloniaMessageBoxHost host = new(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
            host.Show(null, "Message", title, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.None, WinFormsShims.MessageBoxDefaultButton.Button1);
        }

        clicks.Should().Be(0);
        Click(action);
        clicks.Should().Be(1);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task File_picker_should_restore_input_after_cancel_or_failure(bool fail)
    {
        using TestForm owner = new();
        using TestForm other = new();
        int clicks = 0;
        Button ownerAction = AddAction(owner, () => clicks++);
        Button otherAction = AddAction(other, () => clicks++);
        owner.Show();
        other.Show();
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        TaskCompletionSource<IReadOnlyList<IStorageFile>> nativeResponse = new();
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(nativeResponse.Task);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(owner).Returns(storage);
        using IDisposable storageScope = FileRevealTests.InstallStorageFactory(factory);
        Task<string?> picker = NativePicker.PickPathAsync(owner, new FilePickerOpenOptions(), initialDirectory: null);

        Click(ownerAction);
        Click(otherAction);
        clicks.Should().Be(0);
        if (fail)
        {
            IOException expected = new("File picker failed.");
            nativeResponse.SetException(expected);

            Func<Task> wait = () => picker.WaitAsync(TimeSpan.FromSeconds(10));
            (await wait.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(expected);
        }
        else
        {
            nativeResponse.SetResult([]);
            (await picker.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeNull();
        }

        Click(ownerAction);
        Click(otherAction);
        clicks.Should().Be(2);
    }

    [AvaloniaTest]
    public async Task Closing_the_picker_owner_during_folder_lookup_should_restore_input_without_opening_a_chooser()
    {
        using TestForm owner = new();
        using TestForm other = new();
        int clicks = 0;
        Button otherAction = AddAction(other, () => clicks++);
        owner.Show();
        other.Show();
        TaskCompletionSource<IStorageFolder?> startLocation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFolderFromPathAsync(Arg.Any<Uri>()).Returns(startLocation.Task);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(owner).Returns(storage);
        using IDisposable storageScope = FileRevealTests.InstallStorageFactory(factory);
        Task<string?> picker = NativePicker.PickPathAsync(owner, new FilePickerSaveOptions(), Path.GetTempPath());
        try
        {
            Click(otherAction);
            clicks.Should().Be(0);

            owner.Close();
            (await picker.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeNull();
            await storage.DidNotReceive().SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>());

            Click(otherAction);
            clicks.Should().Be(1);
        }
        finally
        {
            startLocation.TrySetResult(null);
        }
    }

    [Test]
    public async Task Linux_close_all_should_unwind_a_pending_native_picker_during_shutdown()
        => await DedicatedHeadlessTestSession.RunAsync(async () =>
        {
            using JoinableTaskContextTestScope threading = new();
            using AppSettingsTestScope settings = new();
            AppSettings.CheckForUpdates.Value = false;
            using GitModuleTestHelper repository = new("close-with-picker");
            using ServiceContainer services = new();
            GitExtensions.ServiceContainerRegistry.RegisterServices(services);
            ShimServices.Install(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
            using FormBrowse browse = new(new GitUICommands(services, repository.Module), new BrowseArguments());
            using FormOpenDirectory modal = new(services.GetRequiredService<IGitExecutorProvider>(), currentModule: null);
            IStorageProvider storage = Substitute.For<IStorageProvider>();
            TaskCompletionSource<IReadOnlyList<IStorageFolder>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
            factory.CreateProvider(modal).Returns(storage);
            using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

            List<string> closed = [];
            bool pickerReturned = false;
            storage.OpenFolderPickerAsync(Arg.Do<FolderPickerOpenOptions>(_ =>
                Dispatcher.UIThread.Post(() => new LinuxLauncherShell().InvokeAction(LinuxLauncherActions.CloseAll))))
                .Returns(result.Task);
            modal.Closed += (_, _) => closed.Add("modal");
            browse.Closed += (_, _) =>
            {
                closed.Add("browse");
                Dispatcher.UIThread.ExitAllFrames();
            };

            browse.Show();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
            await browse.JoinLoadOperationsForTestAsync(deadline.Token);
            Dispatcher.UIThread.Post(() =>
            {
                modal.ClickControl(modal.FindControl<Button>("folderBrowserButton")!);
                pickerReturned = true;
            });
            modal.ShowDialog(browse);

            _ = storage.Received(1).OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>());
            pickerReturned.Should().BeTrue();
            closed.Should().Equal("modal", "browse");
            result.Task.IsCompleted.Should().BeFalse("closing the application must unwind the picker without waiting for a desktop reply");
            result.TrySetResult([]);
        });

    [AvaloniaTest]
    public void ShowDialog_should_restore_input_when_native_show_throws()
    {
        using TestForm owner = new();
        using TestForm dialog = new();
        int clicks = 0;
        Button action = AddAction(owner, () => clicks++);
        owner.Show();
        dialog.Close();

        FluentActions.Invoking(() => dialog.ShowDialog(owner)).Should().Throw<InvalidOperationException>();

        Click(action);
        clicks.Should().Be(1);
    }

    private static Button AddAction(Window window, Action onClick)
    {
        Button action = new() { Content = "Action" };
        action.Click += (_, _) => onClick();
        window.Content = action;
        return action;
    }

    private static byte[] CaptureFrame(Window window)
    {
        using WriteableBitmap frame = window.CaptureRenderedFrame()
            ?? throw new AssertionException("The modal owner did not produce a headless frame.");
        using MemoryStream stream = new();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    private static void Click(Control button)
    {
        TopLevel root = TopLevel.GetTopLevel(button)!;
        Point point = button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private static DragDropEffects Drop(Window window, Control target)
    {
        IInputRoot root = (IInputRoot)typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        Delegate callback = (Delegate)typeof(ITopLevelImpl).GetProperty("Input")!.GetValue(window.PlatformImpl)!;
        IDragDropDevice device = (IDragDropDevice)Activator.CreateInstance(typeof(DragDropDevice))!;
        InputElement inputRoot = (InputElement)root.GetType().GetProperty("RootElement")!.GetValue(root)!;
        Point point = target.TranslatePoint(target.Bounds.Center - target.Bounds.Position, inputRoot)!.Value;
        inputRoot.InputHitTest(point).Should().BeSameAs(target);
        DataTransfer data = new();
        callback.DynamicInvoke(CreateEvent(RawDragEventType.DragEnter));
        RawDragEvent drop = CreateEvent(RawDragEventType.Drop);
        callback.DynamicInvoke(drop);
        return (DragDropEffects)typeof(RawDragEvent).GetProperty("Effects")!.GetValue(drop)!;

        RawDragEvent CreateEvent(RawDragEventType type)
            => (RawDragEvent)Activator.CreateInstance(typeof(RawDragEvent), device, type, root, point, data, DragDropEffects.Copy, RawInputModifiers.None)!;
    }

    private sealed class OwnerControl : Decorator, WinFormsShims.IWin32Window
    {
        public nint Handle => 0;
    }

    private sealed class TestForm : GitExtensionsFormBase
    {
        public TestForm()
        {
            InitializeComplete();
        }
    }
}
