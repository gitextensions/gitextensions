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

    internal static GitCredential? Read(TextReader input)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        while (input.ReadLine() is { Length: > 0 } line)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0 || line.Length > MaxLineLength || line.Contains('\0'))
            {
                return null;
            }

            string name = line[..separator];
            if (name is Protocol or Host or Path or Username or Password or Expiry or RefreshToken)
            {
                fields[name] = line[(separator + 1)..];
            }
        }

        return new(
            fields.GetValueOrDefault(Protocol),
            fields.GetValueOrDefault(Host),
            fields.GetValueOrDefault(Path),
            fields.GetValueOrDefault(Username),
            fields.GetValueOrDefault(Password),
            fields.GetValueOrDefault(Expiry),
            fields.GetValueOrDefault(RefreshToken));
    }

    internal static void WriteAnswer(TextWriter output, GitCredential credential)
    {
        StringBuilder answer = new();
        AppendField(answer, Username, credential.Username);
        AppendField(answer, Password, credential.Password);
        AppendField(answer, Expiry, credential.PasswordExpiryUtc);
        AppendField(answer, RefreshToken, credential.OAuthRefreshToken);
        if (answer.Length > 0)
        {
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
