using System.Security.Cryptography;

namespace GitExtensions.Platform.Credentials;

internal static class WindowsLegacyCredentialStorage
{
    internal static string? GetRoot()
        => OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IsolatedStorage") : null;

    internal static byte[] Unprotect(byte[] protectedData)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Original encrypted credentials require Windows data protection.");
        }

        return ProtectedData.Unprotect(protectedData, null, DataProtectionScope.CurrentUser);
    }
}
