using System.Text.Json;
using AwesomeAssertions;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: Checks that reviewed native equivalents require exact implementation and test links.
[TestFixture]
public sealed class NativeEquivalentDeviationTests
{
    private const string Implementation = "src/app/GitUI.Avalonia/Widget.cs";
    private const string Markup = "src/app/GitUI.Avalonia/Widget.axaml";
    private const string Plugin = "src/plugins/Sample/Widget.NonWindows.cs";
    private const string TestFile = "tests/app/UnitTests/GitUI.Avalonia.Tests/WidgetTests.cs";

    [TestCase(Implementation, "UpdateCaption")]
    [TestCase(Markup, "MenuItem:disabled")]
    [TestCase(Plugin, "UpdateCaption")]
    public void Run_should_report_the_verified_native_evidence_links(string source, string anchor)
    {
        using InventoryFixture fixture = new();
        Dictionary<string, object?> pin = Prepare(fixture);
        pin["nativeImplementation"] = $"{source}#{anchor}";

        WritePins(fixture, pin);

        InventoryReport report = fixture.Run(useFrameworkAdaptations: true);

        report.Findings.Should().NotContain(finding => finding.Path == "member/method:DrawCaption");
        report.AcceptedFrameworkDeviations.Should().ContainSingle(deviation =>
            deviation.Code == "member.missing" && deviation.Reason == "nativeEquivalent"
            && deviation.OriginalPart == "Widget.cs" && deviation.OriginalValue == "private void DrawCaption()"
            && deviation.NativeImplementation == (string)pin["nativeImplementation"]!
            && deviation.NativeTest == $"{TestFile}#Caption_should_reflect_enabled_state");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Run_should_keep_the_native_evidence_on_the_original_event_handler_and_subscription(bool moved)
    {
        using InventoryFixture fixture = new();
        Dictionary<string, object?> member = Prepare(fixture);
        fixture.WriteOriginal("Widget.cs", """
            namespace Sample;
            class Widget
            {
                Widget() { caption.Paint += DrawCaption; }
                private void DrawCaption() { }
            }
            """);
        const string handlerPath = "event.handler/DrawCaption";
        const string wiringPath = "event.wiring/caption.Paint->DrawCaption";
        Dictionary<string, object?> handler = EventPin("event.handler.missing", handlerPath, "DrawCaption");
        Dictionary<string, object?> wiring = EventPin("event.wiring.missing", wiringPath,
            "EventWireEntry { Part = Widget.cs, Target = caption, Event = Paint, Handler = DrawCaption }");
        if (moved)
        {
            handler["originalPart"] = "Different.cs";
            WritePins(fixture, member, handler, wiring);

            Action action = () => fixture.Run(useFrameworkAdaptations: true);
            action.Should().Throw<InvalidDataException>().WithMessage("*original handler or part drifted*");
            return;
        }

        WritePins(fixture, member, handler, wiring);

        InventoryReport report = fixture.Run(useFrameworkAdaptations: true);

        report.Findings.Should().NotContain(finding => finding.Path == handlerPath || finding.Path == wiringPath);
        report.AcceptedFrameworkDeviations.Should().Contain(deviation => deviation.Path == handlerPath
            && deviation.NativeTest == $"{TestFile}#Caption_should_reflect_enabled_state");
        report.AcceptedFrameworkDeviations.Should().Contain(deviation => deviation.Path == wiringPath
            && deviation.NativeImplementation == $"{Implementation}#UpdateCaption");
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Run_should_pin_settings_facts_and_resolve_evidence_on_a_different_type(bool extra, bool drift)
    {
        using InventoryFixture fixture = new();
        Dictionary<string, object?> pin = Prepare(fixture);
        const string owner = "src/app/GitUI.Avalonia/SettingsOwner.cs";
        fixture.WriteTwin($"../{owner}", """
            namespace Sample;
            class SettingsOwner { private static bool ReadOriginalSetting() => AppSettings.Original; }
            """);
        const string plain = "namespace Sample; class Widget { void Update() { } }";
        const string withSetting = "namespace Sample; class Widget { bool Update() => AppSettings.Original; }";
        fixture.WriteOriginal("Widget.cs", extra ? plain : withSetting);
        fixture.WriteTwin("Widget.cs", extra ? withSetting : plain);
        pin.Remove("originalPart");
        pin.Remove("originalAccessibility");
        pin.Remove("originalSignature");
        pin["category"] = "settings";
        pin["code"] = extra ? "setting.extra" : "setting.missing";
        pin["path"] = "setting/read:Original";
        pin[extra ? "twinPart" : "originalPart"] = drift ? "EarlierPart.cs" : "Widget.cs";
        pin[extra ? "twinValue" : "originalValue"] = "SettingEntry { Part = Widget.cs, Key = Original, Access = read }";
        pin["nativeImplementation"] = $"{owner}#ReadOriginalSetting";
        WritePins(fixture, pin);

        if (drift)
        {
            Action action = () => fixture.Run(useFrameworkAdaptations: true);
            action.Should().Throw<InvalidDataException>().WithMessage("*setting part drifted*");
            return;
        }

        InventoryReport report = fixture.Run(useFrameworkAdaptations: true);

        report.Findings.Should().NotContain(finding => finding.Path == "setting/read:Original");
        report.AcceptedFrameworkDeviations.Should().ContainSingle(deviation =>
            deviation.Path == "setting/read:Original" && deviation.NativeImplementation == $"{owner}#ReadOriginalSetting");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Run_should_require_both_live_signatures_for_native_accessibility(bool drift)
    {
        using InventoryFixture fixture = new();
        Dictionary<string, object?> pin = Prepare(fixture);
        fixture.WriteOriginal("Widget.cs", "namespace Sample; class Widget { private Widget() { } }");
        fixture.WriteTwin("Widget.cs", "namespace Sample; class Widget { public Widget() { } }");
        pin["code"] = "member.accessibility";
        pin["path"] = "member/constructor:Widget/accessibility";
        pin["originalSignature"] = drift ? "Widget(int option)" : "Widget()";
        pin["twinPart"] = "Widget.cs";
        pin["twinAccessibility"] = "public";
        pin["twinSignature"] = "Widget()";
        WritePins(fixture, pin);

        if (drift)
        {
            Action action = () => fixture.Run(useFrameworkAdaptations: true);
            action.Should().Throw<InvalidDataException>().WithMessage("*source drifted*");
            return;
        }

        InventoryReport report = fixture.Run(useFrameworkAdaptations: true);

        report.Findings.Should().NotContain(finding => finding.Code == "member.accessibility");
        report.AcceptedFrameworkDeviations.Should().ContainSingle(deviation =>
            deviation.Code == "member.accessibility" && deviation.OriginalValue == "private Widget()" && deviation.TwinValue == "public Widget()");
    }

    [TestCase("rationale", null, "*rationale*")]
    [TestCase("rationale", " ", "*rationale*")]
    [TestCase("nativeImplementation", null, "*requires nativeImplementation*")]
    [TestCase("nativeImplementation", "src/app/GitUI.Avalonia/Widget.cs", "*requires nativeImplementation*")]
    [TestCase("nativeImplementation", "src/app/GitUI.Avalonia/widget.cs#UpdateCaption", "*missing nativeImplementation file*")]
    [TestCase("nativeImplementation", "src/app/GitUI.Avalonia/Widget.cs#Missing", "*native declaration*found 0*")]
    [TestCase("nativeImplementation", "src/app/GitUI/Widget.cs#DrawCaption", "*invalid nativeImplementation project path*")]
    [TestCase("nativeTest", null, "*requires nativeTest*")]
    [TestCase("nativeTest", "tests/app/UnitTests/GitUI.Avalonia.Tests/../WidgetTests.cs#Helper", "*invalid nativeTest project path*")]
    [TestCase("nativeTest", "tests/app/UnitTests/GitUI.Avalonia.Tests/WidgetTests.cs#Helper", "*test method*found 0*")]
    [TestCase("code", "member.accessibility", "*not an exact supported member finding*")]
    [TestCase("code", "comment.changed", "*nativeEquivalent*unsupported finding*")]
    public void Run_should_reject_invalid_or_unreviewed_evidence(string property, string? value, string message)
    {
        using InventoryFixture fixture = new();
        Dictionary<string, object?> pin = Prepare(fixture);
        pin[property] = value;
        WritePins(fixture, pin);

        Action action = () => fixture.Run(useFrameworkAdaptations: true);

        action.Should().Throw<InvalidDataException>().WithMessage(message);
    }

    private static Dictionary<string, object?> Prepare(InventoryFixture fixture)
    {
        fixture.WriteOriginal("Widget.cs", "namespace Sample; class Widget { private void DrawCaption() { } }");
        fixture.WriteTwin("Widget.cs", "namespace Sample; class Widget { private void UpdateCaption() { } }");
        fixture.WriteTwin($"../{Implementation}", "namespace Sample; class Widget { private void UpdateCaption() { } }");
        fixture.WriteTwin($"../{Plugin}", "namespace Sample; class Widget { private void UpdateCaption() { } }");
        fixture.WriteTwin($"../{Markup}", """<UserControl><Style Selector="MenuItem:disabled" /></UserControl>""");
        fixture.WriteTwin($"../{TestFile}", """
            namespace Sample;
            class WidgetTests
            {
                [AvaloniaTest]
                public void Caption_should_reflect_enabled_state() { }
                private void Helper() { }
            }
            """);
        return new()
        {
            ["typeName"] = "Sample.Widget",
            ["code"] = "member.missing",
            ["path"] = "member/method:DrawCaption",
            ["originalPart"] = "Widget.cs",
            ["originalAccessibility"] = "private",
            ["originalSignature"] = "void DrawCaption()",
            ["reason"] = "nativeEquivalent",
            ["rationale"] = "The caption text uses the native control's enabled state instead of an owner-draw handler.",
            ["nativeImplementation"] = $"{Implementation}#UpdateCaption",
            ["nativeTest"] = $"{TestFile}#Caption_should_reflect_enabled_state"
        };
    }

    private static Dictionary<string, object?> EventPin(string code, string path, string value) => new()
    {
        ["typeName"] = "Sample.Widget",
        ["category"] = "events",
        ["code"] = code,
        ["path"] = path,
        ["originalPart"] = "Widget.cs",
        ["originalValue"] = value,
        ["reason"] = "nativeEquivalent",
        ["rationale"] = "The native caption reflects the enabled state without a WinForms Paint subscription.",
        ["nativeImplementation"] = $"{Implementation}#UpdateCaption",
        ["nativeTest"] = $"{TestFile}#Caption_should_reflect_enabled_state"
    };

    private static void WritePins(InventoryFixture fixture, params Dictionary<string, object?>[] pins) =>
        fixture.WriteFrameworkAdaptations(JsonSerializer.Serialize(new { schemaVersion = 4, deviations = pins }));
}
