using AwesomeAssertions;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: Exercises the control and platform conditions used to award composition credit.
[TestFixture]
public sealed class CompositionEligibilityTests
{
    private const string Markup = "View.axaml";
    private const string Code = "View.axaml.cs";
    private const string Family = "Button and icon button";
    private static readonly Dictionary<string, CompositionControl> _controls = new(StringComparer.Ordinal)
    {
        ["Button"] = new(Family, ["gitextensions-dialog-action"]),
    };
    private static readonly HashSet<string> _mappedViews = new(["SimplePrompt", "QuickGitRefSelector"], StringComparer.Ordinal);

    [Test]
    public void Consumer_lookup_should_include_exact_links_and_reject_name_collisions()
    {
        HashSet<string> types = CompositionRunner.UniqueConsumerTypes(
            ["App.Tree", "App.Node"], ["App.Tree", "Linked.BranchPathNode", "Linked.Node"]);
        types.Should().BeEquivalentTo(["Tree", "BranchPathNode"]);
    }

    [Test]
    public void Platform_inspection_should_recognize_only_a_standalone_linked_image()
    {
        byte[] image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        Dictionary<string, string> files = new() { ["Help.png"] = string.Empty };
        HashSet<string> verified = new(StringComparer.Ordinal);
        CompositionEligibility.Check(files, _controls, verified, _mappedViews, image).PlatformIssues.Should().BeEmpty();
        CompositionEligibility.Check(files, _controls, verified, _mappedViews).PlatformIssues.Should().NotBeEmpty();
        CompositionEligibility.Check(files, _controls, verified, _mappedViews, image[..^1]).PlatformIssues.Should().NotBeEmpty();
        CompositionEligibility.Check(files, _controls, verified, _mappedViews, image[1..]).PlatformIssues.Should().NotBeEmpty();
        files.Add(Code, "class View { void Read() => File.ReadAllText(path); }");
        CompositionEligibility.Check(files, _controls, verified, _mappedViews, image).PlatformIssues.Should().HaveCount(2);
    }

    [TestCase("class Chart { protected sealed record Slice(int X); }", true)]
    [TestCase("class Chart { partial class Slice { } }", false)]
    [TestCase("record Value(int X);", true)]
    [TestCase("enum Operation { Add, Remove }", true)]
    [TestCase("class Owner { void Call() => File.Delete(path); }", true)]
    [TestCase("partial class Owner { }", false)]
    [TestCase("class Owner { } class View { }", false)]
    [TestCase("class Owner {", false)]
    [TestCase("#if WINDOWS\nclass Owner { }\n#endif", false)]
    [TestCase("", false)]
    public void Single_file_analysis_should_reject_incomplete_or_conditional_types(string code, bool expected)
        => CompositionEligibility.IsSelfContainedDeclaration(code).Should().Be(expected);

    [Test]
    public void Check_should_require_routes_at_host_and_desktop_calls()
    {
        CompositionDecision decision = Check("<Button />", """
            class View
            {
                void ActivateHistory() => LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([]);
                bool Supported => LinuxDesktopBackend.SupportsProgrammaticPositioning;
                void Clear() => TaskbarProgress.Clear();
            }
            """);
        decision.PlatformSites.Select(site => site.Api).Should().Equal("LocalRepositoryHistory", "LinuxDesktopBackend", "TaskbarProgress");
    }

    [Test]
    public void Check_should_keep_individual_platform_calls_and_distinguish_conditional_operands()
    {
        CompositionDecision decision = Check("<Button />", """
            using System.IO;
            class View
            {
                bool Exists(string path) => File.Exists(path) || File.Exists(path + ".bak");
                void Launch() => OsShellUtil.OpenUrlInDefaultBrowser("url");
                void Choose() => window?.StorageProvider.OpenFilePickerAsync(options);
                void Copy() => ClipboardUtil.TrySetText("text");
            }
            """);

        decision.PlatformSites.Select(site => site.Api).Should().Equal("File", "File", "OsShellUtil", "StorageProvider", "ClipboardUtil");
        decision.PlatformSites.Select(site => site.Line).Should().Equal(4, 4, 5, 6, 7);
        decision.PlatformSites[1].Column.Should().BeGreaterThan(decision.PlatformSites[0].Column);
        decision.PlatformSites.Select(site => site.RequiresFlatpak).Should().Equal(false, false, true, true, true);
        decision.PlatformSites.Select(site => site.Conditional).Should().Equal(false, true, false, true, false);
    }

    [Test]
    public void Check_should_restrict_only_operations_dominated_by_an_OS_guard()
    {
        CompositionDecision decision = Check("<Button />", """
            class View
            {
                void Run()
                {
                    if (AppPlatform.IsWindows) File.Exists("a"); else Directory.Exists("b");
                    if (OperatingSystem.IsMacOS()) File.Exists("c");
                    if (!AppPlatform.IsLinux || !File.Exists("d")) return;
                    ClipboardUtil.TrySetText("text");
                }

                bool Choose() => AppPlatform.IsWindows ? File.Exists("e") : File.Exists("f");
                bool Other() => flag || File.Exists("g");
            }
            """);

        decision.PlatformSites.Select(site => site.OperatingSystem).Should().Equal(
            null, "windows", "linux", null, "macos", null, "linux", "linux", null, "windows", "linux", null);
    }

    [Test]
    public void Check_should_allow_a_verified_control_and_platform_neutral_code()
    {
        CompositionDecision decision = Check(
            """<Button Classes="gitextensions-dialog-action">Continue</Button>""",
            """
            namespace Sample;
            class View
            {
                // File.Exists is not used in this control.
                string Caption => "OperatingSystem.IsWindows()";
                void Choose(int item) => Activate(item);
                void Activate(int item) { }
            }
            """);

        decision.ViewIssues.Should().BeEmpty();
        decision.PlatformIssues.Should().BeEmpty();
        decision.Families.Should().Equal(Family);
    }

    [TestCase("""<Button Background="{DynamicResource GitExtensionsWindowBackgroundBrush}" />""", "Background")]
    [TestCase("""<Button Classes="unreviewed" />""", "unreviewed")]
    [TestCase("""<Button><Button.Template><ControlTemplate /></Button.Template></Button>""", "Button.Template")]
    [TestCase("""<Button><Button.Styles><Style Selector="Button:pressed" /></Button.Styles></Button>""", "Button.Styles")]
    [TestCase("""<TextBox />""", "TextBox")]
    public void Check_should_require_a_family_review_and_reject_local_overrides(string xaml, string reason)
    {
        CompositionDecision decision = Check(xaml, "class View { }");

        decision.ViewIssues.Should().Contain(message => message.Contains(reason, StringComparison.Ordinal));
        decision.PlatformIssues.Should().BeEmpty();
    }

    [TestCase("class View { bool UseNative() => OperatingSystem.IsWindows(); }", "OperatingSystem")]
    [TestCase("class View { void Open() => System.Diagnostics.Process.Start(\"git\"); }", "Process")]
    [TestCase("class View { void Read() => new FileStream(\"file\", FileMode.Open); }", "FileStream")]
    [TestCase("using LocalFile = System.IO.File; class View { bool Exists() => LocalFile.Exists(\"file\"); }", "File")]
    [TestCase("class View { void Open() => _ = window.StorageProvider; }", "StorageProvider")]
    [TestCase("class View { bool NativeWindowExists() => window.PlatformImpl is not null; }", "PlatformImpl")]
    [TestCase("class View { object CurrentScreen() => window.Screens.ScreenFromWindow(window); }", "ScreenFromWindow")]
    [TestCase("class View { void Open(Window window) => window?.Activate(); }", "Activate")]
    [TestCase("class View { void Open() => Activate(); }", "Activate")]
    [TestCase("using System.IO.Abstractions; class View { }", "System.IO.Abstractions")]
    [TestCase("class View { void Float(Window window) => window.Topmost = true; }", "Topmost")]
    [TestCase("using GitExtensions.Platform.Desktop; class View { }", "GitExtensions.Platform.Desktop")]
    [TestCase("class View { bool UseNative() => GitExtensions.Platform.Desktop.NativeWork.Enabled; }", "Platform")]
    [TestCase("class View { FileSystemAvatarCache cache = new(); }", "FileSystemAvatarCache")]
    [TestCase("#if WINDOWS\nclass View { }\n#endif", "#if WINDOWS")]
    public void Check_should_identify_platform_integration_even_with_verified_markup(string source, string reason)
    {
        CompositionDecision decision = Check("<Button />", source);

        decision.ViewIssues.Should().BeEmpty();
        decision.PlatformIssues.Should().ContainSingle(message => message.Contains(reason, StringComparison.Ordinal));
    }

    [TestCase("class View { void Colorize(Button control) => control.SetValue(Button.BackgroundProperty, Brushes.Red); }", "BackgroundProperty")]
    [TestCase("class View { void Change(Button control) => control.Classes.Add(\"color-override\"); }", "Classes")]
    [TestCase("class View : Button { protected override Type StyleKeyOverride => typeof(Button); }", "StyleKeyOverride")]
    [TestCase("class View { void Add(Panel parent) => parent.Children.Add(new Widget()); }", "constructs part of the control tree")]
    public void Check_should_reject_presentation_overrides_created_in_code(string source, string reason)
    {
        CompositionDecision decision = Check("<Button />", source);

        decision.ViewIssues.Should().Contain(message => message.Contains(reason, StringComparison.Ordinal));
    }

    [Test]
    public void Check_should_require_the_native_matrix_before_crediting_a_known_family()
    {
        CompositionDecision decision = CompositionEligibility.Check(
            new Dictionary<string, string> { [Markup] = """<Button xmlns="https://github.com/avaloniaui" />""" },
            _controls, new HashSet<string>(StringComparer.Ordinal), _mappedViews);

        decision.Families.Should().Equal(Family);
        decision.ViewIssues.Should().ContainSingle().Which.Should().Contain("native matrix is open");
    }

    [Test]
    public void Check_should_inspect_programmatically_created_controls_from_code_behind()
    {
        CompositionDecision decision = Check("<Button />", "class View { OtherControl field = new(); }");

        decision.ViewIssues.Should().ContainSingle().Which.Should().Contain("OtherControl");
    }

    [TestCase("class Creator { object Create() => new SimplePrompt(); }", "SimplePrompt")]
    [TestCase("class Selector : QuickGitRefSelector { }", "QuickGitRefSelector")]
    public void Check_should_require_review_for_mapped_views_created_or_inherited_in_code(string source, string view)
    {
        CompositionDecision decision = Check("<Button />", source);

        decision.ViewIssues.Should().ContainSingle().Which.Should().Contain(view);
        decision.PlatformIssues.Should().BeEmpty();
    }

    [Test]
    public void Check_should_require_direct_evidence_when_a_setting_can_supply_its_own_control()
    {
        CompositionDecision decision = Check("<Button />", """
            class Binding
            {
                Button Create(Setting setting)
                {
                    Button control = new();
                    ControlFactory.ApplyModel(setting.CustomControl, control);
                    return control;
                }
            }
            """);

        decision.ViewIssues.Should().ContainSingle().Which.Should().Contain("setting's caller-supplied control");
        decision.PlatformIssues.Should().BeEmpty();
    }

    private static CompositionDecision Check(string content, string code) =>
        CompositionEligibility.Check(new Dictionary<string, string>
        {
            [Markup] = $"<Grid xmlns=\"https://github.com/avaloniaui\">{content}</Grid>",
            [Code] = code,
        }, _controls, new HashSet<string>([Family], StringComparer.Ordinal), _mappedViews);
}
