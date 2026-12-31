using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using GitCommands;
using GitUI;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.Properties;

namespace GitExtensionsTests;

// parity-scaffolding: Verifies the no-services construction path used by the Avalonia designer.
[TestFixture]
[NonParallelizable]
public sealed partial class PreviewabilityTests
{
    private const string EvidencePathEnvironmentVariable = "GITEXT_PREVIEWABILITY_REPORT";
    private const string InputAccessibilityEvidencePathEnvironmentVariable = "GITEXT_INPUT_ACCESSIBILITY_REPORT";

    internal static bool IsDesignAuditChild => DedicatedHeadlessTestSession.IsChildFor(
        $"{typeof(PreviewabilityTests).FullName}.{nameof(Design_preview_audit_should_report_each_view)}")
        || DedicatedHeadlessTestSession.IsChildFor($"{typeof(PreviewabilityTests).FullName}.{nameof(Theme_audit_should_measure_each_view_in_three_themes)}")
        || DedicatedHeadlessTestSession.IsChildFor($"{typeof(PreviewabilityTests).FullName}.{nameof(State_audit_should_measure_the_realized_controls_in_each_view)}");

    [AvaloniaTest]
    public void Designer_should_open_repository_dialogs_without_commands()
    {
        bool originalDesignMode = Design.IsDesignMode;
        SetDesignMode(true);
        try
        {
            using GitUI.CommandsDialogs.FormPull pull = new();
            GitUI.Help.HelpImageDisplayUserControl help = pull.FindControl<GitUI.Help.HelpImageDisplayUserControl>("PanelLeftImage")!;
            help.Image1.Should().NotBeNull();
            help.Width.Should().BeGreaterThanOrEqualTo(help.FindControl<HyperlinkButton>("linkLabelHide")!.Width);

            using GitUI.CommandsDialogs.FormCreateTag tag = new();
            using FormResetCurrentBranch reset = new();
            tag.Show();
            reset.Show();
            try
            {
                tag.FindControl<CheckBox>("pushTag")!.Content.Should().Be("_Push tag to 'origin'");
                reset.FindControl<TextBlock>("_NO_TRANSLATE_BranchInfo")!.Text.Should().Be("Reset branch 'main' to revision:");
            }
            finally
            {
                reset.Close();
                tag.Close();
            }
        }
        finally
        {
            SetDesignMode(originalDesignMode);
        }
    }

    [Test]
    [Category("P0_8B")]
    public Task Design_preview_audit_should_report_each_view() => DedicatedHeadlessTestSession.RunAsync(
        async () =>
        {
            ThreadHelper.HasJoinableTaskContext.Should().BeFalse();
            bool originalDesignMode = Design.IsDesignMode;
            string originalDirectory = Environment.CurrentDirectory;
            IWebProxy originalProxy = HttpClient.DefaultProxy;
            Environment.CurrentDirectory = Path.GetDirectoryName(AppSettings.SettingsFilePath)!;
            HttpClient.DefaultProxy = new DesignPreviewProxy();
            SetDesignMode(true);
            try
            {
                IReadOnlyList<ViewDescriptor> views = GetViewDescriptors(includeAllProjects: true);
                views.Should().NotBeEmpty();
                List<string> failures = [];
                foreach (ViewDescriptor view in views)
                {
                    PreviewabilityResult result = RenderPreview(view);
                    await TestContext.Out.WriteLineAsync("design-audit " + JsonSerializer.Serialize(result));
                    if (result.Status != "passed")
                    {
                        failures.Add($"{result.Path}: {result.ErrorType} {result.ErrorMessage}");
                    }
                }

                failures.Should().BeEmpty("each designer view must paint without access to runtime services");
            }
            finally
            {
                SetDesignMode(originalDesignMode);
                HttpClient.DefaultProxy = originalProxy;
                Environment.CurrentDirectory = originalDirectory;
            }
        },
        () => AppBuilder.Configure<DesignPreviewApplication>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));

    [AvaloniaTest]
    [Category("P0_8B")]
    public void Every_AXAML_view_should_construct_in_design_mode_without_runtime_services()
    {
        IReadOnlyList<ViewDescriptor> views = GetViewDescriptors();
        List<PreviewabilityResult> results = [];
        bool originalDesignMode = Design.IsDesignMode;
        SetDesignMode(true);
        try
        {
            foreach (ViewDescriptor view in views)
            {
                results.Add(Construct(view));
            }
        }
        finally
        {
            SetDesignMode(originalDesignMode);
        }

        WriteEvidence(results);
        PreviewabilityResult[] failures = results.Where(result => result.Status == "failed").ToArray();
        failures.Should().BeEmpty(
            "every AXAML view must construct without commands, services, a repository, or network access; "
            + string.Join(
                Environment.NewLine,
                failures.Select(failure =>
                    $"{failure.Path} ({failure.ClassName}): {failure.ErrorType}: {failure.ErrorMessage}")));
    }

    [AvaloniaTest]
    [Category("P0_8B")]
    public void Non_window_AXAML_views_should_not_construct_hidden_top_levels()
    {
        IReadOnlyList<ViewDescriptor> views = GetViewDescriptors();
        List<string> hiddenTopLevels = [];
        bool originalDesignMode = Design.IsDesignMode;
        SetDesignMode(true);
        try
        {
            foreach (ViewDescriptor view in views.Where(view => view.ViewType is not null
                         && !typeof(Window).IsAssignableFrom(view.ViewType)))
            {
                Control control = (Control)(Activator.CreateInstance(view.ViewType!)
                    ?? throw new InvalidOperationException($"Activator returned null for '{view.ClassName}'."));
                try
                {
                    foreach (FieldInfo field in GetProductInstanceFields(view.ViewType!))
                    {
                        if (typeof(Window).IsAssignableFrom(field.FieldType)
                            && field.GetValue(control) is Window window)
                        {
                            hiddenTopLevels.Add($"{view.Path}: {field.DeclaringType!.FullName}.{field.Name} ({window.GetType().FullName})");
                            window.Close();
                        }
                    }
                }
                finally
                {
                    if (control is IDisposable disposable)
                    {
                        disposable.Dispose();
                    }
                }
            }
        }
        finally
        {
            SetDesignMode(originalDesignMode);
        }

        hiddenTopLevels.Should().BeEmpty(
            "constructing a hosted view must not allocate native windows before the user invokes them");
    }

    [Test]
    [Category("P0_8B")]
    public void Every_AXAML_control_type_used_by_markup_should_have_a_public_parameterless_constructor()
    {
        string repositoryRoot = FindRepositoryRoot();
        IReadOnlyList<Assembly> assemblies = LoadPortableViewAssemblies();
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        List<string> inaccessibleTypes = [];
        foreach (string path in GetAxamlPaths(repositoryRoot))
        {
            XDocument document = XDocument.Load(path, LoadOptions.None);
            foreach (XElement element in document.Root!.DescendantsAndSelf())
            {
                string xmlNamespace = element.Name.NamespaceName;
                if (!xmlNamespace.StartsWith("using:", StringComparison.Ordinal))
                {
                    continue;
                }

                if (element.Attribute(xaml + "Class") is not null)
                {
                    continue;
                }

                string typeName = $"{xmlNamespace["using:".Length..]}.{element.Name.LocalName}";
                Type? type = assemblies
                    .Select(assembly => assembly.GetType(typeName, throwOnError: false))
                    .FirstOrDefault(candidate => candidate is not null);
                if (type is not null
                    && typeof(Control).IsAssignableFrom(type)
                    && type.GetConstructor(Type.EmptyTypes) is null)
                {
                    inaccessibleTypes.Add(
                        $"{Normalize(Path.GetRelativePath(repositoryRoot, path))}: {type.FullName}");
                }
            }
        }

        inaccessibleTypes.Should().BeEmpty(
            "the out-of-process Avalonia previewer constructs markup controls from a generated assembly");
    }

    [AvaloniaTest]
    [Category("P1_5")]
    public void Every_actionable_control_in_every_constructible_view_should_have_an_automation_name()
    {
        IReadOnlyList<ViewDescriptor> views = GetViewDescriptors();
        List<string> unnamedControls = [];
        int actionableCount = 0;
        bool originalDesignMode = Design.IsDesignMode;
        SetDesignMode(true);
        try
        {
            foreach (ViewDescriptor view in views.Where(view => view.ViewType is not null))
            {
                Control control = (Control)(Activator.CreateInstance(view.ViewType!)
                    ?? throw new InvalidOperationException($"Activator returned null for '{view.ClassName}'."));
                foreach (Control actionable in InputAccessibility.EnumerateControls(control).Where(InputAccessibility.IsActionable))
                {
                    actionableCount++;
                    string? automationName = AutomationProperties.GetName(actionable);
                    if (string.IsNullOrWhiteSpace(automationName) || automationName == "Control")
                    {
                        unnamedControls.Add(
                            $"{view.Path}: {actionable.GetType().Name}#{actionable.Name ?? "<unnamed>"}");
                    }
                }

                if (control is Window window)
                {
                    window.Close();
                }

                if (control is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
        }
        finally
        {
            SetDesignMode(originalDesignMode);
        }

        string? evidencePath = Environment.GetEnvironmentVariable(InputAccessibilityEvidencePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(evidencePath))
        {
            string fullEvidencePath = Path.GetFullPath(evidencePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullEvidencePath)!);
            File.WriteAllText(
                fullEvidencePath,
                JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = 1,
                        viewCount = views.Count(view => view.ViewType is not null),
                        actionableControlCount = actionableCount,
                        unnamedControlCount = unnamedControls.Count,
                    },
                    new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        }

        actionableCount.Should().BeGreaterThan(0);
        unnamedControls.Should().BeEmpty(
            "every actionable control exposed by a constructible AXAML view needs a useful automation name");
    }

    private static PreviewabilityResult Construct(ViewDescriptor view)
    {
        if (view.ViewType is null)
        {
            return PreviewabilityResult.Failed(
                view,
                typeof(TypeLoadException).FullName!,
                $"The AXAML class '{view.ClassName}' could not be resolved from the portable UI assemblies.");
        }

        try
        {
            object instance = Activator.CreateInstance(view.ViewType)
                ?? throw new InvalidOperationException($"Activator returned null for '{view.ClassName}'.");
            if (instance is not Control control)
            {
                throw new InvalidOperationException(
                    $"The AXAML class '{view.ClassName}' is not an Avalonia control.");
            }

            if (control is Window window)
            {
                // FormStatus follows the original by replacing the app icon with operation-state badges.
                if (window is not FormStatus && !ReferenceEquals(window.Icon, Images.ApplicationIcon))
                {
                    throw new InvalidOperationException(
                        $"The AXAML window '{view.ClassName}' does not use the Git Extensions application icon.");
                }

                window.Close();
            }

            if (control is IDisposable disposable)
            {
                disposable.Dispose();
            }

            return PreviewabilityResult.Passed(view);
        }
        catch (Exception exception)
        {
            Exception root = Unwrap(exception);
            return PreviewabilityResult.Failed(
                view,
                root.GetType().FullName ?? root.GetType().Name,
                Normalize(root.Message));
        }
    }

    private static PreviewabilityResult RenderPreview(ViewDescriptor view, Action<Window, Control>? inspect = null)
    {
        try
        {
            return RenderView(view, inspect);
        }
        catch (Exception exception)
        {
            Exception root = Unwrap(exception);
            return PreviewabilityResult.Failed(view, root.GetType().Name, root.Message);
        }
    }

    private static PreviewabilityResult RenderView(ViewDescriptor view, Action<Window, Control>? inspect)
    {
        Type viewType = view.ViewType ?? throw new TypeLoadException($"Could not resolve {view.ClassName}.");
        Control control = view.Create?.Invoke() ?? (Control)(Activator.CreateInstance(viewType)
            ?? throw new InvalidOperationException($"Could not construct {view.ClassName}."));
        using IDisposable? disposable = control as IDisposable;
        if (inspect is not null)
        {
            SupplyAuditCommands(control);
        }

        Control? content = control;
        if (control is Window window)
        {
            content = window.Content as Control;
            window.Content = null;
        }

        if (view.Create is not null && control is MenuItem item)
        {
            content = new Menu { Items = { item } };
        }

        if (control is GitUI.ConsoleEmulation.PlainText.PlainTextConsoleCommandRunner runner)
        {
            // Match the output panel in FormStatus and render text in the actual redirected editor.
            Panel panel = new() { Children = { runner } };
            panel.Classes.Add("gitextensions-process-output");
            ((AvaloniaEdit.TextEditor)runner.Content!).Text = "git status";
            content = panel;
        }

        if (content is null)
        {
            return PreviewabilityResult.Empty(view, "The window has no control content.");
        }

        if (inspect is not null)
        {
            DashboardTests.PopulatePreview(content);
            if (content is BugReporter.ExceptionDetails details)
            {
                BugReporter.Serialization.SerializableException error = new(new InvalidOperationException("Preview", new ArgumentException("Nested exception")));
                string argument = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(error.ToXmlString()));
                MethodInfo decode = typeof(BugReporter.Program).GetMethod("Base64Decode", BindingFlags.Static | BindingFlags.NonPublic)!;
                string xml = (string)decode.Invoke(null, [argument])!;
                details.Initialize(BugReporter.Serialization.SerializableException.FromXmlString(xml));
            }

            if (content is GitUI.Blame.BlameControl blame)
            {
                GitUI.Editor.FileViewerInternal author = blame.BlameAuthor.GetLogicalDescendants().OfType<GitUI.Editor.FileViewerInternal>().Single();
                author.TextEditor.Text = "Author";
                author.ShowGutterAvatars = true;
                author.SetGitBlameGutter([new GitUI.Editor.GitBlameEntry { AgeBucketColor = System.Drawing.Color.Green }]);
            }

            if (content is GitExtensions.Plugins.GitStatistics.PieChart.PieChartControl chart)
            {
                chart.ToolTips = ["First", "Second"];
                chart.SetValues([3, 1]);
                chart.SetSliceRelativeHeight(0.2f);
                chart.SetEdgeColorType(GitExtensions.Plugins.GitStatistics.PieChart.EdgeColorType.DarkerThanSurface);
            }
        }

        // The designer renders a window's client content without opening the real dialog.
        Window host = new()
        {
            Background = Brushes.Transparent,
            Content = content,
            Width = PreviewDimension(Design.GetWidth(control), control.Width, 640),
            Height = PreviewDimension(Design.GetHeight(control), control.Height, 480),
        };
        try
        {
            host.Show();
            using IDisposable? columns = inspect is null ? null : PopulateRevisionPreview(content);

            Dispatcher.UIThread.RunJobs();
            using WriteableBitmap frame = host.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The headless compositor returned no frame.");
            inspect?.Invoke(host, content);
            return HasPaintedContent(frame)
                ? PreviewabilityResult.Passed(view)
                : PreviewabilityResult.Empty(view, "The client frame contains only one color.");
        }
        finally
        {
            host.Content = null;
            host.Close();
        }
    }

    private static double PreviewDimension(double design, double actual, double fallback)
    {
        if (double.IsFinite(design) && design > 0)
        {
            return design;
        }

        return double.IsFinite(actual) && actual > 0 ? actual : fallback;
    }

    private static bool HasPaintedContent(WriteableBitmap frame)
    {
        using ILockedFramebuffer pixels = frame.Lock();
        int pixelLength = pixels.Format.BitsPerPixel / 8;
        int rowLength = pixels.Size.Width * pixelLength;
        byte[] first = new byte[rowLength];
        byte[] row = new byte[rowLength];
        Marshal.Copy(pixels.Address, first, 0, first.Length);
        for (int x = pixelLength; x < first.Length; x += pixelLength)
        {
            if (!first.AsSpan(x, pixelLength).SequenceEqual(first.AsSpan(0, pixelLength)))
            {
                return true;
            }
        }

        for (int y = 1; y < pixels.Size.Height; y++)
        {
            Marshal.Copy(pixels.Address + (y * pixels.RowBytes), row, 0, row.Length);
            if (!row.AsSpan().SequenceEqual(first))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<ViewDescriptor> GetViewDescriptors(
        bool includeAllProjects = false,
        [CallerFilePath] string thisFilePath = "")
    {
        string repositoryRoot = FindRepositoryRoot(thisFilePath);
        IReadOnlyList<Assembly> assemblies = LoadPortableViewAssemblies();
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        List<ViewDescriptor> views = [];
        foreach (string path in GetAxamlPaths(repositoryRoot, includeAllProjects))
        {
            XDocument document = XDocument.Load(path, LoadOptions.None);
            string? className = document.Root?.Attribute(xaml + "Class")?.Value;
            if (string.IsNullOrWhiteSpace(className) || document.Root?.Name.LocalName == "Application")
            {
                continue;
            }

            Type? viewType = assemblies
                .Select(assembly => assembly.GetType(className, throwOnError: false))
                .FirstOrDefault(type => type is not null);
            views.Add(new ViewDescriptor(
                Normalize(Path.GetRelativePath(repositoryRoot, path)),
                className,
                viewType));
        }

        return views;
    }

    private static IEnumerable<FieldInfo> GetProductInstanceFields(Type type)
    {
        for (Type? current = type; current is not null && current.Assembly == type.Assembly; current = current.BaseType)
        {
            foreach (FieldInfo field in current.GetFields(
                         BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                yield return field;
            }
        }
    }

    private static IEnumerable<string> GetAxamlPaths(string repositoryRoot, bool includeAllProjects = false)
    {
        string[] sourceRoots =
        [
            includeAllProjects ? Path.Combine(repositoryRoot, "src", "app")
                : Path.Combine(repositoryRoot, "src", "app", "GitUI.Avalonia"),
            Path.Combine(repositoryRoot, "src", "plugins"),
        ];
        return sourceRoots
            .SelectMany(root => Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal);
    }

    private static IReadOnlyList<Assembly> LoadPortableViewAssemblies()
    {
        string[] assemblyPaths = Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll")
            .Where(path =>
            {
                string name = Path.GetFileNameWithoutExtension(path);
                return name == "GitUI.Avalonia"
                       || name == "GitExtensions.Avalonia"
                       || name.StartsWith("GitExtensions.Plugins.", StringComparison.Ordinal);
            })
            .Order(StringComparer.Ordinal)
            .ToArray();
        return assemblyPaths
            .Select(path => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path)))
            .ToArray();
    }

    private static void WriteEvidence(IReadOnlyList<PreviewabilityResult> results)
    {
        string? outputPath = Environment.GetEnvironmentVariable(EvidencePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        string fullPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        PreviewabilityReport report = new()
        {
            SchemaVersion = 1,
            Summary = new PreviewabilitySummary
            {
                ViewCount = results.Count,
                PassedCount = results.Count(result => result.Status == "passed"),
                FailedCount = results.Count(result => result.Status == "failed"),
            },
            Views = results,
        };
        File.WriteAllText(
            fullPath,
            JsonSerializer.Serialize(
                report,
                new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true,
                }) + Environment.NewLine);
    }

    private static Exception Unwrap(Exception exception)
    {
        while (exception is TargetInvocationException { InnerException: not null }
               or TypeInitializationException { InnerException: not null })
        {
            exception = exception.InnerException;
        }

        return exception;
    }

    private static void SetDesignMode(bool value)
    {
        PropertyInfo property = typeof(Design).GetProperty(
            nameof(Design.IsDesignMode),
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("Avalonia's design-mode property could not be resolved.");
        property.SetValue(null, value);
    }

    private static string FindRepositoryRoot(
        [CallerFilePath] string startPath = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(startPath)!);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "GitExtensions.Avalonia.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find the repository root from '{startPath}'.");
    }

    private static string Normalize(string value) =>
        value.Replace('\\', '/');

    private sealed record ViewDescriptor(
        string Path,
        string ClassName,
        Type? ViewType,
        Func<Control>? Create = null);

    private sealed class DesignPreviewApplication : Application
    {
        public override void Initialize()
        {
            Styles.Add(new FluentTheme());
            Uri root = new("avares://GitExtensions.Avalonia/App.axaml");
            foreach (string path in new[]
            {
                "avares://Iciclecreek.Avalonia.Terminal/Themes/Generic.axaml",
                "avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml",
                "avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml",
                "avares://GitUI.Avalonia/Styles/GitExtensionsVisualParity.axaml",
            })
            {
                Styles.Add(new StyleInclude(root) { Source = new Uri(path) });
            }
        }
    }

    private sealed class DesignPreviewProxy : IWebProxy
    {
        public ICredentials? Credentials { get; set; }

        public Uri GetProxy(Uri destination) => throw new InvalidOperationException("A design view requested network access.");

        public bool IsBypassed(Uri host) => false;
    }

    private sealed record PreviewabilityReport
    {
        public required int SchemaVersion { get; init; }

        public required PreviewabilitySummary Summary { get; init; }

        public required IReadOnlyList<PreviewabilityResult> Views { get; init; }
    }

    private sealed record PreviewabilitySummary
    {
        public required int ViewCount { get; init; }

        public required int PassedCount { get; init; }

        public required int FailedCount { get; init; }
    }

    private sealed record PreviewabilityResult
    {
        public required string Path { get; init; }

        public required string ClassName { get; init; }

        public required string Assembly { get; init; }

        public required string Status { get; init; }

        public string? ErrorType { get; init; }

        public string? ErrorMessage { get; init; }

        public static PreviewabilityResult Passed(ViewDescriptor view) =>
            new()
            {
                Path = view.Path,
                ClassName = view.ClassName,
                Assembly = view.ViewType!.Assembly.GetName().Name!,
                Status = "passed",
            };

        public static PreviewabilityResult Failed(
            ViewDescriptor view,
            string errorType,
            string errorMessage) =>
            new()
            {
                Path = view.Path,
                ClassName = view.ClassName,
                Assembly = view.ViewType?.Assembly.GetName().Name ?? "",
                Status = "failed",
                ErrorType = errorType,
                ErrorMessage = errorMessage,
            };

        public static PreviewabilityResult Empty(ViewDescriptor view, string reason) =>
            Passed(view) with { Status = "empty", ErrorMessage = reason };
    }
}
