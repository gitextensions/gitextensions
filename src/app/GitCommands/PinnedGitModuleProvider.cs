using GitExtensions.Extensibility.Git;
using GitExtUtils;

namespace GitCommands;

/// <summary>
///  Binds an operation to an explicitly selected repository, such as a submodule of the displayed repository.
/// </summary>
/// <remarks>
///  Also supplies the module provider as a service for callers that have a repository but no UI owner.
/// </remarks>
/// <param name="module">The module to keep using regardless of repository navigation.</param>
public sealed class PinnedGitModuleProvider(IGitModule module) : ICurrentGitModuleProvider, IServiceProvider
{
    private readonly IGitModule _module = module ?? throw new ArgumentNullException(nameof(module));

    /// <summary>
    ///  Captures the owner's current repository for an operation that must survive navigation.
    /// </summary>
    public static PinnedGitModuleProvider Capture(IServiceProvider serviceProvider)
    {
        ICurrentGitModuleProvider provider = serviceProvider.GetRequiredService<ICurrentGitModuleProvider>();
        return provider as PinnedGitModuleProvider ?? new PinnedGitModuleProvider(provider.Get());
    }

    public IGitModule Get() => _module;

    object? IServiceProvider.GetService(Type serviceType) => serviceType == typeof(ICurrentGitModuleProvider) ? this : null;
}
