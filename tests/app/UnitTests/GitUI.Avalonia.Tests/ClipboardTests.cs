using System.ComponentModel.Design;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Plugins.ReleaseNotesGenerator;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.Menus;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ClipboardTests
{
    private bool _previousDesktopLifetime;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _previousDesktopLifetime = TestAppBuilder.UseDesktopLifetime;
        TestAppBuilder.UseDesktopLifetime = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => TestAppBuilder.UseDesktopLifetime = _previousDesktopLifetime;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);
    }

    [AvaloniaTest]
    [TestCase(0)]
    [TestCase(5)]
    [TestCase(6)]
    public async Task Text_copy_should_retry_a_busy_clipboard_and_flush_only_a_successful_transfer(int failures)
    {
        IClipboard clipboard = Substitute.For<IClipboard>();
        int attempts = 0;
        clipboard.SetDataAsync(Arg.Any<IAsyncDataTransfer>()).Returns(_ =>
            ++attempts <= failures ? Task.FromException(new ExternalException("Clipboard busy")) : Task.CompletedTask);
        Func<Task> copy = () => AvaloniaClipboard.SetTextAsync(clipboard, "Issue details");

        if (failures == 6)
        {
            await copy.Should().ThrowAsync<ExternalException>();
            await clipboard.DidNotReceive().FlushAsync();
        }
        else
        {
            await copy();
            await clipboard.Received(1).FlushAsync();
        }

        attempts.Should().Be(Math.Min(failures + 1, 6));
    }

    [AvaloniaTest]
    public Task Release_notes_should_round_trip_native_html_through_the_main_window()
        => WithMainWindowAsync(async mainWindow =>
        {
            const string fragment = "<b>Release notes \u2014 \u010D</b>";
            HtmlFragment.CopyToClipboard(fragment);
            (await mainWindow.Clipboard!.TryGetTextAsync()).Should().Be(fragment);
            HtmlFragment.FromClipboard().Fragment.Should().Be(fragment);
        });

    [AvaloniaTest]
    [TestCase(1, 96)]
    [TestCase(1.25, 120)]
    [TestCase(1.5, 144)]
    public void FormAbout_should_report_the_standalone_window_scale(double scale, int dpi)
    {
        IClassicDesktopStyleApplicationLifetime desktop = TestAppBuilder.DesktopLifetime;
        desktop.MainWindow.Should().BeNull();
        using FormAbout about = new();
        desktop.Windows.Returns(new[] { about });
        try
        {
            about.Show();
            about.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();

            EnvironmentInfo environment = about.FindControl<EnvironmentInfo>("environmentInfo")!;
            string report = UserEnvironmentInformation.GetInformation();
            report.Should().Contain($"DPI {dpi}dpi");
            environment.FindControl<TextBlock>("environmentIssueInfo")!.Text.Should().Be(report.Replace("- ", ""));
        }
        finally
        {
            desktop.Windows.Returns(Array.Empty<Window>());
            about.Close();
        }
    }

    [AvaloniaTest]
    public Task FormAbout_copy_button_should_use_the_installed_clipboard_and_production_main_window()
        => WithMainWindowAsync(async mainWindow =>
        {
            using FormAbout about = new();
            about.Show(mainWindow);
            Dispatcher.UIThread.RunJobs();
            about.UpdateLayout();
            EnvironmentInfo environment = about.FindControl<EnvironmentInfo>("environmentInfo")!;
            IconButton copy = environment.FindControl<IconButton>("copyButton")!;
            Point point = copy.TranslatePoint(new Point(copy.Bounds.Width / 2, copy.Bounds.Height / 2), about)!.Value;

            about.MouseDown(point, MouseButton.Left);
            about.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            string? copied = await mainWindow.Clipboard!.TryGetTextAsync();
            copied.Should().StartWith(UserEnvironmentInformation.GetInformation());
            about.Close();
        });

    [AvaloniaTest]
    public Task FormClone_should_read_the_installed_clipboard_before_a_main_window_exists()
        => WithInstalledClipboardAsync(async commands =>
        {
            const string source = "https://example.invalid/project.git";
            using FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
            await form.Clipboard!.SetTextAsync($"git clone {source}");
            form.Show();
            Dispatcher.UIThread.RunJobs();

            TestAppBuilder.DesktopLifetime.MainWindow.Should().BeNull();
            form.GetCloneTestAccessor().Source.Text.Should().Be(source);
            form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!.Text.Should().Be("project");
        });

    [AvaloniaTest]
    public Task FormReflog_copy_command_should_put_the_selected_commit_on_the_installed_clipboard()
        => WithMainWindowAsync(async mainWindow =>
        {
            RefLine first = new(ObjectId.Parse("1111111111111111111111111111111111111111"), "HEAD@{0}", "second");
            RefLine second = new(ObjectId.Parse("2222222222222222222222222222222222222222"), "HEAD@{1}", "initial");
            using FormReflog form = new();
            FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.SetRefLines([first, second], first);
            form.Show(mainWindow);
            Dispatcher.UIThread.RunJobs();
            accessor.Reflog.SelectedItem = second;
            accessor.Copy.IsEnabled.Should().BeTrue();
            accessor.Copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            string? copied = await mainWindow.Clipboard!.TryGetTextAsync();
            copied.Should().Be(second.Sha.ToString());
            form.Close();
        });

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public Task Report_issue_should_copy_environment_information_and_open_the_project_links(bool dashboard)
        => WithMainWindowAsync(async mainWindow =>
        {
            const string Project = "https://github.com/gitextensions/gitextensions";
            const string Issues = Project + "/issues";
            const string Translations = Project + "/wiki/Translations";
            WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
            shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
            WinFormsShims.ShimHost.OsShell = shell;
            Dispatcher.UIThread.RunJobs();
            mainWindow.UpdateLayout();
            if (dashboard)
            {
                Dashboard view = mainWindow.GetLogicalDescendants().OfType<Dashboard>().Single(item => item.IsVisible);
                Border contribute = view.FindControl<Border>("flpnlContribute")!;
                DashboardLinkLabel[] links = [.. ((StackPanel)contribute.Child!).Children.OfType<DashboardLinkLabel>()];
                links.Select(link => link.Text).Should().Equal("Develop", "Donate", "Translate", "Issues");
                foreach (DashboardLinkLabel link in links)
                {
                    link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                shell.Received(1).TryLaunch(Project, WinFormsShims.OsShellLaunchKind.OpenUri);
                shell.Received(1).TryLaunch(FormDonate.DonationUrl, WinFormsShims.OsShellLaunchKind.OpenUri);
            }
            else
            {
                HelpToolStripMenuItem help = new();
                foreach (string name in new[] { "userManualToolStripMenuItem", "translateToolStripMenuItem", "reportAnIssueToolStripMenuItem" })
                {
                    help.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }

                shell.Received(1).TryLaunch(AppSettings.DocumentationBaseUrl, WinFormsShims.OsShellLaunchKind.OpenUri);
            }

            shell.Received(1).TryLaunch(Translations, WinFormsShims.OsShellLaunchKind.OpenUri);
            shell.Received(1).TryLaunch(Issues, WinFormsShims.OsShellLaunchKind.OpenUri);
            Dispatcher.UIThread.RunJobs();
            string? copied = await mainWindow.Clipboard!.TryGetTextAsync();
            copied.Should().StartWith(UserEnvironmentInformation.GetInformation());
        });

    private static Task WithMainWindowAsync(Func<Window, Task> verify)
        => WithInstalledClipboardAsync(async commands =>
        {
            commands.StartBrowseDialog(owner: null).Should().BeTrue();
            Window? mainWindow = TestAppBuilder.DesktopLifetime.MainWindow;
            try
            {
                mainWindow.Should().BeOfType<FormBrowse>();
                await verify(mainWindow!);
            }
            finally
            {
                mainWindow?.Close();
                (mainWindow as IDisposable)?.Dispose();
            }
        });

    private static async Task WithInstalledClipboardAsync(Func<GitUICommands, Task> verify)
    {
        using AppSettingsTestScope settings = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        services.RemoveService(typeof(IUpdateCheckService));
        services.AddService<IUpdateCheckService>(Substitute.For<IUpdateCheckService>());
        string directory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.Clipboard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        IClassicDesktopStyleApplicationLifetime desktop = TestAppBuilder.DesktopLifetime;
        FieldInfo[] fields = typeof(GitExtensions.Shims.WinForms.ShimHost).GetFields(BindingFlags.Static | BindingFlags.NonPublic);
        object?[] previousServices = fields.Select(field => field.GetValue(null)).ToArray();
        try
        {
            ShimServices.Install(desktop);
            GitExtensions.Shims.WinForms.ShimHost.OsShell = GitTestIsolation.DesktopShell;
            desktop.MainWindow.Should().BeNull();
            GitUICommands commands = new(services, new GitModule(services.GetRequiredService<IGitExecutorProvider>(), directory));
            GitExtensions.Shims.WinForms.ShimHost.Clipboard.Should().BeOfType<AvaloniaClipboard>();
            await verify(commands);
        }
        finally
        {
            for (int index = 0; index < fields.Length; index++)
            {
                fields[index].SetValue(null, previousServices[index]);
            }

            TestDirectory.Delete(directory);
        }
    }
}
