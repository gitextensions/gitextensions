using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.AboutBoxDialog;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.Menus;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class AboutDialogsTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);
    }

    [AvaloniaTest]
    public void Resources_twin_should_expose_the_original_string_resources()
    {
        GitUI.Properties.Resources.Team.Should().Contain(",");
        GitUI.Properties.Resources.Coders.Should().NotBeNullOrWhiteSpace();
        GitUI.Properties.Resources.Translators.Should().NotBeNullOrWhiteSpace();
        GitUI.Properties.Resources.Designers.Should().NotBeNullOrWhiteSpace();
        GitUI.Properties.Resources.ChangeLog.Should().Contain("#");
    }

    [AvaloniaTest]
    public void FormChangeLog_should_construct_and_load_the_changelog()
    {
        using FormChangeLog form = new();
        form.Title.Should().Be("Change log");

        ITranslation translation = Substitute.For<ITranslation>();
        form.AddTranslationItems(translation);
        translation.Received(1).AddTranslationItem(nameof(FormChangeLog), "$this", "Text", "Change log");

        TextBox changeLog = form.FindControl<TextBox>("ChangeLog")!;
        changeLog.IsReadOnly.Should().BeTrue();
        changeLog.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.NoWrap);
        changeLog.Text.Should().BeEmpty();
        translation.DidNotReceive().AddTranslationItem(nameof(FormChangeLog), "ChangeLog", "Text", Arg.Any<string>());
        form.Show();
        try
        {
            changeLog.Text.Should().Be(GitUI.Properties.Resources.ChangeLog);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormContributors_should_construct_with_three_tabs()
    {
        FormContributors form = new();

        TabControl tabs = (TabControl)form.Content!;
        tabs.ItemCount.Should().Be(3);
        tabs.Classes.Should().Contain("gitextensions-native-tabs");

        TabItem[] pages = tabs.Items.Cast<TabItem>().ToArray();
        pages.Select(page => page.Header).Should().Equal("Developers", "Translators", "Designers");
        pages.Should().OnlyContain(page => page.Classes.Contains("gitextensions-dialog-tab"));
        TextBox[] textBoxes = pages.Select(page => (TextBox)page.Content!).ToArray();
        textBoxes.Should().OnlyContain(textBox => textBox.IsReadOnly && !textBox.IsTabStop);
        textBoxes.Should().OnlyContain(textBox => textBox.BorderThickness == new Thickness(0));
        textBoxes.Should().OnlyContain(textBox => textBox.VerticalContentAlignment == Avalonia.Layout.VerticalAlignment.Top);
        textBoxes.Should().OnlyContain(textBox => textBox.TextWrapping == Avalonia.Media.TextWrapping.Wrap);
        textBoxes[0].Text.Should().Contain("Team:").And.Contain("Contributors:");
        string team = GitUI.Properties.Resources.Team.ReplaceLineEndings(" ");
        string coders = GitUI.Properties.Resources.Coders.ReplaceLineEndings(" ");
        textBoxes[0].Text.Should().Be($"Team:\r\n{team}\r\n\r\nContributors:\r\n{coders}");
        textBoxes[1].Text.Should().Be(GitUI.Properties.Resources.Translators.ReplaceLineEndings(" "));
        textBoxes[2].Text.Should().Be(GitUI.Properties.Resources.Designers.ReplaceLineEndings(" "));
    }

    [AvaloniaTest]
    public void FormAbout_should_open_contributors_as_an_owned_modal_until_Escape()
    {
        using FormAbout owner = new();
        owner.Show();
        bool modal = false;
        bool inTaskbar = true;
        bool escaped = false;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormContributors>((dialog, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                modal = dialog.Modal && dialog.Owner == owner;
                inTaskbar = dialog.ShowInTaskbar;
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                escaped = !dialog.IsVisible;
                if (dialog.IsVisible)
                {
                    dialog.Close();
                }
            }));

        owner.FindControl<HyperlinkButton>("_NO_TRANSLATE_ThanksTo")!.Focus().Should().BeTrue();
        owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
        owner.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
        modal.Should().BeTrue();
        inTaskbar.Should().BeFalse();
        escaped.Should().BeTrue();
        owner.IsVisible.Should().BeTrue();
        owner.OwnedWindows.Should().BeEmpty();
    }

    [AvaloniaTest]
    public void FormContributors_should_navigate_the_tabs_and_select_words_in_the_read_only_editor()
    {
        using FormContributors dialog = new();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        dialog.Title.Should().Be("The application would not be possible without...");
        dialog.WindowStartupLocation.Should().Be(WindowStartupLocation.CenterOwner);
        dialog.CanResize.Should().BeFalse();
        dialog.CanMinimize.Should().BeFalse();
        dialog.CanMaximize.Should().BeFalse();
        TabControl tabs = (TabControl)dialog.Content!;
        tabs.SelectedIndex.Should().Be(0);
        tabs.IsKeyboardFocusWithin.Should().BeTrue();
        TextBox editor = (TextBox)tabs.SelectedContent!;
        dialog.TryFindResource("GitExtensionsWindowBackgroundBrush", dialog.ActualThemeVariant, out object? background).Should().BeTrue();
        editor.Background.Should().BeSameAs(background);
        editor.IsFocused.Should().BeFalse();
        editor.Focus().Should().BeTrue();
        dialog.KeyPress(Key.Home, RawInputModifiers.Control, PhysicalKey.Home, keySymbol: null);
        dialog.KeyPress(Key.Right, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowRight, keySymbol: null);
        editor.SelectedText.Should().Be("Team");
        dialog.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, keySymbol: null);
        editor.Text.Should().StartWith("Team:");

        dialog.KeyPress(Key.Tab, RawInputModifiers.Control, PhysicalKey.Tab, keySymbol: null);
        tabs.SelectedIndex.Should().Be(1);
        tabs.IsKeyboardFocusWithin.Should().BeTrue();
        dialog.KeyPress(Key.Tab, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Tab, keySymbol: null);
        tabs.SelectedIndex.Should().Be(0);
        dialog.KeyPress(Key.PageUp, RawInputModifiers.Control, PhysicalKey.PageUp, keySymbol: null);
        tabs.SelectedIndex.Should().Be(2);
        dialog.KeyPress(Key.PageDown, RawInputModifiers.Control, PhysicalKey.PageDown, keySymbol: null);
        tabs.SelectedIndex.Should().Be(0);
        tabs.IsKeyboardFocusWithin.Should().BeTrue();
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
        dialog.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormContributors_should_match_native_96_dpi_client_geometry()
    {
        FormContributors form = new();

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            form.ClientSize.Should().Be(new Size(624, 442));
            TabControl tabs = (TabControl)form.Content!;
            tabs.Bounds.Should().Be(new Rect(0, 0, 624, 442));
            tabs.Items.Cast<TabItem>().First().Bounds.Height.Should().Be(27);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormAbout_should_keep_thanking_contributors_until_close_succeeds()
    {
        using FormAbout form = new();
        FieldInfo timerField = typeof(FormAbout).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(field => field.FieldType == typeof(DispatcherTimer));
        DispatcherTimer timer = (DispatcherTimer)timerField.GetValue(form)!;
        bool cancelClose = true;
        form.Closing += (_, e) => e.Cancel = cancelClose;
        try
        {
            form.Show();
            timer.IsEnabled.Should().BeTrue();

            form.Close();

            form.IsVisible.Should().BeTrue();
            timer.IsEnabled.Should().BeTrue();
        }
        finally
        {
            cancelClose = false;
            form.Close();
        }

        timer.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormAbout_should_construct_and_emit_its_translation_keys()
    {
        using TranslationTestScope translationScope = new("");
        FormAbout form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormAbout), "label1", "Text", "This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY of FITNESS FOR A PARTICULAR PURPOSE.");
        translation.Received(1).AddTranslationItem(nameof(FormAbout), "label2", "Text", "Git Extensions is open source. Get involved!");
        translation.Received(1).AddTranslationItem(nameof(FormAbout), "linkLabelIcons", "Text", "Some icons by Yusuke Kamiyamane (CCA3)");
        translation.Received(1).AddTranslationItem(nameof(FormAbout), "_copyTooltip", "Text", "Copy environment info");

        Dispatcher.UIThread.RunJobs();
        form.Close();
    }

    [AvaloniaTest]
    public void FormAbout_should_refresh_the_environment_report_when_the_window_is_attached()
    {
        using FormAbout form = new();
        EnvironmentInfo environment = form.FindControl<EnvironmentInfo>("environmentInfo")!;
        TextBlock label = environment.FindControl<TextBlock>("environmentIssueInfo")!;
        label.Text = "Before screen assignment";
        form.Show();
        Dispatcher.UIThread.RunJobs();

        label.Text.Should().Be(UserEnvironmentInformation.GetInformation().Replace("- ", ""));
    }

    [AvaloniaTest]
    public void FormAbout_should_match_native_96_dpi_client_geometry()
    {
        FormAbout form = new();

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            form.ClientSize.Should().Be(new Size(601, 318));
            form.FindControl<StackPanel>("flowLayoutPanel1")!.Bounds.Should().Be(new Rect(0, 0, 157, 318));
            form.FindControl<Image>("logoPictureBox")!.Bounds.Should().Be(new Rect(12, 12, 128, 128));
            TextBlock caption = form.FindControl<TextBlock>("label2")!;
            caption.Bounds.Position.Should().Be(new Point(12, 156));
            caption.Bounds.Width.Should().Be(133);
            caption.Bounds.Height.Should().BeGreaterThanOrEqualTo(caption.TextLayout.Height);
            caption.TextLayout.TextLines.Should().OnlyContain(line => !line.HasCollapsed && !line.HasOverflowed);
            Rect donation = form.FindControl<Border>("pictureDonate")!.Bounds;
            donation.X.Should().Be(6);
            donation.Y.Should().Be(caption.Bounds.Bottom + 16);
            donation.Size.Should().Be(new Size(145, 32));
            form.FindControl<Border>("panel1")!.Bounds.Should().Be(new Rect(157, 0, 444, 318));
            Border tableLayoutPanel1 = (Border)form.FindControl<Border>("panel1")!.Child!;
            tableLayoutPanel1.Bounds.Should().Be(new Rect(0, 0, 444, 318));
            AssertTextBounds(GetBoundsInTable(form.FindControl<HyperlinkButton>("_NO_TRANSLATE_labelProductName")!), new Rect(12, 24, 420, 19));
            AssertTextBounds(GetBoundsInTable(form.FindControl<TextBlock>("_NO_TRANSLATE_labelProductDescription")!), new Rect(12, 43, 420, 13));
            AssertTextBounds(GetBoundsInTable(form.FindControl<HyperlinkButton>("_NO_TRANSLATE_ThanksTo")!), new Rect(12, 79, 420, 13));
            AssertTextBounds(GetBoundsInTable(form.FindControl<HyperlinkButton>("linkLabelIcons")!), new Rect(12, 92, 213, 13));
            GetBoundsInTable(form.FindControl<EnvironmentInfo>("environmentInfo")!).Should().Be(new Rect(12, 105, 420, 139));
            AssertTextBounds(GetBoundsInTable(form.FindControl<TextBlock>("label1")!), new Rect(12, 252, 420, 54));

            static void AssertTextBounds(Rect actual, Rect expected)
            {
                if (OperatingSystem.IsWindows())
                {
                    actual.Should().Be(expected);
                }
                else
                {
                    // Font metrics can change the height and vertical centering of text within its row.
                    actual.X.Should().Be(expected.X);
                    actual.Width.Should().Be(expected.Width);
                    actual.Y.Should().BeApproximately(expected.Y, 1);
                    actual.Height.Should().BeApproximately(expected.Height, 1);
                }
            }

            Rect GetBoundsInTable(Control control)
                => new(control.TranslatePoint(default, tableLayoutPanel1)!.Value, control.Bounds.Size);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Help_menu_should_expose_the_about_changelog_donate_items_under_the_FormBrowse_category()
    {
        HelpToolStripMenuItem menu = new();
        ITranslation translation = Substitute.For<ITranslation>();

        menu.AddControlTranslationItems(translation);

        translation.Received(1).AddTranslationItem("FormBrowse", "changelogToolStripMenuItem", "Text", "&Changelog");
        translation.Received(1).AddTranslationItem("FormBrowse", "donateToolStripMenuItem", "Text", "&Donate");
        translation.Received(1).AddTranslationItem("FormBrowse", "aboutToolStripMenuItem", "Text", "&About");
    }
}
