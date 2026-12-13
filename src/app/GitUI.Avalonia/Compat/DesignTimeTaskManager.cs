using System.Reactive.Concurrency;
using Avalonia.Controls;
using Avalonia.Threading;
using GitUI.UserControls;
using Microsoft.VisualStudio.Threading;

namespace GitUI.Compat;

/// <summary>
/// Creates an isolated task manager when a view is hosted by the Avalonia designer.
/// </summary>
public static class DesignTimeTaskManager
{
    // The previewer has an Avalonia dispatcher but no application task context.
    internal static IScheduler Scheduler => Design.IsDesignMode
        ? new SynchronizationContextScheduler(new AvaloniaSynchronizationContext(), alwaysPost: true)
        : MainThreadScheduler.Instance;

    /// <summary>
    /// Creates a task manager without requiring the application bootstrap in design mode.
    /// </summary>
    public static TaskManager Create()
    {
        // The previewer constructs views without running the entry point that initializes ThreadHelper.
        return Design.IsDesignMode
            ? new TaskManager(new JoinableTaskContext())
            : ThreadHelper.CreateTaskManager();
    }
}
