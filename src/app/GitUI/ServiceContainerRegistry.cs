using System.ComponentModel;
using System.ComponentModel.Design;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.ConEmu;
using GitUI.ConsoleEmulation.Mintty;
using GitUI.Hotkey;
using GitUI.Models;
using GitUI.ScriptsEngine;
using GitUI.Shells;
using GitUI.UserControls;
using ResourceManager;
using ResourceManager.CommitDataRenders;

namespace GitUI;

public static class ServiceContainerRegistry
{
    /// <summary>
    ///  Creates services for one form or control. Both the module and inherited services follow its
    ///  current commands, even when navigation replaces the commands after construction.
    /// </summary>
    internal static IServiceProvider CreateModuleServices(Component owner, Func<IGitUICommands> getCommands)
    {
        CurrentCommandServices context = new(getCommands);
        ServiceContainer services = new(context);
        services.AddService<ICurrentGitModuleProvider>(context);
        GitCommands.ServiceContainerRegistry.RegisterModuleServices(services);
        services.AddService(typeof(ICommitDataBodyRenderer), static (scope, _) => new CommitDataBodyRenderer(scope, scope.GetRequiredService<ILinkFactory>()));
        services.AddService(typeof(IGitBlameParser), static (scope, _) => new GitBlameParser(scope));
        services.AddService(typeof(IRevisionDiffController), static (scope, _) => new RevisionDiffController(scope));
        owner.Disposed += (_, _) => services.Dispose();
        return services;
    }

    public static void RegisterServices(ServiceContainer serviceContainer)
    {
        ScriptsManager scriptsManager = new();
        HotkeySettingsManager hotkeySettingsManager = new(scriptsManager);

        OutputHistoryModel outputHistoryModel = new(AppSettings.OutputHistoryDepth);
        serviceContainer.GetRequiredService<ISubscribableTraceListener>().TraceReceived += (in string message) =>
        {
            // In release builds, all Trace.Write* output is recorded.
            // In debug builds, forward only exceptions and DebugHelper.Trace messages but not all the noisy Debug.Write* output.
#if DEBUG
            const char noBreakSpace = '\u00a0';
            if (message.Contains("Exception") || message.Contains($":{noBreakSpace}"))
#endif
            {
                outputHistoryModel.RecordHistory(message);
            }
        };

        serviceContainer.AddService<IWindowsJumpListManager>(new WindowsJumpListManager(serviceContainer.GetRequiredService<IRepositoryDescriptionProvider>()));
        serviceContainer.AddService<IScriptsManager>(scriptsManager);
        serviceContainer.AddService<IScriptsRunner>(scriptsManager);
        serviceContainer.AddService<IHotkeySettingsManager>(hotkeySettingsManager);
        serviceContainer.AddService<IHotkeySettingsLoader>(hotkeySettingsManager);
        serviceContainer.AddService<ISimplePromptCreator>(new SimplePromptCreator());
        serviceContainer.AddService<IFilePromptCreator>(new FilePromptCreator());
        serviceContainer.AddService<IOutputHistoryProvider>(outputHistoryModel);
        serviceContainer.AddService<IOutputHistoryRecorder>(outputHistoryModel);

        IRepositoryCurrentBranchNameCache branchNameCache = new RepositoryCurrentBranchNameCache(new RepositoryCurrentBranchNameProvider(serviceContainer.GetRequiredService<IGitExecutorProvider>()));
        InvalidRepositoryRemover invalidRepositoryRemover = new();
        serviceContainer.AddService<IRepositoryCurrentBranchNameCache>(branchNameCache);
        serviceContainer.AddService<IInvalidRepositoryRemover>(invalidRepositoryRemover);
        serviceContainer.AddService<IRepositoryHistoryUIService>(new RepositoryHistoryUIService(serviceContainer.GetRequiredService<IGitExecutorProvider>(), branchNameCache, invalidRepositoryRemover));

        serviceContainer.AddService<IShellProvider>(new ShellProvider());

        serviceContainer.AddService<IConsoleEmulatorsRegistry>(
            new ConsoleEmulatorsRegistry(
                consoleEmulators: [new ConEmuConsoleEmulator(serviceContainer.GetRequiredService<IShellProvider>()), new MinttyConsoleEmulator()],
                useConsoleEmulation: AppSettings.UseConsoleEmulatorForCommands,
                consoleEmulatorName: AppSettings.ConsoleEmulatorName,
                consoleEmulatorTheme: AppSettings.ConEmuStyle,
                consoleFont: () => AppSettings.ConEmuConsoleFont));
    }

    private sealed class CurrentCommandServices(Func<IGitUICommands> getCommands) : IServiceProvider, ICurrentGitModuleProvider
    {
        public IGitModule Get() => getCommands().Module;

        public object? GetService(Type serviceType) => getCommands().GetService(serviceType);
    }
}
