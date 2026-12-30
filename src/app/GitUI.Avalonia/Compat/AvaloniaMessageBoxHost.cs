using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  Implements the shim <see cref="IMessageBoxHost"/> with an Avalonia dialog window,
///  preserving the blocking semantics shared code expects from WinForms
///  <c>MessageBox.Show</c>.
/// </summary>
public sealed class AvaloniaMessageBoxHost(IClassicDesktopStyleApplicationLifetime desktop) : IMessageBoxHost
{
    public DialogResult Show(IWin32Window? owner, string? text, string? caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
    {
        DialogResult cancelResult = GetCancelResult(buttons);
        return ModalDialog.Show(owner, ShowDialogAsync, cancelResult, desktop);

        async Task<DialogResult> ShowDialogAsync(Window? ownerWindow)
        {
            Window dialog = new()
            {
                Title = caption ?? string.Empty,

                // Like TaskDialog, Windows draws MessageBox with the system dialog palette.
                RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
                Icon = Properties.Images.ApplicationIcon,
                SizeToContent = SizeToContent.WidthAndHeight,
                CanResize = false,
                CanMinimize = false,
                CanMaximize = false,
                WindowStartupLocation = ownerWindow is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                MaxWidth = 700,
                MinWidth = 320,
            };
            dialog.Classes.Add("gitextensions-message-box");
            WinFormsKeyboardCues.ObserveDialogActions(dialog);

            DialogResult result = cancelResult;

            StackPanel buttonPanel = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
            };

            // Native message boxes cycle through the actions and start on the requested default.
            KeyboardNavigation.SetTabNavigation(buttonPanel, KeyboardNavigationMode.Cycle);
            DialogResult[] choices = GetChoices(buttons);
            for (int index = 0; index < choices.Length; index++)
            {
                DialogResult choice = choices[index];
                Button button = new()
                {
                    Content = choice.ToString(),
                    MinWidth = 80,
                    IsDefault = index == GetDefaultIndex(defaultButton, choices.Length),

                    // A forced close has a fallback answer even when Escape is unavailable.
                    IsCancel = choice == DialogResult.Cancel || buttons == MessageBoxButtons.OK,
                };
                button.Classes.Add("gitextensions-dialog-action");
                if (button.IsDefault)
                {
                    dialog.Opened += (_, _) => button.Focus(NavigationMethod.Tab);
                }

                button.Click += (_, _) =>
                {
                    result = choice;
                    dialog.Close();
                };
                buttonPanel.Children.Add(button);
            }

            StackPanel messagePanel = new()
            {
                Orientation = Orientation.Horizontal,
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
            };
            Avalonia.Controls.Control? messageIcon = DialogIconFactory.Create(icon);
            if (messageIcon is not null)
            {
                messagePanel.Children.Add(messageIcon);
            }

            SelectableTextBlock message = new()
            {
                Text = text ?? string.Empty,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            KeyboardNavigation.SetIsTabStop(message, false);
            messagePanel.Children.Add(message);

            dialog.Content = new StackPanel
            {
                Children =
                {
                    messagePanel,
                    new Border
                    {
                        Classes = { "gitextensions-task-footer" },
                        Child = buttonPanel,
                        Padding = new Avalonia.Thickness(12, 8),
                        BorderThickness = new Avalonia.Thickness(0, 1, 0, 0),
                    },
                },
            };

            await ModalDialog.ShowAsync<object>(dialog, ownerWindow);
            return result;
        }
    }

    private static DialogResult[] GetChoices(MessageBoxButtons buttons)
        => buttons switch
        {
            MessageBoxButtons.OKCancel => [DialogResult.OK, DialogResult.Cancel],
            MessageBoxButtons.AbortRetryIgnore => [DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore],
            MessageBoxButtons.YesNoCancel => [DialogResult.Yes, DialogResult.No, DialogResult.Cancel],
            MessageBoxButtons.YesNo => [DialogResult.Yes, DialogResult.No],
            MessageBoxButtons.RetryCancel => [DialogResult.Retry, DialogResult.Cancel],
            MessageBoxButtons.CancelTryContinue => [DialogResult.Cancel, DialogResult.TryAgain, DialogResult.Continue],
            _ => [DialogResult.OK],
        };

    /// <summary>
    ///  The result to report when the window is closed without pressing a button,
    ///  mirroring the WinForms close-box behavior.
    /// </summary>
    private static DialogResult GetCancelResult(MessageBoxButtons buttons)
        => buttons switch
        {
            MessageBoxButtons.OK => DialogResult.OK,
            MessageBoxButtons.YesNo => DialogResult.No,
            MessageBoxButtons.AbortRetryIgnore => DialogResult.Abort,
            _ => DialogResult.Cancel,
        };

    private static int GetDefaultIndex(MessageBoxDefaultButton defaultButton, int buttonCount)
    {
        int index = (int)defaultButton >> 8;
        return index < buttonCount ? index : 0;
    }

    // parity-scaffolding: Exposes the original message-box button semantics to focused parity tests.
    internal readonly struct TestAccessor
    {
        internal static DialogResult[] GetChoices(MessageBoxButtons buttons) => AvaloniaMessageBoxHost.GetChoices(buttons);
        internal static DialogResult GetCancelResult(MessageBoxButtons buttons) => AvaloniaMessageBoxHost.GetCancelResult(buttons);
        internal static int GetDefaultIndex(MessageBoxDefaultButton defaultButton, int buttonCount) => AvaloniaMessageBoxHost.GetDefaultIndex(defaultButton, buttonCount);
    }
}
