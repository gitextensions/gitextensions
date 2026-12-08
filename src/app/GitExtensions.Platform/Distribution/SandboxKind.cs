namespace GitExtensions.Platform.Distribution;

/// <summary>
///  The sandbox the application runs in.
/// </summary>
public enum SandboxKind
{
    None,
    Flatpak,
    Snap,
    Msix,
    AppSandbox,
}
