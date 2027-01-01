namespace GitUI.BuildServerIntegration;

partial class BuildServerWatcher
{
    /// <summary>
    ///  Remembers build-server decisions for the lifetime of this repository browser window.
    /// </summary>
    private sealed class ServerDecisions
    {
        private readonly Dictionary<(string Repository, string Adapter, string Origin), bool> _decisions = [];

        /// <summary>
        ///  Asks once per repository, adapter and server origin. A refresh while the prompt is
        ///  open cannot initiate a connection before the user approves it.
        /// </summary>
        /// <param name="repository">The repository's working directory.</param>
        /// <param name="adapter">The build-server adapter name.</param>
        /// <param name="server">The server origin, including scheme, host and port.</param>
        /// <param name="confirm">Prompts the user for the specified repository and server.</param>
        /// <returns><see langword="true"/> only if the user approved the connection.</returns>
        public bool IsTrusted(string repository, string adapter, string server, Func<string, string, bool> confirm)
        {
            // Do not ask again on each refresh or while the question is shown
            var key = (repository, adapter, server);
            if (_decisions.TryAdd(key, false))
            {
                _decisions[key] = confirm(repository, server);
            }

            return _decisions[key];
        }
    }
}
