using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUIPluginInterfaces;
using NSubstitute;
using ResourceManager;
using ResourceManager.CommitDataRenders;

namespace ResourceManagerTests.CommitDataRenders;
public class CommitDataBodyRendererTests
{
    private IGitModule _module = null!;
    private IServiceProvider _services = null!;
    private ILinkFactory _linkFactory = null!;
    private CommitDataBodyRenderer _renderer = null!;
    private CommitDataBodyRenderer _rendererReal = null!;

    [SetUp]
    public void Setup()
    {
        _module = Substitute.For<IGitModule>();
        _services = Substitute.For<IServiceProvider>();
        _services.GetService(typeof(ICurrentGitModuleProvider)).Returns(_ => new PinnedGitModuleProvider(_module));
        _linkFactory = Substitute.For<ILinkFactory>();

        _renderer = new CommitDataBodyRenderer(_services, _linkFactory);
        _rendererReal = new CommitDataBodyRenderer(_services, new LinkFactory());
    }

    [Test]
    public void Render_should_throw_if_data_null()
    {
        ((Action)(() => _renderer.Render(null!, true))).Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void Render_should_render_body_with_links()
    {
        _module.TryResolvePartialCommitId(Arg.Any<string>(), out _).Returns(ci =>
        {
            ci[1] = ci[0] switch
            {
                "b3e7944" => ObjectId.Parse("b3e79447928051cfb3494c9c0ef1a1d0ecde56a8"),
                "11119447928051cfb3494c9c0ef1a1d0ecde56a8" => ObjectId.Parse((string)ci[0]),
                _ => throw new Exception($"<shall not be called for {ci[0]}>")
            };
            return true;
        });

        CommitData data = new(ObjectId.Random(),
            [],
            "John Doe (Acme Inc) <John.Doe@test.com>", DateTime.UtcNow,
            "John Doe <John.Doe@test.com>", DateTime.UtcNow,
            @"fix\n\nAllow cherry-picking multiple commits from FormBrowse menu

This short hex number shall not be turned into a link 12ab56, neither a github e-mail 1234567+user@github.com
b3e79447928051cfb3494c9c0ef1a1d0ecde56a8f is too long for a commit hash.
The ability to do so from the RevisionGrid context menu has been added in commit
b3e7944 and 11119447928051cfb3494c9c0ef1a1d0ecde56a8
@line 42.
");

        string result = _rendererReal.Render(data, true);
        _services.Received(1).GetService(typeof(ICurrentGitModuleProvider));

        result.Should().Be(@"fix\n\nAllow cherry-picking multiple commits from FormBrowse menu

This short hex number shall not be turned into a link 12ab56, neither a github e-mail 1234567+user@github.com
b3e79447928051cfb3494c9c0ef1a1d0ecde56a8f is too long for a commit hash.
The ability to do so from the RevisionGrid context menu has been added in commit
<a href='gitext://gotocommit/b3e79447928051cfb3494c9c0ef1a1d0ecde56a8'>b3e7944</a> and <a href='gitext://gotocommit/11119447928051cfb3494c9c0ef1a1d0ecde56a8'>11119447928051cfb3494c9c0ef1a1d0ecde56a8</a>
@line 42.");
    }

    [Test]
    public void Render_should_render_body_without_links()
    {
        CommitData data = new(ObjectId.Random(),
            [],
            "John Doe (Acme Inc) <John.Doe@test.com>", DateTime.UtcNow,
            "John Doe <John.Doe@test.com>", DateTime.UtcNow,
            "fix\n\nAllow cherry-picking multiple commits from FormBrowse menu\r\n\r\nThe ability to do so from the RevisionGrid context menu has been added in commit\r\nb3e79447928051cfb3494c9c0ef1a1d0ecde56a8\r\n");

        string result = _rendererReal.Render(data, false);
        _services.DidNotReceive().GetService(typeof(ICurrentGitModuleProvider));

        // TODO remove leading newline and achieve padding at the top via the control layout
        result.Should().Be("fix\n\nAllow cherry-picking multiple commits from FormBrowse menu\r\n\r\nThe ability to do so from the RevisionGrid context menu has been added in commit\r\nb3e79447928051cfb3494c9c0ef1a1d0ecde56a8");
    }
}
