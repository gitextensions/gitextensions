using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI;
using GitUI.Compat;
using GitUI.NBugReports;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

// parity-scaffolding: Provides the existing failure probes with the reporter's actual native delegates.
internal static class BugReportTestSupport
{
    internal static IBugReportLauncher BugReportLauncher
    {
        get => Get<IBugReportLauncher>(nameof(BugReportLauncher));
        set => Set(nameof(BugReportLauncher), value);
    }

    internal static Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> TaskDialogPresenter
    {
        get => Get<Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton>>(nameof(TaskDialogPresenter));
        set => Set(nameof(TaskDialogPresenter), value);
    }

    internal static Action RestartApplication
    {
        get => Get<Action>(nameof(RestartApplication));
        set => Set(nameof(RestartApplication), value);
    }

    internal static Action<Action> RestartScheduler
    {
        get => Get<Action<Action>>(nameof(RestartScheduler));
        set => Set(nameof(RestartScheduler), value);
    }

    internal static Action<Window?, string?> RepositoryPresenter
    {
        get => Get<Action<Window?, string?>>(nameof(RepositoryPresenter));
        set => Set(nameof(RepositoryPresenter), value);
    }

    internal static Func<string> EnvironmentInformationProvider
    {
        get => Get<Func<string>>(nameof(EnvironmentInformationProvider));
        set => Set(nameof(EnvironmentInformationProvider), value);
    }

    internal static Action<int> ExitApplication
    {
        get => Get<Action<int>>(nameof(ExitApplication));
        set => Set(nameof(ExitApplication), value);
    }

    private static T Get<T>(string name) => (T)GetProperty(name).GetValue(null)!;

    private static void Set<T>(string name, T value) => GetProperty(name).SetValue(null, value);

    private static PropertyInfo GetProperty(string name)
        => typeof(UIReporter).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Static)
           ?? throw new MissingMemberException(typeof(UIReporter).FullName, name);
}

// parity-scaffolding: Preserves test-only interception of the actual confirmation dialog route.
internal static class MessageBoxTestSupport
{
    internal static Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> TaskDialogPresenter
    {
        get => GetPresenter(null);
        set => SetPresenter(null, value);
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "get_TaskDialogPresenter")]
    private static extern Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> GetPresenter(MessageBoxes? messages);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "set_TaskDialogPresenter")]
    private static extern void SetPresenter(
        MessageBoxes? messages,
        Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> presenter);
}
