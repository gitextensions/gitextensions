using System.Runtime.CompilerServices;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

// parity-scaffolding: Publishes an existing repository query through the original preview update boundary.
internal static class FormAddToGitIgnoreTestSupport
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdatePreviewPanel")]
    public static extern void UpdateIgnorePreview(this FormAddToGitIgnore form, IReadOnlyList<string> ignoredFiles);
}
