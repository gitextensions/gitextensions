using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.NUnit;
using GitUI.Compat;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class MainWindowStartupTests
{
    private bool _previousDesktopLifetime;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        WindowActivationService.Install();
        _previousDesktopLifetime = TestAppBuilder.UseDesktopLifetime;
        TestAppBuilder.UseDesktopLifetime = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => TestAppBuilder.UseDesktopLifetime = _previousDesktopLifetime;

    [AvaloniaTest]
    [TestCase(true, false, false)]
    [TestCase(false, false, false)]
    [TestCase(true, true, false)]
    [TestCase(true, false, true)]
    public void Startup_should_raise_only_an_activating_main_window_left_behind_on_Windows(bool activate, bool foreground, bool minimized)
    {
        IClassicDesktopStyleApplicationLifetime desktop = TestAppBuilder.DesktopLifetime;
        desktop.MainWindow.Should().BeNull();
        ShutdownMode previousMode = desktop.ShutdownMode;
        OwnerWindow main = new() { ShowActivated = activate, WindowState = minimized ? WindowState.Minimized : WindowState.Normal };
        Func<nint>? previousForeground = ApplicationForms.TestAccessor.ActiveWindow;
        ApplicationForms.TestAccessor.ActiveWindow = () => foreground ? ApplicationForms.GetHandle(main) : 123;
        Window secondary = new();
        bool mainRaised = false;
        bool secondaryRaised = false;
        main.PropertyChanged += (_, change) => mainRaised |= change.Property == Window.TopmostProperty && main.Topmost;
        secondary.PropertyChanged += (_, change) => secondaryRaised |= change.Property == Window.TopmostProperty && secondary.Topmost;
        try
        {
            System.Reflection.MethodInfo show = typeof(GitUI.GitUICommands).GetMethod("ShowModelessWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            show.Invoke(null, [main, null]);
            desktop.MainWindow.Should().BeSameAs(main);
            mainRaised.Should().Be(activate && !foreground && !minimized && OperatingSystem.IsWindows());
            main.Topmost.Should().BeFalse();
            show.Invoke(null, [secondary, main]);
            secondary.Owner.Should().BeSameAs(main);
            secondaryRaised.Should().BeFalse();
        }
        finally
        {
            ApplicationForms.TestAccessor.ActiveWindow = previousForeground;
            secondary.Close();
            main.Close();
            desktop.MainWindow = null;
            desktop.ShutdownMode = previousMode;
        }
    }

    private sealed class OwnerWindow : Window, GitExtensions.Shims.WinForms.IWin32Window
    {
        public nint Handle => 0;
    }
}
