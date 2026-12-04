using System.ComponentModel.Design;
using GitCommands;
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
        Action unbound = () => ownerServices.GetRequiredService<ICurrentGitModuleProvider>();
        unbound.Should().Throw<InvalidOperationException>();

        IGitUICommands a = new GitUICommands(root, Substitute.For<IGitModule>());
        IGitUICommandsSource firstSource = Substitute.For<IGitUICommandsSource>();
        IGitUICommandsSource secondSource = Substitute.For<IGitUICommandsSource>();
        firstSource.UICommands.Returns(a);
        first.UICommandsSource = firstSource;
        ICurrentGitModuleProvider original = ownerServices.GetRequiredService<ICurrentGitModuleProvider>();
        original.Get().Should().BeSameAs(a.Module);

        IGitUICommands b = a.WithGitModule(Substitute.For<IGitModule>());
        secondSource.UICommands.Returns(b);
        second.UICommandsSource = secondSource;
        second.UICommands.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(b.Module);
        first.UICommands.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(a.Module);

        firstSource.UICommands.Returns(b);
        ownerServices.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(b.Module);
        original.Get().Should().BeSameAs(a.Module);
        firstSource.UICommands.Returns(a);
        ownerServices.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(a.Module);
        second.Services.GetRequiredService<ICurrentGitModuleProvider>().Get().Should().BeSameAs(b.Module);
        ownerServices.GetRequiredService<ICommitDataManager>().Should().BeSameAs(firstManager);
        second.Services.GetRequiredService<ICommitDataManager>().Should().NotBeSameAs(firstManager);
        root.GetService<ICurrentGitModuleProvider>().Should().BeNull();
    }

    private sealed class TestModuleControl : GitModuleControl
    {
        public IServiceProvider Services => ServiceProvider;
    }

    private sealed class TestModuleForm(IGitUICommands commands) : GitModuleForm(commands)
    {
        public IServiceProvider Services => ServiceProvider;
    }

    private sealed class TestPlainControl : GitExtensionsControl
    {
        public IServiceProvider Services => ServiceProvider;
    }
}
