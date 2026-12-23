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

    /// <summary>
    ///  Runs one request for the Flatpak fallback, which asks before it stores a credential.
    /// </summary>
    /// <param name="confirmStore">Asks the user whether to store the credential. No transaction is open while it waits.</param>
    /// <param name="beginTransaction">Opens the exclusive keyring transaction.</param>
    internal int RunFallback(string action, TextReader input, TextWriter output, bool mayUnlock, Func<bool> confirmStore, Func<IDisposable?> beginTransaction)
    {
        if (action is not ("get" or "store" or "erase")
            || GitCredentialProtocol.Read(input, out GitCredentialState state) is not { CanLookUp: true } request)
        {
            return 0;
        }

        if (action == "store")
        {
            // After a successful read Git stores the returned credential again. Git with helper
            // state marks that request, so the keyring stays closed until the user agrees: a locked
            // keyring would otherwise ask to unlock before the question.
            if (!mayUnlock || !request.CanStore || state.IsReturnedCredential)
            {
                return 0;
            }

            if (!state.IsSupported)
            {
                // Older Git sends no state. Compare with the stored entry instead.
                using (beginTransaction())
                {
                    if (store.Get(request, mayUnlock).Contains(request))
                    {
                        return 0;
                    }
                }
            }

            if (!confirmStore())
            {
                return 0;
            }
        }

        using (beginTransaction())
        {
            return Run(action, request, output, mayUnlock, state.IsSupported ? GitCredentialProtocol.ReturnedState : null);
        }
    }

    internal int Run(string action, GitCredential request, TextWriter output, bool mayUnlock, string? answerState = null)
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
                        GitCredentialProtocol.WriteAnswer(output, credential, answerState);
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
