using GitCommands;
using GitExtensions.Platform;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Git;
using GitUI.Compat;

namespace GitExtensions.Compat;

internal static class GitStartupEnvironment
{
    internal static void Initialize()
        => DispatcherPump.Wait(() => LinuxAskPass.InitializeAsync(AppSettings.GitCommand));

    internal static int RunCredentialHelper(string credentialAction)
    {
        if (AppPlatform.IsFlatpak)
        {
            return FlatpakCredentialStore.Run(credentialAction);
        }

        if (!AppPlatform.IsLinux)
        {
            return (int)CredentialStoreStatus.KeyringUnavailable;
        }

        CredentialService helper = new(new UnavailableCredentialStore());
        return helper.Run(credentialAction, Console.In, Console.Out, mayUnlock: false);
    }

    private sealed class UnavailableCredentialStore : ICredentialStore
    {
        public IReadOnlyList<GitCredential> Get(GitCredential request, bool mayUnlock) => [];

        public void Store(GitCredential credential, bool mayUnlock)
        {
        }

        public void Erase(GitCredential request, bool mayUnlock)
        {
        }

        public bool ForgetOwn() => false;

        public CredentialStoreStatus Probe() => CredentialStoreStatus.KeyringUnavailable;
    }
}
