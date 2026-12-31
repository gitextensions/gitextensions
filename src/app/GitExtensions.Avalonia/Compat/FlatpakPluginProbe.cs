using Avalonia.Controls;
using Avalonia.Threading;
using GitExtensions.Platform;
using GitUI;

namespace GitExtensions.Compat;

internal static class FlatpakPluginProbe
{
    public static void InstallIfRequested(GitUICommands commands)
    {
        if (!AppPlatform.IsFlatpak || Environment.GetEnvironmentVariable("GITEXTENSIONS_FLATPAK_PLUGIN_SMOKE") != "1")
        {
            return;
        }

        commands.PostRegisterPlugin += (_, e) =>
        {
            if (e.OwnerForm is Window window)
            {
                // Browse updates the repository host menu immediately after registration returns.
                Dispatcher.UIThread.Post(() => Report(window), DispatcherPriority.Background);
            }
        };
    }

    private static void Report(Window window)
    {
        foreach (string name in AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name).OfType<string>())
        {
            if (name.StartsWith("GitExtensions.Plugins.", StringComparison.Ordinal))
            {
                Console.WriteLine($"bundled-plugin={name}");
            }
        }

        Menu? menu = window.FindControl<Menu>("mainMenuStrip");
        MenuItem? host = window.FindControl<MenuItem>("_repositoryHostsToolStripMenuItem");
        if (host is { IsEffectivelyVisible: true } && menu?.Items.Contains(host) == true)
        {
            Console.WriteLine($"repository-host-menu={host.Header}");
        }
    }
}
