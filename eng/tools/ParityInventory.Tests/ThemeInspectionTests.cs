using AwesomeAssertions;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: A color coincidence elsewhere in a form is not a WinForms counterpart.
[TestFixture]
public sealed class ThemeInspectionTests
{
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
    public void Inspect_should_reject_untraced_code(string statement)
        => Inspect("<Grid/>", statement).Issues.Should().NotBeEmpty();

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

    private static ThemeInspection Inspect(string markup, string statement = "", string designer = "")
        => ThemeInspection.Inspect(
            new Dictionary<string, string> { ["View.axaml"] = markup, ["View.axaml.cs"] = $"class View {{ void Init() {{ {statement} }} }}" },
            new Dictionary<string, string> { ["View.Designer.cs"] = designer },
            []);
}
