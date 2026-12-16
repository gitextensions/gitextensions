using System.ComponentModel.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.GitImpact;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using SkiaSharp;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class GitImpactPluginTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.GitImpactTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormImpact_should_construct_with_original_layout_and_translation_keys()
    {
        using FormImpact form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.Width.Should().Be(863);
        form.Height.Should().Be(484);
        form.FindControl<ImpactControl>("Impact").Should().NotBeNull();
        form.FindControl<Border>("pnlAuthorColor")!.Width.Should().Be(20);
        form.FindControl<CheckBox>("cbIncludingSubmodules")!.Content.Should().Be("Including submodules");
        form.GetTestAccessor().IsAuthorVisible.Should().BeFalse();

        translation.Received(1).AddTranslationItem(
            nameof(FormImpact), "_authorCommits", "Text", "{0} ({1} Commits, {2} Changed Lines)");
        translation.Received(1).AddTranslationItem(
            nameof(FormImpact), "cbIncludingSubmodules", "Text", "Including submodules");
        translation.Received(1).AddTranslationItem(
            nameof(FormImpact), "lblAuthor", "Text", "Author");
    }

    [AvaloniaTest]
    public void GitImpactPlugin_should_expose_its_embedded_icon()
    {
        GitImpactPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("F1ACFE42-6A5E-4C30-AC10-9A7C4BB8B480"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public async Task FormImpact_should_show_the_selected_author_and_apply_the_submodule_option()
    {
        GitModule module = CreateRepository();
        using FormImpact form = new(module);
        form.Show();
        ImpactControl impact = form.FindControl<ImpactControl>("Impact")!;
        TextBlock author = form.FindControl<TextBlock>("lblAuthor")!;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while (!impact.Authors.Contains("Avalonia Test"))
        {
            await Task.Delay(20, timeout.Token);
        }

        author.IsVisible.Should().BeFalse();
        form.UpdateLayout();
        using var frame = form.CaptureRenderedFrame();
        Point hit = impact.GetTestAccessor().GetAuthorHitPoint("Avalonia Test");
        form.MouseMove(impact.TranslatePoint(hit, form)!.Value);
        Dispatcher.UIThread.RunJobs();

        author.IsVisible.Should().BeTrue();
        author.Text.Should().Be("Avalonia Test (2 Commits, 3 Changed Lines)");
        CheckBox submodules = form.FindControl<CheckBox>("cbIncludingSubmodules")!;
        form.ClickControl(submodules);
        submodules.IsChecked.Should().BeTrue();
        impact.ShowSubmodules.Should().BeTrue();
    }

    [AvaloniaTest]
    public async Task ImpactLoader_should_read_repository_commit_impact()
    {
        GitModule module = CreateRepository();
        using ImpactLoader loader = new(module)
        {
            RespectMailmap = true,
        };
        TaskCompletionSource<IList<ImpactLoader.Commit>> loaded = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        loader.CommitLoaded += commits => loaded.TrySetResult(commits);
        loader.Exited += (_, _) => exited.TrySetResult();

        loader.Execute();
        IList<ImpactLoader.Commit> commits = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));

        commits.Should().HaveCount(2);
        commits.Should().OnlyContain(commit => commit.Author == "Avalonia Test");
        commits.Sum(commit => commit.Data.Commits).Should().Be(2);
        commits.Sum(commit => commit.Data.AddedLines).Should().Be(3);
        commits.Sum(commit => commit.Data.DeletedLines).Should().Be(0);
    }

    [AvaloniaTest]
    public async Task ImpactLoader_should_discover_submodules_off_the_dispatcher()
    {
        GitModule repository = CreateRepository();
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(repository.WorkingDir);
        module.GitExecutable.Returns(repository.GitExecutable);
        TaskCompletionSource<bool> discovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.GetSubmodulesLocalPaths().Returns(_ =>
        {
            discovery.TrySetResult(Dispatcher.UIThread.CheckAccess());
            return [];
        });

        using ImpactLoader loader = new(module) { ShowSubmodules = true };
        TaskCompletionSource<bool> published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        loader.CommitLoaded += _ => published.TrySetResult(Dispatcher.UIThread.CheckAccess());

        loader.Execute();
        (await discovery.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeFalse();
        (await published.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
    }

    [AvaloniaTest]
    public async Task ImpactLoader_should_publish_the_main_repository_while_submodule_discovery_is_pending()
    {
        GitModule repository = CreateRepository();
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(repository.WorkingDir);
        module.GitExecutable.Returns(repository.GitExecutable);
        TaskCompletionSource discovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseDiscovery = new();
        module.GetSubmodulesLocalPaths().Returns(_ =>
        {
            discovery.TrySetResult();
            if (!releaseDiscovery.Wait(TimeSpan.FromSeconds(20)))
            {
                throw new TimeoutException("Submodule discovery was not released.");
            }

            return [];
        });

        using ImpactLoader loader = new(module) { ShowSubmodules = true };
        TaskCompletionSource<IList<ImpactLoader.Commit>> loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        loader.CommitLoaded += commits => loaded.TrySetResult(commits);
        loader.Exited += (_, _) => exited.TrySetResult();

        loader.Execute();
        try
        {
            await discovery.Task.WaitAsync(TimeSpan.FromSeconds(10));
            IList<ImpactLoader.Commit> commits = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            commits.Should().HaveCount(2);
            exited.Task.IsCompleted.Should().BeFalse();
        }
        finally
        {
            releaseDiscovery.Set();
        }

        await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [AvaloniaTest]
    public async Task ImpactLoader_should_cancel_and_join_the_owned_Git_request_on_disposal()
    {
        IGitModule module = Substitute.For<IGitModule>();
        IExecutable executable = Substitute.For<IExecutable>();
        IProcess process = Substitute.For<IProcess>();
        using StreamReader output = new(new MemoryStream());
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.WorkingDir.Returns("impact-repository");
        module.GitExecutable.Returns(executable);
        executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<System.Text.Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(process);
        process.StandardOutput.Returns(output);
        process.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(async call =>
        {
            CancellationToken token = call.Arg<CancellationToken>();
            started.TrySetResult(token);
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return 0;
        });

        using ImpactLoader loader = new(module);
        int publications = 0;
        loader.CommitLoaded += _ => publications++;
        loader.Exited += (_, _) => publications++;
        loader.Execute();
        CancellationToken request = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        request.IsCancellationRequested.Should().BeFalse();

        loader.Dispose();

        request.IsCancellationRequested.Should().BeTrue();
        process.Received(1).Dispose();
        publications.Should().Be(0);
    }

    [AvaloniaTest]
    public void ImpactControl_should_aggregate_draw_and_select_authors()
    {
        using ImpactControl control = new();
        Window window = new()
        {
            Width = 400,
            Height = 240,
            Content = control,
        };
        try
        {
            window.Show();
            ImpactControlTestSupport.Accessor accessor = control.GetTestAccessor();
            DateOnly firstWeek = new(2026, 7, 6);
            int invalidated = 0;
            control.Invalidated += (_, _) => invalidated++;

            accessor.AddCommits(
            [
                new ImpactLoader.Commit(firstWeek, "Alice", new ImpactLoader.DataPoint(1, 8, 2)),
                new ImpactLoader.Commit(firstWeek.AddDays(7), "Alice", new ImpactLoader.DataPoint(1, 4, 1)),
            ]);

            accessor.PathCount.Should().Be(1);
            accessor.GraphWidth.Should().Be(170);
            control.Authors.Should().Equal("Alice");
            System.Drawing.Color author = System.Drawing.Color.FromArgb("Alice".GetHashCode() | unchecked((int)0xFF000000)).AdaptBackColor();
            control.GetAuthorColor("Alice").Should().Be(Color.FromArgb(author.A, author.R, author.G, author.B));
            control.GetAuthorInfo("Alice").Should().BeEquivalentTo(new ImpactLoader.DataPoint(2, 12, 3));
            invalidated.Should().Be(1);
            window.CaptureRenderedFrame().Should().NotBeNull();

            Point hitPoint = accessor.GetAuthorHitPoint("Alice");
            control.TrySetAuthorByScreenPosition((int)hitPoint.X, (int)hitPoint.Y).Should().BeTrue();
            control.SelectedAuthor.Should().Be("Alice");
            control.TrySetAuthorByScreenPosition((int)hitPoint.X, (int)hitPoint.Y).Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void ImpactControl_should_fill_the_plot_with_the_window_background()
    {
        const string WindowBrush = "GitExtensionsWindowBackgroundBrush";
        const string PanelBrush = "GitExtensionsPanelBackgroundBrush";
        IResourceDictionary resources = Application.Current!.Resources;
        bool hadWindowBrush = resources.TryGetValue(WindowBrush, out object? originalWindowBrush);
        bool hadPanelBrush = resources.TryGetValue(PanelBrush, out object? originalPanelBrush);
        resources[WindowBrush] = Brushes.LightSalmon;
        resources[PanelBrush] = Brushes.MediumPurple;
        using ImpactControl control = new();
        Window window = new() { Width = 400, Height = 240, Content = control };
        try
        {
            window.Show();
            using WriteableBitmap frame = window.CaptureRenderedFrame()
                ?? throw new AssertionException("The impact plot did not render.");
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap bitmap = SKBitmap.Decode(stream);
            bitmap.GetPixel(15, 40).Should().Be(SKColors.LightSalmon);
        }
        finally
        {
            window.Close();
            Restore(WindowBrush, hadWindowBrush, originalWindowBrush);
            Restore(PanelBrush, hadPanelBrush, originalPanelBrush);
        }

        void Restore(string name, bool present, object? brush)
        {
            if (present)
            {
                resources[name] = brush;
            }
            else
            {
                resources.Remove(name);
            }
        }
    }

    [Test]
    public void ImpactControl_should_expose_the_original_protected_dispose_overload()
    {
        System.Reflection.MethodInfo dispose = typeof(ImpactControl)
            .GetMethod(nameof(IDisposable.Dispose),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, [typeof(bool)])
            .Should().BeAssignableTo<System.Reflection.MethodInfo>().Subject;

        dispose.IsFamily.Should().BeTrue();
        dispose.IsVirtual.Should().BeTrue();
    }

    [Test]
    public void AddIntermediateEmptyWeeks_should_bridge_each_author_span()
    {
        DateOnly firstWeek = new(2026, 7, 6);
        SortedDictionary<DateOnly, Dictionary<string, ImpactLoader.DataPoint>> impact = new()
        {
            [firstWeek] = new() { ["Alice"] = new ImpactLoader.DataPoint(1, 2, 0) },
            [firstWeek.AddDays(7)] = new() { ["Bob"] = new ImpactLoader.DataPoint(1, 1, 0) },
            [firstWeek.AddDays(14)] = new() { ["Alice"] = new ImpactLoader.DataPoint(1, 3, 0) },
        };

        ImpactLoader.AddIntermediateEmptyWeeks(ref impact, ["Alice", "Bob"]);

        ImpactLoader.DataPoint bridge = impact[firstWeek.AddDays(7)]["Alice"];
        bridge.Commits.Should().Be(0);
        bridge.ChangedLines.Should().Be(0);
        impact[firstWeek].Should().NotContainKey("Bob");
        impact[firstWeek.AddDays(14)].Should().NotContainKey("Bob");
    }

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "impact.txt"), "one\ntwo\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "impact.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        File.AppendAllText(Path.Combine(_workingDirectory, "impact.txt"), "three\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "impact.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "second" }).Should().BeTrue();
        return module;
    }
}
