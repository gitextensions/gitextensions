using System.ComponentModel.Design;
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
        services.AddService(typeof(ICommitDataManager), static (scope, _) => new CommitDataManager(scope));
        services.AddService(typeof(ICommitTemplateManager), static (scope, _) => new CommitTemplateManager(scope));
        services.AddService(typeof(IConfigFileRemoteSettingsManager), static (scope, _) => new ConfigFileRemoteSettingsManager(scope));
        services.AddService(typeof(IFullPathResolver), static (scope, _) => new FullPathResolver(scope.GetRequiredService<ICurrentGitModuleProvider>()));
        services.AddService(typeof(IGitDescribeProvider), static (scope, _) => new GitDescribeProvider(scope));
        services.AddService(typeof(IGitGpgController), static (scope, _) => new GitGpgController(scope));
        services.AddService(typeof(IGitRevisionInfoProvider), static (scope, _) => new GitRevisionInfoProvider(scope));
        services.AddService(typeof(IGitRevisionTester), static (scope, _) => new GitRevisionTester(scope.GetRequiredService<IFullPathResolver>()));
        services.AddService(typeof(IRepoNameExtractor), static (scope, _) => new RepoNameExtractor(scope));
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
