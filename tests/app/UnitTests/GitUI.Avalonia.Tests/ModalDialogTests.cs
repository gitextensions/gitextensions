using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitUI.Compat;
using NSubstitute;
using ResourceManager;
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
        using TestForm disabled = new() { IsEnabled = false };
        using TestForm dialog = new();
        OwnerControl ownerControl = new();
        owner.Content = ownerControl;
        int clicks = 0;
        other.Content = new Button { Content = "Other window" };
        ((Button)other.Content).Click += (_, _) => clicks++;
        owner.Show();
        disabled.Show();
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
        Button action = (Button)other.Content;
        Click(other, action);
        int clicksWhileModal = -1;
        bool ownerEnabled = true;
        WindowBase? actualOwner = null;
        Dispatcher.UIThread.Post(() =>
        {
            actualOwner = dialog.Owner;
            ownerEnabled = owner.IsEffectivelyEnabled;
            Click(other, action);
            clicksWhileModal = clicks;
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(requestedOwner).Should().Be(WinFormsShims.DialogResult.OK);
        if (ownerKind is "window" or "control")
        {
            actualOwner.Should().BeSameAs(owner);
            ownerEnabled.Should().BeFalse();
        }
        else if (ownerKind == "hidden")
        {
            actualOwner.Should().BeNull();
        }

        clicksWhileModal.Should().Be(1);
        Click(other, action);
        clicks.Should().Be(2);
        owner.IsEffectivelyEnabled.Should().BeTrue();
        disabled.IsEffectivelyEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Nested_dialog_should_block_its_parent_and_restore_only_that_dialog_on_close()
    {
        using TestForm owner = new();
        using TestForm outer = new();
        using TestForm inner = new();
        owner.Show();
        bool[] enabled = [];
        Dispatcher.UIThread.Post(() =>
        {
            bool usableBeforeInner = outer.IsEffectivelyEnabled;
            Dispatcher.UIThread.Post(() =>
            {
                enabled = [usableBeforeInner, owner.IsEffectivelyEnabled, outer.IsEffectivelyEnabled, inner.IsEffectivelyEnabled];
                inner.DialogResult = WinFormsShims.DialogResult.OK;
            });
            inner.ShowDialog(outer);
            enabled = [.. enabled, owner.IsEffectivelyEnabled, outer.IsEffectivelyEnabled];
            outer.DialogResult = WinFormsShims.DialogResult.OK;
        });

        outer.ShowDialog(owner);

        enabled.Should().Equal(true, false, false, true, false, true);
        owner.IsEffectivelyEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void ShowDialog_should_restore_owner_focus_and_enable_a_modeless_window_opened_during_the_dialog()
    {
        TextBox editor = new();
        using TestForm owner = new() { Content = editor };
        using TestForm dialog = new();
        using TestForm modeless = new();
        owner.Show();
        owner.Activate();
        Dispatcher.UIThread.RunJobs();
        editor.Focus().Should().BeTrue();
        bool modelessEnabledWhileModal = true;
        Dispatcher.UIThread.Post(() =>
        {
            modeless.Show();
            modelessEnabledWhileModal = modeless.IsEffectivelyEnabled;
            dialog.DialogResult = WinFormsShims.DialogResult.OK;
        });

        dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();

        modelessEnabledWhileModal.Should().BeFalse();
        owner.FocusManager!.GetFocusedElement().Should().BeSameAs(editor);
        modeless.IsVisible.Should().BeTrue();
        modeless.IsEffectivelyEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Shim_dialog_should_block_visible_windows_until_dismissed(bool taskDialog)
    {
        const string title = "Modal test";
        Window other = new();
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window.Title == title)
            {
                Dispatcher.UIThread.Post(window.Close);
            }
        });
        bool otherEnabled = true;
        other.Show();
        try
        {
            Dispatcher.UIThread.Post(() => otherEnabled = other.IsEffectivelyEnabled);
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

            otherEnabled.Should().BeFalse();
            other.IsEffectivelyEnabled.Should().BeTrue();
        }
        finally
        {
            other.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task File_picker_should_restore_input_after_cancel_or_failure(bool fail)
    {
        using TestForm owner = new();
        Window other = new();
        owner.Show();
        other.Show();
        owner.Activate();
        Dispatcher.UIThread.RunJobs();
        try
        {
            IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
            TaskCompletionSource<XdgFileChooserResult> response = new();
            portal.ShowFileChooserAsync(Arg.Any<XdgFileChooserRequest>()).Returns(response.Task);
            Task<IReadOnlyList<IStorageFile>> picker = PortalPickerGuard.OpenFilePickerAsync(
                owner.StorageProvider, new FilePickerOpenOptions(), portal, () => true);

            owner.IsEffectivelyEnabled.Should().BeFalse();
            other.IsEffectivelyEnabled.Should().BeFalse();
            if (fail)
            {
                response.SetException(new IOException("File picker failed."));
                IOException? failure = null;
                try
                {
                    await picker;
                }
                catch (IOException exception)
                {
                    failure = exception;
                }

                failure.Should().BeSameAs(response.Task.Exception!.InnerException);
            }
            else
            {
                response.SetResult(new XdgFileChooserResult(1, []));
                (await picker).Should().BeEmpty();
            }

            owner.IsEffectivelyEnabled.Should().BeTrue();
            other.IsEffectivelyEnabled.Should().BeTrue();
        }
        finally
        {
            other.Close();
        }
    }

    [AvaloniaTest]
    public void ShowDialog_should_restore_input_when_native_show_throws()
    {
        using TestForm owner = new();
        using TestForm dialog = new();
        owner.Show();
        dialog.Close();

        FluentActions.Invoking(() => dialog.ShowDialog(owner)).Should().Throw<InvalidOperationException>();

        owner.IsEffectivelyEnabled.Should().BeTrue();
        owner.PlatformImpl.Should().NotBeNull();
    }

    private static void Click(Window window, Button button)
    {
        Point point = button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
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
