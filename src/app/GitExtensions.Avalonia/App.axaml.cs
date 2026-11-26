using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GitExtensions.Compat;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;

namespace GitExtensions;

public partial class App : Application
{
    public override void Initialize()
    {
        Program.InitializeDocumentationBaseUrl();
        AvaloniaXamlLoader.Load(this);
        AvaloniaFontSettings.InstallPlatformDefaults(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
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
