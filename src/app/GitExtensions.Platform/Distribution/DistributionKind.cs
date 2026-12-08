namespace GitExtensions.Platform.Distribution;

/// <summary>
///  How the application was installed.
/// </summary>
public enum DistributionKind
{
    /// <summary>An installed Windows copy.</summary>
    WindowsInstaller,

    /// <summary>A Windows copy marked portable through the <c>IsPortable</c> application setting.</summary>
    WindowsPortable,

    /// <summary>A Windows copy running with MSIX package identity.</summary>
    Msix,

    /// <summary>A macOS application bundle, installed directly or through Homebrew.</summary>
    MacAppBundle,

    /// <summary>A macOS copy inside the App Sandbox. Described for packagers; not a supported target.</summary>
    MacAppStore,

    /// <summary>A Flatpak installation.</summary>
    Flatpak,

    /// <summary>A snap with strict (or devmode) confinement.</summary>
    StrictSnap,

    /// <summary>A snap with classic confinement.</summary>
    ClassicSnap,

    /// <summary>An AppImage.</summary>
    AppImage,

    /// <summary>A Linux distribution package or tarball (apt, rpm and similar).</summary>
    SystemPackage,
}
