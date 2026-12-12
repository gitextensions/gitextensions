namespace GitExtensions.Platform.Credentials;

/// <summary>
///  The Git credential protocol fields understood by the system keyring.
/// </summary>
public sealed record GitCredential(
    string? Protocol = null,
    string? Host = null,
    string? Path = null,
    string? Username = null,
    string? Password = null,
    string? PasswordExpiryUtc = null,
    string? OAuthRefreshToken = null)
{
    internal bool CanLookUp => !string.IsNullOrEmpty(Protocol) && (!string.IsNullOrEmpty(Host) || !string.IsNullOrEmpty(Path));

    internal bool CanStore => CanLookUp && Username is not null && Password is not null;

    internal bool HasExpired(DateTimeOffset now)
        => long.TryParse(PasswordExpiryUtc, System.Globalization.CultureInfo.InvariantCulture, out long expiry)
            && expiry <= now.ToUnixTimeSeconds();

    public override string ToString() => nameof(GitCredential);
}
