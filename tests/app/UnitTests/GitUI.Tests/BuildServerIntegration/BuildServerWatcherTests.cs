using GitCommands.Settings;
using GitExtensions.Extensibility.Settings;
using BuildServerWatcher = GitUI.BuildServerIntegration.BuildServerWatcher.TestAccessor;

namespace GitUITests.BuildServerIntegration;

[TestFixture]
public class BuildServerWatcherTests
{
    private const string _name = "BuildServer.AppVeyor.ProjectUrl";
    private const string _server = "https://build.example.test/project";
    private const string _otherServer = "https://other.example.test/project";

    private readonly string[] _files = new string[3];
    private readonly GitExtSettingsCache[] _caches = new GitExtSettingsCache[3];
    private DistributedSettings _effective = null!;

    private GitExtSettingsCache User => _caches[0];
    private GitExtSettingsCache Repository => _caches[1];
    private GitExtSettingsCache Local => _caches[2];

    [SetUp]
    public void Setup()
    {
        for (int i = 0; i < _files.Length; i++)
        {
            _files[i] = Path.GetTempFileName();
            File.WriteAllText(_files[i], """<?xml version="1.0" encoding="utf-8"?><dictionary />""");
            _caches[i] = new GitExtSettingsCache(_files[i], autoSave: false);
        }

        DistributedSettings user = new(lowerPriority: null, User, SettingLevel.Global);
        _effective = new(new DistributedSettings(user, Repository, SettingLevel.Distributed), Local, SettingLevel.Effective);
    }

    [TearDown]
    public void TearDown()
    {
        for (int i = 0; i < _files.Length; i++)
        {
            _caches[i].Dispose();
            File.Delete(_files[i]);
        }
    }

    [TestCase("https://build.example.test/project", "https://build.example.test:443")]
    [TestCase("http://build.example.test:8765/a?b#c", "http://build.example.test:8765")]
    [TestCase("build.example.test:8111", "http://build.example.test:8111")]
    [TestCase("https://dev.azure.com@build.example.test/project", "https://build.example.test:443")]
    [TestCase("https://dev.azure.com\u3002example.test/", "https://dev.azure.com.example.test:443")]
    [TestCase("https://b\u00FCild.example.test/", "https://xn--bild-0ra.example.test:443")]
    [TestCase("file://build.example.test/share", null)]
    [TestCase("\\\\build.example.test\\share", null)]
    [TestCase("https://", null)]
    public void GetOrigin(string address, string? expected)
        => BuildServerWatcher.GetOrigin(address).Should().Be(expected);

    [TestCase("https://build.example.test/{cRepoShortName}", "name", "https://build.example.test:443")]
    [TestCase("https://{cRepoShortName}.example.test/", "name", "https://name.example.test:443")]
    [TestCase("https://{cRepoShortName}@build.example.test/", "name", "https://build.example.test:443")]
    [TestCase("https://{cRepoShortName}@build.example.test/", "other.example.test?", "https://build.example.test:443", "https://other.example.test:443")]
    [TestCase("https://{cRepoShortName}@build.example.test/", "other.example.test#", "https://build.example.test:443", "https://other.example.test:443")]
    [TestCase("file://{cRepoShortName}/", "name")]
    public void GetOrigins(string address, string repoName, params string[] expected)
        => BuildServerWatcher.GetOrigins(address, text => text.Replace("{cRepoShortName}", repoName)).Should().Equal(expected);

    [Test]
    public void GetServersNamedByRepository_does_not_return_a_server_set_by_the_user()
    {
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().BeEmpty();

        User.SetValue(_name, _server);
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().BeEmpty();

        Repository.SetValue(_name, _server);
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().BeEmpty();

        Repository.SetValue(_name, _otherServer);
        Local.SetValue(_name, _server);
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().BeEmpty();
    }

    [Test]
    public void GetServersNamedByRepository_returns_all_servers()
    {
        // The file could contain the address of a well-known server in a setting which is not used
        Repository.SetValue("BuildServer.AppVeyor.BuildServerUrl", _otherServer);
        Repository.SetValue(_name, _server);
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().Equal(_otherServer, _server);
    }

    [Test]
    public void GetServersNamedByRepository_returns_the_server_of_the_repository()
    {
        Repository.SetValue(_name, _server);
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().Equal(_server);

        User.SetValue(_name, _otherServer);
        BuildServerWatcher.GetServersNamedByRepository(_effective, "AppVeyor").Should().Equal(_server);
    }

    [Test]
    public void IsTrusted_should_scope_decisions_to_repository_adapter_and_origin()
    {
        const string repo = "repo";
        const string adapter = "AppVeyor";
        var check = BuildServerWatcher.CreateTrustCheck();
        check(repo, adapter, _server, (_, _) => true).Should().BeTrue();
        check(repo, adapter, _server, (_, _) => throw new InvalidOperationException()).Should().BeTrue();
        check("other", adapter, _server, (_, _) => false).Should().BeFalse();
        check(repo, "other", _server, (_, _) => false).Should().BeFalse();
        check(repo, adapter, _otherServer, (_, _) => false).Should().BeFalse();
        check(repo, adapter, _otherServer, (_, _) => throw new InvalidOperationException()).Should().BeFalse();
    }
}
