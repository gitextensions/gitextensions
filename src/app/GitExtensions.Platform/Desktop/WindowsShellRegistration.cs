using GitExtensions.Platform.Host;
using Microsoft.Win32;

namespace GitExtensions.Platform.Desktop;

internal static class WindowsShellRegistration
{
    internal static bool Supported => AppPlatform.IsWindows;

    internal static bool IsRegistered(Action reportAccessError)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return !string.IsNullOrEmpty(WindowsRegistry.ReadString(
               Registry.LocalMachine,
               @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved",
               "{3C16B20A-BA16-4156-916F-0A375ECFFE24}", reportAccessError))
           && !string.IsNullOrEmpty(WindowsRegistry.ReadString(
               Registry.ClassesRoot,
               @"*\shellex\ContextMenuHandlers\GitExtensions2", null, reportAccessError))
           && !string.IsNullOrEmpty(WindowsRegistry.ReadString(
               Registry.ClassesRoot,
               @"Directory\shellex\ContextMenuHandlers\GitExtensions2", null, reportAccessError))
           && !string.IsNullOrEmpty(WindowsRegistry.ReadString(
               Registry.ClassesRoot,
               @"Directory\Background\shellex\ContextMenuHandlers\GitExtensions2", null, reportAccessError));
    }
}
