using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GitExtensions.Compat;
using GitExtensions.Platform.Host;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;

namespace GitExtensions;

public partial class App : Application
{
    private readonly StartupSettingsRepair? _settingsRepair;

    public App()
    {
    }

    internal App(StartupSettingsRepair settingsRepair)
    {
        _settingsRepair = settingsRepair;
    }

    public override void Initialize()
    {
        ApplicationForms.TrackWindows();
        if (_settingsRepair is null)
        {
            Program.InitializeDocumentationBaseUrl();
        }

        AvaloniaXamlLoader.Load(this);
        AvaloniaFontSettings.InstallPlatformDefaults(this);
        LinuxWindowChrome.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Avalonia needs a running dispatcher for the recovery dialogs, before normal settings startup.
        if (_settingsRepair is { } settingsRepair && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime repairDesktop)
        {
            repairDesktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            AvaloniaSynchronizationContext.InstallIfNeeded();
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    settingsRepair.Show(new AvaloniaMessageBoxHost(repairDesktop), StartupSettingsRepair.Restart);
                }
                catch (Exception exception)
                {
                    // If the recovery dialog fails, write the error before shutdown.
                    Console.Error.WriteLine(exception);
                }
                finally
                {
                    repairDesktop.Shutdown(1);
                }
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }

        // Avalonia reports recoverable UI failures through its dispatcher instead of WinForms ThreadException.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Program.ReportUnhandledException(e.Exception, isTerminating: false);
            e.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The JoinableTaskContext must capture Avalonia's UI SynchronizationContext,
            // which is established here by installing the context before constructing it.
            // This context installed to obtain UI synchronization context only
            AvaloniaSynchronizationContext.InstallIfNeeded();

            // Store the shared JoinableTaskContext
            ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

            ShimServices.Install(desktop);

            // Cross-platform constraint: external tools need host-visible files, while their launch proxies stay private.
            DispatcherPump.Wait(FlatpakToolEnvironment.InitializeAsync);

            string[] args = Environment.GetCommandLineArgs();
            Action runApplication = Program.InitializeApplication(desktop, args);

            // NOTE we perform the rest of the application's startup in another method to defer
            // the JIT processing more types than required to configure native bug reporting.
            // In this way, there's more chance we can handle startup exceptions correctly.
            Dispatcher.UIThread.Post(runApplication);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
