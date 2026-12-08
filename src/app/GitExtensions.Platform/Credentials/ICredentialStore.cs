namespace GitExtensions.Platform.Credentials;

/// <summary>
///  Reads and writes credentials in a secure keyring.
/// </summary>
public interface ICredentialStore
{
    /// <summary>
    ///  Returns the credentials that match the request.
    /// </summary>
    IReadOnlyList<GitCredential> Get(GitCredential request, bool mayUnlock);

    /// <summary>
    ///  Inserts or replaces a credential for the given account.
    /// </summary>
    void Store(GitCredential credential, bool mayUnlock);

    /// <summary>
    ///  Removes matching credentials. A supplied password must also match.
    /// </summary>
    void Erase(GitCredential request, bool mayUnlock);

    /// <summary>
    ///  Removes credentials written by the application.
    /// </summary>
    bool ForgetOwn();

    /// <summary>
    ///  Reports whether the keyring can be reached.
    /// </summary>
    CredentialStoreStatus Probe();
}

/// <summary>
///  Status and helper exit code used by the settings probe.
/// </summary>
public enum CredentialStoreStatus
{
    Available = 0,
    KeyringUnavailable = 3,
    LibraryUnavailable = 4,
}
