using System.Text;

namespace GitExtensions.Platform.Credentials;

/// <summary>
///  Reads one Git credential request and formats helper replies.
/// </summary>
internal static class GitCredentialProtocol
{
    private const int MaxLineLength = 65535;

    private const string Expiry = "password_expiry_utc";
    private const string Host = "host";
    private const string Password = "password";
    private const string Path = "path";
    private const string Protocol = "protocol";
    private const string RefreshToken = "oauth_refresh_token";
    private const string Username = "username";

    /// <summary>
    ///  The opaque helper state attached to a credential that the fallback helper returned.
    ///  Git 2.46 and later send it back with the store request for that credential.
    /// </summary>
    internal const string ReturnedState = "gitextensions.fallback:returned";

    private const string Capability = "capability[]";
    private const string State = "state[]";
    private const string StateCapability = "state";

    internal static GitCredential? Read(TextReader input)
        => Read(input, out _);

    internal static GitCredential? Read(TextReader input, out GitCredentialState state)
    {
        state = default;
        bool supportsState = false;
        bool returned = false;
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        while (input.ReadLine() is { Length: > 0 } line)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0 || line.Length > MaxLineLength || line.Contains('\0'))
            {
                return null;
            }

            string name = line[..separator];
            string value = line[(separator + 1)..];
            if (name is Protocol or Host or Path or Username or Password or Expiry or RefreshToken)
            {
                fields[name] = value;
            }
            else if (name == Capability && value == StateCapability)
            {
                supportsState = true;
            }
            else if (name == State && value == ReturnedState)
            {
                returned = true;
            }
        }

        state = new(supportsState, returned);

        return new(
            fields.GetValueOrDefault(Protocol),
            fields.GetValueOrDefault(Host),
            fields.GetValueOrDefault(Path),
            fields.GetValueOrDefault(Username),
            fields.GetValueOrDefault(Password),
            fields.GetValueOrDefault(Expiry),
            fields.GetValueOrDefault(RefreshToken));
    }

    internal static void WriteAnswer(TextWriter output, GitCredential credential, string? state = null)
    {
        StringBuilder answer = new();
        AppendField(answer, Username, credential.Username);
        AppendField(answer, Password, credential.Password);
        AppendField(answer, Expiry, credential.PasswordExpiryUtc);
        AppendField(answer, RefreshToken, credential.OAuthRefreshToken);
        if (answer.Length > 0)
        {
            if (state is not null)
            {
                answer.Insert(0, $"{Capability}={StateCapability}\n{State}={state}\n");
            }

            output.Write(answer.Append('\n').ToString());
            output.Flush();
        }
    }

    private static void AppendField(StringBuilder answer, string name, string? value)
    {
        if (value is not null && value.AsSpan().IndexOfAny('\n', '\r', '\0') < 0)
        {
            answer.Append(name).Append('=').Append(value).Append('\n');
        }
    }
}

/// <summary>
///  The helper state fields of one Git credential request.
/// </summary>
/// <param name="IsSupported">Git can send helper state back with later requests.</param>
/// <param name="IsReturnedCredential">The request carries the credential that the fallback helper returned.</param>
internal readonly record struct GitCredentialState(bool IsSupported, bool IsReturnedCredential);
