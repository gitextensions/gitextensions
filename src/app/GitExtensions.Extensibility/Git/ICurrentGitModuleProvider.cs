namespace GitExtensions.Extensibility.Git;

/// <summary>
///  Provides the current module of the owning repository context, not a process-wide active repository.
/// </summary>
public interface ICurrentGitModuleProvider
{
    /// <summary>
    ///  Gets the module to use for one operation, including its asynchronous work. Resolve the provider
    ///  again from the owner's services when starting another operation: navigation may have replaced it.
    /// </summary>
    IGitModule Get();
}
