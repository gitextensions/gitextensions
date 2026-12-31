using System.Runtime.Versioning;
using Microsoft.Win32;

namespace GitExtensions.Platform.Host;

internal static class WindowsRegistry
{
    [SupportedOSPlatform("windows")]
    internal static string ReadString(RegistryKey root, string subkey, string? key, Action reportAccessError)
    {
        try
        {
            using RegistryKey? registryKey = root.OpenSubKey(subkey, writable: false);
            return registryKey?.GetValue(key) as string ?? string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            reportAccessError();
            return string.Empty;
        }
    }
}
