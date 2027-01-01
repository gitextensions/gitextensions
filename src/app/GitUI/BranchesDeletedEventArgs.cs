using GitExtensions.Extensibility.Git;

namespace GitUI;

/// <summary>
///  Marks a repository refresh following a successful branch deletion.
/// </summary>
internal sealed class BranchesDeletedEventArgs(IGitUICommands commands) : GitUIEventArgs(ownerForm: null, commands);
