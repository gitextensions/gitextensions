using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GitExtensions.Platform.Native.Windows;

[SupportedOSPlatform("windows")]
internal static partial class Kernel32
{
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>
    ///  Whether the process runs with MSIX package identity. Asking for the package name with an empty buffer reports
    ///  a buffer that is too small when there is an identity, and APPMODEL_ERROR_NO_PACKAGE when there is none.
    /// </summary>
    internal static bool HasPackageIdentity()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, IntPtr.Zero) == ErrorInsufficientBuffer;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
