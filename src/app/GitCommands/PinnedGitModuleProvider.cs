using GitExtensions.Extensibility.Git;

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

    public IGitModule Get() => _module;

    object? IServiceProvider.GetService(Type serviceType) => serviceType == typeof(ICurrentGitModuleProvider) ? this : null;
}
