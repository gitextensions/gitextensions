using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Compat;
using GitUI.Theming;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

// parity-scaffolding: The same designer client is measured under all three runtime palettes.
public sealed partial class PreviewabilityTests
{
    private const string PanelBrush = "GitExtensionsPanelBackgroundBrush";
    private const string ProbeColor = "#284269";

    [Test]
    public Task Theme_audit_should_measure_each_view_in_three_themes() => RunViewAuditAsync(async () =>
    {
        IReadOnlyList<ViewDescriptor> views = GetAuditViews();
        views.Should().NotBeEmpty();
        ThemePathProvider paths = new();
        Directory.CreateDirectory(paths.UserThemesDirectory!);
        ThemeId custom = new("parity-probe");
        File.WriteAllText(paths.GetThemePath(custom),
            $"@import url(\"dark.css\");\n.PanelBackground {{ color: {ProbeColor}; }}\n.WindowText {{ color: #EDDBBA; }}");
        AppSettings.ThemeVariations = ThemeVariations.None;
        foreach (ThemeId theme in new[] { ThemeId.DefaultLight, ThemeId.DefaultDark, custom })
        {
            SetDesignMode(false);
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            AppSettings.ThemeId.Should().Be(theme);
            Application app = Application.Current!;
            ResourceDictionary palette = (ResourceDictionary)app.Resources.ThemeDictionaries[app.ActualThemeVariant];
            ISolidColorBrush panel = palette[PanelBrush].Should().BeAssignableTo<ISolidColorBrush>().Which;
            panel.Color.Should().Be(AvaloniaThemeResources.ToMediaColor(
                AvaloniaThemeResources.ResolveAppColor(ThemeModule.Settings, AppColor.PanelBackground)));
            if (theme == custom)
            {
                panel.Color.Should().Be(Color.Parse(ProbeColor));
            }

            SetDesignMode(true);
            VerifyInputBrushes(palette);
            int passed = 0;
            foreach (ViewDescriptor view in views)
            {
                ThemeMeasurement measurement = new();
                List<(string Path, ThemeMeasurement Measurement)> consumers = [];
                PreviewabilityResult result = RenderPreview(view, (host, content) =>
                {
                    if (view.ViewType == typeof(GitUI.CommandsDialogs.FormRemotes))
                    {
                        content.GetVisualDescendants().OfType<CheckBox>()
                            .Single(box => box.Name == "checkBoxSepPushUrl").IsChecked = true;
                        Dispatcher.UIThread.RunJobs();
                        host.UpdateLayout();
                    }

                    measurement.Inspect(content, view.Create is null ? XDocument.Load(Path.Combine(FindRepositoryRoot(), view.Path)) : null, palette);
                    foreach (Control control in CodeOnlyControls(content))
                    {
                        ThemeMeasurement nested = new();
                        nested.Inspect(control, null, palette);
                        consumers.Add(($"{view.Path}#{control.Name}", nested));
                    }
                });
                if (result.Status != "passed")
                {
                    measurement.Issues.Add($"{result.Status}: {result.ErrorMessage}");
                }

                if (Path.GetFileName(view.Path) is "Dashboard.axaml" or "UserRepositoriesList.axaml" or "RevisionGridControl.axaml")
                {
                    measurement.Issues.Should().BeEmpty($"{view.Path} in {theme.Name}");
                }

                if (measurement.Passed)
                {
                    passed++;
                }

                await RecordAsync(view.Path, result.Status, measurement);
                foreach ((string path, ThemeMeasurement nested) in consumers)
                {
                    await RecordAsync(path, result.Status, nested);
                }
            }

            await MeasureRepositoryNodesAsync((path, tree) =>
            {
                ThemeMeasurement nodes = new();
                nodes.Inspect(tree, null, palette);
                nodes.Issues.Should().BeEmpty($"{path} in {theme.Name}");
                return RecordAsync(path, "passed", nodes);
            });
            passed.Should().BeGreaterThan(0);

            Task RecordAsync(string path, string frame, ThemeMeasurement measurement)
                => TestContext.Out.WriteLineAsync("theme-audit " + JsonSerializer.Serialize(new
                {
                    Path = path,
                    Theme = theme == custom ? "custom" : theme.Name,
                    Panel = panel.Color.ToString(),
                    Frame = frame,
                    measurement.Checked,
                    measurement.Issues,
                    Passed = frame == "passed" && measurement.Passed,
                }));
        }
    });

    [AvaloniaTest]
    public void Theme_measurement_should_reject_missing_and_fallback_brushes()
    {
        const string missing = "GitExtensionsPlantedMissingBrush";
        ResourceDictionary palette = new() { [PanelBrush] = new SolidColorBrush(Colors.Blue) };
        Border border = new() { Name = "probe", Background = (IBrush)palette[PanelBrush]! };
        Window host = new() { Content = border };
        try
        {
            host.Show();
            ThemeMeasurement good = new();
            good.Inspect(border, XDocument.Parse("<Border/>"), palette);
            good.Passed.Should().BeTrue();

            const string alias = "LocalCaptionBrush";
            XDocument markup = XDocument.Parse($"<Border><TextBlock Foreground=\"{{DynamicResource {alias}}}\"/></Border>");
            border.Resources[alias] = palette[PanelBrush];
            ThemeMeasurement shared = new();
            shared.Inspect(border, markup, palette);
            shared.Passed.Should().BeTrue();

            border.Resources[alias] = new SolidColorBrush(Colors.Blue);
            ThemeMeasurement independent = new();
            independent.Inspect(border, markup, palette);
            independent.Issues.Should().Contain(issue => issue.Contains(alias));

            border.Background = new SolidColorBrush(Colors.Blue);
            ThemeMeasurement fallback = new();
            fallback.Inspect(border, XDocument.Parse("<Border/>"), palette);
            fallback.Passed.Should().BeFalse();
            fallback.Issues.Should().Contain(issue => issue.Contains("Background"));

            border[!Border.BackgroundProperty] = new DynamicResourceExtension(missing);
            Dispatcher.UIThread.RunJobs();
            ThemeMeasurement absent = new();
            absent.Inspect(border, XDocument.Parse($"<Border Background=\"{{DynamicResource {missing}}}\"/>"), palette);
            absent.Passed.Should().BeFalse();
            absent.Issues.Should().Contain(issue => issue.Contains(missing));
        }
        finally
        {
            host.Close();
        }
    }

    private static Task RunViewAuditAsync(Func<Task> audit) => DedicatedHeadlessTestSession.RunAsync(
        async () =>
        {
            ThreadHelper.HasJoinableTaskContext.Should().BeFalse();
            bool originalDesignMode = Design.IsDesignMode;
            string originalDirectory = Environment.CurrentDirectory;
            IWebProxy originalProxy = HttpClient.DefaultProxy;
            using AppSettingsTestScope settings = new();
            Environment.CurrentDirectory = Path.GetDirectoryName(AppSettings.SettingsFilePath)!;
            HttpClient.DefaultProxy = new DesignPreviewProxy();
            // Opening settings and toggling destructive options can ask for confirmation in the isolated audit.
            WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
            messages.Show(default, default, default, default, default, default).ReturnsForAnyArgs(WinFormsShims.DialogResult.No);
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            // Code-built controls also use the context during construction and disposal.
            using JoinableTaskContext context = new();
            ThreadHelper.JoinableTaskContext = context;
            try
            {
                await audit();
            }
            finally
            {
                ThreadHelper.JoinableTaskContext = null!;
                SetDesignMode(originalDesignMode);
                HttpClient.DefaultProxy = originalProxy;
                Environment.CurrentDirectory = originalDirectory;
                settings.Dispose();
                AvaloniaThemeSettings.ApplyAppSettings();
            }
        },
        () => AppBuilder.Configure<DesignPreviewApplication>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }),
        timeout: TimeSpan.FromMinutes(15));

    private static void VerifyInputBrushes(ResourceDictionary palette)
    {
        TextBox text = new();
        ComboBox combo = new();
        DatePicker date = new() { Classes = { "gitextensions-native-disabled-edit" }, SelectedDate = DateTimeOffset.Now };
        RepeatButton repeat = new();
        Separator separator = new();
        ListBox list = new();
        NumericUpDown number = new();
        ProgressBar progress = new();
        CheckBox toggle = new() { Content = "_Toggle", IsChecked = true };
        ToggleButton filter = new() { Content = "_Filter", IsChecked = true, Classes = { "gitextensions-toolbar-button" } };
        HyperlinkButton link = new() { Content = "Details" };
        SplitButton split = new() { Content = "_Action" };
        ThemeAwareTextEditor editor = new() { Height = 50, ShowLineNumbers = true };
        Window host = new() { Content = new StackPanel { Children = { text, combo, date, repeat, separator, list, number, progress, toggle, filter, split, link, editor } } };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            Color windowText = AvaloniaThemeResources.ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(
                ThemeModule.Settings, System.Drawing.KnownColor.WindowText));
            object? caption = palette["GitExtensionsControlForegroundBrush"];
            toggle.Foreground.Should().BeSameAs(caption);
            toggle.GetVisualDescendants().OfType<AccessText>().Single().Foreground.Should().BeSameAs(caption);
            filter.GetVisualDescendants().OfType<AccessText>().Single().Foreground.Should().BeSameAs(caption);
            filter.Foreground = text.CaretBrush;
            filter.GetVisualDescendants().OfType<AccessText>().Single().Foreground.Should().BeSameAs(text.CaretBrush);
            link.Foreground.Should().BeSameAs(palette["GitExtensionsNativeLinkForegroundBrush"]);
            split.Foreground.Should().BeSameAs(caption);
            split.GetVisualDescendants().OfType<ContentPresenter>().Where(presenter => presenter.Name == "PART_ContentPresenter")
                .Should().NotBeEmpty().And.OnlyContain(presenter => presenter.Foreground == caption);
            editor.LineNumbersForeground.Should().BeSameAs(palette["GitExtensionsDiffLineNumberBrush"]);
            editor.LineNumbersForeground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(
                AvaloniaThemeResources.ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.GrayText)));
            editor.TextArea.TextView.LinkTextForegroundBrush.Should().BeSameAs(palette["GitExtensionsNativeLinkForegroundBrush"]);
            editor.SearchResultsBrush.Should().BeSameAs(palette["GitExtensionsEditorSearchResultsBrush"]);
            editor.SearchResultsBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(
                AvaloniaThemeResources.ToMediaColor(System.Drawing.Color.Yellow.AdaptBackColor()));
            text.CaretBrush.Should().BeSameAs(palette["GitExtensionsWindowTextBrush"]);
            text.CaretBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(windowText);
            combo.PlaceholderForeground.Should().BeSameAs(text.CaretBrush);
            repeat.Foreground.Should().BeSameAs(text.CaretBrush);
            list.Foreground.Should().BeSameAs(text.CaretBrush);
            list.BorderBrush.Should().BeSameAs(text.CaretBrush);
            list.Background.Should().BeSameAs(palette["GitExtensionsWindowBackgroundBrush"]);
            TextBlock month = date.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PART_MonthTextBlock");
            month.Foreground.Should().BeSameAs(text.CaretBrush);
            date.IsEnabled = false;
            month.Foreground.Should().BeSameAs(palette["GitExtensionsNativeDisabledDateForegroundBrush"]);
            date.GetVisualDescendants().OfType<ContentPresenter>().Single(presenter =>
                presenter.Name == "PART_ContentPresenter" && presenter.TemplatedParent is Button { Name: "PART_FlyoutButton" })
                .Background.Should().BeSameAs(palette["GitExtensionsNativeDisabledDateBackgroundBrush"]);
            combo.IsEnabled = false;
            combo.GetVisualDescendants().OfType<PathIcon>().Single(icon => icon.Name == "DropDownGlyph")
                .Foreground.Should().BeSameAs(palette["GitExtensionsDisabledForegroundBrush"]);
            combo.GetVisualDescendants().OfType<ContentControl>().Single(content => content.Name == "ContentPresenter")
                .Foreground.Should().BeSameAs(palette["GitExtensionsDisabledForegroundBrush"]);
            text.IsEnabled = false;
            text.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement")
                .BorderBrush.Should().BeSameAs(palette["GitExtensionsNativeEditBorderBrush"]);
            text.IsEnabled = true;
            number.PlaceholderForeground.Should().BeSameAs(text.PlaceholderForeground);
            number.GetVisualDescendants().OfType<TextBox>().Single().PlaceholderForeground.Should().BeSameAs(text.PlaceholderForeground);
            progress.Background.Should().BeSameAs(palette["GitExtensionsControlBackgroundBrush"]);
            progress.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ProgressBarRoot")
                .Background.Should().BeSameAs(progress.Background);
            progress.IsIndeterminate = true;
            progress.Background.Should().BeSameAs(palette["GitExtensionsNativeProgressTrackBrush"]);
            progress.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ProgressBarRoot")
                .Background.Should().BeSameAs(progress.Background);
            progress.IsIndeterminate = false;
            progress.Background.Should().BeSameAs(palette["GitExtensionsControlBackgroundBrush"]);
            separator.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should()
                .Be(Color.FromArgb(102, windowText.R, windowText.G, windowText.B));
            text.PlaceholderForeground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should()
                .Be(Color.FromArgb(153, windowText.R, windowText.G, windowText.B));
        }
        finally
        {
            host.Close();
        }
    }

    private sealed class ThemeMeasurement
    {
        // Shared native styles also publish fixed light/dark roles such as the scrollbar thumb.
        private static readonly string[] _sharedBrushKeys = [.. XDocument.Load(Path.Combine(
                FindRepositoryRoot(), "src", "app", "GitUI.Avalonia", "Styles", "GitExtensionsVisualParity.axaml"))
            .Descendants().Attributes(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))
            .Select(attribute => attribute.Value)
            .Where(key => key.StartsWith("GitExtensions", StringComparison.Ordinal) && key.EndsWith("Brush", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)];

        internal int Checked { get; private set; }

        internal SortedSet<string> Issues { get; } = new(StringComparer.Ordinal);

        internal bool Passed => Checked > 0 && Issues.Count == 0;

        internal void Inspect(Control content, XDocument? markup, ResourceDictionary palette)
        {
            HashSet<object> published = new(ReferenceEqualityComparer.Instance);
            foreach (object key in palette.Keys)
            {
                if (palette[key] is IBrush brush)
                {
                    published.Add(brush);
                }
            }

            HashSet<string> available = new(StringComparer.Ordinal);
            foreach (string key in _sharedBrushKeys)
            {
                if (Application.Current!.TryGetResource(key, content.ActualThemeVariant, out object? value) && value is IBrush brush)
                {
                    published.Add(brush);
                    available.Add(key);
                }
            }

            foreach (XAttribute attribute in markup?.Descendants().Attributes() ?? [])
            {
                string value = attribute.Value;
                if (value.StartsWith("{DynamicResource ", StringComparison.Ordinal)
                    || value.StartsWith("{StaticResource ", StringComparison.Ordinal))
                {
                    string key = value[(value.IndexOf(' ') + 1)..].TrimEnd('}');
                    if ((key.EndsWith("Brush", StringComparison.Ordinal)
                         || attribute.Name.LocalName is "Background" or "Foreground" or "Fill" or "Stroke")
                        && !available.Contains(key) && (!palette.TryGetValue(key, out object? resource) || resource is not IBrush)
                        && (!content.TryFindResource(key, out object? alias) || alias is not IBrush || !published.Contains(alias)))
                    {
                        Issues.Add($"Unresolved theme brush {key}");
                    }
                }
            }

            foreach (Control control in content.GetVisualDescendants().Prepend(content).OfType<Control>())
            {
                if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
                {
                    continue;
                }

                foreach (AvaloniaProperty property in AvaloniaPropertyRegistry.Instance.GetRegistered(control))
                {
                    if (!typeof(IBrush).IsAssignableFrom(property.PropertyType)
                        || control.GetValue(property) is not IBrush brush)
                    {
                        continue;
                    }

                    if (published.Contains(brush))
                    {
                        Checked++;
                    }
                    else if (brush is not ISolidColorBrush { Color.A: 0 })
                    {
                        Control? owner = control.GetVisualAncestors().OfType<Control>().FirstOrDefault(parent => !string.IsNullOrEmpty(parent.Name)
                            && !parent.Name.StartsWith("PART_", StringComparison.Ordinal));
                        Issues.Add($"{control.GetType().Name}#{control.Name}.{property.Name} fallback {brush} in {owner?.GetType().Name}#{owner?.Name} ({control.TemplatedParent?.GetType().Name})");
                    }
                }
            }

            if (Checked == 0)
            {
                Issues.Add("No painted theme brush was measured.");
            }
        }
    }
}
