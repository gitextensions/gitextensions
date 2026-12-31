using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Settings;
using GitExtUtils.GitUI.Theming;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.Theming;

namespace GitExtensionsTests;

[TestFixture]
public sealed partial class ThemeCapabilityTests
{
    [AvaloniaTest]
    [NonParallelizable]
    public void Grid_header_should_keep_system_rules_and_use_the_custom_current_column_color()
    {
        Application application = Application.Current!;
        ThemeVariant variant = ThemeVariant.Dark;
        bool hadResources = application.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? originalResources);
        ThemeSettings originalSettings = ThemeModule.Settings;
        ResourceDictionary resources = new();
        Theme custom = new(
            new Dictionary<AppColor, System.Drawing.Color> { [AppColor.PanelBackground] = System.Drawing.Color.Black },
            new Dictionary<System.Drawing.KnownColor, System.Drawing.Color>
            {
                [System.Drawing.KnownColor.Control] = System.Drawing.Color.Lime,
                [System.Drawing.KnownColor.WindowFrame] = System.Drawing.Color.Magenta,
                [System.Drawing.KnownColor.Highlight] = System.Drawing.Color.Gold,
            },
            new ThemeId("grid-header-custom"));
        try
        {
            application.Resources.ThemeDictionaries[variant] = resources;
            AvaloniaThemeResources.Apply(application, new ThemeSettings(custom, Theme.Default, ThemeVariations.None, useSystemVisualStyle: false));
            GetBrushColor((IBrush)resources["GitExtensionsDataGridViewHeaderBackgroundBrush"]!).Should().Be(Color.Parse("#202020"));
            GetBrushColor((IBrush)resources["GitExtensionsDataGridViewGridLineBrush"]!).Should().Be(Color.Parse("#282828"));
            GetBrushColor((IBrush)resources["GitExtensionsDataGridViewCurrentHeaderBrush"]!).Should().Be(Colors.Gold);
            GetBrushColor((IBrush)resources["GitExtensionsKnownColorControlBrush"]!).Should().Be(Colors.Lime);
            GetBrushColor((IBrush)resources["GitExtensionsKnownColorWindowFrameBrush"]!).Should().Be(Colors.Magenta);
        }
        finally
        {
            if (hadResources)
            {
                application.Resources.ThemeDictionaries[variant] = originalResources!;
            }
            else
            {
                application.Resources.ThemeDictionaries.Remove(variant);
            }

            ColorHelper.ThemeSettings = originalSettings;
        }
    }

    [TestCase(false, true, 0xC8, 0xFF, 0xC8)]
    [TestCase(false, false, 0xFF, 0xC8, 0xC8)]
    [TestCase(true, true, 0x00, 0x95, 0x00)]
    [TestCase(true, false, 0x95, 0x00, 0x00)]
    public void Filter_background_should_match_the_original_resolved_color(
        bool isDark,
        bool isValid,
        byte red,
        byte green,
        byte blue)
    {
        AvaloniaThemeResources.ResolveFilterBackground(isDark, isValid)
            .Should().Be(System.Drawing.Color.FromArgb(red, green, blue));
    }

    [GeneratedRegex(@"\bSystemColors\.(?<name>[A-Za-z_][A-Za-z0-9_]*)\b")]
    private static partial Regex SystemColorRegex();

    [GeneratedRegex(@"\.(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{\s*color:\s*#(?<hex>[0-9A-Fa-f]{6})")]
    private static partial Regex CssColorRegex();

    [GeneratedRegex(@"#[0-9A-Fa-f]{6}\b")]
    private static partial Regex HexColorRegex();

    [Test]
    public void App_color_resource_mapping_should_be_explicit_and_exhaustive()
    {
        AvaloniaThemeResources.MappedAppColors.Should().Equal(Enum.GetValues<AppColor>());
        AvaloniaThemeResources.MappedAppColors.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public void System_color_resource_mapping_should_match_the_WinForms_source_inventory()
    {
        string repositoryRoot = FindRepositoryRoot();
        string originalRoot = Path.Combine(repositoryRoot, "src", "app", "GitUI");
        System.Drawing.KnownColor[] consumedColors = Directory
            .EnumerateFiles(originalRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .SelectMany(path => SystemColorRegex().Matches(File.ReadAllText(path)).Cast<Match>())
            .Select(match => Enum.Parse<System.Drawing.KnownColor>(match.Groups["name"].Value))
            .Distinct()
            .OrderBy(name => name.ToString(), StringComparer.Ordinal)
            .ToArray();

        AvaloniaThemeResources.MappedSystemColors
            .OrderBy(name => name.ToString(), StringComparer.Ordinal)
            .Should()
            .Equal(consumedColors);
        AvaloniaThemeResources.MappedSystemColors.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public void Every_shipped_theme_should_be_deployed_discoverable_and_loadable()
    {
        string repositoryRoot = FindRepositoryRoot();
        string sourceThemesDirectory = Path.Combine(repositoryRoot, "src", "app", "GitUI", "Themes");
        ThemePathProvider pathProvider = new();
        ThemeRepository repository = CreateRepository(pathProvider);
        string[] sourceFiles = Directory
            .EnumerateFiles(sourceThemesDirectory, "*.css", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;
        string[] deployedFiles = Directory
            .EnumerateFiles(pathProvider.AppThemesDirectory, "*.css", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;
        ThemeId[] expectedIds = sourceFiles
            .Select(Path.GetFileNameWithoutExtension)
            .Select(name => new ThemeId(name!, isBuiltin: true))
            .Distinct()
            .OrderBy(id => id.Name, StringComparer.Ordinal)
            .ToArray();
        ThemeId[] actualIds = repository
            .GetThemeIds()
            .Where(id => id.IsBuiltin)
            .OrderBy(id => id.Name, StringComparer.Ordinal)
            .ToArray();

        deployedFiles.Should().Contain(sourceFiles);
        actualIds.Should().Contain(expectedIds);
        foreach (ThemeId themeId in expectedIds)
        {
            Theme theme = repository.GetTheme(themeId, ThemeVariations.None);
            theme.Id.Should().Be(themeId);
            foreach (AppColor appColor in AvaloniaThemeResources.MappedAppColors)
            {
                System.Drawing.Color resolved = theme.GetColor(appColor);
                if (resolved.IsEmpty)
                {
                    resolved = repository.GetInvariantTheme().GetColor(appColor);
                }

                if (appColor == AppColor.GraphBranch8)
                {
                    resolved.IsEmpty.Should().BeTrue();
                }
                else
                {
                    resolved.IsEmpty.Should().BeFalse($"{themeId} should resolve {appColor}");
                }
            }
        }
    }

    [Test]
    public void User_and_portable_theme_paths_should_retain_the_original_contract()
    {
        string temporaryRoot = CreateTemporaryDirectory();
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        Lazy<string?> originalApplicationDataPath = settingsAccessor.ApplicationDataPath;
        try
        {
            string userDirectory = Path.Combine(temporaryRoot, "user");
            settingsAccessor.ApplicationDataPath = new Lazy<string?>(() => userDirectory);
            ThemePathProvider userPathProvider = new();
            Directory.CreateDirectory(userPathProvider.UserThemesDirectory!);
            ThemeId userThemeId = new("p1-3-user");
            File.WriteAllText(
                userPathProvider.GetThemePath(userThemeId),
                "@import url(\"invariant.css\");" + Environment.NewLine
                    + ".PanelBackground { color: #abcdef; }" + Environment.NewLine
                    + ".Branch { color: #123456; }");
            ThemeRepository userRepository = CreateRepository(userPathProvider);

            userRepository.GetThemeIds().Should().Contain(userThemeId);
            Theme userTheme = userRepository.GetTheme(userThemeId, ThemeVariations.None);
            userTheme.GetColor(AppColor.PanelBackground).ToArgb().Should().Be(
                System.Drawing.ColorTranslator.FromHtml("#abcdef").ToArgb());
            userTheme.GetColor(AppColor.Branch).ToArgb().Should().Be(
                System.Drawing.ColorTranslator.FromHtml("#123456").ToArgb());

            userRepository.Delete(userThemeId);
            userRepository.GetThemeIds().Should().NotContain(userThemeId);
            userRepository.Save(userTheme);
            userRepository.GetThemeIds().Should().Contain(userThemeId);
            Theme reloaded = userRepository.GetTheme(userThemeId, ThemeVariations.None);
            reloaded.GetColor(AppColor.PanelBackground).Should().Be(userTheme.GetColor(AppColor.PanelBackground));
            reloaded.GetColor(AppColor.Branch).Should().Be(userTheme.GetColor(AppColor.Branch));
            userRepository.Invoking(repository => repository.Delete(ThemeId.DefaultLight))
                .Should().Throw<InvalidOperationException>();

            string applicationDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            settingsAccessor.ApplicationDataPath = new Lazy<string?>(() => applicationDirectory);
            ThemePathProvider portablePathProvider = new();
            ThemeRepository portableRepository = CreateRepository(portablePathProvider);

            portablePathProvider.UserThemesDirectory.Should().BeNull();
            portableRepository.GetInvariantTheme().Id.Should().Be(ThemeId.DefaultLight);
            portablePathProvider.Invoking(provider => provider.GetThemePath(userThemeId))
                .Should()
                .Throw<InvalidOperationException>();
        }
        finally
        {
            settingsAccessor.ApplicationDataPath = originalApplicationDataPath;
            Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    [AvaloniaTest]
    public void Runtime_theme_switch_should_repaint_an_existing_window()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");
        ThemeId originalThemeId = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        GitUI.Editor.FileViewer viewer = new();
        Window window = new()
        {
            Width = 600,
            Height = 160,
            Content = viewer,
        };
        try
        {
            AppSettings.ThemeVariations = ThemeVariations.None;
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            GetBrushColor(window.Background).Should().Be(Color.Parse("#F0F0F0"));
            AssertEditorBrushes(Application.Current!, ThemeVariant.Light);
            window.UpdateLayout();
            AvaloniaEdit.Rendering.TextView textView = viewer.TextEditor.TextArea.TextView;
            Point hover = textView.TranslatePoint(new Point(100, 40), window)!.Value;
            window.MouseMove(hover, Avalonia.Input.RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Border toolbar = viewer.FindControl<Border>("fileviewerToolbar")!;
            GetBrushColor(toolbar.Background).Should().Be(AvaloniaThemeResources.ToMediaColor(
                AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.Control)),
                "the original Designer gives the viewer toolbar the themed SystemColors.Control background");
            AssertToolbarPaint("light");

            AppSettings.ThemeId = ThemeId.DefaultDark;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();

            window.IsVisible.Should().BeTrue();
            GetBrushColor(window.Background).Should().Be(Color.Parse("#202020"));
            AssertEditorBrushes(Application.Current!, ThemeVariant.Dark);
            GetBrushColor(toolbar.Background).Should().Be(AvaloniaThemeResources.ToMediaColor(
                AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.Control)),
                "the existing viewer must follow the original toolbar color role after a theme switch");
            AssertToolbarPaint("dark");

            void AssertToolbarPaint(string theme)
            {
                toolbar.IsEffectivelyVisible.Should().BeTrue("the actual viewer pointer handler reveals its toolbar");
                using Avalonia.Media.Imaging.WriteableBitmap frame = window.CaptureRenderedFrame()
                    ?? throw new AssertionException("The themed viewer must render headlessly.");
                if (Environment.GetEnvironmentVariable("GITEXT_COMMIT_EVIDENCE") is { Length: > 0 } evidence)
                {
                    Directory.CreateDirectory(evidence);
                    frame.Save(Path.Combine(evidence, $"viewer-toolbar-{theme}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }

                using MemoryStream encoded = new();
                frame.Save(encoded, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                encoded.Position = 0;
                using SkiaSharp.SKBitmap pixels = SkiaSharp.SKBitmap.Decode(encoded);
                Point blank = toolbar.TranslatePoint(new Point(toolbar.Bounds.Width - 2, toolbar.Bounds.Height - 2), window)!.Value;
                System.Drawing.Color expected = AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.Control);
                pixels.GetPixel((int)(blank.X * window.RenderScaling), (int)(blank.Y * window.RenderScaling))
                    .Should().Be(new SkiaSharp.SKColor(expected.R, expected.G, expected.B, expected.A),
                        "the original toolbar paints an opaque themed Control background behind its items");
            }
        }
        finally
        {
            window.Close();
            AppSettings.ThemeId = originalThemeId;
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_syntax_should_use_the_source_theme_for_tokens_and_live_custom_changes()
    {
        const string syntax = """
            <SyntaxDefinition name="Theme probe" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="plain" foreground="#101010" fontWeight="bold" />
              <Color name="paired" foreground="#101010" background="#F0F0F0" />
              <Property name="LineComment" value="#" />
              <RuleSet>
                <Rule color="plain">alpha</Rule>
                <Span begin="\[" end="\]" ruleSet="inner" />
              </RuleSet>
              <RuleSet name="inner">
                <Rule color="paired">beta</Rule>
              </RuleSet>
            </SyntaxDefinition>
            """;
        using AppSettingsTestScope settings = new();
        using GitUI.Editor.FileViewer viewer = new();
        Window window = new() { Width = 600, Height = 180, Content = viewer };
        System.Drawing.Color originalForeground = System.Drawing.Color.FromArgb(0x10, 0x10, 0x10);
        System.Drawing.Color originalBackground = System.Drawing.Color.FromArgb(0xF0, 0xF0, 0xF0);
        try
        {
            AppSettings.ThemeVariations = ThemeVariations.None;
            AppSettings.UseSystemVisualStyle.Value = false;
            Apply(ThemeId.DefaultLight);
            window.Show();
            await viewer.ViewTextAsync("syntax-probe.txt", "alpha [beta] alpha");
            using XmlReader syntaxReader = XmlReader.Create(new StringReader(syntax));
            IHighlightingDefinition definition = HighlightingLoader.Load(syntaxReader, HighlightingManager.Instance);
            viewer.TextEditor.SyntaxHighlighting = definition;
            TextView textView = viewer.TextEditor.TextArea.TextView;
            ThemeBasedHighlighting colorizer = textView.LineTransformers.OfType<ThemeBasedHighlighting>().Should().ContainSingle().Which;
            viewer.TextEditor.SyntaxHighlighting.Name.Should().Be("Theme probe");
            viewer.TextEditor.SyntaxHighlighting.Properties.Should().Contain("LineComment", "#");
            definition.GetNamedColor("paired").Should().NotBeNull();
            definition.GetNamedRuleSet("inner").Should().NotBeNull();
            AssertColors(originalForeground, originalBackground, originalForeground, reuseForeground: false);

            Apply(ThemeId.DefaultDark);
            System.Drawing.Color darkEditorBackground = AppColor.EditorBackground.GetThemeColor();
            System.Drawing.Color darkTokenBackground = originalBackground.AdaptBackColor();
            AssertColors(originalForeground.AdaptForeColor(darkEditorBackground), darkTokenBackground,
                originalForeground.AdaptForeColor(darkTokenBackground), reuseForeground: true);

            ThemePathProvider paths = new();
            Directory.CreateDirectory(paths.UserThemesDirectory!);
            ThemeId custom = new("syntax-probe-custom-dark");
            File.WriteAllText(paths.GetThemePath(custom), "@import url(\"dark.css\");\n.EditorBackground { color: #FFF2AE; }");
            AppSettings.ThemeId = custom;
            ThemeModule.TestAccessor.ReloadThemeSettings(CreateRepository(paths));
            AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
            Dispatcher.UIThread.RunJobs();
            ThemeModule.Settings.Theme.Id.Should().Be(custom);
            viewer.TextEditor.ActualThemeVariant.Should().Be(ThemeVariant.Dark);
            AppColor.EditorBackground.GetThemeColor().ToArgb().Should().Be(System.Drawing.ColorTranslator.FromHtml("#FFF2AE").ToArgb());
            System.Drawing.Color customTokenBackground = originalBackground.AdaptBackColor();
            AssertColors(originalForeground.AdaptForeColor(AppColor.EditorBackground.GetThemeColor()), customTokenBackground,
                originalForeground.AdaptForeColor(customTokenBackground), reuseForeground: false);
            textView.LineTransformers.OfType<ThemeBasedHighlighting>().Should().ContainSingle().Which.Should().BeSameAs(colorizer);

            textView.Document.Replace(0, "alpha".Length, "[beta]");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            VisualLineElement[] edited = textView.VisualLines.Single().Elements.Where(element => ReadText(element) == "beta").ToArray();
            edited.Should().HaveCount(2);
            GetBrushColor(edited[0].BackgroundBrush).Should().Be(AvaloniaThemeResources.ToMediaColor(customTokenBackground));
            GetBrushColor(edited[0].TextRunProperties.ForegroundBrush).Should().Be(
                AvaloniaThemeResources.ToMediaColor(originalForeground.AdaptForeColor(customTokenBackground)));

            void AssertColors(System.Drawing.Color plainForeground, System.Drawing.Color pairedBackground,
                System.Drawing.Color pairedForeground, bool reuseForeground)
            {
                window.UpdateLayout();
                VisualLineElement[] plain = textView.VisualLines.Single().Elements.Where(element => ReadText(element) == "alpha").ToArray();
                plain.Should().HaveCount(2);
                plain[0].TextRunProperties.Typeface.Weight.Should().Be(FontWeight.Bold);
                GetBrushColor(plain[0].TextRunProperties.ForegroundBrush).Should().Be(AvaloniaThemeResources.ToMediaColor(plainForeground));
                VisualLineElement paired = textView.VisualLines.Single().Elements.Single(element => ReadText(element) == "beta");
                GetBrushColor(paired.TextRunProperties.ForegroundBrush).Should().Be(AvaloniaThemeResources.ToMediaColor(pairedForeground));
                GetBrushColor(paired.BackgroundBrush).Should().Be(AvaloniaThemeResources.ToMediaColor(pairedBackground));
                if (reuseForeground)
                {
                    plain[1].TextRunProperties.ForegroundBrush.Should().BeSameAs(plain[0].TextRunProperties.ForegroundBrush);
                }
            }

            string ReadText(VisualLineElement element)
                => textView.Document.GetText(element.RelativeTextOffset, element.DocumentLength);
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
        }

        static void Apply(ThemeId theme)
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_whitespace_markers_should_follow_the_original_theme_colors()
    {
        Application application = Application.Current!;
        ThemeVariant? originalVariant = application.RequestedThemeVariant;
        using AppSettingsTestScope settings = new();
        GitUI.Editor.FileViewer viewer = new();
        Window window = new() { Width = 600, Height = 220, Content = viewer };

        try
        {
            AppSettings.ThemeVariations = ThemeVariations.None;
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AppSettings.ShowNonPrintingChars.Value = false;
            AvaloniaThemeSettings.ApplyAppSettings();
            window.Show();
            await viewer.ViewTextAsync("sample.txt", "one \ttwo\n");
            viewer.FindControl<MenuItem>("showNonprintableCharactersToolStripMenuItem")!
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            AvaloniaEdit.Rendering.TextView textView = viewer.TextEditor.TextArea.TextView;
            textView.Options.ShowSpaces.Should().BeTrue();
            textView.Options.ShowTabs.Should().BeTrue();
            textView.Options.ShowEndOfLine.Should().BeTrue();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            Dispatcher.UIThread.RunJobs();
            GetBrushColor(textView.NonPrintableCharacterBrush).Should().Be(Color.Parse("#B6B6C0"));

            AppSettings.ThemeId = ThemeId.DefaultDark;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            GetBrushColor(textView.NonPrintableCharacterBrush).Should().Be(Color.Parse("#5A5A5A"));

            ThemePathProvider pathProvider = new();
            Directory.CreateDirectory(pathProvider.UserThemesDirectory!);
            ThemeId customThemeId = new("whitespace-dark");
            File.WriteAllText(
                pathProvider.GetThemePath(customThemeId),
                "@import url(\"dark.css\");" + Environment.NewLine
                    + ".ControlDarkDark { color: #dd8833; }");
            AppSettings.ThemeId = customThemeId;
            ThemeModule.TestAccessor.ReloadThemeSettings(CreateRepository(pathProvider));
            AvaloniaThemeResources.Apply(application, ThemeModule.Settings);
            Dispatcher.UIThread.RunJobs();

            AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.ControlDarkDark)
                .Should().Be(System.Drawing.Color.FromArgb(0xDD, 0x88, 0x33));
            GetBrushColor(textView.NonPrintableCharacterBrush).Should().Be(Color.Parse("#5A5A5A"));

            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            GetBrushColor(textView.NonPrintableCharacterBrush).Should().Be(Color.Parse("#B6B6C0"));
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant = originalVariant;
        }
    }

    [AvaloniaTest]
    public void Colors_page_should_apply_repaint_persist_and_reset_a_user_theme()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");
        string temporaryRoot = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(temporaryRoot, "test.settings");
            using GitExtSettingsCache settingsCache = GitExtSettingsCache.Create(settingsPath);
            DistributedSettings isolatedSettings = new(
                lowerPriority: null,
                settingsCache,
                SettingLevel.Unknown);
            AppSettings.UsingContainer(isolatedSettings, Run);
        }
        finally
        {
            Directory.Delete(temporaryRoot, recursive: true);
        }

        return;

        void Run()
        {
            AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
            Lazy<string?> originalApplicationDataPath = settingsAccessor.ApplicationDataPath;
            ThemeId originalThemeId = AppSettings.ThemeId;
            string[] originalVariations = AppSettings.ThemeVariations;
            bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
            ThemeVariant? originalVariant = application.RequestedThemeVariant;
            Window? window = null;
            try
            {
                string userDirectory = Path.Combine(temporaryRoot, "user");
                settingsAccessor.ApplicationDataPath = new Lazy<string?>(() => userDirectory);
                ThemePathProvider pathProvider = new();
                Directory.CreateDirectory(pathProvider.UserThemesDirectory!);
                ThemeId userThemeId = new("p1-3-live");
                File.WriteAllText(
                    pathProvider.GetThemePath(userThemeId),
                    "@import url(\"invariant.css\");" + Environment.NewLine
                        + ".PanelBackground { color: #abcdef; }" + Environment.NewLine
                        + ".Branch { color: #123456; }");
                ThemeRepository repository = CreateRepository(pathProvider);

                AppSettings.ThemeId = ThemeId.DefaultLight;
                AppSettings.ThemeVariations = ThemeVariations.None;
                ThemeModule.TestAccessor.ReloadThemeSettings(repository);
                application.RequestedThemeVariant = ThemeVariant.Light;
                AvaloniaThemeResources.Apply(application, ThemeModule.Settings);

                ColorsSettingsPage page = new();
                page.LoadSettings();
                window = new Window
                {
                    Width = 900,
                    Height = 560,
                    RequestedThemeVariant = ThemeVariant.Light,
                    Content = page,
                };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                GetBrushColor(window.Background).Should().Be(Color.Parse("#F0F0F0"));

                page.SelectedThemeId = userThemeId;
                page.FindControl<Control>("_NO_TRANSLATE_restartNeededPanel")!.IsVisible.Should().BeTrue();
                page.SaveSettings();
                AppSettings.ThemeId.Should().Be(userThemeId);

                ThemeModule.TestAccessor.ReloadThemeSettings(repository);
                AvaloniaThemeResources.Apply(application, ThemeModule.Settings);
                Dispatcher.UIThread.RunJobs();

                GetBrushColor(window.Background).Should().Be(Color.Parse("#F0F0F0"));
                GetResourceBrushColor(application, AppColor.Branch).Should().Be(Color.Parse("#123456"));
                AssertEveryMappedColorIsPublished(application, ThemeVariant.Light);

                AppSettings.SettingsContainer.SettingsCache.Save();
                AppSettings.ThemeId = ThemeId.DefaultLight;
                AppSettings.SettingsContainer.SettingsCache.Load();
                AppSettings.ThemeId.Should().Be(userThemeId);
                ThemeModule.TestAccessor.ReloadThemeSettings(repository);
                AvaloniaThemeResources.Apply(application, ThemeModule.Settings);
                GetResourceBrushColor(application, AppColor.Branch).Should().Be(Color.Parse("#123456"));

                page.PopulateThemeMenu(Enumerable.Repeat(ThemeId.WindowsAppColorModeId, 1).Concat(repository.GetThemeIds()));
                page.SelectedThemeId = ThemeId.DefaultLight;
                page.SaveSettings();
                ThemeModule.TestAccessor.ReloadThemeSettings(repository);
                AvaloniaThemeResources.Apply(application, ThemeModule.Settings);
                Dispatcher.UIThread.RunJobs();

                GetBrushColor(window.Background).Should().Be(Color.Parse("#F0F0F0"));
                foreach (AppColor appColor in AvaloniaThemeResources.MappedAppColors)
                {
                    System.Drawing.Color expected = AppColorDefaults.GetBy(appColor);
                    string key = AvaloniaThemeResources.AppColorPrefix + appColor + "Brush";
                    if (expected.IsEmpty)
                    {
                        application.TryGetResource(key, ThemeVariant.Light, out _).Should().BeFalse();
                    }
                    else
                    {
                        GetResourceBrushColor(application, appColor).Should().Be(
                            Color.FromArgb(expected.A, expected.R, expected.G, expected.B));
                    }
                }
            }
            finally
            {
                window?.Close();
                settingsAccessor.ApplicationDataPath = originalApplicationDataPath;
                AppSettings.ThemeId = originalThemeId;
                AppSettings.ThemeVariations = originalVariations;
                AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
                AppSettings.SettingsContainer.SettingsCache.Save();
                AvaloniaThemeSettings.ApplyAppSettings();
                application.RequestedThemeVariant = originalVariant;
            }
        }
    }

    [Test]
    public void Configurable_color_literals_should_not_bypass_the_theme_boundary()
    {
        string repositoryRoot = FindRepositoryRoot();
        string invariantThemePath = Path.Combine(repositoryRoot, "src", "app", "GitUI", "Themes", "invariant.css");
        HashSet<string> configurableHexValues = CssColorRegex()
            .Matches(File.ReadAllText(invariantThemePath))
            .Cast<Match>()
            .Where(match => Enum.TryParse(match.Groups["name"].Value, out AppColor _))
            .Select(match => "#" + match.Groups["hex"].Value.ToUpperInvariant())
            .Where(hex => hex is not "#000000" and not "#FFFFFF")
            .ToHashSet(StringComparer.Ordinal);
        string twinRoot = Path.Combine(repositoryRoot, "src", "app", "GitUI.Avalonia");
        string stylesFallback = Path.Combine(twinRoot, "Styles", "GitExtensionsVisualParity.axaml");
        string resourceBoundary = Path.Combine(twinRoot, "Compat", "AvaloniaThemeResources.cs");
        List<string> findings = [];

        foreach (string path in Directory.EnumerateFiles(twinRoot, "*", SearchOption.AllDirectories)
                     .Where(path => Path.GetExtension(path) is ".cs" or ".axaml")
                     .Where(path => !IsBuildOutput(path))
                     .Where(path => !string.Equals(path, stylesFallback, StringComparison.OrdinalIgnoreCase))
                     .Where(path => !string.Equals(path, resourceBoundary, StringComparison.OrdinalIgnoreCase)))
        {
            string[] lines = File.ReadAllLines(path);
            for (int index = 0; index < lines.Length; index++)
            {
                foreach (Match match in HexColorRegex().Matches(lines[index]))
                {
                    string hex = match.Value.ToUpperInvariant();
                    if (configurableHexValues.Contains(hex))
                    {
                        findings.Add($"{Path.GetRelativePath(repositoryRoot, path)}:{index + 1}: {hex}");
                    }
                }
            }
        }

        findings.Should().BeEmpty(
            "configurable colors must resolve through AppColor/AvaloniaThemeResources; "
                + "the shared style file is the documented designer/pre-startup fallback");
    }

    private static ThemeRepository CreateRepository(IThemePathProvider pathProvider)
        => new(
            new ThemePersistence(new ThemeLoader(new ThemeCssUrlResolver(pathProvider), new ThemeFileReader())),
            pathProvider);

    private static void AssertEditorBrushes(Application application, ThemeVariant themeVariant)
    {
        bool dark = themeVariant == ThemeVariant.Dark;
        VerifyBrush("EditorScanRegion", System.Drawing.Color.FromArgb(160, 160, 160).AdaptBackColor().DimColor());
        VerifyBrush("EditorValidation", System.Drawing.Color.Red.AdaptBackColor());
        VerifyBrush("EditorComment", ThemeModule.Settings.UseSystemVisualStyle
            ? System.Drawing.Color.DarkGreen
            : System.Drawing.Color.DarkGreen.AdaptForeColor(AppColor.EditorBackground.GetThemeColor()));
        VerifyBrush("RebaseReword", dark ? System.Drawing.Color.MediumPurple : System.Drawing.Color.Purple);
        VerifyBrush("RebaseEdit", dark ? System.Drawing.Color.LightGray : System.Drawing.Color.DarkGray);
        VerifyBrush("RebaseSquash", dark ? System.Drawing.Color.CornflowerBlue : System.Drawing.Color.DarkBlue);
        VerifyBrush("RebaseFixup", dark ? System.Drawing.Color.Coral : System.Drawing.Color.LightCoral);
        VerifyBrush("RebaseDrop", dark ? System.Drawing.Color.IndianRed : System.Drawing.Color.Red);
        VerifyBrush("BranchSearchBorder", System.Drawing.Color.LightGray.AdaptBackColor());

        void VerifyBrush(string name, System.Drawing.Color expected)
        {
            string key = $"GitExtensions{name}Brush";
            application.TryGetResource(key, themeVariant, out object? brush).Should().BeTrue(key);
            ISolidColorBrush actual = AvaloniaThemeResources.GetThemeBrush(key, themeVariant);
            actual.Should().BeSameAs(brush);
            actual.Color.Should().Be(AvaloniaThemeResources.ToMediaColor(expected), key);
        }
    }

    private static void AssertEveryMappedColorIsPublished(Application application, ThemeVariant themeVariant)
    {
        AssertEditorBrushes(application, themeVariant);
        foreach (AppColor appColor in AvaloniaThemeResources.MappedAppColors)
        {
            System.Drawing.Color expected = AvaloniaThemeResources.ResolveAppColor(ThemeModule.Settings, appColor);
            string key = AvaloniaThemeResources.AppColorPrefix + appColor + "Brush";
            if (expected.IsEmpty)
            {
                application.TryGetResource(key, themeVariant, out _).Should().BeFalse();
            }
            else
            {
                GetResourceBrushColor(application, appColor).Should().Be(
                    Color.FromArgb(expected.A, expected.R, expected.G, expected.B));
            }
        }

        foreach (System.Drawing.KnownColor knownColor in AvaloniaThemeResources.MappedSystemColors)
        {
            string key = AvaloniaThemeResources.KnownColorPrefix + knownColor + "Brush";
            application.TryGetResource(key, themeVariant, out object? resource).Should().BeTrue();
            resource.Should().BeOfType<SolidColorBrush>();
        }

        string[] commitSummaryResourceKeys =
        [
            "GitExtensionsCommitSummaryTagsBackgroundBrush",
            "GitExtensionsCommitSummaryTagsForegroundBrush",
            "GitExtensionsCommitSummaryBranchesBackgroundBrush",
            "GitExtensionsCommitSummaryBranchesForegroundBrush",
        ];
        foreach (string key in commitSummaryResourceKeys)
        {
            application.TryGetResource(key, themeVariant, out object? resource).Should().BeTrue();
            resource.Should().BeOfType<SolidColorBrush>();
        }
    }

    private static Color GetResourceBrushColor(Application application, AppColor appColor)
    {
        string key = AvaloniaThemeResources.AppColorPrefix + appColor + "Brush";
        application.TryGetResource(key, ThemeVariant.Light, out object? resource).Should().BeTrue();
        return resource.Should().BeOfType<SolidColorBrush>().Which.Color;
    }

    private static Color GetBrushColor(IBrush? brush)
        => brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;

    private static bool IsBuildOutput(string path)
        => path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj");

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "GitExtensions.P1.3", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string FindRepositoryRoot([CallerFilePath] string startPath = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(startPath)!);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GitExtensions.Avalonia.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
