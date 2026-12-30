using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

// Avalonia stand-ins for the WinForms task-dialog object model, limited to the members
// the ported forms use, so upstream TaskDialog code ports mechanically: a page with
// heading/text, regular buttons (including an explicit default), command links,
// a verification checkbox, and a footnote.
// The one intentional call-site change: WinForms identifies the owner by handle
// (TaskDialog.ShowDialog(Handle, page)); here the owner is passed directly
// (TaskDialog.ShowDialog(this, page)).

public class TaskDialogButton
{
    public static TaskDialogButton OK { get; } = new("OK");
    public static TaskDialogButton Yes { get; } = new("Yes");
    public static TaskDialogButton No { get; } = new("No");
    public static TaskDialogButton Cancel { get; } = new("Cancel");
    public static TaskDialogButton Close { get; } = new("Close");

    // Help carries a page-specific Click handler. A shared instance would invoke every previous page.
    public static TaskDialogButton Help => new("Help");

    public TaskDialogButton(string? text = null, string? descriptionText = null)
    {
        Text = text;
        DescriptionText = descriptionText;
    }

    public string? Text { get; set; }

    public string? DescriptionText { get; set; }

    public bool AllowCloseDialog { get; init; } = true;

    public event EventHandler? Click;

    internal void PerformClick() => Click?.Invoke(this, EventArgs.Empty);
}

public sealed class TaskDialogCommandLinkButton : TaskDialogButton
{
    public TaskDialogCommandLinkButton(string? text = null, string? descriptionText = null)
        : base(text, descriptionText)
    {
    }

    public TaskDialogCommandLinkButton(string? text, bool allowCloseDialog)
        : base(text)
    {
        AllowCloseDialog = allowCloseDialog;
    }
}

public enum TaskDialogExpanderPosition
{
    AfterFootnote
}

public sealed class TaskDialogExpander
{
    public string? CollapsedButtonText { get; set; }

    public string? ExpandedButtonText { get; set; }

    public TaskDialogExpanderPosition Position { get; set; }

    public string? Text { get; set; }

    public bool IsExpanded { get; set; }
}

public sealed class TaskDialogVerificationCheckBox
{
    public string? Text { get; set; }

    public bool Checked { get; set; }
}

public enum TaskDialogIcon
{
    None = 0,
    Information,
    Warning,
    Error
}

public sealed class TaskDialogPage
{
    public string? Text { get; set; }

    public string? Heading { get; set; }

    public string? Caption { get; set; }

    public TaskDialogIcon Icon { get; set; }

    public List<TaskDialogButton> Buttons { get; } = [];

    public TaskDialogButton? DefaultButton { get; set; }

    public TaskDialogVerificationCheckBox? Verification { get; set; }

    public string? Footnote { get; set; }

    public TaskDialogExpander? Expander { get; set; }

    public bool AllowCancel { get; set; }

    public bool SizeToContent { get; set; }
}

public static class TaskDialog
{
    /// <summary>
    ///  Shows the page modally and returns the button that closed it (like the WinForms
    ///  <c>TaskDialog.ShowDialog</c>; closing the window counts as Cancel).
    /// </summary>
    public static TaskDialogButton ShowDialog(WinFormsShims.IWin32Window? owner, TaskDialogPage page)
        => ShowDialog(owner, page, configureWindow: null);

    // A native command that opens a storage picker needs the actual dialog as its portal owner.
    public static TaskDialogButton ShowDialog(WinFormsShims.IWin32Window? owner, TaskDialogPage page, Action<Window>? configureWindow)
    {
        return ModalDialog.Show(owner, ShowDialogAsync, TaskDialogButton.Cancel);

        async Task<TaskDialogButton> ShowDialogAsync(Window? ownerWindow)
        {
            Window dialog = new()
            {
                Title = page.Caption ?? string.Empty,

                // The original system task dialog retains its own light palette under a dark app theme.
                RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
                SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight,
                WindowStartupLocation = ownerWindow is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                MaxWidth = 540,
                MinWidth = 360,
            };
            dialog.Classes.Add("gitextensions-task-dialog");
            SystemDialogChrome.Configure(dialog, page.AllowCancel || page.Buttons.Contains(TaskDialogButton.Cancel), hideCloseWhenUnavailable: true);
            WinFormsKeyboardCues.ObserveDialogActions(dialog);

            TaskDialogButton result = TaskDialogButton.Cancel;
            if (page.AllowCancel)
            {
                // WinForms AllowCancel dismisses without choosing No, even when no Cancel button is shown.
                dialog.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                    {
                        result = TaskDialogButton.Cancel;
                        e.Handled = true;
                        dialog.Close();
                    }
                };
            }

            StackPanel content = new()
            {
                Spacing = 12,
            };

            if (!string.IsNullOrEmpty(page.Heading))
            {
                SelectableTextBlock heading = new()
                {
                    Text = page.Heading,
                    Classes = { "gitextensions-task-heading" },
                    FontSize = 16,
                    TextWrapping = TextWrapping.Wrap,
                };
                KeyboardNavigation.SetIsTabStop(heading, false);
                content.Children.Add(heading);
            }

            if (!string.IsNullOrEmpty(page.Text))
            {
                SelectableTextBlock text = new()
                {
                    Text = page.Text,
                    TextWrapping = page.SizeToContent ? TextWrapping.WrapWithOverflow : TextWrapping.Wrap,
                    TextTrimming = page.SizeToContent ? TextTrimming.CharacterEllipsis : TextTrimming.None,
                };
                KeyboardNavigation.SetIsTabStop(text, false);
                content.Children.Add(text);
            }

            // Command links precede standard buttons in the native task dialog's default-button order.
            TaskDialogButton? defaultButton = page.DefaultButton
                ?? page.Buttons.OfType<TaskDialogCommandLinkButton>().FirstOrDefault()
                ?? page.Buttons.FirstOrDefault();

            // WinForms renders command links as a stack of wide buttons above the
            // regular button row.
            StackPanel commandLinks = new() { Spacing = 2 };
            foreach (TaskDialogButton pageButton in page.Buttons.Where(button => button is TaskDialogCommandLinkButton))
            {
                Button commandLink = CreateButton(pageButton, minWidth: 320, HorizontalAlignment.Stretch);
                commandLink.HorizontalContentAlignment = HorizontalAlignment.Left;
                commandLink.Classes.Add("gitextensions-command-link");
                commandLinks.Children.Add(commandLink);
            }

            if (commandLinks.Children.Count > 0)
            {
                content.Children.Add(commandLinks);
            }

            StackPanel footer = new() { Spacing = 8 };
            CheckBox? verification = null;
            if (page.Verification is not null)
            {
                verification = new CheckBox
                {
                    Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(page.Verification.Text ?? string.Empty),
                    IsChecked = page.Verification.Checked,
                };
            }

            if (!string.IsNullOrEmpty(page.Footnote))
            {
                SelectableTextBlock footnote = new()
                {
                    Text = page.Footnote,
                    Opacity = 0.7,
                    TextWrapping = TextWrapping.Wrap,
                };
                KeyboardNavigation.SetIsTabStop(footnote, false);
                content.Children.Add(footnote);
            }

            if (page.Expander is not null)
            {
                Expander expander = new()
                {
                    Header = AvaloniaTranslationUtils.ToAvaloniaMnemonics(page.Expander.CollapsedButtonText ?? string.Empty),
                    Content = new SelectableTextBlock
                    {
                        Text = page.Expander.Text ?? string.Empty,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    IsExpanded = page.Expander.IsExpanded,
                };
                expander.PropertyChanged += (_, eventArgs) =>
                {
                    if (eventArgs.Property == Expander.IsExpandedProperty)
                    {
                        string text = expander.IsExpanded
                            ? page.Expander.ExpandedButtonText ?? page.Expander.CollapsedButtonText ?? string.Empty
                            : page.Expander.CollapsedButtonText ?? string.Empty;
                        expander.Header = AvaloniaTranslationUtils.ToAvaloniaMnemonics(text);
                    }
                };
                footer.Children.Add(expander);
            }

            StackPanel buttonPanel = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
            };

            foreach (TaskDialogButton pageButton in page.Buttons.Where(button => button is not TaskDialogCommandLinkButton))
            {
                Button button = CreateButton(pageButton, minWidth: 80, HorizontalAlignment.Right);

                // WinForms only enables Escape for a Cancel action or an explicitly cancelable page.
                button.IsCancel = pageButton == TaskDialogButton.Cancel;
                buttonPanel.Children.Add(button);
            }

            if (verification is not null)
            {
                Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
                Grid.SetColumn(buttonPanel, 1);
                row.Children.Add(verification);
                row.Children.Add(buttonPanel);
                footer.Children.Add(row);
            }
            else if (buttonPanel.Children.Count > 0)
            {
                footer.Children.Add(buttonPanel);
            }

            Grid root = new()
            {
                Classes = { "gitextensions-task-content" },
                Margin = new Avalonia.Thickness(12),
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            };
            Control? pageIcon = DialogIconFactory.Create(page.Icon);
            if (pageIcon is not null)
            {
                root.Children.Add(pageIcon);
                root.ColumnSpacing = 8;
            }

            Grid.SetColumn(content, 1);
            root.Children.Add(content);
            DockPanel layout = new();
            if (footer.Children.Count > 0)
            {
                Border actions = new()
                {
                    Classes = { "gitextensions-task-footer" },
                    Child = footer,
                    Padding = new Avalonia.Thickness(12, 8),
                    BorderThickness = new Avalonia.Thickness(0, 1, 0, 0),
                };
                DockPanel.SetDock(actions, Dock.Bottom);
                layout.Children.Add(actions);
            }

            layout.Children.Add(root);
            dialog.Content = layout;
            if (page.SizeToContent)
            {
                // A constrained wrapping pass can report only the widest wrapped line. The native
                // size-to-content route keeps the natural content width up to its dialog width limit.
                layout.Measure(Avalonia.Size.Infinity);
                dialog.MinWidth = Math.Clamp(layout.DesiredSize.Width, dialog.MinWidth, dialog.MaxWidth);
            }

            configureWindow?.Invoke(dialog);

            await ModalDialog.ShowAsync<object>(dialog, ownerWindow);

            if (page.Verification is not null && verification is not null && ownerWindow is not { PlatformImpl: null })
            {
                page.Verification.Checked = verification.IsChecked == true;
            }

            return result;

            Button CreateButton(TaskDialogButton pageButton, double minWidth, HorizontalAlignment alignment)
            {
                Button button = new()
                {
                    Content = CreateButtonContent(pageButton),
                    IsDefault = ReferenceEquals(pageButton, defaultButton),
                    MinWidth = minWidth,
                    HorizontalAlignment = alignment,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                button.Classes.Add("gitextensions-dialog-action");
                if (button.IsDefault)
                {
                    dialog.Opened += (_, _) => button.Focus(NavigationMethod.Tab);
                }

                button.Click += (_, _) =>
                {
                    if (pageButton.AllowCloseDialog)
                    {
                        result = pageButton;
                        dialog.Close();
                    }

                    pageButton.PerformClick();
                };
                return button;
            }

            static object CreateButtonContent(TaskDialogButton pageButton)
            {
                AccessText title = new()
                {
                    Text = AvaloniaTranslationUtils.ToAvaloniaMnemonics(pageButton.Text ?? string.Empty),
                };
                if (string.IsNullOrEmpty(pageButton.DescriptionText))
                {
                    return title;
                }

                return new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        title,
                        new TextBlock
                        {
                            Text = pageButton.DescriptionText,
                            Opacity = 0.75,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                };
            }
        }
    }
}
