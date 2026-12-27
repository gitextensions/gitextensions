using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using GitExtensionsTests;
using GitUI;
using GitUI.Compat;
using GitUI.NBugReports;
using NSubstitute;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace GitExtensionsTests;

public static class TestAppBuilder
{
    internal static bool UseDesktopLifetime { get; set; }

    internal static IClassicDesktopStyleApplicationLifetime DesktopLifetime
        => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop
            : throw new InvalidOperationException("The fixture must enable the desktop lifetime before Avalonia starts.");

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<HeadlessApplication>()
            .UseBundledFonts()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                // Render real frames with Skia so tests can capture and compare pixels
                // (golden-image tests); the default headless drawing produces no pixels.
                UseHeadlessDrawing = false,
            })
            .AfterSetup(_ =>
            {
                GitModuleForm.IsUnitTestActive = true;

                // No user can dismiss an unexpected report in a headless test; retain it as a test failure.
                GitExtensionsTests.BugReportTestSupport.TaskDialogPresenter = (owner, page) =>
                    throw new AssertionException($"Unhandled UI error: {page.Heading}{Environment.NewLine}{page.Text}");
            });

        // The compositor verifies dispatcher access during platform setup, before NUnit can run SetUp.
        Action initialize = builder.RuntimePlatformServicesInitializer!;
        return builder.UseRuntimePlatformSubsystem(() =>
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                RestoreSessionDispatcher();
            }

            initialize();
        }, builder.RuntimePlatformServicesName!);
    }

    private static void RestoreSessionDispatcher()
    {
        // A worker from the previous test can claim UIThread after HeadlessUnitTestSession resets it.
        // Reuse Avalonia's own test reset and lock so the new session owns the first dispatcher atomically.
        const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
        Type dispatcher = typeof(Dispatcher);
        object sync = dispatcher.GetField("s_globalLock", Flags)?.GetValue(null)
            ?? throw new MissingFieldException(dispatcher.FullName, "s_globalLock");
        Action reset = dispatcher.GetMethod("ResetBeforeUnitTests", Flags)?.CreateDelegate<Action>()
            ?? throw new MissingMethodException(dispatcher.FullName, "ResetBeforeUnitTests");

        lock (sync)
        {
            reset();
            Dispatcher.UIThread.VerifyAccess();
        }
    }

    private sealed class HeadlessApplication : GitExtensions.App
    {
        public override void RegisterServices()
        {
            // Desktop clipboard integration needs its external lifetime before framework initialization makes it immutable.
            if (UseDesktopLifetime)
            {
                ApplicationLifetime = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
            }

            base.RegisterServices();
        }

        public override void OnFrameworkInitializationCompleted()
        {
            // Clipboard integration exercises the production window commands without starting an interactive desktop lifetime.
            if (!UseDesktopLifetime)
            {
                base.OnFrameworkInitializationCompleted();
            }
        }
    }
}
