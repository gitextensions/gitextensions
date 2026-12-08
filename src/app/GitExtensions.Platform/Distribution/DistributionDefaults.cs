using System.Collections.Immutable;

namespace GitExtensions.Platform.Distribution;

/// <summary>
///  The answers each kind of installation gives unless its packager declares otherwise.
/// </summary>
/// <remarks>
///  <list type="table">
///   <listheader><term>Kind</term><description>Git, host bridge, credential default and choices, built-in store</description></listheader>
///   <item><term>Windows installer, portable, MSIX</term><description>system, direct, Git's helpers / built-in, Credential Manager</description></item>
///   <item><term>macOS app bundle</term><description>system, direct, Git's helpers / built-in, Keychain</description></item>
///   <item><term>Mac App Store</term><description>not a target; the app bundle answers inside the App Sandbox</description></item>
///   <item><term>Flatpak</term><description>bundled with a host choice, flatpak-spawn, host helpers / built-in, libsecret</description></item>
///   <item><term>Strict snap</term><description>bundled, direct, built-in only, libsecret</description></item>
///   <item><term>Classic snap, system package, AppImage</term><description>system, direct, Git's helpers / built-in, libsecret</description></item>
///  </list>
///  Every Linux kind uses the application's own password prompt; Windows and macOS keep Git's default.
/// </remarks>
public static class DistributionDefaults
{
    private static readonly ImmutableArray<CredentialChoice> _gitHelpersOrBuiltIn = [CredentialChoice.GitHelpers, CredentialChoice.BuiltIn];
    private static readonly ImmutableArray<CredentialChoice> _hostHelpersOrBuiltIn = [CredentialChoice.HostHelpers, CredentialChoice.BuiltIn];
    private static readonly ImmutableArray<CredentialChoice> _builtInOnly = [CredentialChoice.BuiltIn];

    public static OperatingSystemFamily GetOperatingSystem(DistributionKind kind)
        => kind switch
        {
            DistributionKind.WindowsInstaller or DistributionKind.WindowsPortable or DistributionKind.Msix => OperatingSystemFamily.Windows,
            DistributionKind.MacAppBundle or DistributionKind.MacAppStore => OperatingSystemFamily.MacOS,
            DistributionKind.Flatpak or DistributionKind.StrictSnap or DistributionKind.ClassicSnap
                or DistributionKind.AppImage or DistributionKind.SystemPackage => OperatingSystemFamily.Linux,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

    public static DistributionProfile For(DistributionKind kind)
        => kind switch
        {
            DistributionKind.WindowsInstaller or DistributionKind.WindowsPortable
                => Create(kind, SandboxKind.None, GitSource.System, HostBridge.Direct, _gitHelpersOrBuiltIn, CredentialChoice.GitHelpers,
                    BuiltInCredentialStore.CredentialManager, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault),
            DistributionKind.Msix
                => Create(kind, SandboxKind.Msix, GitSource.System, HostBridge.Direct, _gitHelpersOrBuiltIn, CredentialChoice.GitHelpers,
                    BuiltInCredentialStore.CredentialManager, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault),
            DistributionKind.MacAppBundle
                => Create(kind, SandboxKind.None, GitSource.System, HostBridge.Direct, _gitHelpersOrBuiltIn, CredentialChoice.GitHelpers,
                    BuiltInCredentialStore.Keychain, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault),
            DistributionKind.MacAppStore
                => Create(kind, SandboxKind.AppSandbox, GitSource.System, HostBridge.Direct, _gitHelpersOrBuiltIn, CredentialChoice.GitHelpers,
                    BuiltInCredentialStore.Keychain, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault),
            DistributionKind.Flatpak
                => Create(kind, SandboxKind.Flatpak, GitSource.BundledWithHostChoice, HostBridge.FlatpakSpawn, _hostHelpersOrBuiltIn, CredentialChoice.HostHelpers,
                    BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.PackageScripts, AskPassMode.Own),
            DistributionKind.StrictSnap
                => Create(kind, SandboxKind.Snap, GitSource.Bundled, HostBridge.Direct, _builtInOnly, CredentialChoice.BuiltIn,
                    BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.Own),
            DistributionKind.ClassicSnap or DistributionKind.AppImage or DistributionKind.SystemPackage
                => Create(kind, SandboxKind.None, GitSource.System, HostBridge.Direct, _gitHelpersOrBuiltIn, CredentialChoice.GitHelpers,
                    BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.Own),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

    private static DistributionProfile Create(
        DistributionKind kind,
        SandboxKind sandbox,
        GitSource gitSource,
        HostBridge hostBridge,
        ImmutableArray<CredentialChoice> credentialChoices,
        CredentialChoice defaultCredentialChoice,
        BuiltInCredentialStore builtInCredentialStore,
        CredentialHelperLaunch helperLaunch,
        AskPassMode askPass)
        => new()
        {
            Os = GetOperatingSystem(kind),
            Kind = kind,
            Sandbox = sandbox,
            GitSource = gitSource,
            HostBridge = hostBridge,
            CredentialChoices = credentialChoices,
            DefaultCredentialChoice = defaultCredentialChoice,
            BuiltInCredentialStore = builtInCredentialStore,
            HelperLaunch = helperLaunch,
            AskPass = askPass,
        };
}
