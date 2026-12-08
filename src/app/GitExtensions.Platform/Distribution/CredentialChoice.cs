namespace GitExtensions.Platform.Distribution;

/// <summary>
///  A credential storage choice offered to the user.
/// </summary>
public enum CredentialChoice
{
    /// <summary>Git's own credential helpers, as the user configured them.</summary>
    GitHelpers,

    /// <summary>The credential helpers configured on the host, reached through the host bridge.</summary>
    HostHelpers,

    /// <summary>The application's built-in storage in the operating system's credential store.</summary>
    BuiltIn,
}
