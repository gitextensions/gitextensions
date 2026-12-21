namespace GitExtensions.Platform.Credentials;

/// <summary>
///  Handles Git's helper actions using the selected keyring.
/// </summary>
public sealed class CredentialService(ICredentialStore store, TimeProvider? clock = null)
{
    /// <summary>
    ///  The command-line switch used to start the credential helper.
    /// </summary>
    public const string Command = "--git-credential";

    internal const string FallbackCommand = "--git-credential-fallback";

    /// <summary>
    ///  Runs one request and returns the helper exit code.
    /// </summary>
    public int Run(string action, TextReader input, TextWriter output, bool mayUnlock)
    {
        if (action == "probe")
        {
            return (int)store.Probe();
        }

        if (action == "forget")
        {
            return store.ForgetOwn() ? 0 : 1;
        }

        if (action is not ("get" or "store" or "erase") || GitCredentialProtocol.Read(input) is not { CanLookUp: true } request)
        {
            return 0;
        }

        return Run(action, request, output, mayUnlock);
    }

    internal int Run(string action, GitCredential request, TextWriter output, bool mayUnlock)
    {
        DateTimeOffset now = (clock ?? TimeProvider.System).GetUtcNow();
        switch (action)
        {
            case "get":
                foreach (GitCredential credential in store.Get(request, mayUnlock))
                {
                    if (credential.HasExpired(now))
                    {
                        store.Erase(credential, mayUnlock);
                    }
                    else if (credential.Username is not null && credential.Password is not null)
                    {
                        GitCredentialProtocol.WriteAnswer(output, credential);
                        break;
                    }
                }

                break;
            case "store" when request.CanStore:
                if (request.HasExpired(now))
                {
                    store.Erase(request, mayUnlock);
                }
                else
                {
                    store.Store(request, mayUnlock);
                }

                break;
            case "erase":
                store.Erase(request, mayUnlock);
                break;
        }

        return 0;
    }
}
