using GitCommands;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Git;
using GitUI.Compat;

namespace GitExtensions.Compat;

internal static class GitStartupEnvironment
{
    internal static void Initialize()
        => DispatcherPump.Wait(() => LinuxAskPass.InitializeAsync(AppSettings.GitCommand));

    internal static int RunCredentialHelper(string credentialAction)
        => CredentialHelperApplication.Run(credentialAction);
}
