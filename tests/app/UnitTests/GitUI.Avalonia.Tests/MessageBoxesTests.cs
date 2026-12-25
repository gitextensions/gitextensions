using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Settings;
using GitUI;
using GitUI.Compat;

namespace GitExtensionsTests;

[TestFixture]
public sealed class MessageBoxesTests
{
    [AvaloniaTest]
    [TestCase("default", false, false)]
    [TestCase("no", false, true)]
    [TestCase("yes", true, true)]
    [TestCase("escape", false, false)]
    [TestCase("owner closed", false, false)]
    public void Confirmation_input_should_only_keep_verification_after_a_button_decision(string route, bool approved, bool persisted)
    {
        using AppSettingsTestScope settings = new();
        ISetting<bool> preference = AppSettings.DontConfirmResolveConflicts;
        preference.Value = false;
        using InitializedTestForm owner = new();
        using InitializedTestForm reopened = new();
        const string caption = "Fixture confirmation";
        owner.Show();
        int shown = 0;
        Exception? inputError = null;
        using IDisposable observed = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
        {
            if (dialog.Title != caption)
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                int displayed = ++shown;
                try
                {
                    dialog.Owner.Should().BeSameAs(displayed == 1 ? owner : reopened);
                    CheckBox verification = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
                    verification.IsChecked.Should().BeFalse();
                    if (displayed > 1 || route == "default")
                    {
                        dialog.PressKey(Key.Enter, PhysicalKey.Enter);
                        return;
                    }

                    dialog.ClickControl(verification);
                    switch (route)
                    {
                        case "yes":
                        case "no":
                            PressChoice(dialog, route == "yes" ? "Yes" : "No");
                            break;
                        case "escape":
                            dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                            dialog.IsVisible.Should().BeTrue();
                            preference.Value.Should().BeFalse();
                            dialog.ClickControl(verification);
                            PressChoice(dialog, "No");
                            break;
                        case "owner closed":
                            owner.Close();
                            break;
                    }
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
        });
        try
        {
            MessageBoxes.ConfirmSuppressible(owner, "Continue with the fixture?", caption, preference, defaultNo: true).Should().Be(approved);
            inputError.Should().BeNull();
            preference.Value.Should().Be(persisted);
            reopened.Show();
            MessageBoxes.ConfirmSuppressible(reopened, "Continue with the fixture?", caption, preference, defaultNo: true).Should().Be(persisted);
            inputError.Should().BeNull();
            shown.Should().Be(persisted ? 1 : 2);
        }
        finally
        {
            reopened.Close();
            owner.Close();
        }

        static void PressChoice(Window dialog, string text)
        {
            Button action = dialog.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content is AccessText label && label.Text?.Replace("_", string.Empty, StringComparison.Ordinal) == text);
            dialog.ClickControl(action);
        }
    }

    [TearDown]
    public void TearDown()
    {
        GitExtensionsTests.MessageBoxTestSupport.TaskDialogPresenter = TaskDialog.ShowDialog;
    }

    [Test]
    public void ConfirmSuppressible_should_confirm_without_showing_a_dialog_when_suppressed()
    {
        TestSetting dontConfirm = new() { Value = true };

        bool confirmed = MessageBoxes.ConfirmSuppressible(owner: null, "message", "caption", dontConfirm);

        confirmed.Should().BeTrue();
        dontConfirm.Value.Should().BeTrue();
    }

    [Test]
    public void ConfirmSuppressible_should_persist_checked_suppression_after_confirmation()
    {
        TestSetting dontConfirm = new();
        GitExtensionsTests.MessageBoxTestSupport.TaskDialogPresenter = (_, page) =>
        {
            page.Verification!.Checked = true;
            return TaskDialogButton.Yes;
        };

        bool confirmed = MessageBoxes.ConfirmSuppressible(owner: null, "message", "caption", dontConfirm);

        confirmed.Should().BeTrue();
        dontConfirm.Value.Should().BeTrue();
    }

    private sealed class TestSetting : ISetting<bool>
    {
        public string Name => "DontConfirm";

        public bool Default => false;

        public bool Value { get; set; }

        public string FullPath => Name;
    }
}
