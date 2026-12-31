using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.NUnit;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using GitExtensions.Platform.Desktop;
using GitExtensions.Shims.WinForms;
using GitUI.Compat;
using NSubstitute;

namespace GitUI.Avalonia.Tests;

[TestFixture]
public sealed class PortalShellTests
{
    [TestCase(OsShellLaunchKind.Open, "/tmp/file.txt")]
    [TestCase(OsShellLaunchKind.OpenAs, "/tmp/file.txt")]
    [TestCase(OsShellLaunchKind.OpenDirectory, "/tmp/folder")]
    [TestCase(OsShellLaunchKind.ShowInDirectory, "/tmp/folder/file.txt")]
    [TestCase(OsShellLaunchKind.OpenUri, "https://example.com")]
    public async Task Linux_launches_route_to_xdg_desktop_portal(OsShellLaunchKind kind, string target)
    {
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
        portal.TryLaunchAsync(target, kind).Returns(true);
        AvaloniaOsShell shell = new(desktop, portal, () => true);

        bool launched = await shell.TryLaunchAsync(target, kind);

        launched.Should().BeTrue();
        await portal.Received(1).TryLaunchAsync(target, kind);
    }

    [AvaloniaTest]
    public async Task Framework_launch_should_distinguish_absolute_uris_files_and_directories()
    {
        string file = typeof(PortalShellTests).Assembly.Location;
        string directory = Path.GetDirectoryName(file)!;
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        ILauncher launcher = Substitute.For<ILauncher>();
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile document = Substitute.For<IStorageFile>();
        IStorageFolder folder = Substitute.For<IStorageFolder>();
        storage.TryGetFileFromPathAsync(new Uri(file)).Returns(document);
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(uri => Path.TrimEndingDirectorySeparator(uri.LocalPath) == directory)).Returns(folder);
        IWindowImpl platform = Substitute.For<IWindowImpl>();
        platform.TryGetFeature(typeof(ILauncher)).Returns(launcher);
        platform.TryGetFeature(typeof(IStorageProvider)).Returns(storage);
        Window window = new();
        // Keep the headless renderer and exchange only the platform features queried by the launcher.
        System.Reflection.PropertyInfo implementation = typeof(TopLevel).GetProperty("PlatformImpl")!;
        object? previous = implementation.GetValue(window);
        desktop.MainWindow.Returns(window);
        AvaloniaOsShell shell = new(desktop, Substitute.For<IXdgDesktopPortal>(), () => false);
        const string url = "https://example.invalid/help";
        launcher.LaunchUriAsync(new Uri(url)).Returns(true);
        launcher.LaunchFileAsync(document).Returns(true);
        launcher.LaunchFileAsync(folder).Returns(true);
        try
        {
            implementation.SetValue(window, platform);
            (await shell.TryLaunchAsync("relative", OsShellLaunchKind.OpenUri)).Should().BeFalse();
            (await shell.TryLaunchAsync(url, OsShellLaunchKind.OpenUri)).Should().BeTrue();
            (await shell.TryLaunchAsync(file, OsShellLaunchKind.Open)).Should().BeTrue();
            (await shell.TryLaunchAsync(directory, OsShellLaunchKind.Open)).Should().BeTrue();

            await launcher.Received(1).LaunchUriAsync(new Uri(url));
            await launcher.Received(1).LaunchFileAsync(document);
            await launcher.Received(1).LaunchFileAsync(folder);
        }
        finally
        {
            implementation.SetValue(window, previous);
            window.Close();
        }
    }

    [Test]
    public async Task Missing_portal_is_reported_as_failed_launch()
    {
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
        portal.TryLaunchAsync(Arg.Any<string>(), Arg.Any<OsShellLaunchKind>()).Returns(false);
        AvaloniaOsShell shell = new(desktop, portal, () => true);

        bool launched = await shell.TryLaunchAsync("https://example.com", OsShellLaunchKind.OpenUri);

        launched.Should().BeFalse();
    }

    [TestCase(0u, true)]
    [TestCase(1u, true)]
    [TestCase(2u, false)]
    public void Portal_response_distinguishes_dismissal_from_failure(uint response, bool handled)
    {
        XdgDesktopPortal.IsHandledResponse(response).Should().Be(handled);
    }

    [Test]
    public void Every_product_picker_call_should_use_the_shared_modal_scope()
    {
        string repositoryRoot = FindRepositoryRoot();
        string[] sourceRoots =
        [
            Path.Combine(repositoryRoot, "src", "app", "GitUI.Avalonia"),
            Path.Combine(repositoryRoot, "src", "app", "GitExtensions.Avalonia"),
            Path.Combine(repositoryRoot, "src", "plugins"),
        ];
        string[] pickerMethods =
        [
            "OpenFilePickerAsync",
            "OpenFolderPickerAsync",
            "SaveFilePickerAsync",
            "PickPath",
            "PickPathAsync",
            "PickPathsAsync",
        ];
        List<string> pickerCalls = [];
        List<string> unguardedCalls = [];

        foreach (string sourceRoot in sourceRoots)
        {
            foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
                         .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                             && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                             && !path.EndsWith($"{Path.DirectorySeparatorChar}NativePicker.cs", StringComparison.Ordinal)))
            {
                string[] lines = File.ReadAllLines(file);
                for (int index = 0; index < lines.Length; index++)
                {
                    if (!pickerMethods.Any(method => lines[index].Contains($"{method}(", StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    string relativePath = Path.GetRelativePath(repositoryRoot, file);
                    string location = $"{relativePath}:{index + 1}";
                    pickerCalls.Add(location);
                    bool guarded = lines[index].Contains("NativePicker.", StringComparison.Ordinal);
                    if (!guarded)
                    {
                        unguardedCalls.Add(location);
                    }
                }
            }
        }

        pickerCalls.Should().NotBeEmpty();
        unguardedCalls.Should().BeEmpty();
    }

    private static string FindRepositoryRoot([CallerFilePath] string startPath = "")
    {
        DirectoryInfo? directory = new FileInfo(startPath).Directory;
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GitExtensions.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
