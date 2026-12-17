using System.ComponentModel.Design;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Update;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.Menus;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FormUpdatesTests
{
    [AvaloniaTest]
    public async Task Update_dialog_should_parse_the_shared_feed_and_expose_host_appropriate_actions()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        ConfigFile config = new(fileName: "");
        config.SetValue("Version \"99.1\".ReleaseType", "Major");
        config.SetValue("Version \"99.1\".DownloadPage", "https://example.test/GitExtensions-x64-99.1.msi");
        config.SetValue("Version \"99.1\".NetRuntimeVersion", "99.0.2");

        FormUpdates form = CreateForm(
            new Version(98, 0),
            _ => Task.FromResult(config.GetAsString()));
        GitExtensionsFormBase owner = new();

        form.SearchForUpdatesAndShow(owner, alwaysShow: false);
        await GetOperations(form).JoinPendingOperationsAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        FormUpdates.TestAccessor accessor = form.GetTestAccessor();
        GetField<bool>(form, "_updateFound").Should().BeTrue();
        form.UpdateLabel.Text.Should().Be("There is a new version 99.1 of Git Extensions available");
        form.linkChangeLog.IsVisible.Should().BeTrue();
        form.linkDirectDownload.IsVisible.Should().BeTrue();
        string architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        string downloadUrl = $"https://example.test/GitExtensions-{architecture}-99.1.msi";
        GetField<string>(form, "_updateUrl").Should().Be(downloadUrl);
        using DesktopRouteTests.RecordingShell shell = new();
        accessor.LaunchUrl(FormUpdates.LaunchType.DirectDownload);
        shell.Targets.Should().Equal(OperatingSystem.IsWindows() && !AppSettings.IsPortable()
            ? downloadUrl
            : "https://github.com/gitextensions/gitextensions/releases");
        form.btnUpdateNow.IsVisible.Should().Be(
            OperatingSystem.IsWindows() && !AppSettings.IsPortable());
        accessor.linkRequiredNetRuntime.IsVisible.Should().Be(OperatingSystem.IsWindows());
        if (OperatingSystem.IsWindows())
        {
            accessor.NetRuntimeDownloadUrl.Should().MatchRegex("[?&]arch=[a-z0-9]+&rid=win-[a-z0-9]+(?:&|$)");
        }
    }

    [AvaloniaTest]
    public void Update_dialog_should_link_only_the_exact_required_runtime_version()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("The required .NET Desktop Runtime link is Windows-only.");
        }

        FormUpdates form = CreateForm(new Version(98, 0), _ => Task.FromResult(string.Empty));
        FormUpdates.TestAccessor accessor = form.GetTestAccessor();
        accessor.DisplayNetRuntimeLink(accessor.linkRequiredNetRuntime.Text!, new Version(99, 2, 3));

        accessor.linkRequiredNetRuntime.Text.Should().Be("Required: .NET 99.2 Desktop Runtime 99.2.3 or later 99.x");
        HyperlinkButton link = accessor.linkRequiredNetRuntime.FindControl<HyperlinkButton>("linkLabel")!;
        link.Content.Should().Be("99.2.3");
    }

    [AvaloniaTest]
    public void Update_dialog_should_preserve_existing_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        FormUpdates form = CreateForm(new Version(98, 0), _ => Task.FromResult(string.Empty));

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(FormUpdates), "$this", "Text", "Check for update");
        translation.Received(1).AddTranslationItem(
            nameof(FormUpdates), "UpdateLabel", "Text", "Searching for updates");
        translation.Received(1).AddTranslationItem(
            nameof(FormUpdates), "linkRequiredDotNetRuntime", "Text",
            "Required: .NET {0} Desktop Runtime {1} or later {2}.x");
        translation.Received(1).AddTranslationItem(
            nameof(FormUpdates), "linkRequiredDotNetRuntime", "ToolTipText",
            Arg.Is<string>(text => text.StartsWith("Download latest .NET Desktop Runtime.", StringComparison.Ordinal)));
    }

    [AvaloniaTest]
    public void Update_install_policy_should_never_launch_the_windows_installer_on_other_hosts()
    {
        UpdateInstaller.CanInstallUpdate(isWindows: true, isPortable: false).Should().BeTrue();
        UpdateInstaller.CanInstallUpdate(isWindows: true, isPortable: true).Should().BeFalse();
        UpdateInstaller.CanInstallUpdate(isWindows: false, isPortable: false).Should().BeFalse();
        UpdateInstaller.CanInstallUpdate(isWindows: false, isPortable: true).Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Installer_handoff_should_close_the_download_and_honor_cancellation(bool cancelAfterDownload)
    {
        string fileName = $"GitExtensions-test-{Guid.NewGuid():N}.msi";
        Uri updateUri = new($"https://updates.example.invalid/{fileName}");
        string legacyPath = Path.Combine(Path.GetTempPath(), fileName);
        const string payload = "completed test installer";
        const string previousDownload = "an earlier download";
        File.WriteAllText(legacyPath, previousDownload);

        using CancellationTokenSource cancellation = new();
        byte[] content = Encoding.UTF8.GetBytes(payload);
        using MemoryStream source = cancelAfterDownload ? new CancelWhenClosedStream(content, cancellation) : new MemoryStream(content);
        using HttpClient client = new(new InstallerResponseHandler(source));
        string? openedPath = null;
        try
        {
            Func<Task> install = () => FormUpdates.DownloadAndInstallUpdateAsync(client, updateUri, StartInstaller, cancellation.Token);
            if (cancelAfterDownload)
            {
                await install.Should().ThrowAsync<OperationCanceledException>();
                openedPath.Should().BeNull();
            }
            else
            {
                await install();
                openedPath.Should().NotBeNull();
            }

            File.ReadAllText(legacyPath).Should().Be(previousDownload);
            if (cancelAfterDownload)
            {
                Directory.EnumerateDirectories(Path.GetTempPath(), "gitextensions-open-*")
                    .Should().NotContain(directory => File.Exists(Path.Join(directory, fileName)));
            }
        }
        finally
        {
            File.Delete(legacyPath);
            if (openedPath is not null)
            {
                File.Delete(openedPath);
                if (Path.GetDirectoryName(openedPath) is string directory
                    && Path.GetFileName(directory).StartsWith("gitextensions-open-", StringComparison.Ordinal))
                {
                    Directory.Delete(directory);
                }
            }
        }

        void StartInstaller(ProcessStartInfo startInfo)
        {
            Path.GetFileName(startInfo.FileName).Should().Be("msiexec.exe");
            openedPath = startInfo.ArgumentList[1];
            startInfo.ArgumentList.Should().Equal("/i", openedPath, "/qb", "LAUNCH=1");
            Path.GetFileName(openedPath).Should().Be(fileName);
            if (!cancelAfterDownload)
            {
                using FileStream installer = File.OpenRead(openedPath);
                using StreamReader reader = new(installer);
                reader.ReadToEnd().Should().Be(payload);
            }
        }
    }

    [AvaloniaTest]
    public void Browse_should_expose_manual_and_weekly_update_checks_through_the_same_service()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using ServiceContainer services = CreateServiceContainer();
        IUpdateCheckService updateService = Substitute.For<IUpdateCheckService>();
        services.AddService<IUpdateCheckService>(updateService);
        string workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.UpdateTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);

        bool originalCheckForUpdates = AppSettings.CheckForUpdates;
        DateTime originalLastUpdateCheck = AppSettings.LastUpdateCheck;
        try
        {
            AppSettings.CheckForUpdates.Value = true;
            AppSettings.LastUpdateCheck = DateTime.Now.AddDays(-8);
            GitModule module = new(services.GetRequiredService<IGitExecutorProvider>(), workingDirectory);
            FormBrowse form = new(new GitUICommands(services, module), new BrowseArguments());
            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Version applicationVersion = typeof(FormBrowse).Assembly.GetName().Version!;
                updateService.Received(1).SearchForUpdatesAndShow(form, applicationVersion, alwaysShow: false);
                AppSettings.LastUpdateCheck.Should().BeAfter(DateTime.Now.AddDays(-1));

                HelpToolStripMenuItem helpMenu = form.FindControl<HelpToolStripMenuItem>("helpToolStripMenuItem")
                    ?? throw new InvalidOperationException("The Help menu was not created.");
                MenuItem manualCheck = helpMenu.GetTestAccessor().CheckUpdatesMenuItem;
                manualCheck.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                updateService.Received(1).SearchForUpdatesAndShow(form, applicationVersion, alwaysShow: true);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CheckForUpdates.Value = originalCheckForUpdates;
            AppSettings.LastUpdateCheck = originalLastUpdateCheck;
            Directory.Delete(workingDirectory, recursive: true);
        }
    }

    private static FormUpdates CreateForm(Version currentVersion, Func<CancellationToken, Task<string>> loadReleases)
    {
        FormUpdates form = new(currentVersion);
        // Substitute only external feed I/O while retaining the original constructor and real update flow.
        typeof(FormUpdates).GetField("_loadReleases", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(form, loadReleases);
        return form;
    }

    private static TaskManager GetOperations(FormUpdates form) => GetField<TaskManager>(form, "_operations");

    private static T GetField<T>(FormUpdates form, string name)
        => (T)typeof(FormUpdates).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;

    private static ServiceContainer CreateServiceContainer()
    {
        ServiceContainer services = new();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        services.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        services.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        services.AddService<IAppTitleGenerator>(new AppTitleGenerator(repositoryDescriptionProvider));
        services.AddService<ILinkFactory>(new LinkFactory());
        GitCommands.ServiceContainerRegistry.RegisterServices(services);
        GitUI.ServiceContainerRegistry.RegisterServices(services);
        return services;
    }

    private sealed class InstallerResponseHandler(Stream installer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new InstallerContent(installer) });
    }

    private sealed class InstallerContent : StreamContent
    {
        private readonly Stream _installer;

        public InstallerContent(Stream installer)
            : base(installer)
        {
            _installer = installer;
        }

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
            => Task.FromResult(_installer);
    }

    private sealed class CancelWhenClosedStream(byte[] content, CancellationTokenSource cancellation) : MemoryStream(content)
    {
        public override async ValueTask DisposeAsync()
        {
            await cancellation.CancelAsync();
            await base.DisposeAsync();
        }
    }
}
