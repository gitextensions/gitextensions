using System.Text.Json;

namespace GitUI.ScriptsEngine;

partial class ScriptsManager
{
    internal static partial class ScriptRunner
    {
        /// <summary>
        ///  Keeps script approvals in memory for the current Git Extensions session.
        ///  Each approval applies to one script definition and one expanded target.
        /// </summary>
        private sealed class TargetApprovals
        {
            // Settings saves recreate ScriptInfo objects. Snapshot the complete definition, including the script ID.
            private readonly HashSet<(string Definition, string Target)> _approved = [];

            /// <summary>
            ///  Prompts unless the user previously chose to remember approval for this script
            ///  and resolved target.
            /// </summary>
            /// <param name="script">The script requesting permission to open the target.</param>
            /// <param name="target">The expanded target, with relative paths resolved against the repository.</param>
            /// <param name="prompt">Returns the user's decision and whether to remember an approval.</param>
            /// <returns><see langword="true"/> if the target may be opened for this invocation.</returns>
            public bool Confirm(ScriptInfo script, string target, Func<(bool Approved, bool Remember)> prompt)
            {
                var key = (JsonSerializer.Serialize(script), target);
                if (_approved.Contains(key))
                {
                    return true;
                }

                (bool approved, bool remember) = prompt();
                if (approved && remember)
                {
                    _approved.Add(key);
                }

                return approved;
            }

            /// <summary>
            ///  Revokes approvals for edited or removed scripts so restoring an earlier
            ///  definition does not restore its approvals.
            /// </summary>
            /// <param name="scripts">The complete set of scripts after saving settings.</param>
            public void RetainUnchanged(IEnumerable<ScriptInfo> scripts)
            {
                HashSet<string> definitions = scripts.Select(script => JsonSerializer.Serialize(script)).ToHashSet();
                _approved.RemoveWhere(key => !definitions.Contains(key.Definition));
            }
        }
    }
}
