using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI.CommandsDialogs.Menus;

namespace GitExtensionsTests;

// parity-scaffolding: Observes the existing named native menu items.
internal static class StartToolStripMenuItemTestSupport
{
    public static Accessor GetTestAccessor(this StartToolStripMenuItem menu) => new(menu);

    internal readonly struct Accessor(StartToolStripMenuItem menu)
    {
        public MenuItem RecentRepositoriesMenuItem => menu.FindControl<MenuItem>("tsmiRecentRepositories")!;

        public MenuItem FavouriteRepositoriesMenuItem => menu.FindControl<MenuItem>("tsmiFavouriteRepositories")!;

        public MenuItem InitNewRepositoryMenuItem => menu.FindControl<MenuItem>("initNewRepositoryToolStripMenuItem")!;

        public MenuItem CloneMenuItem => menu.FindControl<MenuItem>("cloneToolStripMenuItem")!;

        public MenuItem ExitMenuItem => menu.FindControl<MenuItem>("exitToolStripMenuItem")!;
    }
}

// parity-scaffolding: Observes the existing named native menu items.
internal static class CopyPathsToolStripMenuItemTestSupport
{
    public static Accessor GetTestAccessor(this CopyPathsToolStripMenuItem menu) => new(menu);

    internal readonly struct Accessor(CopyPathsToolStripMenuItem menu)
    {
        public MenuItem RelativePosixMenuItem => menu.FindControl<MenuItem>("copyRelativePathsPosixToolStripMenuItem")!;

        public MenuItem RelativeNativeMenuItem => menu.FindControl<MenuItem>("copyRelativePathsNativeToolStripMenuItem")!;

        public MenuItem FullNativeMenuItem => menu.FindControl<MenuItem>("copyFullPathsNativeToolStripMenuItem")!;

        public MenuItem FullWslMenuItem => menu.FindControl<MenuItem>("copyFullPathsWslToolStripMenuItem")!;

        public MenuItem FullCygwinMenuItem => menu.FindControl<MenuItem>("copyFullPathsCygwinToolStripMenuItem")!;

        public static string GetFilePaths(IEnumerable<string?> paths, string prefixDir, Func<string, string> convertPath)
            => GetFilePathsCore(null, paths, prefixDir, convertPath);
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "GetFilePaths")]
    private static extern string GetFilePathsCore(CopyPathsToolStripMenuItem? target,
        IEnumerable<string?> paths, string prefixDir, Func<string, string> convertPath);
}

// parity-scaffolding: Observes the existing named native menu items.
internal static class HelpToolStripMenuItemTestSupport
{
    public static Accessor GetTestAccessor(this HelpToolStripMenuItem menu) => new(menu);

    internal readonly struct Accessor(HelpToolStripMenuItem menu)
    {
        public MenuItem UserManualMenuItem => menu.FindControl<MenuItem>("userManualToolStripMenuItem")!;

        public MenuItem TranslateMenuItem => menu.FindControl<MenuItem>("translateToolStripMenuItem")!;

        public MenuItem TelemetryMenuItem => menu.FindControl<MenuItem>("tsmiTelemetryEnabled")!;

        public MenuItem ReportIssueMenuItem => menu.FindControl<MenuItem>("reportAnIssueToolStripMenuItem")!;

        public MenuItem CheckUpdatesMenuItem => menu.FindControl<MenuItem>("checkForUpdatesToolStripMenuItem")!;
    }
}

// parity-scaffolding: Observes the existing named native menu items.
internal static class ToolsToolStripMenuItemTestSupport
{
    public static Accessor GetTestAccessor(this ToolsToolStripMenuItem menu) => new(menu);

    internal readonly struct Accessor(ToolsToolStripMenuItem menu)
    {
        public MenuItem GitBashMenuItem => menu.FindControl<MenuItem>("gitBashToolStripMenuItem")!;

        public MenuItem GitGuiMenuItem => menu.FindControl<MenuItem>("gitGUIToolStripMenuItem")!;

        public MenuItem GitKMenuItem => menu.FindControl<MenuItem>("kGitToolStripMenuItem")!;

        public MenuItem PuTTYMenuItem => menu.FindControl<MenuItem>("PuTTYToolStripMenuItem")!;

        public MenuItem GitCommandLogMenuItem => menu.FindControl<MenuItem>("gitcommandLogToolStripMenuItem")!;

        public MenuItem SettingsMenuItem => menu.FindControl<MenuItem>("settingsToolStripMenuItem")!;
    }
}
