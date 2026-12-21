using AwesomeAssertions;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: A placement report must distinguish guard expressions from settings and consumers.
[TestFixture]
public sealed class PlatformPlacementTests
{
    [Test]
    public void Report_should_locate_guards_aliases_and_conditional_operands()
    {
        const string platform = """
            namespace GitExtensions.Platform;
            public static class AppPlatform
            {
                public static bool IsWindows => OperatingSystem.IsWindows();
                public static bool IsFlatpak => false;
            }
            """;
        const string view = """
            using P = GitExtensions.Platform.AppPlatform;
            using static GitExtensions.Platform.AppPlatform;
            class View
            {
                bool Copied => P.IsWindows;
                bool Added => System.OperatingSystem.IsLinux();
                bool Sandboxed(bool enabled) => enabled && IsFlatpak;
                bool ViaWrapper() => Sandboxed(true);
                string Text => "AppPlatform.IsWindows";
                bool IsFlatpakSetting => Settings.IsFlatpak;
            }
            class Settings { public static bool IsFlatpak => false; }
            """;

        IReadOnlyList<PlatformPlacement> rows = PlatformPlacement.Analyze(
        [
            CSharpSyntaxTree.ParseText(platform, path: "src/app/GitExtensions.Platform/AppPlatform.cs"),
            CSharpSyntaxTree.ParseText(view, path: "src/app/GitUI.Avalonia/View.cs"),
        ]);

        rows.Should().HaveCount(5);
        rows[0].Layer.Should().Be("platform");
        rows[1].Api.Should().Be("AppPlatform.IsWindows");
        rows[1].Layer.Should().Be("UI");
        rows[1].Line.Should().Be(5);
        rows[2].Api.Should().Be("OperatingSystem.IsLinux");
        rows[3].Conditional.Should().BeTrue();
        rows[3].Route.Should().Contain("Flatpak");
        rows[4].Kind.Should().Be("consumer");
        rows[4].Route.Should().Be(rows[3].Route);
    }

    [Test]
    public void Report_should_skip_linked_originals_and_generated_files()
    {
        PlatformPlacement.InScope("src/app/GitUI/Original.cs").Should().BeFalse();
        PlatformPlacement.InScope("src/app/GitUI.Avalonia/obj/Generated.cs").Should().BeFalse();
        PlatformPlacement.InScope("src/plugins/Plugin/Form.cs").Should().BeFalse();
        PlatformPlacement.InScope("src/plugins/Plugin/Form.axaml.cs").Should().BeTrue();
    }
}
