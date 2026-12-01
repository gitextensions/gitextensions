using System.ComponentModel.Design;
using System.IO.Abstractions;
using GitCommands;
using GitCommands.Git;
using GitCommands.Submodules;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs.BrowseDialog;
using ResourceManager;

namespace GitExtensions;

internal static class ServiceContainerRegistry
{
    public static void RegisterServices(ServiceContainer serviceContainer)
    {
        GitExtUtils.ServiceContainerRegistry.RegisterServices(serviceContainer);

        FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);

        serviceContainer.AddService<IFileSystem>(fileSystem);
        serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        serviceContainer.AddService<IAppTitleGenerator>(new AppTitleGenerator(repositoryDescriptionProvider));
        serviceContainer.AddService<ILinkFactory>(new LinkFactory());

        GitCommands.ServiceContainerRegistry.RegisterServices(serviceContainer);
        serviceContainer.AddService<Func<ISubmoduleStatusProvider>>(
            () => new SubmoduleStatusProvider(serviceContainer.GetRequiredService<IGitExecutorProvider>()));
        GitUI.ServiceContainerRegistry.RegisterServices(serviceContainer);
        serviceContainer.AddService<IUpdateCheckService>(new UpdateCheckService());
    }
}
