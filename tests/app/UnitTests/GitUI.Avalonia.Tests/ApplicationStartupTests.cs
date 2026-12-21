using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommonTestUtils;
using GitCommands;
using GitExtensions;
using GitExtensions.Compat;
using GitExtensions.Platform.Desktop;
using GitUI.Compat;
using GitUI.NBugReports;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ApplicationStartupTests
{
    internal static Func<string[], string?> GetWorkingDir { get; } =
        typeof(Program).GetMethod("GetWorkingDir", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .CreateDelegate<Func<string[], string?>>();

    [Test]
    public void Entry_point_should_supply_the_original_STA_apartment_for_the_Windows_clipboard()
    {
        typeof(Program).Assembly.EntryPoint.Should().NotBeNull();
        typeof(Program).Assembly.EntryPoint!.IsDefined(typeof(STAThreadAttribute), inherit: false)
            .Should().BeTrue("the CLR uses the compiled entry point, not an async Main method's attributes, to initialize Windows OLE");
    }

    [TestCase("wayland-0", ":0", null, true, "Wayland", null)]
    [TestCase("wayland-0", ":0", "Compositor too old.", true, "X11", "Compositor too old. Using X11 instead.")]
    [TestCase("wayland-0", ":0", "Compositor too old.", false, "Unavailable", "Compositor too old. The X11 display could not be opened.")]
    [TestCase("wayland-0", null, "Compositor too old.", false, "Unavailable", "Compositor too old. DISPLAY is unset.")]
    [TestCase(null, ":0", null, true, "X11", null)]
    [TestCase("", null, null, false, "Unavailable", "WAYLAND_DISPLAY is unset. DISPLAY is unset.")]
    [Category("P0_6")]
    public void Linux_desktop_selection_should_use_only_a_usable_display(
        string? waylandDisplay,
        string? x11Display,
        string? waylandFailure,
        bool x11Available,
        string expectedBackend,
        string? expectedDiagnostic)
    {
        (LinuxDesktopBackend.Backend backend, string? diagnostic) = LinuxDesktopBackend.Select(
            waylandDisplay,
            x11Display,
            _ => waylandFailure,
            _ => waylandFailure is null && !string.IsNullOrWhiteSpace(waylandDisplay)
                ? throw new AssertionException("A capable Wayland display should be used before attempting X11.")
                : x11Available);

        backend.ToString().Should().Be(expectedBackend);
        diagnostic.Should().Be(expectedDiagnostic);
    }

    [TestCase("Compositor too old.", null, "Compositor too old. DISPLAY is unset. Start with X11 using flatpak run --nosocket=wayland org.example.App")]
    [TestCase(null, null, "WAYLAND_DISPLAY is unset. DISPLAY is unset.")]
    [TestCase("Compositor too old.", ":0", "Compositor too old. The X11 display could not be opened.")]
    [Category("P0_6")]
    public void Linux_desktop_selection_inside_Flatpak_should_name_the_X11_command_only_when_Wayland_hid_X11(
        string? waylandFailure,
        string? x11Display,
        string expectedDiagnostic)
    {
        (LinuxDesktopBackend.Backend backend, string? diagnostic) = LinuxDesktopBackend.Select(
            waylandFailure is null ? null : "wayland-0",
            x11Display,
            _ => waylandFailure,
            _ => false,
            "org.example.App");

        backend.Should().Be(LinuxDesktopBackend.Backend.Unavailable);
        diagnostic.Should().Be(expectedDiagnostic);
    }

    [Test]
    public void Wayland_startup_should_bind_both_modal_key_repeat_accessors()
    {
        AvaloniaModalInput.InitializeWaylandBindings().Should().BeTrue(
            "the startup probe must bind both private methods in the packaged Avalonia.Wayland assembly");
    }

    [Test]
    public void GetWorkingDir_should_resolve_compare_from_the_current_directory()
    {
        using GitModuleTestHelper current = new("compare-current");
        using GitModuleTestHelper other = new("compare-argument");
        string previousDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = current.Module.WorkingDir;

            string? workingDir = GetWorkingDir(["ge", "compare", other.Module.WorkingDir, "HEAD"]);

            workingDir.Should().NotBeNull();
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDir!))
                .Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(current.Module.WorkingDir)));
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }

    [Test]
    public void GetWorkingDir_should_find_the_repository_for_a_nested_file_argument()
    {
        using GitModuleTestHelper repository = new("file-argument");
        string directory = Directory.CreateDirectory(Path.Join(repository.Module.WorkingDir, "nested path")).FullName;
        string file = Path.Join(directory, "message.txt");
        File.WriteAllText(file, "message");

        string? resolved = GetWorkingDir(["ge", "fileeditor", file]);

        resolved.Should().Be(Path.GetFullPath(repository.Module.WorkingDir));
        Path.EndsInDirectorySeparator(resolved!).Should().BeTrue();
    }

    [Test]
    public void GetWorkingDir_should_apply_the_trailing_quote_workaround_only_on_windows()
    {
        bool windows = OperatingSystem.IsWindows();
        using GitModuleTestHelper repository = new(windows ? "quoted-argument" : "quoted-argument\"");
        string workingDirectory = Path.TrimEndingDirectorySeparator(repository.Module.WorkingDir);
        string argument = windows ? workingDirectory + '"' : workingDirectory;

        string? resolved = GetWorkingDir(["ge", "browse", argument]);
        resolved.Should().NotBeNull();
        Path.TrimEndingDirectorySeparator(resolved!).Should().Be(workingDirectory);
    }

    [Platform("Linux")]
    [TestCase(false)]
    [TestCase(true)]
    public void GetWorkingDir_should_preserve_a_literal_repository_path_with_trailing_whitespace(bool restoreRecent)
    {
        using GitModuleTestHelper root = new("startup-path-root");
        root.Module.GitExecutable.RunCommand("init --quiet candidate").Should().BeTrue();
        root.Module.GitExecutable.RunCommand("init --quiet \"candidate \"").Should().BeTrue();
        string literal = Path.Combine(root.Module.WorkingDir, "candidate ");
        Directory.Exists(Path.Combine(literal, ".git")).Should().BeTrue();
        using AppSettingsTestScope settings = new();
        AppSettings.StartWithRecentWorkingDir.Value = true;
        AppSettings.RecentWorkingDir.Value = literal;

        string? resolved = GetWorkingDir(restoreRecent ? ["ge"] : ["ge", "browse", literal]);

        resolved.Should().NotBeNull();
        Path.TrimEndingDirectorySeparator(resolved!).Should().Be(literal);
        Path.EndsInDirectorySeparator(resolved!).Should().BeTrue();
    }

    [TestCase("dotnet", true)]
    [TestCase("dotnet.exe", true)]
    [TestCase("GitExtensions.Avalonia", false)]
    public void Application_launch_should_preserve_the_raw_browse_arguments_and_managed_entry(string name, bool managed)
    {
        string executable = Path.Combine("host directory", name);
        string entry = Path.Combine("application directory", "GitExtensions.Avalonia.dll");
        const string raw = "browse -commit=a123,b456 \"some directory\"";
        GitExtensions.Platform.Host.ApplicationLaunch launch = GitExtensions.Platform.Host.ApplicationLaunch.Describe(executable, entry);
        launch.WithArguments(raw).Command.Should().Be(executable);
        launch.WithArguments(raw).Arguments.Should().Be(managed ? $"\"{entry}\" {raw}" : raw);
        launch.WithArguments("").Arguments.Should().Be(managed ? $"\"{entry}\"" : "");
        launch.CreateStartInfo(["openrepo", "some directory"]).ArgumentList.Should()
            .Equal(managed ? new[] { entry, "openrepo", "some directory" } : ["openrepo", "some directory"]);
    }

    [Test]
    public void GetGitExtensionsFullPath_should_accept_the_Avalonia_entry_point()
    {
        AppSettings.TestAccessor accessor = AppSettings.GetTestAccessor();
        string originalPath = accessor.ApplicationExecutablePath;
        string avaloniaPath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GitExtensions.Avalonia.exe");

        try
        {
            accessor.ApplicationExecutablePath = avaloniaPath;

            AppSettings.GetGitExtensionsFullPath().Should().Be(avaloniaPath);
            GitExtensions.Platform.Host.ApplicationProcess.ForScript.Executable.Should()
                .Be(OperatingSystem.IsWindows() ? avaloniaPath : Environment.ProcessPath);
            GitExtensions.Platform.Host.ApplicationProcess.Current.WithArguments("browse").Command.Should().Be(Environment.ProcessPath);
            GitExtensions.Platform.Host.ApplicationProcess.CreateStartInfo("--bugreport", "payload").FileName.Should().Be(Environment.ProcessPath);
        }
        finally
        {
            accessor.ApplicationExecutablePath = originalPath;
        }
    }

    [AvaloniaTest]
    public void Dispatcher_should_keep_the_window_usable_after_the_user_ignores_a_UI_exception()
    {
        const string failure = "Recoverable dispatcher failure";
        Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> previousPresenter = GitExtensionsTests.BugReportTestSupport.TaskDialogPresenter;
        int reports = 0;
        GitExtensionsTests.BugReportTestSupport.TaskDialogPresenter = (_, page) =>
        {
            reports++;
            page.Heading.Should().Be(failure);
            TaskDialogButton ignore = page.Buttons.Single(button => button.Text == GitUI.TranslatedStrings.ButtonIgnore);
            ignore.PerformClick();
            return ignore;
        };
        Button button = new() { Content = "Throw" };
        Window window = new() { Content = button };
        button.Click += (_, _) => throw new InvalidOperationException(failure);
        bool continued = false;
        try
        {
            window.Show();
            Dispatcher.UIThread.Post(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Dispatcher.UIThread.Post(() => continued = true);
            Action dispatch = () => Dispatcher.UIThread.RunJobs();

            dispatch.Should().NotThrow();

            reports.Should().Be(1);
            continued.Should().BeTrue();
            window.IsVisible.Should().BeTrue();
            window.Title = "Still usable";
            window.Title.Should().Be("Still usable");
        }
        finally
        {
            window.Close();
            GitExtensionsTests.BugReportTestSupport.TaskDialogPresenter = previousPresenter;
        }
    }

    [AvaloniaTest]
    public void Dispatcher_should_fail_a_headless_test_when_an_unexpected_UI_error_is_reported()
    {
        const string failure = "Unexpected dispatcher failure";
        Button button = new() { Content = "Throw" };
        Window window = new() { Content = button };
        button.Click += (_, _) => throw new InvalidOperationException(failure);
        try
        {
            window.Show();
            Dispatcher.UIThread.Post(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Action dispatch = () => Dispatcher.UIThread.RunJobs();

            dispatch.Should().Throw<AssertionException>().WithMessage($"Unhandled UI error:*{failure}*");
        }
        finally
        {
            window.Close();
        }
    }
}
