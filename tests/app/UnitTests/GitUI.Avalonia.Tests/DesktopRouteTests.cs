using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using GitCommands;
using GitExtensions.Extensibility;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.SettingsDialog.ShellExtension;
using GitUI.Infrastructure;
using Microsoft.VisualStudio.Threading;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class DesktopRouteTests
{
    [Test]
    public void Process_group_wrapper_should_preserve_arguments_and_use_the_first_match_on_PATH()
    {
        Type extensions = typeof(GitCommands.Git.Extensions.ProcessExtensions);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        string? saved = Environment.GetEnvironmentVariable("PATH");
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            string wrapper = Path.Join(directory.FullName, "setsid");
            Environment.SetEnvironmentVariable("PATH", Path.Join(directory.FullName, "missing") + Path.PathSeparator + directory.FullName);
            MethodInfo find = extensions.GetMethod("GetSetsidPath", flags)!;
            find.Invoke(null, null).Should().BeNull();
            File.WriteAllText(wrapper, string.Empty);
            find.Invoke(null, null).Should().Be(wrapper);
            ProcessStartInfo start = new("git") { ArgumentList = { "add", "two words.txt" } };
            extensions.GetMethod("WrapStartInfo", flags)!.Invoke(null, [start, wrapper]);
            start.FileName.Should().Be(wrapper);
            start.ArgumentList.Should().Equal("git", "add", "two words.txt");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public void Process_queries_should_bind_the_platform_entry_points_and_read_the_current_Windows_command()
    {
        Type extensions = typeof(GitCommands.Git.Extensions.ProcessExtensions);
        MethodInfo read = extensions.GetMethod("TryGetCommandLine", BindingFlags.NonPublic | BindingFlags.Static)!;
        read.GetCustomAttribute<SupportedOSPlatformAttribute>()!.PlatformName.Should().Be("windows");
        Type native = extensions.GetNestedType("NativeMethods", BindingFlags.NonPublic)!;
        var imports = native.GetMethods(BindingFlags.Static | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<DllImportAttribute>()!)
            .Select(import => $"{import.Value}:{import.EntryPoint}");
        imports.Should().BeEquivalentTo(
            "kernel32.dll:SetConsoleCtrlHandler", "kernel32.dll:AttachConsole", "kernel32.dll:GenerateConsoleCtrlEvent",
            "kernel32.dll:OpenProcess", "ntdll.dll:NtQueryInformationProcess", "libc:getpgid", "libc:kill");
        if (OperatingSystem.IsWindows())
        {
            using Process process = Process.GetCurrentProcess();
            ((string?)read.Invoke(null, [process])).Should().ContainEquivalentOf(Path.GetFileName(Environment.ProcessPath!));
        }
    }

    [TestCase("/s {0}")]
    [TestCase("/s /u {0}")]
    public void Registration_should_quote_the_native_library_and_report_a_failed_start(string pattern)
    {
        using AppSettingsTestScope settings = new();
        string library = Environment.Is64BitOperatingSystem ? "GitExtensionsShellEx64.dll" : "GitExtensionsShellEx32.dll";
        string path = Path.Join(Path.GetTempPath(), "test folder", library);
        string? requested = null;
        ProcessStartInfo? launch = null;
        Func<string, string> resolve = name =>
        {
            requested = name;
            return path;
        };
        Func<ProcessStartInfo, Process?> start = info =>
        {
            launch = info;
            return null;
        };
        MethodInfo register = typeof(ShellExtensionManager).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "RunRegSvrForShellExtensionDlls" && method.GetParameters().Length == 3);
        Action act = () => register.Invoke(null, [pattern, resolve, start]);
        act.Should().Throw<TargetInvocationException>().WithInnerException<UserExternalOperationException>();
        requested.Should().Be(library);
        launch.Should().NotBeNull();
        launch!.FileName.Should().Be(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "regsvr32.exe"));
        launch.UseShellExecute.Should().BeTrue();
        launch.Verb.Should().Be("RunAs");
        launch.Arguments.Should().Be(string.Format(pattern, $"\"{path}\""));
    }

    [AvaloniaTest]
    public void Missing_PuTTY_utilities_should_report_the_missing_file_only_on_Windows()
    {
        using JoinableTaskContextTestScope context = new();
        using AppSettingsTestScope settings = new();
        AppSettings.Pageant = settings.WindowPositionPath + ".pageant.exe";
        AppSettings.Puttygen = settings.WindowPositionPath + ".puttygen.exe";
        Check(PuttyHelpers.StartPageant, AppSettings.Pageant);
        Check(() => PuttyHelpers.StartPuttygen(Path.GetTempPath()), AppSettings.Puttygen);

        if (!OperatingSystem.IsWindows())
        {
            PuttyHelpers.StartPageantIfConfigured(() => throw new InvalidOperationException("Unexpected key request")).Should().BeFalse();
        }

        static void Check(Action action, string path)
        {
            if (OperatingSystem.IsWindows())
            {
                UserExternalOperationException error = action.Should().Throw<UserExternalOperationException>().Which;
                error.Message.Should().Be(TranslatedStrings.ErrorFileNotFound);
                error.InnerException.Should().BeOfType<FileNotFoundException>();
                error.Context.Should().Be($"'{path}'\r\n\r\n{TranslatedStrings.ErrorSshPuTTYInstalled}");
            }
            else
            {
                action.Should().NotThrow();
            }
        }
    }

    [AvaloniaTest]
    public async Task PuTTY_actions_should_require_the_UI_thread_only_on_Windows()
    {
        using JoinableTaskContextTestScope context = new();
        using AppSettingsTestScope settings = new();
        AppSettings.Pageant = settings.WindowPositionPath + ".pageant.exe";
        AppSettings.Puttygen = settings.WindowPositionPath + ".puttygen.exe";
        Action[] actions =
        [
            PuttyHelpers.StartPageant,
            () => PuttyHelpers.StartPuttygen(Path.GetTempPath()),
            () => PuttyHelpers.StartPageantIfConfigured(() => throw new InvalidOperationException("Unexpected key request")).Should().BeFalse(),
        ];
        foreach (Action action in actions)
        {
            Func<Task> worker = () => Task.Run(action);
            if (OperatingSystem.IsWindows())
            {
                await worker.Should().ThrowAsync<COMException>();
            }
            else
            {
                await worker.Should().NotThrowAsync();
            }
        }
    }

    [AvaloniaTest]
    public void Checklist_should_check_all_three_PuTTY_files_and_the_native_SSH_path()
    {
        using AppSettingsTestScope settings = new();
        string saved = AppSettings.SshPath;
        try
        {
            ChecklistSettingsPage page = new();
            string missing = settings.WindowPositionPath + ".missing";
            AppSettings.SshPath = Path.Join(missing, "plink.exe");
            AppSettings.Plink = typeof(DesktopRouteTests).Assembly.Location;
            AppSettings.Puttygen = AppSettings.Plink;
            AppSettings.Pageant = missing;
            Check(page, "CheckSSHSettings").Should().BeFalse();
            Click(page, "SshConfig_Fix");
            AppSettings.Pageant = AppSettings.Plink;
            Check(page, "CheckSSHSettings").Should().Be(OperatingSystem.IsWindows());
            AppSettings.SshPath = AppSettings.Plink;
            Check(page, "CheckSSHSettings").Should().BeTrue();
            if (!OperatingSystem.IsWindows())
            {
                Check(page, "CheckGitExtensionRegistrySettings").Should().BeTrue();
                Check(page, "CheckGitExtensionsInstall").Should().BeTrue();
                Check(page, "CheckGitExe").Should().BeTrue();
                ShellExtensionManager.FilesExist().Should().BeFalse();
            }
        }
        finally
        {
            AppSettings.SshPath = saved;
        }

        static bool Check(ChecklistSettingsPage page, string method)
            => (bool)typeof(ChecklistSettingsPage).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
    }

    [AvaloniaTest]
    public void Checklist_and_updates_should_open_help_through_the_platform_shell()
    {
        using RecordingShell shell = new();
        Click(new ChecklistSettingsPage(), "GcmDetectedFix");
        using FormUpdates updates = new(new Version(98, 0));
        FormUpdates.TestAccessor accessor = updates.GetTestAccessor();
        accessor.LaunchUrl(FormUpdates.LaunchType.ChangeLog);
        accessor.DisplayNetRuntimeLink("Runtime {0} {1} {2}", new Version(99, 2, 3));
        accessor.LaunchUrl(FormUpdates.LaunchType.DotNetRuntime);
        shell.Targets[0].Should().EndWith("/wiki/Fix-GitCredentialWinStore-missing");
        shell.Targets[1].Should().Be("https://github.com/gitextensions/gitextensions/releases");
        shell.Targets.Should().HaveCount(OperatingSystem.IsWindows() ? 3 : 2);
        if (OperatingSystem.IsWindows())
        {
            shell.Targets[2].Should().Contain("apphost_version=99.2.3");
        }
    }

    [AvaloniaTest]
    public void Reset_confirmation_should_size_to_the_active_screen()
    {
        using FormResetChanges dialog = new(true, true, "Reset changes?\nFiles will be restored.");
        dialog.SizeToContent.Should().Be(SizeToContent.WidthAndHeight);
        var screen = dialog.Screens.ScreenFromWindow(dialog) ?? dialog.Screens.Primary;
        screen.Should().NotBeNull();
        dialog.MaxWidth.Should().Be(screen!.WorkingArea.Width / screen.Scaling * 3 / 4);
        dialog.MaxHeight.Should().Be(screen.WorkingArea.Height / screen.Scaling * 3 / 4);
    }

    [AvaloniaTest]
    public async Task Missing_Plink_connection_should_report_the_configured_path_without_launching_a_command()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using AppSettingsTestScope settings = new();
        AppSettings.Plink = settings.WindowPositionPath + ".plink.exe";
        using FormRemotes form = new();
        TaskCompletionSource<Exception> failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WinFormsShims.Application.ThreadException += Report;
        try
        {
            Click(form, "TestConnection");
            Exception error = await failure.Task.WaitAsync(TimeSpan.FromSeconds(10));
            error.GetBaseException().Should().BeOfType<FileNotFoundException>();
            error.Should().BeOfType<UserExternalOperationException>().Which.Context.Should().Contain(AppSettings.Plink);
        }
        finally
        {
            WinFormsShims.Application.ThreadException -= Report;
        }

        void Report(object? sender, System.Threading.ThreadExceptionEventArgs args) => failure.TrySetResult(args.Exception);
    }

    private static void Click(Control owner, string name)
        => owner.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal sealed class RecordingShell : WinFormsShims.IOsShell, IDisposable
    {
        private readonly WinFormsShims.IOsShell? _previous;

        public RecordingShell()
        {
            try
            {
                _previous = WinFormsShims.ShimHost.OsShell;
            }
            catch (InvalidOperationException)
            {
                _previous = null;
            }

            WinFormsShims.ShimHost.OsShell = this;
        }

        public List<string> Targets { get; } = [];

        public bool TryLaunch(string target, WinFormsShims.OsShellLaunchKind kind)
        {
            Targets.Add(target);
            return true;
        }

        public void Dispose() => WinFormsShims.ShimHost.OsShell = _previous!;
    }
}
