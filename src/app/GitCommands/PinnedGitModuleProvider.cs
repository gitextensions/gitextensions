using GitExtensions.Extensibility.Git;

namespace GitCommands;

/// <summary>
///  Binds an operation to an explicitly selected repository, such as a submodule of the displayed repository.
/// </summary>
/// <param name="module">The module to keep using regardless of repository navigation.</param>
public sealed class PinnedGitModuleProvider(IGitModule module) : ICurrentGitModuleProvider
{
    private readonly IGitModule _module = module ?? throw new ArgumentNullException(nameof(module));

    /// <summary>
    ///  Captures the owner's current repository for an operation that must survive navigation.
    /// </summary>
    public static PinnedGitModuleProvider Capture(ICurrentGitModuleProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider as PinnedGitModuleProvider ?? new PinnedGitModuleProvider(provider.Get());
    }

    public IGitModule Get() => _module;
}
