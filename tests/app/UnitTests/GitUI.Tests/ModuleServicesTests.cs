using System.ComponentModel.Design;
using GitCommands;
using GitCommands.ExternalLinks;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.ScriptsEngine;
using NSubstitute;
using ResourceManager;

namespace GitUITests;

[Apartment(ApartmentState.STA)]
public class ModuleServicesTests
{
    [Test]
    public void GetService_should_resolve_module_providers_locally_and_forward_other_services()
    {
        IServiceProvider root = Substitute.For<IServiceProvider>();
        IGitExecutorProvider executors = Substitute.For<IGitExecutorProvider>();
        root.GetService(typeof(IGitExecutorProvider)).Returns(executors);
        GitUICommands commands = new(root, Substitute.For<IGitModule>());

        ICurrentGitModuleProvider first = commands.GetRequiredService<ICurrentGitModuleProvider>();
        ICurrentGitModuleProvider second = commands.GetRequiredService<ICurrentGitModuleProvider>();

        second.Should().NotBeSameAs(first);
        second.Get().Should().BeSameAs(commands.Module);
        commands.GetRequiredService<IGitExecutorProvider>().Should().BeSameAs(executors);
        root.DidNotReceive().GetService(typeof(ICurrentGitModuleProvider));
    }

    [Test]
    public void ExecuteCommand_should_reuse_bound_scripts_but_run_against_the_current_commands()
    {
        const int command = 42;
        IServiceProvider root = Substitute.For<IServiceProvider>();
        IScriptOptionsProvider options = Substitute.For<IScriptOptionsProvider>();
        IScriptsManager scripts = Substitute.For<IScriptsManager>();
        IScriptsRunner runner = Substitute.For<IScriptsRunner>();
        ScriptInfo script = new() { HotkeyCommandIdentifier = command };
        scripts.GetScript(command).Returns(script);
        root.GetService(typeof(IScriptsManager)).Returns(scripts);
        root.GetService(typeof(IScriptsRunner)).Returns(runner);
        IGitUICommands first = new GitUICommands(root, Substitute.For<IGitModule>());
        IGitUICommands second = first.WithGitModule(Substitute.For<IGitModule>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(first);
        using TestScriptControl view = new(options) { UICommandsSource = source };
        root.ClearReceivedCalls();

        view.RunCommand(command).Should().BeTrue();
        source.UICommands.Returns(second);
        view.RunCommand(command).Should().BeTrue();

        runner.Received(1).RunScript(script, view, first, options);
        runner.Received(1).RunScript(script, view, second, options);
        root.DidNotReceive().GetService(Arg.Any<Type>());
    }

    [Test]
    public void UICommands_should_bind_form_services_on_first_assignment_only()
    {
        IServiceProvider root = Substitute.For<IServiceProvider>();
        IHotkeySettingsLoader hotkeys = Substitute.For<IHotkeySettingsLoader>();
        IScriptsRunner runner = Substitute.For<IScriptsRunner>();
        IScriptsManager scripts = Substitute.For<IScriptsManager>();
        root.GetService(typeof(IHotkeySettingsLoader)).Returns(hotkeys);
        root.GetService(typeof(IScriptsRunner)).Returns(runner);
        root.GetService(typeof(IScriptsManager)).Returns(scripts);
        IGitUICommands first = new GitUICommands(root, Substitute.For<IGitModule>());
        IGitUICommands second = first.WithGitModule(Substitute.For<IGitModule>());
        using TestModuleForm form = new(null);

        form.AssignCommands(first);
        root.ClearReceivedCalls();
        form.AssignCommands(second);

        form.HotkeySettingsReader.Should().BeSameAs(hotkeys);
        form.ScriptsRunner.Should().BeSameAs(runner);
        form.Module.Should().BeSameAs(second.Module);
        root.DidNotReceive().GetService(Arg.Any<Type>());
    }

    [Test]
    public void ServiceProvider_should_resolve_revision_links_per_view_before_binding_to_a_repository()
    {
        using TestModuleControl first = new();
        using TestModuleControl second = new();

        IGitRevisionExternalLinksParser parser = first.Services.GetRequiredService<IGitRevisionExternalLinksParser>();

        first.Services.GetRequiredService<IGitRevisionExternalLinksParser>().Should().BeSameAs(parser);
        second.Services.GetRequiredService<IGitRevisionExternalLinksParser>().Should().NotBeSameAs(parser);
    }

    [Test]
    public void ServiceProvider_should_let_plain_child_controls_use_their_forms_services()
    {
        using ServiceContainer root = new();
        root.AddService(Substitute.For<IHotkeySettingsLoader>());
        root.AddService(Substitute.For<IScriptsRunner>());
        IScriptsManager scripts = Substitute.For<IScriptsManager>();
        root.AddService(scripts);
        GitUICommands commands = new(root, Substitute.For<IGitModule>());
        using TestModuleForm form = new(commands);
        using TestPlainControl child = new();
        form.Controls.Add(child);

        child.Services.GetRequiredService<ICommitDataManager>().Should().BeSameAs(form.Services.GetRequiredService<ICommitDataManager>());
        child.Services.GetRequiredService<IScriptsManager>().Should().BeSameAs(scripts);
    }

    [Test]
    public void ServiceProvider_should_follow_only_its_own_commands_source()
    {
        using ServiceContainer root = new();
        using TestModuleControl first = new();
        using TestModuleControl second = new();
        IServiceProvider ownerServices = first.Services;
        ICommitDataManager firstManager = ownerServices.GetRequiredService<ICommitDataManager>();
        ICurrentGitModuleProvider live = ownerServices.GetRequiredService<ICurrentGitModuleProvider>();
        Action unbound = () => live.Get();
        unbound.Should().Throw<InvalidOperationException>();

        IGitUICommands a = new GitUICommands(root, Substitute.For<IGitModule>());
        IGitUICommandsSource firstSource = Substitute.For<IGitUICommandsSource>();
        IGitUICommandsSource secondSource = Substitute.For<IGitUICommandsSource>();
        firstSource.UICommands.Returns(a);
        first.UICommandsSource = firstSource;
        ICurrentGitModuleProvider pinned = PinnedGitModuleProvider.Capture(live);
        live.Get().Should().BeSameAs(a.Module);

        IGitUICommands b = a.WithGitModule(Substitute.For<IGitModule>());
        secondSource.UICommands.Returns(b);
        second.UICommandsSource = secondSource;
        second.UICommands.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(b.Module);
        first.UICommands.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(a.Module);

        firstSource.UICommands.Returns(b);
        live.Get().Should().BeSameAs(b.Module);
        pinned.Get().Should().BeSameAs(a.Module);
        firstSource.UICommands.Returns(a);
        live.Get().Should().BeSameAs(a.Module);
        second.Services.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(b.Module);
        ownerServices.GetRequiredService<ICommitDataManager>().Should().BeSameAs(firstManager);
        second.Services.GetRequiredService<ICommitDataManager>().Should().NotBeSameAs(firstManager);
        root.GetService<ICurrentGitModuleProvider>().Should().BeNull();
    }

    private sealed class TestModuleControl : GitModuleControl
    {
        public IServiceProvider Services => ServiceProvider;
    }

    private sealed class TestModuleForm(IGitUICommands? commands) : GitModuleForm(commands, enablePositionRestore: false)
    {
        public IServiceProvider Services => ServiceProvider;

        public void AssignCommands(IGitUICommands commands) => UICommands = commands;
    }

    private sealed class TestPlainControl : GitExtensionsControl
    {
        public IServiceProvider Services => ServiceProvider;
    }

    private sealed class TestScriptControl(IScriptOptionsProvider options) : GitModuleControl
    {
        public bool RunCommand(int command) => ExecuteCommand(command);

        protected override IScriptOptionsProvider GetScriptOptionsProvider() => options;
    }
}
