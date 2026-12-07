using CommonTestUtils;
using GitUI;
using GitUI.UserControls.RevisionGrid;

namespace GitExtensions.UITests;

/// <summary>
///  Synchronization helpers for integration tests that drive the revision grid.
/// </summary>
internal static class RevisionGridTestExtensions
{
    /// <summary>
    ///  Waits for the active revision refresh and its UI updates without blocking the form's message loop.
    /// </summary>
    public static async Task WaitForRefreshAsync(this RevisionGridControl grid)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RevisionGridControl.TestAccessor accessor = grid.GetTestAccessor();
        if (accessor.IsRefreshingRevisions)
        {
            TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<RevisionLoadEventArgs> onLoaded = (_, _) => loaded.TrySetResult();
            grid.RevisionsLoaded += onLoaded;
            try
            {
                await loaded.Task.WaitAsync(AsyncTestHelper.UnexpectedTimeout);
            }
            finally
            {
                grid.RevisionsLoaded -= onLoaded;
            }
        }

        // The end of the refresh and the UI's final row selection are separate notifications.
        await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
        accessor.IsDataLoadComplete.Should().BeTrue();
    }
}
