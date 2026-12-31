using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Threading;
using AvaloniaEdit;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.Compat;
using GitUI.ConsoleEmulation.Embedded;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.Editor;
using GitUI.SpellChecker;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid.Columns;
using Microsoft.VisualStudio.Threading;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class BundledFontTests
{
    private const string Ui = "Open Sans";
    private const string Noto = "Noto Sans";
    private const string Mono = "Cascadia Mono";

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void Defaults_should_resolve_the_actual_menu_grid_editor_and_console_faces()
    {
        try
        {
            using AppSettingsTestScope settings = new();
            AvaloniaFontSettings.ApplyAppSettings();
            CheckConsumers();
        }
        finally
        {
            AvaloniaFontSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public void Stored_fixed_width_families_that_are_not_installed_should_use_the_bundled_monospace_face()
    {
        // Earlier builds saved every font key, so profiles on Linux hold Consolas. It must not fall back to the proportional UI default.
        const string Missing = "Git Extensions Missing Mono";
        try
        {
            using AppSettingsTestScope settings = new();
            AppSettings.FixedWidthFont = new WinFormsShims.Font(Missing, 11, WinFormsShims.FontStyle.Italic);
            AppSettings.MonospaceFont = new WinFormsShims.Font(Missing, 9, WinFormsShims.FontStyle.Bold);
            WinFormsShims.Font console = new(Missing, 12);
            AppSettings.ConEmuConsoleFont = console;
            AvaloniaFontSettings.ApplyAppSettings();

            CheckConsumers();
            Face(EmbeddedConsoleTheme.CreateTerminal(new(null, console)).FontFamily).Should().Be(Mono);
            using PlainTextConsoleCommandRunner runner = new(new(null, console));
            Face(((TextEditor)runner.Content!).FontFamily).Should().Be(Mono);
            Avalonia.Application application = Avalonia.Application.Current!;
            Face((FontFamily)application.Resources["GitExtensionsFixedWidthFontFamily"]!).Should().Be(Mono);
            Face((FontFamily)application.Resources["GitExtensionsMonospaceFontFamily"]!).Should().Be(Mono);
            application.Resources["GitExtensionsFixedWidthFontSize"].Should().Be(11 * (96d / 72));
            application.Resources["GitExtensionsFixedWidthFontStyle"].Should().Be(FontStyle.Italic);
            application.Resources["GitExtensionsMonospaceFontWeight"].Should().Be(FontWeight.Bold);

            AppearanceFontsSettingsPage page = new();
            page.LoadSettings();
            AppearanceFontsSettingsPageTestSupport.Accessor controls = page.GetTestAccessor();
            controls.DiffFont.Content.Should().Be($"{Missing}, 11");
            Face(controls.DiffFont.FontFamily).Should().Be(Mono);
            Face(controls.MonospaceFont.FontFamily).Should().Be(Mono);
            page.SaveSettings();
            AppSettings.FixedWidthFont.Name.Should().Be(Missing);
            AppSettings.MonospaceFont.Name.Should().Be(Missing);
            AppSettings.ConEmuConsoleFont!.Name.Should().Be(Missing);
        }
        finally
        {
            AvaloniaFontSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public void Settings_should_show_fractional_point_sizes()
    {
        using AppSettingsTestScope settings = new();
        AppearanceFontsSettingsPage page = new();
        page.LoadSettings();
        AppearanceFontsSettingsPageTestSupport.Accessor controls = page.GetTestAccessor();
        controls.ApplicationFont.Content.Should().Be($"{Ui}, {8.5F.ToString(CultureInfo.CurrentCulture)}");
        controls.DiffFont.Content.Should().Be($"{Mono}, 10");
    }

    /// <summary>
    ///  Gets the face a stored fixed-width family renders with: the family itself when it is installed, otherwise Cascadia Mono.
    /// </summary>
    internal static string ExpectedMonospace(string storedFamily)
        => FontManager.Current.SystemFonts.Any(family => string.Equals(family.Name, storedFamily, StringComparison.OrdinalIgnoreCase))
            ? storedFamily
            : Mono;

    private static void CheckConsumers()
    {
        using NativeToolStrip strip = new();
        using RevisionGridControl grid = new();
        using FileViewer diff = new();
        using BlameControl blame = new();
        using OutputHistoryControl history = new();
        using PlainTextConsoleShellRunner shell = new();
        TextBlock date = (TextBlock)new DateColumnProvider(grid).CreateCell();
        TextBlock id = (TextBlock)new CommitIdColumnProvider(grid).CreateCell();
        Window window = new() { Content = new StackPanel { Children = { date, id } } };
        try
        {
            window.Show();
            window.UpdateLayout();
            diff.InitializeRuntimeState();
            blame.InitializeNestedViewerRuntimeState();
            Face(FontManager.Current.DefaultFontFamily).Should().Be(Ui);
            Face(strip.FontFamily).Should().Be(Ui);
            Face(date.FontFamily).Should().Be(Ui);
            Face(id.FontFamily).Should().Be(Mono);
            Face(diff.TextEditor.FontFamily).Should().Be(Mono);
            Face(blame.BlameAuthor.TextEditor.FontFamily).Should().Be(Mono);
            Face(blame.BlameFile.TextEditor.FontFamily).Should().Be(Mono);
            Face(history.TextBox.FontFamily).Should().Be(Mono);
            Grid shellGrid = (Grid)shell.Control;
            Face(shellGrid.Children.OfType<TextBox>().Single().FontFamily).Should().Be(Mono);
            TextEditor output = (TextEditor)shellGrid.Children.OfType<PlainTextConsoleCommandRunner>().Single().Content!;
            Face(output.FontFamily).Should().Be(Mono);
            Face(EmbeddedConsoleTheme.CreateTerminal(new(null, null)).FontFamily).Should().Be(Mono);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Dialogs_should_use_the_bundled_faces_in_list_templates_and_text_controls()
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree worktrees = new();
        ListBox list = worktrees.FindControl<ListBox>("Worktrees")!;
        GitWorktree item = new("path", GitWorktreeHeadType.Branch, "1234567", "main", IsDeleted: false);
        Grid row = (Grid)list.ItemTemplate!.Build(item)!;
        Face(row.Children.OfType<TextBlock>().Single(cell => Grid.GetColumn(cell) == 3).FontFamily).Should().Be(Mono);

        using FormVerify verify = new();
        FormVerifyTestSupport.Accessor accessor = verify.GetTestAccessor();
        accessor.SetPreviewRows();
        Grid warning = (Grid)accessor.Warnings.ItemTemplate!.Build(accessor.Warnings.Items[0])!;
        foreach (int column in new[] { 5, 6 })
        {
            Face(warning.Children.OfType<TextBlock>().Single(cell => Grid.GetColumn(cell) == column).FontFamily).Should().Be(Mono);
        }

        using ViewPullRequestsForm requests = new();
        Face(requests.FindControl<ItemsControl>("_discussionWB")!.FontFamily).Should().Be(Ui);
        EditNetSpell comment = requests.FindControl<EditNetSpell>("_postCommentText")!;
        Face(comment.FindControl<TextBox>("TextBox")!.FontFamily).Should().Be(Ui);

        using FormGitCommandLog log = new();
        log.Show();
        try
        {
            log.UpdateLayout();
            Face(log.FindControl<ListBox>("LogItems")!.FontFamily).Should().Be(Mono);
            Face(log.FindControl<TextBox>("LogOutput")!.FontFamily).Should().Be(Mono);
            log.FindControl<TabControl>("TabControl")!.SelectedIndex = 1;
            log.UpdateLayout();
            Face(log.FindControl<ListBox>("CommandCacheItems")!.FontFamily).Should().Be(Mono);
            Face(log.FindControl<TextBox>("commandCacheOutput")!.FontFamily).Should().Be(Mono);
        }
        finally
        {
            log.Close();
        }
    }

    [AvaloniaTest]
    public void Settings_should_keep_unset_keys_and_round_trip_explicit_families()
    {
        using AppSettingsTestScope settings = new();
        AppearanceFontsSettingsPage page = new();
        page.LoadSettings();
        AppearanceFontsSettingsPageTestSupport.Accessor controls = page.GetTestAccessor();
        Face(controls.ApplicationFont.FontFamily).Should().Be(Ui);
        controls.ApplicationFont.FontSize.Should().Be(8.5 * (96d / 72));
        controls.CommitFont.FontSize.Should().Be(8.5 * (96d / 72));
        Face(controls.CommitFont.FontFamily).Should().Be(Ui);
        Face(controls.DiffFont.FontFamily).Should().Be(Mono);
        Face(controls.MonospaceFont.FontFamily).Should().Be(Mono);
        page.SaveSettings();
        foreach (string key in new[] { "font", "commitfont", "difffont", "monospacefont" })
        {
            AppSettings.SettingsContainer.GetValue(key).Should().BeNull();
        }

        controls.SetFonts(new("Consolas", 10), new("Segoe UI", 9), new("Tahoma", 11), new(Mono, 9));
        page.SaveSettings();
        page.LoadSettings();
        controls.ApplicationFont.FontFamily.Name.Should().Be("Segoe UI");
        if (OperatingSystem.IsWindows())
        {
            Face(controls.ApplicationFont.FontFamily).Should().Be("Segoe UI");
        }

        Face(controls.DiffFont.FontFamily).Should().Be(ExpectedMonospace("Consolas"));

        AvaloniaFontSettings.FixedWidthFont.Name.Should().Be("Consolas");
        AppSettings.CommitFont.Name.Should().Be("Tahoma");
        AppSettings.MonospaceFont.Name.Should().Be(Mono);
    }

    [AvaloniaTest]
    public void Picker_should_include_bundled_and_system_families_and_preview_the_selected_face()
    {
        IReadOnlyList<string> families = FontDialog.GetSystemFontNames(fixedPitchOnly: false);
        families.Should().Contain(Ui).And.Contain(Mono);
        families.Should().ContainSingle(name => string.Equals(name, Noto, StringComparison.OrdinalIgnoreCase));
        families.Should().Contain(FontManager.Current.SystemFonts.First().Name);
        FontDialog.GetSystemFontNames(fixedPitchOnly: true).Should().Contain(Mono).And.NotContain(Ui).And.NotContain(Noto);
        using FontDialogWindow dialog = new(new WinFormsShims.Font(Ui, 8.5F), fixedPitchOnly: false);
        FontDialogWindow.TestAccessor picker = dialog.GetTestAccessor();
        Face(picker.Preview.FontFamily).Should().Be(Ui);
        picker.FontFamily.Text = Mono;
        picker.Accept();
        dialog.SelectedFont.Name.Should().Be(Mono);
        Face(picker.Preview.FontFamily).Should().Be(Mono);
    }

    [AvaloniaTest]
    public void Settings_should_round_trip_Noto_Sans_only_for_the_selected_application_font()
    {
        try
        {
            using AppSettingsTestScope settings = new();
            AppearanceFontsSettingsPage page = new();
            page.LoadSettings();
            using FontDialogWindow dialog = new(AppSettings.Font, fixedPitchOnly: false);
            FontDialogWindow.TestAccessor picker = dialog.GetTestAccessor();
            picker.FontFamily.Text = picker.FontFamily.Items.OfType<string>().Single(name => name == Noto);
            picker.Bold.IsChecked = true;
            picker.Italic.IsChecked = true;
            picker.Accept();

            FontFamily bundled = new("avares://GitUI.Avalonia/Fonts#Noto Sans");
            picker.Preview.FontFamily.Should().Be(bundled);
            AppearanceFontsSettingsPageTestSupport.Accessor controls = page.GetTestAccessor();
            controls.SetFonts(AvaloniaFontSettings.DefaultFixedWidthFont, dialog.SelectedFont,
                AvaloniaFontSettings.DefaultUiFont, AvaloniaFontSettings.DefaultMonospaceFont);
            page.SaveSettings();
            AppSettings.SettingsContainer.GetValue("font").Should().Be("Noto Sans;8.5;_IC_;1;1");
            foreach (string key in new[] { "commitfont", "difffont", "monospacefont" })
            {
                AppSettings.SettingsContainer.GetValue(key).Should().BeNull();
            }

            AvaloniaFontSettings.ApplyAppSettings();
            page.LoadSettings();
            controls.ApplicationFont.FontFamily.Should().Be(bundled);
            controls.ApplicationFont.FontWeight.Should().Be(FontWeight.Bold);
            controls.ApplicationFont.FontStyle.Should().Be(FontStyle.Italic);
            Avalonia.Application.Current!.Resources["GitExtensionsUiFontFamily"].Should().Be(bundled);
            Face(FontManager.Current.DefaultFontFamily).Should().Be(Ui);
            Face(controls.CommitFont.FontFamily).Should().Be(Ui);
            Face(controls.DiffFont.FontFamily).Should().Be(Mono);
            Face(controls.MonospaceFont.FontFamily).Should().Be(Mono);
        }
        finally
        {
            AvaloniaFontSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    [TestCase(FontStyle.Normal, FontWeight.Normal, "Regular")]
    [TestCase(FontStyle.Italic, FontWeight.Normal, "Italic")]
    [TestCase(FontStyle.Normal, FontWeight.Bold, "Bold")]
    [TestCase(FontStyle.Italic, FontWeight.Bold, "BoldItalic")]
    public void Noto_Sans_should_resolve_each_embedded_face_without_simulation(FontStyle style, FontWeight weight, string suffix)
    {
        AvaloniaFontSettings.IsBundled("noto sans").Should().BeTrue();
        FontFamily family = AvaloniaFontSettings.Resolve("noto sans");
        family.Should().Be(new FontFamily("avares://GitUI.Avalonia/Fonts#Noto Sans"));
        using Stream asset = AssetLoader.Open(new Uri($"avares://GitUI.Avalonia/Fonts/NotoSans-{suffix}.ttf"));
        byte[] expected = SHA256.HashData(asset);
        foreach (FontFamily requested in new[] { family, new FontFamily(Noto) })
        {
            GlyphTypeface face = new Typeface(requested, style, weight).GlyphTypeface;
            face.FamilyName.Should().Be(Noto);
            face.Style.Should().Be(style);
            face.Weight.Should().Be(weight);
            face.FontSimulations.Should().Be(FontSimulations.None);
            face.PlatformTypeface.TryGetStream(out Stream? stream).Should().BeTrue();
            using Stream actual = stream!;
            SHA256.HashData(actual).Should().Equal(expected);
        }
    }

    [AvaloniaTest]
    public void Bundled_styles_should_resolve_and_missing_scripts_should_use_system_glyphs()
    {
        foreach (FontFamily family in new[] { AvaloniaFontSettings.UiFamily, AvaloniaFontSettings.MonoFamily })
        {
            foreach (FontStyle style in new[] { FontStyle.Normal, FontStyle.Italic })
            {
                foreach (FontWeight weight in new[] { FontWeight.Normal, FontWeight.Bold })
                {
                    GlyphTypeface face = new Typeface(family, style, weight).GlyphTypeface;
                    face.FamilyName.Should().Be(family.Name);
                    face.Style.Should().Be(style);
                    face.Weight.Should().Be(weight);
                }
            }

            foreach (string sample in new[] { "↑", "Русский", "简体中文", "日本語", "Ελληνικά", "Tiếng Việt", "עברית", "׳״" })
            {
                using TextLayout layout = new(sample, new Typeface(family), 12, Brushes.Black);
                ShapedTextRun[] runs = layout.TextLines.Single().TextRuns.OfType<ShapedTextRun>().ToArray();
                runs.Should().NotBeEmpty();
                foreach (ShapedTextRun run in runs)
                {
                    GlyphTypeface actual = run.ShapedBuffer.GlyphTypeface;
                    TestContext.Out.WriteLine($"{family.Name} {sample} {actual.FamilyName}");
                    run.ShapedBuffer.Should().OnlyContain(glyph => glyph.GlyphIndex != 0);
                    if (sample == "Русский" || (family == AvaloniaFontSettings.UiFamily && sample is "Ελληνικά" or "Tiếng Việt" or "עברית"))
                    {
                        actual.FamilyName.Should().Be(family.Name);
                    }

                    if (sample is "简体中文" or "日本語")
                    {
                        actual.FamilyName.Should().NotBe(family.Name);
                    }
                }
            }
        }
    }

    private static string Face(FontFamily family)
    {
        GlyphTypeface glyphTypeface = new Typeface(family).GlyphTypeface;
        string resolved = glyphTypeface.FamilyName;
        if (resolved == Mono)
        {
            glyphTypeface.Metrics.IsFixedPitch.Should().BeTrue();
        }

        TestContext.Out.WriteLine($"{family} resolved to {resolved}");
        return resolved;
    }
}
