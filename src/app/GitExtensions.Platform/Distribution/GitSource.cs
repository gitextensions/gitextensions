namespace GitExtensions.Platform.Distribution;

/// <summary>
///  Where the Git executable comes from.
/// </summary>
public enum GitSource
{
    /// <summary>The Git installed on the system, as configured by the user.</summary>
    System,

    /// <summary>The Git shipped with the application.</summary>
    Bundled,

    /// <summary>The Git shipped with the application by default, with the host's Git as an opt-in.</summary>
    BundledWithHostChoice,
}
