using System.Runtime.CompilerServices;
using GitExtensions.Extensibility.Git;
using GitUI;
using Microsoft.VisualStudio.Threading;

namespace GitExtensionsTests;

// parity-scaffolding: Awaits the provider's native menu update in the cache and cancellation tests.
internal static class CustomDiffMergeToolTestSupport
{
    public static Task AwaitMenuUpdateAsync(
        this CustomDiffMergeToolProvider provider,
        IGitModule module,
        IList<CustomDiffMergeTool> menus,
        bool isDiff,
        CancellationToken cancellationToken = default)
        => LoadCustomDiffMergeToolsCoreAsync(provider, module, menus, isDiff, delay: 0, joinableTaskFactory: null, cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "LoadCustomDiffMergeToolsCoreAsync")]
    private static extern Task LoadCustomDiffMergeToolsCoreAsync(
        CustomDiffMergeToolProvider provider,
        IGitModule module,
        IList<CustomDiffMergeTool> menus,
        bool isDiff,
        int delay,
        JoinableTaskFactory? joinableTaskFactory,
        CancellationToken cancellationToken);
}
