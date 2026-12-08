namespace GitExtensions.Platform.Distribution;

/// <summary>
///  The operating system store behind <see cref="CredentialChoice.BuiltIn"/>.
/// </summary>
public enum BuiltInCredentialStore
{
    /// <summary>Windows Credential Manager.</summary>
    CredentialManager,

    /// <summary>The macOS Keychain.</summary>
    Keychain,

    /// <summary>libsecret: the Secret portal's file inside a sandbox, otherwise the D-Bus Secret Service.</summary>
    LibSecret,
}
