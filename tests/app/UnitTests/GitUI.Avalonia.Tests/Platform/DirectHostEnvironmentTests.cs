using System.ComponentModel;
using System.Diagnostics;
using CommonTestUtils;
using GitExtensions.Platform.Distribution;
using GitExtensions.Platform.Host;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DirectHostEnvironmentTests
{
    private readonly List<ProcessStartInfo> _queries = [];

    [SetUp]
    public void SetUp() => _queries.Clear();

    [Test]
    public async Task LocateAsync_should_find_a_real_executable_on_PATH()
    {
        string root = Path.Combine(Path.GetTempPath(), "GitExtensions.DirectHost-" + Guid.NewGuid().ToString("N"));
        string empty = Path.Combine(root, "empty");
        string bin = Path.Combine(root, "bin");
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(bin);
        try
        {
            string tool = Path.Combine(bin, OperatingSystem.IsWindows() ? "ge-tool.exe" : "ge-tool");
            File.WriteAllText(tool, string.Empty);
            string notExecutable = Path.Combine(empty, "ge-tool");
            File.WriteAllText(notExecutable, string.Empty);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(notExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            DirectHostEnvironment host = new(CurrentOs(), name => name == "PATH" ? empty + Path.PathSeparator + bin : null,
                isExecutable: path => File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0),
                Query);

            (await host.LocateAsync("ge-tool")).Should().Be(new HostProgram(tool));
            (await host.LocateAsync(tool)).Should().Be(new HostProgram(tool));
            (await host.LocateAsync("ge-missing")).Should().BeNull();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Test]
    public async Task LocateAsync_should_follow_PATH_order_and_PATHEXT_on_Windows()
    {
        HashSet<string> files = [@"C:\Tools\meld.cmd", @"C:\Program Files\Meld\meld.exe", @"C:\Tools\tool.ps1"];
        Dictionary<string, string> variables = new()
        {
            ["PATH"] = @"C:\Empty;""C:\Program Files\Meld\"";C:\Tools",
            ["PATHEXT"] = ".COM;.EXE;.CMD",
        };
        DirectHostEnvironment host = new(OperatingSystemFamily.Windows, variables.GetValueOrDefault, files.Contains, Query);

        (await host.LocateAsync("meld")).Should().Be(new HostProgram(@"C:\Program Files\Meld\meld.exe"));
        (await host.LocateAsync("meld.cmd")).Should().Be(new HostProgram(@"C:\Tools\meld.cmd"));
        (await host.LocateAsync("tool")).Should().BeNull();
        (await host.LocateAsync(@"C:\Tools\meld")).Should().Be(new HostProgram(@"C:\Tools\meld.cmd"));
    }

    [Test]
    public async Task LocateAsync_should_add_Homebrew_after_PATH_on_macOS_only()
    {
        HashSet<string> files = ["/opt/homebrew/bin/meld", "/usr/local/bin/gource", "/Users/me/bin/gource"];
        Dictionary<string, string> variables = new() { ["PATH"] = "/usr/bin:/Users/me/bin" };
        DirectHostEnvironment macOS = new(OperatingSystemFamily.MacOS, variables.GetValueOrDefault, files.Contains, Query);
        DirectHostEnvironment linux = new(OperatingSystemFamily.Linux, variables.GetValueOrDefault, files.Contains, Query);

        (await macOS.LocateAsync("meld")).Should().Be(new HostProgram("/opt/homebrew/bin/meld"));
        (await macOS.LocateAsync("gource")).Should().Be(new HostProgram("/Users/me/bin/gource"));
        (await linux.LocateAsync("meld")).Should().BeNull();
    }

    [Test]
    public async Task LocateAsync_should_offer_an_installed_Flatpak_application_on_Linux()
    {
        HashSet<string> files = ["/usr/bin/flatpak"];
        Dictionary<string, string> variables = new() { ["PATH"] = "/usr/local/bin:/usr/bin" };
        DirectHostEnvironment linux = new(OperatingSystemFamily.Linux, variables.GetValueOrDefault, files.Contains,
            QueryReturning(new HostQueryResult(0, "org.gnome.Meld\nio.github.Other\n", string.Empty)));

        HostProgram? program = await linux.LocateAsync("meld", ["org.example.Missing", "org.gnome.Meld"]);

        program.Should().Be(new HostProgram("/usr/bin/flatpak", ["run", "org.gnome.Meld"]));
        _queries.Should().ContainSingle();
        _queries[0].FileName.Should().Be("/usr/bin/flatpak");
        _queries[0].ArgumentList.Should().Equal("list", "--app", "--columns=application");
    }

    [Test]
    public async Task LocateAsync_should_not_find_a_Flatpak_application_when_flatpak_is_absent_or_fails()
    {
        Dictionary<string, string> variables = new() { ["PATH"] = "/usr/bin" };
        DirectHostEnvironment noFlatpak = new(OperatingSystemFamily.Linux, variables.GetValueOrDefault, _ => false, Query);
        DirectHostEnvironment failing = new(OperatingSystemFamily.Linux, variables.GetValueOrDefault, path => path == "/usr/bin/flatpak",
            QueryReturning(new HostQueryResult(1, "org.gnome.Meld\n", "error")));
        DirectHostEnvironment notStarting = new(OperatingSystemFamily.Linux, variables.GetValueOrDefault, path => path == "/usr/bin/flatpak",
            (_, _) => throw new Win32Exception(2));
        DirectHostEnvironment macOS = new(OperatingSystemFamily.MacOS, variables.GetValueOrDefault, path => path == "/usr/bin/flatpak", Query);

        (await noFlatpak.LocateAsync("meld", ["org.gnome.Meld"])).Should().BeNull();
        (await failing.LocateAsync("meld", ["org.gnome.Meld"])).Should().BeNull();
        (await notStarting.LocateAsync("meld", ["org.gnome.Meld"])).Should().BeNull();
        (await macOS.LocateAsync("meld", ["org.gnome.Meld"])).Should().BeNull();
        _queries.Should().ContainSingle("only the failing listing reaches flatpak");
    }

    [Test]
    public void CreateStartInfo_should_start_the_program_directly_with_its_prefix_arguments_and_environment()
    {
        DirectHostEnvironment host = new(OperatingSystemFamily.Linux);

        ProcessStartInfo startInfo = host.CreateStartInfo(
            new HostProgram("/usr/bin/flatpak", ["run", "org.gnome.Meld"]),
            ["--diff", "a b", "c"],
            "/home/user/repo",
            new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" });

        startInfo.FileName.Should().Be("/usr/bin/flatpak");
        startInfo.ArgumentList.Should().Equal("run", "org.gnome.Meld", "--diff", "a b", "c");
        startInfo.Arguments.Should().BeEmpty();
        startInfo.WorkingDirectory.Should().Be("/home/user/repo");
        startInfo.UseShellExecute.Should().BeFalse();
        startInfo.Environment["GIT_TERMINAL_PROMPT"].Should().Be("0");
    }

    [Test]
    public void HostPath_and_ShareFile_should_return_paths_unchanged()
    {
        DirectHostEnvironment host = new(CurrentOs());
        string path = Path.Combine(Path.GetTempPath(), "file.txt");

        host.HostPath(path).Should().Be(path);
        host.ShareFile(path).Should().Be(path);
        host.Bridge.Should().Be(HostBridge.Direct);
    }

    [Test]
    public async Task Launch_should_start_the_host_program()
    {
        DirectHostEnvironment host = new(CurrentOs());
        HostProgram? git = await host.LocateAsync("git");
        git.Should().NotBeNull();

        using Process process = host.Launch(git!, ["--version"], Path.GetTempPath());
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);

        process.ExitCode.Should().Be(0);
    }

    private static OperatingSystemFamily CurrentOs()
        => OperatingSystem.IsWindows() ? OperatingSystemFamily.Windows
            : OperatingSystem.IsMacOS() ? OperatingSystemFamily.MacOS
            : OperatingSystemFamily.Linux;

    private Task<HostQueryResult> Query(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        _queries.Add(startInfo);
        throw new AssertionException("No host query was expected.");
    }

    private HostQuery QueryReturning(HostQueryResult result)
        => (startInfo, _) =>
        {
            _queries.Add(startInfo);
            return Task.FromResult(result);
        };
}
