using AwesomeAssertions;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: A color coincidence elsewhere in a form is not a WinForms counterpart.
[TestFixture]
public sealed class ThemeInspectionTests
{
    [Test]
    public void Runtime_trace_should_require_exact_paint_and_unchanged_provider_and_consumer()
    {
        const string site = "8 untraced paint userColor";
        const string path = "View.cs";
        ThemeInspection inspection = new([], [$"{path}:{site}", $"{path}:9 untraced paint userColor"], [], false);
        System.Text.Json.Nodes.JsonObject reviews = new()
        {
            [path] = new System.Text.Json.Nodes.JsonObject
            {
                ["sha256"] = ReviewedPaint.Digest("twin\n"),
                ["reason"] = "Runtime color supplied by the remote.",
                ["sources"] = new System.Text.Json.Nodes.JsonObject { ["Remote.cs"] = ReviewedPaint.Digest("original") },
                ["expressions"] = new System.Text.Json.Nodes.JsonArray(site),
            },
        };

        Check("twin\r\n", "original").Issues.Should().ContainSingle().Which.Should().Contain(":9 ");
        Check("twin\n", "original").OriginalLiterals.Should().ContainSingle().Which.Should().Contain("Remote.cs");
        Check("changed", "original").Issues.Should().HaveCount(2);
        Check("twin\n", "changed").Issues.Should().HaveCount(2);
        Check("twin\n", null).Issues.Should().HaveCount(2);

        ThemeInspection Check(string consumer, string? source)
            => ReviewedPaint.Apply(inspection, new Dictionary<string, string> { [path] = consumer }, reviews, _ => source);
    }

    [TestCase("<TextBlock Foreground='Red'/>")]
    [TestCase("<TextBox CaretBrush='#abcdef'/>")]
    [TestCase("<Setter Property='Foreground' Value='Black'/>")]
    [TestCase("<SolidColorBrush Color='#010203'/>")]
    [TestCase("<TextBlock><TextBlock.Foreground>Red</TextBlock.Foreground></TextBlock>")]
    [TestCase("<TextBlock Foreground='{DynamicResource SystemAccentColor}'/>")]
    public void Inspect_should_reject_untraced_markup(string markup)
        => Inspect(markup).Issues.Should().ContainSingle();

    [TestCase("label.Foreground = Brushes.Red;")]
    [TestCase("label.Background = new SolidColorBrush(Colors.Red);")]
    [TestCase("var paint = Color.FromRgb(255, 0, 0);")]
    [TestCase("var paint = Color.Parse(\"#ff0000\");")]
    [TestCase("label.Background = other;")]
    [TestCase("label.Foreground = AvaloniaThemeResources.ToMediaColor(userValue);")]
    [TestCase("label.Foreground = AvaloniaThemeResources.ToMediaColor(Other.ResolveSystemColor(value));")]
    [TestCase("label.Foreground = Other.ResolveSystemBrush(KnownColor.Window);")]
    [TestCase("label.Foreground = AvaloniaThemeResources.ResolveSystemBrush(KnownColor.Red);")]
    [TestCase("label.Foreground = AvaloniaThemeResources.GetThemeBrush(unknown);")]
    [TestCase("label.Foreground = AvaloniaThemeResources.GetThemeBrush(\"UnknownBrush\");")]
    [TestCase("label.Foreground = AvaloniaThemeResources.DashboardBrush(\"Heading\", userValue);")]
    [TestCase("label.Foreground = AvaloniaThemeResources.DashboardPaletteBrush(theme, \"Unknown\");")]
    [TestCase("label.Foreground = AvaloniaThemeResources.DashboardPaletteBrush(theme, role);")]
    [TestCase("label.Foreground = Other.DashboardBackdrop(theme);")]
    public void Inspect_should_reject_untraced_code(string statement)
        => Inspect("<Grid/>", statement).Issues.Should().NotBeEmpty();

    [TestCase("new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(settings, KnownColor.Window)))")]
    [TestCase("AvaloniaThemeResources.ResolveSystemBrush(KnownColor.WindowText)")]
    [TestCase("AvaloniaThemeResources.GetThemeBrush(\"GitExtensionsWindowTextBrush\")")]
    [TestCase("AvaloniaThemeResources.DashboardPaletteBrush(theme, \"Heading\")")]
    [TestCase("AvaloniaThemeResources.DashboardBackdrop(theme)")]
    public void Inspect_should_follow_shared_conversions_and_brushes(string expression)
        => Inspect("<Grid/>", $"label.Foreground = {expression};").Issues.Should().BeEmpty();

    [Test]
    public void Inspect_should_require_the_same_element_property_and_literal()
    {
        const string designer = "class View {\nvoid Init() {\nthis.label.ForeColor = Color.FromArgb(255, 0, 0);\n}\n}";
        ThemeInspection inspection = Inspect("<TextBlock Name='label' Foreground='#FF0000'/>", "label.Foreground = Brushes.Red;", designer);
        inspection.Issues.Should().BeEmpty();
        inspection.OriginalLiterals.Should().HaveCount(2).And.OnlyContain(line => line.Contains("View.Designer.cs:3"));
        Inspect("<TextBlock Name='other' Foreground='Red'/>", "", designer).Issues.Should().ContainSingle();
        Inspect("<TextBlock Name='label' Background='Red'/>", "", designer).Issues.Should().ContainSingle();
        Inspect("<TextBlock Name='label' Foreground='Blue'/>", "", designer).Issues.Should().ContainSingle();
    }

    [Test]
    public void Inspect_should_distinguish_custom_drawing_and_ignore_comments()
    {
        ThemeInspection result = Inspect("<Grid Background='{DynamicResource GitExtensionsPanelBackgroundBrush}'/>",
            "/* label.Foreground = Brushes.Red; */ DrawingContext drawing = context;");
        result.Issues.Should().BeEmpty();
        result.CustomDrawing.Should().BeTrue();
    }

    [TestCase("Color.Blue", "Blue", true)]
    [TestCase("Color.Blue", "Red", false)]
    [TestCase("SystemColors.ControlText", "Red", false)]
    [TestCase("Color.Red.AdaptForeColor(label.BackColor)", "Red", false)]
    public void Inspect_should_prefer_runtime_assignments_to_designer_values(string runtime, string candidate, bool accepted)
    {
        ThemeInspection result = ThemeInspection.Inspect(
            new Dictionary<string, string> { ["View.axaml"] = $"<TextBlock Name='label' Foreground='{candidate}'/>" },
            new Dictionary<string, string>
            {
                ["View.cs"] = $"class View {{ void Update() {{ label.ForeColor = {runtime}; }} }}",
                ["View.Designer.cs"] = "class View { void Init() { this.label.ForeColor = Color.Red; } }",
            },
            []);

        result.Issues.Any().Should().Be(!accepted);
        if (accepted)
        {
            result.OriginalLiterals.Should().ContainSingle().Which.Should().EndWith("View.cs:1");
        }
    }

    [TestCase("label.SetForeColorForBackColor()")]
    [TestCase("this.label.SetForeColorForBackColor()")]
    [TestCase("ColorHelper.SetForeColorForBackColor(this.label)")]
    public void Inspect_should_reject_only_the_foreground_adapted_by_the_original_helper(string call)
    {
        ThemeInspection result = ThemeInspection.Inspect(
            new Dictionary<string, string>
            {
                ["View.axaml"] = "<Grid><TextBlock Name='label' Foreground='Red'/><TextBlock Name='other' Foreground='Red'/></Grid>",
            },
            new Dictionary<string, string>
            {
                ["View.cs"] = $"class View {{ void Init() {{ InitializeComponent(); {call}; }} }}",
                ["View.Designer.cs"] = "class View { void InitializeComponent() { label.ForeColor = Color.Red; other.ForeColor = Color.Red; } }",
            },
            []);

        result.Issues.Should().ContainSingle();
        result.OriginalLiterals.Should().ContainSingle().Which.Should().Contain("other.Foreground").And.EndWith("View.Designer.cs:1");
    }

    [TestCase("bool", true)]
    [TestCase("IBrush", false)]
    [TestCase("Unknown", false)]
    public void Inspect_should_distinguish_background_flags_from_copied_brushes(string type, bool flag)
    {
        string code = $$"""
            class Script
            {
                public {{type}} RunInBackground { get; set; }
                void Update(Script other)
                {
                    RunInBackground = other.RunInBackground;
                }
            }
            """;
        ThemeInspection result = ThemeInspection.Inspect(new Dictionary<string, string> { ["View.cs"] = code }, new Dictionary<string, string>(), []);
        result.Issues.Any().Should().Be(!flag);
    }

    [Test]
    public void Inspect_should_distinguish_a_checkbox_flag_from_a_brush_selected_by_that_flag()
    {
        Inspect("<Grid/>", "script.RunInBackground = check.IsChecked == true;").Issues.Should().BeEmpty();
        Inspect("<Grid/>", "label.Background = check.IsChecked == true ? primary : other;").Issues.Should().NotBeEmpty();
    }

    [TestCase("GitExtensionsWindowBackgroundBrush", "value", "", "brush", true)]
    [TestCase("SystemBackgroundBrush", "value", "", "brush", false)]
    [TestCase("GitExtensionsWindowBackgroundBrush", "unknown", "", "brush", false)]
    [TestCase("GitExtensionsWindowBackgroundBrush", "value", "brush = unknown;", "brush", false)]
    [TestCase("GitExtensionsWindowBackgroundBrush", "value", "", "other", false)]
    public void Inspect_should_follow_only_the_guarded_theme_lookup(string key, string variable, string before, string assigned, bool shared)
    {
        string code = $$"""
            if (invalid && ResourceNodeExtensions.TryFindResource(control, "{{key}}", out object? value) && {{variable}} is IBrush brush)
            {
                {{before}}
                control.Background = {{assigned}};
            }
            """;
        Inspect("<Grid/>", code).Issues.Any().Should().Be(!shared);
    }

    private static ThemeInspection Inspect(string markup, string statement = "", string designer = "")
        => ThemeInspection.Inspect(
            new Dictionary<string, string> { ["View.axaml"] = markup, ["View.axaml.cs"] = $"class View {{ void Init() {{ {statement} }} }}" },
            new Dictionary<string, string> { ["View.Designer.cs"] = designer },
            []);
}
