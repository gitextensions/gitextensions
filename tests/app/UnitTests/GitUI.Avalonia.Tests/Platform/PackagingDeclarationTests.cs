using GitExtensions.Platform.Distribution;

namespace GitExtensionsTests;

[TestFixture]
public sealed class PackagingDeclarationTests
{
    private readonly List<string> _warnings = [];

    [SetUp]
    public void SetUp() => _warnings.Clear();

    [Test]
    public void Declared_kind_should_replace_detection_with_its_defaults()
    {
        FakeDistributionEnvironment environment = CreateLinux("""{ "kind": "classicSnap" }""");

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.ClassicSnap));
        _warnings.Should().BeEmpty();
    }

    [Test]
    public void Declared_answers_should_override_the_declared_kind()
    {
        FakeDistributionEnvironment environment = CreateLinux("""
            {
              // A distribution that ships libsecret and prefers built-in storage.
              "Kind": "SYSTEMPACKAGE",
              "credentialChoices": ["builtIn", "gitHelpers"],
              "defaultCredentialChoice": "builtIn",
              "askPass": "gitDefault",
              "maintainer": "ignored",
            }
            """);

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.SystemPackage) with
        {
            CredentialChoices = [CredentialChoice.BuiltIn, CredentialChoice.GitHelpers],
            DefaultCredentialChoice = CredentialChoice.BuiltIn,
            AskPass = AskPassMode.GitDefault,
        });
        _warnings.Should().BeEmpty();
    }

    [Test]
    public void Declared_answers_without_a_kind_should_override_the_detected_kind()
    {
        FakeDistributionEnvironment environment = CreateLinux("""{ "gitSource": "bundled", "sandbox": "none" }""");
        environment.Variables["APPIMAGE"] = "/home/user/GitExtensions.AppImage";

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.AppImage) with { GitSource = GitSource.Bundled });
    }

    [Test]
    public void Declaration_should_apply_on_every_operating_system()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Windows);
        environment.Files[environment.PackagingFile] = """{ "kind": "windowsPortable" }""";

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.WindowsPortable));
    }

    [TestCase("{ \"kind\": ", "is ignored")]
    [TestCase("[ \"flatpak\" ]", "not a JSON object")]
    [TestCase("{ \"kind\": \"windowsInstaller\" }", "does not run on Linux")]
    [TestCase("{ \"kind\": \"tarball\" }", "'kind' has the unknown value \"tarball\"")]
    [TestCase("{ \"kind\": 9 }", "'kind' has the unknown value 9")]
    [TestCase("{ \"askPass\": \"1\" }", "'askPass' has the unknown value")]
    [TestCase("{ \"askPass\": \"own,gitDefault\" }", "'askPass' has the unknown value")]
    [TestCase("{ \"credentialChoices\": \"builtIn\" }", "not an array")]
    [TestCase("{ \"credentialChoices\": [] }", "no credential choice")]
    [TestCase("{ \"credentialChoices\": [\"builtIn\", \"BuiltIn\"] }", "listed twice")]
    [TestCase("{ \"credentialChoices\": [\"builtIn\"] }", "default credential choice GitHelpers is not offered")]
    [TestCase("{ \"kind\": \"flatpak\", \"KIND\": \"appImage\" }", "appears twice")]
    public void Invalid_declaration_should_be_logged_and_detection_kept(string json, string reason)
    {
        FakeDistributionEnvironment environment = CreateLinux(json);

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.SystemPackage));
        _warnings.Should().ContainSingle().Which.Should().Contain(environment.PackagingFile).And.Contain(reason);
    }

    [Test]
    public void Unreadable_declaration_should_be_logged_and_detection_kept()
    {
        FakeDistributionEnvironment environment = CreateLinux(json: null);
        environment.Files["/.flatpak-info"] = string.Empty;

        Detect(environment).Should().Be(DistributionDefaults.For(DistributionKind.Flatpak));
        _warnings.Should().ContainSingle().Which.Should().Contain("denied");
    }

    [Test]
    public void Declaration_should_be_read_from_the_application_directory()
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Linux);
        environment.Files["/packaging.json"] = """{ "kind": "appImage" }""";

        Detect(environment).Kind.Should().Be(DistributionKind.SystemPackage);
        environment.PackagingFile.Should().Be(Path.Join(FakeDistributionEnvironment.ApplicationDirectory, "packaging.json"));
    }

    private DistributionProfile Detect(FakeDistributionEnvironment environment)
        => DistributionDetector.Detect(environment, _warnings.Add);

    private static FakeDistributionEnvironment CreateLinux(string? json)
    {
        FakeDistributionEnvironment environment = new(OperatingSystemFamily.Linux);
        environment.Files[environment.PackagingFile] = json;
        return environment;
    }
}
