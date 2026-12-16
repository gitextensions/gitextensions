using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using CommonTestUtils;
using GitExtensions.Platform.Host;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FlatpakHostEnvironmentTests
{
    private readonly List<ProcessStartInfo> _queries = [];
    private readonly Queue<HostQueryResult> _results = [];
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);

    [SetUp]
    public void SetUp()
    {
        _queries.Clear();
        _results.Clear();
        _variables.Clear();
    }

    [Test]
    public async Task LocateAsync_should_ask_the_host_shell_through_flatpak_spawn()
    {
        _results.Enqueue(new HostQueryResult(0, "/usr/bin/meld\n", string.Empty));

        HostProgram? program = await CreateHost().LocateAsync("meld");

        program.Should().Be(new HostProgram("/usr/bin/meld"));
        _queries.Should().ContainSingle();
        _queries[0].FileName.Should().Be("/usr/bin/flatpak-spawn");
        _queries[0].ArgumentList.Should().Equal(
            "--host", "--watch-bus", "/bin/sh", "-c", "command -v \"$1\" || exit 44", "gitextensions-tool-lookup", "meld");
    }

    [Test]
    public async Task LocateAsync_should_return_null_when_the_host_has_no_such_program()
    {
        _results.Enqueue(new HostQueryResult(44, string.Empty, string.Empty));

        (await CreateHost().LocateAsync("meld")).Should().BeNull();
        _queries.Should().ContainSingle();
    }

    [Test]
    public async Task LocateAsync_should_offer_the_first_installed_host_Flatpak_application()
    {
        _results.Enqueue(new HostQueryResult(44, string.Empty, string.Empty));
        _results.Enqueue(new HostQueryResult(0, "/usr/bin/flatpak\0org.gnome.Meld\ncom.visualstudio.code\n", string.Empty));

        HostProgram? program = await CreateHost().LocateAsync("meld", ["org.example.Missing", "org.gnome.Meld"]);

        program.Should().Be(new HostProgram("/usr/bin/flatpak", ["run", "org.gnome.Meld"]));
        _queries.Should().HaveCount(2);
        _queries[1].ArgumentList.Should().Equal(
            "--host", "--watch-bus", "/bin/sh", "-c",
            "flatpak=$(command -v flatpak) || exit 0; printf '%s\\0' \"$flatpak\"; \"$flatpak\" list --app --columns=application",
            "gitextensions-installed-host-apps");
    }

    [TestCase(0, "")]
    [TestCase(0, "org.gnome.Meld\n")]
    [TestCase(1, "/usr/bin/flatpak\0org.gnome.Meld\n")]
    [TestCase(0, "/usr/bin/flatpak\0org.example.Other\n")]
    public async Task LocateAsync_should_return_null_without_a_matching_host_Flatpak_application(int exitCode, string output)
    {
        _results.Enqueue(new HostQueryResult(44, string.Empty, string.Empty));
        _results.Enqueue(new HostQueryResult(exitCode, output, "error"));

        (await CreateHost().LocateAsync("meld", ["org.gnome.Meld"])).Should().BeNull();
    }

    [Test]
    public async Task LocateAsync_should_report_an_unavailable_host()
    {
        _results.Enqueue(new HostQueryResult(1, string.Empty, "Portal call failed: org.freedesktop.DBus.Error.ServiceUnknown"));
        FlatpakHostEnvironment notStarting = new(_variables.GetValueOrDefault, (_, _) => throw new Win32Exception(2, "No such file"), "/usr/bin/flatpak-spawn");

        Func<Task> denied = () => CreateHost().LocateAsync("meld");
        Func<Task> missing = () => notStarting.LocateAsync("meld");

        (await denied.Should().ThrowAsync<HostUnavailableException>()).WithMessage("*not available in this Flatpak installation*ServiceUnknown*");
        (await missing.Should().ThrowAsync<HostUnavailableException>()).WithMessage("*No such file*");
    }

    [Test]
    public void CreateStartInfo_should_run_the_program_on_the_host_with_its_directory_and_environment()
    {
        ProcessStartInfo startInfo = CreateHost().CreateStartInfo(
            new HostProgram("/usr/bin/flatpak", ["run", "org.gnome.Meld"]),
            ["--diff", "a b"],
            "/home/user/repo/./src/..",
            new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0", ["EMPTY"] = string.Empty });

        startInfo.FileName.Should().Be("/usr/bin/flatpak-spawn");
        startInfo.UseShellExecute.Should().BeFalse();
        startInfo.WorkingDirectory.Should().BeEmpty();
        startInfo.ArgumentList.Should().Equal(
            "--host", "--watch-bus", "--directory=/home/user/repo", "--env=GIT_TERMINAL_PROMPT=0", "--env=EMPTY=",
            "/usr/bin/flatpak", "run", "org.gnome.Meld", "--diff", "a b");
    }

    [Test]
    public void CreateStartInfo_should_refuse_what_the_host_cannot_receive()
    {
        FlatpakHostEnvironment host = CreateHost();
        HostProgram program = new("/usr/bin/meld");

        Action sandboxDirectory = () => host.CreateStartInfo(program, [], "/tmp/repo");
        Action badName = () => host.CreateStartInfo(program, [], environment: new Dictionary<string, string> { ["A=B"] = "C" });

        sandboxDirectory.Should().Throw<ArgumentException>().WithMessage("*/tmp/repo*");
        badName.Should().Throw<ArgumentException>().WithMessage("*'A=B'*");
    }

    [TestCase("/home/user/repo/file.txt", "/home/user/repo/file.txt")]
    [TestCase("/home/user/.var/app/com.github.gitextensions.GitExtensions.Avalonia/cache/x", "/home/user/.var/app/com.github.gitextensions.GitExtensions.Avalonia/cache/x")]
    [TestCase("/media/usb//repo/", "/media/usb/repo")]
    [TestCase("/var/home/user/repo", "/var/home/user/repo")]
    [TestCase("/run/host/usr/share/meld", "/usr/share/meld")]
    [TestCase("/run/host/etc", "/etc")]
    [TestCase("/app/bin/git", null)]
    [TestCase("/usr/bin/git", null)]
    [TestCase("/tmp/patch.diff", null)]
    [TestCase("/var/tmp/x", null)]
    [TestCase("/run/user/1000/doc/1a2b3c/file.txt", null)]
    [TestCase("/run/host/fonts/x.ttf", null)]
    [TestCase("/home/user/../../tmp/x", null)]
    [TestCase("/apple/file", "/apple/file")]
    public void HostPath_should_translate_sandbox_paths(string path, string? expected)
    {
        CreateHost().HostPath(path).Should().Be(expected);
    }

    [Test]
    public void HostPath_should_require_an_absolute_path()
    {
        Action relative = () => CreateHost().HostPath("repo/file.txt");

        relative.Should().Throw<ArgumentException>();
    }

    [Test]
    public void ShareFile_should_return_host_visible_paths_without_copying()
    {
        _variables["XDG_CACHE_HOME"] = "/nonexistent-cache";

        CreateHost().ShareFile("/home/user/repo/file.txt").Should().Be("/home/user/repo/file.txt");
    }

    [Test]
    public void ShareFile_should_report_missing_shared_storage()
    {
        Action noCache = () => CreateHost().ShareFile("/tmp/patch.diff");

        noCache.Should().Throw<HostUnavailableException>().WithMessage("*cache directory*");
    }

    [Test]
    [NUnit.Framework.Platform(Exclude = "Win", Reason = "Flatpak sandbox paths are POSIX paths.")]
    [UnsupportedOSPlatform("windows")]
    public void ShareFile_should_copy_a_sandbox_only_file_into_private_shared_storage()
    {
        // The application uses a host-visible TMPDIR. Exercise the sandbox-private mount explicitly.
        string root = Path.Combine("/tmp", "GitExtensions.FlatpakShare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Combine(root, "patch.diff");
            File.WriteAllText(source, "contents");
            _variables["XDG_CACHE_HOME"] = Path.Combine(root, "cache") + "/";
            CreateHost().HostPath(source).Should().BeNull("the test file must live in the sandbox's private /tmp");

            string shared = CreateHost().ShareFile(source);

            Path.GetFileName(shared).Should().Be("patch.diff");
            Path.GetDirectoryName(Path.GetDirectoryName(shared)).Should().Be(Path.Combine(root, "cache", "GitExtensions", "SharedFiles"));
            File.ReadAllText(shared).Should().Be("contents");
            File.GetUnixFileMode(Path.GetDirectoryName(shared)!).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            CreateHost().ShareFile(source).Should().NotBe(shared);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Test]
    public void Launch_should_report_a_missing_host_launcher()
    {
        FlatpakHostEnvironment host = new(_variables.GetValueOrDefault, Query, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "flatpak-spawn"));

        Action launch = () => host.Launch(new HostProgram("/usr/bin/meld"), []);

        launch.Should().Throw<HostUnavailableException>().WithInnerException<Win32Exception>();
    }

    private FlatpakHostEnvironment CreateHost()
        => new(_variables.GetValueOrDefault, Query, "/usr/bin/flatpak-spawn");

    private Task<HostQueryResult> Query(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        _queries.Add(startInfo);
        return Task.FromResult(_results.Dequeue());
    }
}
