using AwesomeAssertions;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: Limits reviewed Designer field omissions to allocations that do not escape initialization.
[TestFixture]
public sealed class DesignerLifecycleDeviationTests
{
    [TestCase("spacer = new ToolStripSeparator(); spacer.Name = \"spacer\";")]
    [TestCase("this.spacer = new(); this.spacer.Name = \"spacer\";")]
    [TestCase("""
        spacer = new ToolStripSeparator();
        ((System.ComponentModel.ISupportInitialize)(spacer)).BeginInit();
        spacer.Name = "spacer";
        ((System.ComponentModel.ISupportInitialize)(spacer)).EndInit();
        """)]
    public void Run_should_accept_a_Designer_only_allocation(string initialization)
    {
        using InventoryFixture fixture = Prepare(initialization, "");

        InventoryReport report = fixture.Run(useFrameworkAdaptations: true);

        report.Findings.Should().NotContain(finding => finding.Path == "member/field:spacer");
        report.AcceptedFrameworkDeviations.Should().ContainSingle(deviation =>
            deviation.Code == "member.missing" && deviation.Reason == "designerLifecycle"
            && deviation.OriginalPart == "Widget.Designer.cs" && deviation.OriginalValue == "private ToolStripSeparator spacer");
    }

    [TestCase("spacer = new ToolStripSeparator(); Items.Add(spacer);", "")]
    [TestCase("spacer = new ToolStripSeparator(components);", "")]
    [TestCase("spacer = new ToolStripSeparator(); spacer.Click += OnClick;", "")]
    [TestCase("spacer = new ToolStripSeparator(); spacer.Tag = spacer.Name;", "")]
    [TestCase("spacer = new ToolStripSeparator(); ((System.ComponentModel.ISupportInitialize)(spacer)).BeginInit();", "")]
    [TestCase("spacer.Name = \"spacer\";", "")]
    [TestCase("spacer = new ToolStripSeparator();", "void Apply() => spacer.Name = \"live\";")]
    [TestCase("spacer = new ToolStripSeparator();", "bool IsActive() => spacer.Enabled;")]
    [TestCase("spacer = new ToolStripSeparator();", "#if OTHER_PLATFORM\nvoid Apply() => Items.Add(spacer);\n#endif")]
    public void Run_should_reject_a_Designer_field_that_is_used_or_not_allocated(string initialization, string runtimeUse)
    {
        using InventoryFixture fixture = Prepare(initialization, runtimeUse);

        Action action = () => fixture.Run(useFrameworkAdaptations: true);

        action.Should().Throw<InvalidDataException>().WithMessage("*allocated and unused outside Designer initialization*");
    }

    private static InventoryFixture Prepare(string initialization, string runtimeUse)
    {
        InventoryFixture fixture = new();
        fixture.WriteOriginal("Widget.Designer.cs", $$"""
            namespace Sample;
            partial class Widget
            {
                private ToolStripSeparator spacer;
                private void InitializeComponent() { {{initialization}} }
            }
            """);
        fixture.WriteOriginal("Widget.cs", $$"""
            namespace Sample;
            partial class Widget
            {
                {{runtimeUse}}
            }
            """);
        fixture.WriteTwin("Widget.axaml.cs", "namespace Sample; partial class Widget { }");
        fixture.WriteFrameworkAdaptations("""
            {
              "schemaVersion": 4,
              "deviations": [
                {
                  "typeName": "Sample.Widget",
                  "code": "member.missing",
                  "path": "member/field:spacer",
                  "originalPart": "Widget.Designer.cs",
                  "originalAccessibility": "private",
                  "originalSignature": "ToolStripSeparator spacer",
                  "reason": "designerLifecycle",
                  "rationale": "InitializeComponent allocates the source separator without inserting it into a menu."
                }
              ]
            }
            """);
        return fixture;
    }
}
