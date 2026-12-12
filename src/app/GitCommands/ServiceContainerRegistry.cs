using System.ComponentModel.Design;
using GitCommands.ExternalLinks;
using GitCommands.Git;
using GitCommands.Git.Gpg;
using GitCommands.Remotes;
using GitCommands.Submodules;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;

namespace GitCommands;

public static class ServiceContainerRegistry
{
    /// <summary>
    ///  Registers repository-dependent services in an owner's container, never in the application container.
    /// </summary>
    public static void RegisterModuleServices(IServiceContainer services)
    {
        ICurrentGitModuleProvider provider = services.GetRequiredService<ICurrentGitModuleProvider>();
        services.AddService(typeof(ICommitDataManager), (_, _) => new CommitDataManager(provider));
        services.AddService(typeof(ICommitTemplateManager), (_, _) => new CommitTemplateManager(provider));
        services.AddService(typeof(IConfigFileRemoteSettingsManager), (_, _) => new ConfigFileRemoteSettingsManager(provider));
        services.AddService(typeof(IConfiguredLinkDefinitionsProvider), static (scope, _) =>
            new ConfiguredLinkDefinitionsProvider(scope.GetRequiredService<IExternalLinksStorage>()));
        services.AddService(typeof(IExternalLinkRevisionParser), static (scope, _) =>
            new ExternalLinkRevisionParser(scope.GetRequiredService<IConfigFileRemoteSettingsManager>()));
        services.AddService(typeof(IExternalLinksStorage), static (_, _) => new ExternalLinksStorage());
        services.AddService(typeof(IFullPathResolver), (_, _) => new FullPathResolver(provider));
        services.AddService(typeof(IGitDescribeProvider), (_, _) => new GitDescribeProvider(provider));
        services.AddService(typeof(IGitGpgController), (_, _) => new GitGpgController(provider));
        services.AddService(typeof(IGitRevisionExternalLinksParser), static (scope, _) =>
            new GitRevisionExternalLinksParser(scope.GetRequiredService<IConfiguredLinkDefinitionsProvider>(), scope.GetRequiredService<IExternalLinkRevisionParser>()));
        services.AddService(typeof(IGitRevisionInfoProvider), (_, _) => new GitRevisionInfoProvider(provider));
        services.AddService(typeof(IGitRevisionTester), static (scope, _) => new GitRevisionTester(scope.GetRequiredService<IFullPathResolver>()));
        services.AddService(typeof(IRepoNameExtractor), (_, _) => new RepoNameExtractor(provider));
    }

    public static void RegisterServices(ServiceContainer serviceContainer)
    {
        IGitDirectoryResolver gitDirectoryResolver = serviceContainer.GetRequiredService<IGitDirectoryResolver>();
        GitExecutorProvider executorProvider = new(gitDirectoryResolver);
        serviceContainer.AddService<IGitExecutorProvider>(executorProvider);
        serviceContainer.AddService<ISubmoduleStatusProvider>(new SubmoduleStatusProvider(executorProvider));

        serviceContainer.AddService<IGitBranchNameNormaliser>(new GitBranchNameNormaliser());
    }
}
