using System.Collections.Immutable;
using GitExtensions.Platform.Distribution;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DistributionDetectorTests
{
    private const string PortableConfiguration = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <applicationSettings>
            <GitCommands.Properties.Settings>
              <setting name="IsPortable" serializeAs="String"><value>{0}</value></setting>
            </GitCommands.Properties.Settings>
          </applicationSettings>
        </configuration>
        """;

    private readonly List<string> _warnings = [];

    [SetUp]
    public void SetUp() => _warnings.Clear();

    [Test]
    public void Detect_should_find_Flatpak_from_its_info_file_before_snap_and_AppImage_variables()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Linux);
        environment.Files["/.flatpak-info"] = "[Application]\nname=com.github.gitextensions.GitExtensions.Avalonia\n";
        environment.Variables["SNAP_NAME"] = "gitextensions";
        environment.Variables["APPIMAGE"] = "/home/user/GitExtensions.AppImage";

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.Flatpak));
        _warnings.Should().BeEmpty();
    }

    [TestCase("name: gitextensions\nconfinement: strict\ngrade: stable\n", DistributionKind.StrictSnap)]
    [TestCase("name: gitextensions\nconfinement: classic\n", DistributionKind.ClassicSnap)]
    [TestCase("name: gitextensions\r\nconfinement: 'classic' # needs host Git\r\n", DistributionKind.ClassicSnap)]
    [TestCase("confinement: \"devmode\"\n", DistributionKind.StrictSnap)]
    [TestCase("name: gitextensions\napps:\n  gitextensions:\n    confinement: classic\n", DistributionKind.StrictSnap)]
    public void Detect_should_read_snap_confinement_from_snap_yaml(string snapYaml, DistributionKind expected)
    {
        FakeDistributionEnvironment environment = CreateSnap();
        environment.Files["/snap/gitextensions/42/meta/snap.yaml"] = snapYaml;

        Detect(environment).Should().Be(DistributionDefaults.For(expected));
        _warnings.Should().BeEmpty();
    }

    [Test]
    public void Detect_should_assume_strict_confinement_when_snap_yaml_is_missing_or_unknown()
    {
        FakeDistributionEnvironment missing = CreateSnap();
        FakeDistributionEnvironment unreadable = CreateSnap();
        unreadable.Files["/snap/gitextensions/42/meta/snap.yaml"] = null;
        FakeDistributionEnvironment unknown = CreateSnap();
        unknown.Files["/snap/gitextensions/42/meta/snap.yaml"] = "confinement: sideways\n";
        FakeDistributionEnvironment noSnapDirectory = CreateSnap();
        noSnapDirectory.Variables.Remove("SNAP");

        Detect(missing).Kind.Should().Be(DistributionKind.StrictSnap);
        Detect(unreadable).Kind.Should().Be(DistributionKind.StrictSnap);
        Detect(unknown).Kind.Should().Be(DistributionKind.StrictSnap);
        Detect(noSnapDirectory).Kind.Should().Be(DistributionKind.StrictSnap);
        _warnings.Should().HaveCount(4);
        _warnings[2].Should().Contain("'sideways'");
    }

    [Test]
    public void Detect_should_find_AppImage_from_its_variable()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Linux);
        environment.Variables["APPIMAGE"] = "/home/user/GitExtensions.AppImage";

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.AppImage));
    }

    [Test]
    public void Detect_should_treat_other_Linux_installations_as_a_system_package()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Linux);
        environment.Variables["SNAP_NAME"] = string.Empty;
        environment.Variables["APPIMAGE"] = string.Empty;

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.SystemPackage));
    }

    [Test]
    public void Detect_should_find_MSIX_from_package_identity_before_the_portable_setting()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Windows) { HasPackageIdentity = true };
        environment.Files[environment.ApplicationConfigurationFile!] = string.Format(PortableConfiguration, "True");

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.Msix));
    }

    [TestCase("True", DistributionKind.WindowsPortable)]
    [TestCase(" true ", DistributionKind.WindowsPortable)]
    [TestCase("False", DistributionKind.WindowsInstaller)]
    [TestCase("yes", DistributionKind.WindowsInstaller)]
    public void Detect_should_read_the_portable_application_setting_on_Windows(string value, DistributionKind expected)
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Windows);
        environment.Files[environment.ApplicationConfigurationFile!] = string.Format(PortableConfiguration, value);

        Detect(environment).Should().Be(DistributionDefaults.For(expected));
        _warnings.Should().BeEmpty();
    }

    [Test]
    public void Detect_should_treat_Windows_without_a_readable_portable_setting_as_installed()
    {
        FakeDistributionEnvironment noFile = new(OperatingSystemFamily.Windows);
        FakeDistributionEnvironment noPath = new(OperatingSystemFamily.Windows) { ApplicationConfigurationFile = null };
        FakeDistributionEnvironment noSetting = new(OperatingSystemFamily.Windows);
        noSetting.Files[noSetting.ApplicationConfigurationFile!] = "<configuration />";
        FakeDistributionEnvironment broken = new(OperatingSystemFamily.Windows);
        broken.Files[broken.ApplicationConfigurationFile!] = "<configuration>";

        Detect(noFile).Kind.Should().Be(DistributionKind.WindowsInstaller);
        Detect(noPath).Kind.Should().Be(DistributionKind.WindowsInstaller);
        Detect(noSetting).Kind.Should().Be(DistributionKind.WindowsInstaller);
        Detect(broken).Kind.Should().Be(DistributionKind.WindowsInstaller);
        _warnings.Should().ContainSingle().Which.Should().Contain("portable setting");
    }

    [Test]
    public void Detect_should_find_the_macOS_App_Sandbox_from_its_container_variable()
    {
        FakeDistributionEnvironment bundle = new(OperatingSystemFamily.MacOS);
        FakeDistributionEnvironment sandboxed = new(OperatingSystemFamily.MacOS);
        sandboxed.Variables["APP_SANDBOX_CONTAINER_ID"] = "com.github.gitextensions";

        Detect(bundle).Should().Be(DistributionDefaults.For(DistributionKind.MacAppBundle));
        Detect(sandboxed).Should().Be(DistributionDefaults.For(DistributionKind.MacAppStore));
    }

    [Test]
    public void Detect_should_ignore_platform_markers_of_other_operating_systems()
    {
        FakeDistributionEnvironment windows = new(OperatingSystemFamily.Windows);
        windows.Files["/.flatpak-info"] = string.Empty;
        windows.Variables["SNAP_NAME"] = "gitextensions";
        FakeDistributionEnvironment linux = new(OperatingSystemFamily.Linux) { HasPackageIdentity = true };
        linux.Files[linux.ApplicationConfigurationFile!] = string.Format(PortableConfiguration, "True");
        linux.Variables["APP_SANDBOX_CONTAINER_ID"] = "com.github.gitextensions";

        Detect(windows).Kind.Should().Be(DistributionKind.WindowsInstaller);
        Detect(linux).Kind.Should().Be(DistributionKind.SystemPackage);
    }

    [TestCase(DistributionKind.WindowsInstaller, OperatingSystemFamily.Windows, SandboxKind.None, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.CredentialManager, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault)]
    [TestCase(DistributionKind.WindowsPortable, OperatingSystemFamily.Windows, SandboxKind.None, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.CredentialManager, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault)]
    [TestCase(DistributionKind.Msix, OperatingSystemFamily.Windows, SandboxKind.Msix, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.CredentialManager, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault)]
    [TestCase(DistributionKind.MacAppBundle, OperatingSystemFamily.MacOS, SandboxKind.None, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.Keychain, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault)]
    [TestCase(DistributionKind.MacAppStore, OperatingSystemFamily.MacOS, SandboxKind.AppSandbox, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.Keychain, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.GitDefault)]
    [TestCase(DistributionKind.Flatpak, OperatingSystemFamily.Linux, SandboxKind.Flatpak, GitSource.BundledWithHostChoice, HostBridge.FlatpakSpawn, "HostHelpers,BuiltIn", BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.PackageScripts, AskPassMode.Own)]
    [TestCase(DistributionKind.StrictSnap, OperatingSystemFamily.Linux, SandboxKind.Snap, GitSource.Bundled, HostBridge.Direct, "BuiltIn", BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.Own)]
    [TestCase(DistributionKind.ClassicSnap, OperatingSystemFamily.Linux, SandboxKind.None, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.Own)]
    [TestCase(DistributionKind.AppImage, OperatingSystemFamily.Linux, SandboxKind.None, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.Own)]
    [TestCase(DistributionKind.SystemPackage, OperatingSystemFamily.Linux, SandboxKind.None, GitSource.System, HostBridge.Direct, "GitHelpers,BuiltIn", BuiltInCredentialStore.LibSecret, CredentialHelperLaunch.GitConfigEnvironment, AskPassMode.Own)]
    public void Defaults_should_follow_the_table_for_each_kind(
        DistributionKind kind,
        OperatingSystemFamily os,
        SandboxKind sandbox,
        GitSource gitSource,
        HostBridge hostBridge,
        string choices,
        BuiltInCredentialStore store,
        CredentialHelperLaunch helperLaunch,
        AskPassMode askPass)
    {
        ImmutableArray<CredentialChoice> expectedChoices = [.. choices.Split(',').Select(Enum.Parse<CredentialChoice>)];
        DistributionProfile profile = DistributionDefaults.For(kind);

        profile.Os.Should().Be(os);
        profile.Kind.Should().Be(kind);
        profile.Sandbox.Should().Be(sandbox);
        profile.GitSource.Should().Be(gitSource);
        profile.HostBridge.Should().Be(hostBridge);
        profile.CredentialChoices.Should().Equal(expectedChoices);
        profile.DefaultCredentialChoice.Should().Be(expectedChoices[0]);
        profile.BuiltInCredentialStore.Should().Be(store);
        profile.HelperLaunch.Should().Be(helperLaunch);
        profile.AskPass.Should().Be(askPass);
        profile.GetInconsistency().Should().BeNull();
    }

    [Test]
    public void Defaults_should_cover_every_kind()
    {
        foreach (DistributionKind kind in Enum.GetValues<DistributionKind>())
        {
            DistributionDefaults.For(kind).Kind.Should().Be(kind);
        }
    }

    private DistributionProfile Detect(FakeDistributionEnvironment environment)
        => DistributionDetector.Detect(environment, _warnings.Add);

    private static FakeDistributionEnvironment CreateSnap()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Linux);
        environment.Variables["SNAP_NAME"] = "gitextensions";
        environment.Variables["SNAP"] = "/snap/gitextensions/42/";
        return environment;
    }
}
