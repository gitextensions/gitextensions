using GitExtensions.Platform.Credentials;

namespace GitExtensions.Compat;

internal static class GitStartupEnvironment
{
    internal static int RunCredentialHelper(string credentialAction)
        => CredentialHelperApplication.Run(credentialAction);
}
