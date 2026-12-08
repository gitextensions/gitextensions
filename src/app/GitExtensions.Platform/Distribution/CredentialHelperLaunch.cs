namespace GitExtensions.Platform.Distribution;

/// <summary>
///  How Git starts the application's credential helper when built-in storage is chosen.
/// </summary>
public enum CredentialHelperLaunch
{
    /// <summary>The package's own Git wrapper and host bridge scripts configure the helper.</summary>
    PackageScripts,

    /// <summary>The application passes the helper to the Git processes it starts through <c>GIT_CONFIG_*</c> variables.</summary>
    GitConfigEnvironment,
}
