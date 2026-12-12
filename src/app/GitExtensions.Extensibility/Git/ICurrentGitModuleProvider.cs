namespace GitExtensions.Extensibility.Git;

/// <summary>
///  Provides the current module of the owning repository context, not a process-wide active repository.
/// </summary>
public interface ICurrentGitModuleProvider
{
    /// <summary>
    ///  Gets the module to use for one operation, including its asynchronous work. Call again for the
    ///  next operation: a view's provider follows navigation, while a pinned provider always returns the same module.
    /// </summary>
    IGitModule Get();
}
