using System.ComponentModel.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Wayland;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Compat;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Desktop;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Host;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.Infrastructure.Telemetry;
using GitUI.NBugReports;
using GitUIPluginInterfaces;
using Application = GitExtensions.Shims.WinForms.Application;

using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensions;

// Framework constraint: the CLR entry point stays synchronous for STA; the Flatpak-only probe finishes before UI startup.
// Cross-platform constraint: a Linux desktop-file action starts a new process, which hands the action to the
// running instances before UI startup instead of opening its own window.
internal static class Program
{
    private static readonly ServiceContainer _serviceContainer = new();
    private static readonly Lazy<bool> DocumentationBaseUrlInitialization = new(() =>
    {
        AppSettings.SetDocumentationBaseUrl(AppSettings.ProductVersion);
        return true;
    });

    /// <summary>
    /// The main entry point for the application.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (GitAskPass.GetPrompt(args) is { } askPassPrompt)
        {
            GitAskPass.SilencePromptDiagnostics();
            return StartDesktop(() => CreateAvaloniaAppBuilder(() => new GitCredentialPromptApplication(askPassPrompt)), args) ?? 1;
        }

        if (args.FirstOrDefault() == AvaloniaBugReportProcess.Command)
        {
            return StartDesktop(BuildBugReportApp, args) ?? 1;
        }

        if (args is [GitCredentialPromptApplication.Command, string prompt] && AppPlatform.IsFlatpak)
        {
            GitAskPass.SilencePromptDiagnostics();
            return StartDesktop(() => CreateAvaloniaAppBuilder(() => new GitCredentialPromptApplication(prompt)), args) ?? 1;
        }

        if (args is [CredentialService.FallbackCommand, string fallbackAction])
        {
            return CredentialHelperApplication.Run(fallbackAction, () =>
            {
                GitAskPass.SilencePromptDiagnostics();
                bool accepted = false;
                int? status = StartDesktop(() => CreateAvaloniaAppBuilder(() =>
                    new GitCredentialPromptApplication("No host credential helper is configured or accessible. Save this credential in the built-in sandbox keyring?",
                        answer => accepted = answer == "yes")), args);
                return status == 0 && accepted;
            });
        }

        if (args is [CredentialService.Command, string credentialAction])
        {
            return GitStartupEnvironment.RunCredentialHelper(credentialAction);
        }

        if (LinuxLauncherNative.GetDesktopAction(args) is { } desktopAction)
        {
            return LinuxLauncherShell.RunDesktopAction(desktopAction);
        }

        GitAskPass.Initialize();

        // is this exception caused by the configuration?
        if (StartupSettingsRepair.Detect() is { } settingsRepair)
        {
            return HandleConfigurationException(settingsRepair, args);
        }

        ServiceContainerRegistry.RegisterServices(_serviceContainer);

        InitializeDocumentationBaseUrl();
        AppTitleGenerator.Initialise(ThisAssembly.Git.Sha, ThisAssembly.Git.Branch);

        // If an error happens before we had a chance to init the environment information
        // the call to GetInformation() from UIReporter.ShowNBug() will fail.
        // There's no perf hit calling Initialise() multiple times.
        UserEnvironmentInformation.Initialise(ThisAssembly.Git.Sha, ThisAssembly.Git.IsDirty);

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FlatpakConformanceProbe.ReportPathEnvironmentVariable)))
        {
#pragma warning disable VSTHRD002
            int? flatpakConformanceExitCode = FlatpakConformanceProbe.RunIfRequestedAsync().GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
            return flatpakConformanceExitCode!.Value;
        }

        if (StartDesktop(BuildAvaloniaApp, args) is not int exitCode)
        {
            return 1;
        }

        AppSettings.SaveSettings();
        return exitCode;
    }

    /// <summary>
    ///  Also used by the Avalonia designer/previewer tooling, which discovers it by name.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp()
        => CreateAvaloniaAppBuilder(() => new App());

    private static AppBuilder CreateAvaloniaAppBuilder<T>(Func<T> createApplication)
        where T : Avalonia.Application
    {
        AppBuilder builder = AppBuilder.Configure(createApplication)
            .UsePlatformDetect();

        if (AppPlatform.IsLinux)
        {
            (LinuxDesktopBackend.Backend backend, string? diagnostic) = LinuxDesktopBackend.Select();
            LinuxDesktopBackend.Selected = backend;
            if (backend == LinuxDesktopBackend.Backend.Unavailable)
            {
                throw new DesktopUnavailableException(diagnostic!);
            }

            if (diagnostic is not null)
            {
                Console.Error.WriteLine(diagnostic);
            }

            if (backend == LinuxDesktopBackend.Backend.Wayland)
            {
                AvaloniaModalInput.InitializeWaylandBindings();
                WaylandToolTipPlacement.Install();

                // Wayland launchers link a window to its desktop entry, icon and launcher state by the app id,
                // which Avalonia otherwise sets to the assembly name.
                builder = builder.With(new WaylandPlatformOptions { AppId = LinuxLauncherShell.DesktopId }).UseWayland();
            }
        }

        return builder.LogToTrace();
    }

    private static AppBuilder BuildBugReportApp() => CreateAvaloniaAppBuilder(() => new BugReportApplication());

    private static int? StartDesktop(Func<AppBuilder> build, string[] args)
    {
        try
        {
            return build().StartWithClassicDesktopLifetime(args);
        }
        catch (DesktopUnavailableException ex)
        {
            Console.Error.WriteLine($"Git Extensions could not start a desktop session. {ex.Message}");
            return null;
        }
    }

    internal static void InitializeDocumentationBaseUrl()
        => _ = DocumentationBaseUrlInitialization.Value;

    internal static Action InitializeApplication(IClassicDesktopStyleApplicationLifetime desktop, string[] args)
    {
        // If you want to suppress the BugReportInvoker when debugging and exit quickly, uncomment the condition:
        ////if (!Debugger.IsAttached)
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportUnhandledException(
            e.ExceptionObject as Exception ?? new InvalidOperationException($"Unhandled object: {e.ExceptionObject}"),
            e.IsTerminating);
        Application.ThreadException += (_, e) => ReportUnhandledException(e.Exception, isTerminating: false);

        AvaloniaFontSettings.InstallSystemDefaults();

        // Cross-platform constraint: portable plugins are isolated from WinForms-only user plugins.
        string? userPluginsPath = UserPluginsDirectory.GetPath(AppSettings.LocalApplicationDataPath.Value);
        ManagedExtensibility.Initialise(userPluginsPath: userPluginsPath);
        AppSettings.LoadSettings();
        FlatpakHostGit.InitializeEnvironment();
        AvaloniaThemeSettings.ApplyAppSettings();
        AvaloniaFontSettings.ApplyAppSettings();

        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), GetWorkingDir(args));
        BugReportInvoker.ExecutorProvider = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitUICommands commands = new(_serviceContainer, module);
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        desktop.Exit += (_, _) =>
        {
            BugReportInvoker.IgnoreFailedToLoadAnAssembly = true;
            AppSettings.SaveSettings();
        };

        return () => RunApplication(desktop, commands, args);
    }

    private static void RunApplication(
        IClassicDesktopStyleApplicationLifetime desktop,
        GitUICommands commands,
        string[] args)
    {
        try
        {
            if (AppPlatform.IsWindows)
            {
                FormFixHome.CheckHomePath();
            }

            if (string.IsNullOrEmpty(AppSettings.Translation))
            {
                using FormChooseTranslation formChoose = new();
                formChoose.ShowDialog();
            }

            AskTelemetryPermission();
            DiagnosticsClient.Initialize(ThisAssembly.Git.IsDirty, desktop);

            FlatpakHostGit.InitializeEnvironment();
            DispatcherPump.Wait(async () =>
            {
                await FlatpakHostGit.NotifyIfFallingBackAsync();
                return true;
            });
            FileEditorConformanceProbe.InstallIfRequested(desktop);
            FlatpakPluginProbe.InstallIfRequested(commands);

            StartupCoordinator coordinator = new(_serviceContainer, LocateMissingGit);
            if (!coordinator.EnsurePrerequisites(commands, args))
            {
                desktop.Shutdown(-1);
                return;
            }

            if (args.Length <= 1)
            {
                commands.StartBrowseDialog(owner: null);
            }
            else
            {
                // if we are here args.Length > 1

                // Avoid replacing the ExitCode eventually set while parsing arguments,
                // i.e. assume -1 and afterwards, only set it to 0 if no error is indicated.
                int exitCode = -1;
                try
                {
                    if (commands.RunCommand(args))
                    {
                        exitCode = 0;
                    }
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine(exception);
                    GitUI.MessageBoxes.ShowError(
                        owner: null,
                        $"Invalid Git Extensions command line:{Environment.NewLine}{Environment.NewLine}{exception}",
                        "Command-line error");
                }

                if (desktop.MainWindow is null)
                {
                    desktop.Shutdown(exitCode);
                }
            }

            // parity-scaffolding: opt-in native Linux desktop evidence until the platform gate closes.
            WaylandConformanceProbe.StartIfRequested(desktop);

            // parity-scaffolding: opt-in XDG portal evidence until the platform gate closes.
            PortalConformanceProbe.StartIfRequested(desktop);

            // parity-scaffolding: font evidence is requested only after the runtime screenshot.
            RuntimeFontProbe.StartIfRequested(desktop);

            HostGitConformanceProbe.StartIfRequested(desktop, commands);
        }
        catch (Exception exception)
        {
            // TODO: remove catch-all
            ReportUnhandledException(exception, isTerminating: false);
            desktop.Shutdown(-1);
        }
    }

    private static void AskTelemetryPermission()
    {
        AppSettings.TelemetryEnabled.Value ??= GitUI.MessageBoxes.Show(
            null,
            ResourceManager.TranslatedStrings.TelemetryPermissionMessage,
            ResourceManager.TranslatedStrings.TelemetryPermissionCaption,
            WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question) == WinFormsShims.DialogResult.Yes;
    }

    // parity-scaffolding: exercise consent independently of the desktop lifetime.
    internal readonly struct TestAccessor
    {
        internal static void AskTelemetryPermission() => Program.AskTelemetryPermission();
    }

    internal static void ReportUnhandledException(Exception exception, bool isTerminating)
    {
        Console.Error.WriteLine(exception);
        if (isTerminating || Dispatcher.UIThread.CheckAccess())
        {
            BugReportInvoker.Report(exception, isTerminating);
        }
        else
        {
            Dispatcher.UIThread.Invoke(() => BugReportInvoker.Report(exception, isTerminating));
        }
    }

    private static string? GetWorkingDir(string[] args)
    {
        string? workingDir = null;

        // The arguments of "compare" are revisions, not paths: find its repository from the current directory.
        if (args.Length >= 3 && args[1] != "compare")
        {
            // there is bug in .net
            // while parsing command line arguments, it unescapes " incorrectly
            // https://github.com/gitextensions/gitextensions/issues/3489
            // On Unix a trailing quote in argv belongs to the repository path.
            string dirArg = FileSystemPath.FromCommandLineArgument(args[2]);
            if (!string.IsNullOrWhiteSpace(dirArg))
            {
                if (!Directory.Exists(dirArg))
                {
                    dirArg = Path.GetDirectoryName(dirArg)!;
                }

                workingDir = FindWorkingDirectory(dirArg);

                if (Directory.Exists(workingDir))
                {
                    workingDir = Path.GetFullPath(workingDir);
                }

                // Do not add this working directory to the recent repositories. It is a nice feature, but it
                // also increases the startup time
                ////if (Module.ValidWorkingDir())
                ////   Repositories.RepositoryHistory.AddMostRecentRepository(Module.WorkingDir);
            }
        }

        if (args.Length <= 1 && workingDir is null && AppSettings.StartWithRecentWorkingDir)
        {
            if (GitModule.IsValidGitWorkingDir(AppSettings.RecentWorkingDir))
            {
                workingDir = AppSettings.RecentWorkingDir;
            }
        }

        if (args.Length > 1 && workingDir is null)
        {
            // If no working dir is yet found, try to find one relative to the current working directory.
            // This allows the `fileeditor` command to discover repository configuration which is
            // required for core.commentchar support.
            workingDir = FindWorkingDirectory(Environment.CurrentDirectory);
        }

        return FileSystemPath.EnsureWorkingDirectorySeparator(workingDir);

        static string? FindWorkingDirectory(string? path)
        {
            // The shared Windows-oriented Git lookup trims a terminal space on Unix.
            path = FileSystemPath.ProtectWorkingDirectory(path, normalizeExistingUnixPath: true);

            return GitModule.TryFindGitWorkingDir(path);
        }
    }

    /// <summary>
    /// Used in the rare event that the configuration file for the application is corrupted.
    /// </summary>
    private static int HandleConfigurationException(StartupSettingsRepair repair, string[] args)
    {
        return StartDesktop(() => CreateAvaloniaAppBuilder(() => new App(repair)), args) ?? 1;
    }

    private static bool LocateMissingGit(Func<bool> solveGitCommand)
    {
        TaskDialogPage page = new()
        {
            Heading = ResourceManager.TranslatedStrings.GitExecutableNotFound,
            Icon = TaskDialogIcon.Error,
            Buttons = { TaskDialogButton.Cancel },
            AllowCancel = true,
            SizeToContent = true,
        };
        TaskDialogCommandLinkButton btnFindGitExecutable = new(ResourceManager.TranslatedStrings.FindGitExecutable, allowCloseDialog: false);
        TaskDialogCommandLinkButton btnInstallGitInstructions = new(ResourceManager.TranslatedStrings.InstallGitInstructions);
        page.Buttons.Add(btnFindGitExecutable);
        page.Buttons.Add(btnInstallGitInstructions);

        // Avalonia's native file picker needs a live window as its owner.
        Window dialog = null!;
        bool located = false;
        btnFindGitExecutable.Click += (_, _) =>
        {
            try
            {
                string? path = DispatcherPump.Wait(() => PickGitExecutableAsync(dialog));
                if (path is not null)
                {
                    AppSettings.GitCommandValue = path;
                }

                located = solveGitCommand();
            }
            finally
            {
                dialog.Close();
            }
        };

        TaskDialogButton result = TaskDialog.ShowDialog(owner: null, page, window => dialog = window);
        if (result == btnInstallGitInstructions)
        {
            OsShellUtil.OpenUrlInDefaultBrowser(@"https://github.com/gitextensions/gitextensions/wiki/Application-Dependencies#git");
        }

        return located;

        static Task<string?> PickGitExecutableAsync(Window owner)
        {
            FilePickerOpenOptions options = new()
            {
                AllowMultiple = false,
                FileTypeFilter = ExecutableFilePatterns.For("git", includeWindowsCommandScript: true)
                    .Select(pattern => new FilePickerFileType(pattern) { Patterns = [pattern] })
                    .ToArray(),
            };
            return NativePicker.PickPathAsync(owner, options, initialDirectory: null);
        }
    }

    private sealed class DesktopUnavailableException(string message) : Exception(message);
}
