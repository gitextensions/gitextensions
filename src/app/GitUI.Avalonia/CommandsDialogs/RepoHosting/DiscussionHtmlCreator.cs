using System.Net;
using GitExtensions.Extensibility.Plugins;

namespace GitUI.CommandsDialogs.RepoHosting;

internal static class DiscussionHtmlCreator
{
    // Avalonia renders typed native rows instead of routing HTML through a platform browser control.
    // Avalonia applies the source message-box font and system colors to native controls, so the
    // original HTML CSS font-key naming TODO has no portable key to rename here.
    public static IReadOnlyList<DiscussionRow> CreateFor(List<IDiscussionEntry>? entries = null)
    {
        return entries?.Select(CreatePresentation).ToArray() ?? [];

        static DiscussionRow CreatePresentation(IDiscussionEntry entry)
        {
            ICommitDiscussionEntry? commitEntry = entry as ICommitDiscussionEntry;
            return new DiscussionRow(
                Format(entry.Author),
                entry.Created.ToString(),
                Format(entry.Body),
                commitEntry is null ? null : Format(commitEntry.Sha));
        }

        // The provider still sends escaped values from the original HTML path. Render their decoded text natively.
        static string Format(object? value) => WebUtility.HtmlDecode(value?.ToString()) ?? "[UNKNOWN]";
    }
}
