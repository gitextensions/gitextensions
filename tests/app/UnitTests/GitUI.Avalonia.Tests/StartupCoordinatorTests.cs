using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class StartupCoordinatorTests
{
    private static readonly Func<Func<bool>, bool> LocateMissingGit =
        typeof(GitExtensions.Program).GetMethod("LocateMissingGit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .CreateDelegate<Func<Func<bool>, bool>>();

    private bool _originalCheckSettings;
    private string _originalGitCommand = string.Empty;
    private string _originalRecentWorkingDir = string.Empty;
    private bool _originalStartWithRecentWorkingDir;

    [SetUp]
    public void SetUp()
    {
        _originalCheckSettings = AppSettings.CheckSettings;
        _originalGitCommand = AppSettings.GitCommandValue;
        _originalRecentWorkingDir = AppSettings.RecentWorkingDir ?? string.Empty;
        _originalStartWithRecentWorkingDir = AppSettings.StartWithRecentWorkingDir;
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.CheckSettings = _originalCheckSettings;
        AppSettings.GitCommandValue = _originalGitCommand;
        AppSettings.RecentWorkingDir = _originalRecentWorkingDir;
        AppSettings.StartWithRecentWorkingDir = _originalStartWithRecentWorkingDir;
    }

    [Test]
    public void Valid_startup_settings_should_skip_repairs_and_settings_dialog()
    {
        AppSettings.CheckSettings = true;
        List<string> calls = [];
        GitExtensions.StartupCoordinator coordinator = CreateCoordinator(
            calls,
            solveResults: [true],
            checkResults: [true]);

        bool result = coordinator.EnsurePrerequisites(CreateCommands(), ["app"]);

        result.Should().BeTrue();
        calls.Should().Equal("solve-git", "check");
    }

    [Test]
    public void Unresolved_startup_settings_should_try_repairs_then_open_the_checklist()
    {
        AppSettings.CheckSettings = true;
        List<string> calls = [];
        List<Type> openedPages = [];
        GitExtensions.StartupCoordinator coordinator = CreateCoordinator(
            calls,
            solveResults: [true, true],
            checkResults: [false, false],
            autoSolveResult: true,
            openedPages);

        bool result = coordinator.EnsurePrerequisites(CreateCommands(), ["app"]);

        result.Should().BeTrue();
        calls.Should().Equal("solve-git", "check", "auto-solve", "check", "settings", "solve-git");
        openedPages.Should().Equal(typeof(ChecklistSettingsPage));
    }

    [Test]
    public void Cancelling_git_location_without_a_valid_git_command_should_stop_startup()
    {
        AppSettings.CheckSettings = false;
        List<string> calls = [];
        List<Type> openedPages = [];
        GitExtensions.StartupCoordinator coordinator = CreateCoordinator(
            calls,
            solveResults: [false],
            checkResults: [],
            autoSolveResult: false,
            openedPages);

        bool result = coordinator.EnsurePrerequisites(CreateCommands(), ["app"]);

        result.Should().BeFalse();
        calls.Should().Equal("solve-git", "locate-git");
        openedPages.Should().BeEmpty();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Missing_git_should_offer_the_original_startup_actions(bool openInstructions)
    {
        System.Reflection.FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField(
            "_osShell", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        const string instructions = "https://github.com/gitextensions/gitextensions/wiki/Application-Dependencies#git";
        shell.TryLaunch(instructions, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        try
        {
            using UpstreamTaskDialogObserver observer = new(window =>
            {
                window.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Should().Contain(block => block.Text == ResourceManager.TranslatedStrings.GitExecutableNotFound);
                window.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.Classes.Contains("gitextensions-command-link"))
                    .Select(button => ((AccessText)button.Content!).Text)
                    .Should().Equal(
                        AvaloniaTranslationUtils.ToAvaloniaMnemonics(ResourceManager.TranslatedStrings.FindGitExecutable),
                        AvaloniaTranslationUtils.ToAvaloniaMnemonics(ResourceManager.TranslatedStrings.InstallGitInstructions));
                UpstreamTaskDialogObserver.Click(
                    window,
                    openInstructions
                        ? AvaloniaTranslationUtils.ToAvaloniaMnemonics(ResourceManager.TranslatedStrings.InstallGitInstructions)
                        : "Cancel");
            });
            GitExtensions.StartupCoordinator coordinator = new(
                () => false,
                _ => false,
                _ => false,
                (_, _) => false,
                LocateMissingGit);

            coordinator.EnsurePrerequisites(CreateCommands(), ["app"]).Should().BeFalse();

            observer.Count.Should().Be(1);
            observer.Failure.Should().BeNull();
            shell.Received(openInstructions ? 1 : 0).TryLaunch(instructions, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            shellField.SetValue(null, previousShell);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Missing_git_find_action_should_apply_the_selected_executable_before_retrying(bool pickExecutable)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("This fixture validates the original Windows executable filters.");
        }

        using AppSettingsTestScope settings = new();
        AppSettings.CheckSettings = true;
        string executable = Path.Combine(Path.GetTempPath(), "Git Extensions", "git.exe");
        IStorageFile pickedFile = Substitute.For<IStorageFile>();
        pickedFile.Path.Returns(new Uri(executable));
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.CanOpen.Returns(true);
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>())
            .Returns(Task.FromResult<IReadOnlyList<IStorageFile>>(pickExecutable ? [pickedFile] : []));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable storageScope = FileRevealTests.InstallStorageFactory(factory);
        using UpstreamTaskDialogObserver observer = new(window => UpstreamTaskDialogObserver.Click(
            window,
            AvaloniaTranslationUtils.ToAvaloniaMnemonics(ResourceManager.TranslatedStrings.FindGitExecutable)));

        int solveCalls = 0;
        GitExtensions.StartupCoordinator coordinator = new(
            () => ++solveCalls == 2 && AppSettings.GitCommandValue == executable,
            _ => false,
            _ => true,
            (_, _) => false,
            LocateMissingGit);

        coordinator.EnsurePrerequisites(CreateCommands(), ["app"]).Should().Be(pickExecutable);

        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        solveCalls.Should().Be(2);
        await storage.Received(1).OpenFilePickerAsync(Arg.Is<FilePickerOpenOptions>(options =>
            options.FileTypeFilter!.SelectMany(type => type.Patterns!).SequenceEqual(new[] { "git.exe", "git.cmd" })));
    }

    [Test]
    public void Uninstall_should_bypass_git_and_settings_prerequisites()
    {
        AppSettings.CheckSettings = true;
        List<string> calls = [];
        GitExtensions.StartupCoordinator coordinator = CreateCoordinator(
            calls,
            solveResults: [],
            checkResults: []);

        bool result = coordinator.EnsurePrerequisites(CreateCommands(), ["app", "uninstall"]);

        result.Should().BeTrue();
        calls.Should().BeEmpty();
    }

    [AvaloniaTest]
    public void Checklist_should_report_invalid_settings_without_throwing_when_git_is_unavailable()
    {
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = new StubMessageBoxHost();

        try
        {
            IGitModule module = Substitute.For<IGitModule>();
            module.GitExecutable.Returns(Substitute.For<IExecutable>());
            CommonLogic commonLogic = new(module);
            SettingsPageHostMock pageHost = new(new CheckSettingsLogic(commonLogic));
            ChecklistSettingsPage page = SettingsPageBase.Create<ChecklistSettingsPage>(
                pageHost,
                Substitute.For<IServiceProvider>());

            bool result = page.CheckSettings();

            result.Should().BeFalse();
            string[] windowsOnlyRows =
            [
                "ShellExtensionsRegistered",
                "GitBinFound",
                "GitExtensionsInstall",
                "SshConfig",
            ];
            windowsOnlyRows
                .Select(name => Avalonia.Controls.ControlExtensions
                    .FindControl<Avalonia.Controls.Button>(page, name)!.IsVisible)
                .Should().OnlyContain(isVisible => isVisible == OperatingSystem.IsWindows());
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }

        static WinFormsShims.IMessageBoxHost? TryGetMessageBoxHost()
        {
            try
            {
                return WinFormsShims.ShimHost.MessageBoxHost;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    [Test]
    public void Working_directory_selection_should_distinguish_dashboard_recent_and_explicit_launches()
    {
        string repository = FindRepositoryRoot();

        AppSettings.StartWithRecentWorkingDir = false;
        ApplicationStartupTests.GetWorkingDir(["app"]).Should().BeNull();

        AppSettings.RecentWorkingDir = repository;
        AppSettings.StartWithRecentWorkingDir = true;
        NormalizePath(ApplicationStartupTests.GetWorkingDir(["app"])!)
            .Should().Be(NormalizePath(repository));

        AppSettings.StartWithRecentWorkingDir = false;
        NormalizePath(ApplicationStartupTests.GetWorkingDir(["app", "browse", repository])!)
            .Should().Be(NormalizePath(repository));
    }

    private static GitExtensions.StartupCoordinator CreateCoordinator(
        ICollection<string> calls,
        IReadOnlyList<bool> solveResults,
        IReadOnlyList<bool> checkResults,
        bool autoSolveResult = false,
        ICollection<Type>? openedPages = null)
    {
        Queue<bool> solve = new(solveResults);
        Queue<bool> check = new(checkResults);
        return new GitExtensions.StartupCoordinator(
            () =>
            {
                calls.Add("solve-git");
                return solve.Dequeue();
            },
            _ =>
            {
                calls.Add("auto-solve");
                return autoSolveResult;
            },
            _ =>
            {
                calls.Add("check");
                return check.Dequeue();
            },
            (_, page) =>
            {
                calls.Add("settings");
                openedPages?.Add(((SettingsPageReferenceByType)page).SettingsPageType);
                return true;
            },
            _ =>
            {
                calls.Add("locate-git");
                return false;
            });
    }

    private static IGitUICommands CreateCommands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(Substitute.For<IExecutable>());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        return commands;
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !Directory.Exists(Path.Join(directory.FullName, ".git")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The test checkout root was not found.");
    }

    private static string NormalizePath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
            => WinFormsShims.DialogResult.OK;
    }
}
