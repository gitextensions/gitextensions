using System.Collections;
using System.IO.Abstractions;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using NSubstitute;

namespace GitCommandsTests;
public class CommitTemplateManagerTests
{
    private readonly string _workingDir = @"c:\dev\repo";
    private IGitModule _module = null!;
    private FileBase _file = null!;
    private IFileSystem _fileSystem = null!;
    private CommitTemplateManager _manager = null!;

    [SetUp]
    public void Setup()
    {
        _module = Substitute.For<IGitModule>();

        _file = Substitute.For<FileBase>();
        _fileSystem = Substitute.For<IFileSystem>();
        _fileSystem.File.Returns(_file);
        _manager = new CommitTemplateManager(new PinnedGitModuleProvider(_module), _fileSystem);
    }

    [TestCase(null)]
    [TestCase("")]
    public void LoadGitCommitTemplate_commit_template_not_defined(string? template)
    {
        _module.GetEffectiveSetting("commit.template").Returns(template);

        _manager.LoadGitCommitTemplate().Should().BeNull();
    }

    [TestCase("~/template.txt")]
    [TestCase("./template.txt")]
    [TestCase("template.txt")]
    public void LoadGitCommitTemplate_should_throw_if_template_not_found(string? template)
    {
        _module.WorkingDir.Returns(_workingDir);
        _module.GetEffectiveSetting("commit.template").Returns(template);

        ((Action)(() => _manager.LoadGitCommitTemplate())).Should().Throw<FileNotFoundException>();
    }

    [Test]
    public void LoadGitCommitTemplate_should_load_file_content()
    {
        const string relativePath = "./template.txt";
        string fullPath = Path.GetFullPath(Path.Combine(_workingDir, relativePath));

        _module.WorkingDir.Returns(_workingDir);
        _module.GetEffectiveSetting("commit.template").Returns(relativePath);
        _file.Exists(fullPath).Returns(true);
        _file.ReadAllText(fullPath).Returns("line1");

        string? content = _manager.LoadGitCommitTemplate();

        content.Should().Be("line1");
    }

    [Test]
    public void LoadGitCommitTemplate_should_resolve_a_relative_template_in_the_repo_that_configured_it()
    {
        IGitModule other = Substitute.For<IGitModule>();
        IGitModule current = _module;
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(ICurrentGitModuleProvider)).Returns(_ => new PinnedGitModuleProvider(current));
        CommitTemplateManager manager = new(services, _fileSystem);
        _module.WorkingDir.Returns(_workingDir);
        other.WorkingDir.Returns(@"c:\dev\other");
        const string fileName = "template.txt";
        string fullPath = Path.Combine(_workingDir, fileName);
        _module.GetEffectiveSetting("commit.template").Returns(_ =>
        {
            current = other;
            return fileName;
        });
        _file.Exists(fullPath).Returns(true);
        _file.ReadAllText(fullPath).Returns("original template");

        manager.LoadGitCommitTemplate().Should().Be("original template");
        manager.LoadGitCommitTemplate().Should().BeNull();
        other.Received(1).GetEffectiveSetting("commit.template");
    }

    [Test]
    public void Register_should_not_add_duplicates()
    {
        const string templateName = "template1";
        int count = _manager.RegisteredTemplates.Count();
        _manager.Register(templateName, () => "text1", null);
        _manager.Register(templateName, () => "text2", null);
        _manager.RegisteredTemplates.Should().HaveCount(count + 1);
    }

    [Test]
    public void RegisteredTemplates_should_be_threadsafe()
    {
        _manager.Register("template1", () => "text1", null);
        _manager.Register("template2", () => "text2", null);
        int i = _manager.RegisteredTemplates.Count() + 1;
        foreach (CommitTemplateItem managerRegisteredTemplate in _manager.RegisteredTemplates)
        {
            _manager.Unregister(managerRegisteredTemplate.Name);
            _manager.Register($"template{i}", () => "text", null);
            i++;
        }
    }

    [Test]
    public void RegisteredTemplates_should_be_immutable()
    {
        _manager.Register("template1", () => "text1", null);
        int expectedCount = _manager.RegisteredTemplates.Count();
        expectedCount.Should().BeGreaterThan(0);
        ((IList)_manager.RegisteredTemplates).Clear();
        _manager.RegisteredTemplates.Should().HaveCount(expectedCount);
    }

    [Test]
    public void RegisteredTemplates_should_be_store_IsRegex()
    {
        int count = _manager.RegisteredTemplates.Count();
        _manager.Register("regexTest", () => "text1", icon: null, isRegex: true);
        _manager.RegisteredTemplates.ElementAt(count).IsRegex.Should().BeTrue();
    }

    [Test]
    public void RegisteredTemplates_default_IsRegex_should_be_False()
    {
        int count = _manager.RegisteredTemplates.Count();
        _manager.Register("regexTest2", () => "text1", icon: null);
        _manager.RegisteredTemplates.ElementAt(count).IsRegex.Should().BeFalse();
    }

    public class IntegrationTests
    {
        [Test]
        public void LoadGitCommitTemplate_real_filesystem()
        {
            using GitModuleTestHelper helper = new();
            CommitTemplateManager manager = new(new PinnedGitModuleProvider(helper.Module));

            const string content = "line1\r\nline2\rline3\nline4";

            helper.Module.SetSetting("commit.template", "template.txt");
            helper.CreateRepoFile("template.txt", content);

            string? body = manager.LoadGitCommitTemplate();

            body.Should().Be(content);
        }
    }
}
