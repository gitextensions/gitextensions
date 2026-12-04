using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using NSubstitute;

namespace GitCommandsTests;
public class FullPathResolverTests
{
    private readonly string _workingDir = @"c:\dev\repo";
    private FullPathResolver _resolver = null!;

    [SetUp]
    public void Setup()
    {
        _resolver = new FullPathResolver(ProviderForDirectory(_workingDir));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public void Resolve_should_return_null_if_path_null_or_illegal_chars(string? path)
    {
        _resolver.Resolve(path).Should().BeNull();
    }

    [TestCase(@"c:\")]
    public void Resolve_should_return_original_path_if_rooted(string? path)
    {
        _resolver.Resolve(path).Should().Be(path);
    }

    [TestCase(@"folder\", 10000)]
    public void Resolve_should_return_long_full_path(string dir, int repeats)
    {
        string path = string.Concat(Enumerable.Repeat(dir, repeats)) + "filename.txt";
        _resolver.Resolve(path).Should().Be($"{_workingDir}\\{path}");
    }

    [TestCase(@"file")]
    [TestCase("folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\filename.txt")]
    [TestCase("folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder#\\filename.txt")]
    [TestCase("folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\folder\\filename.txt")]
    public void Resolve_should_return_full_path(string? path)
    {
        _resolver.Resolve(path).Should().Be($"{_workingDir}\\{path}");
    }

    [TestCase("drivers/gpu/drm/nouveau/nvkm/subdev/i2c/aux.c")]
    public void Resolve_handles_system_filenames(string? path)
    {
        _resolver.Resolve(path).Should().Be($"{_workingDir}\\{path!.Replace("/", "\\")}");
    }

    [TestCase(@"C:\dev\repo")]
    [TestCase(@"C:\dev\repo\")]
    [TestCase(@"C:\dev\repo/")]
    [TestCase(@"C:\dev\c#\repo\")]
    public void Resolve_combines_paths(string? workingDir)
    {
        FullPathResolver resolver = new(ProviderForDirectory(workingDir));
        resolver.Resolve("file.txt").Should().Be(Path.Combine(workingDir!, "file.txt").Replace("/", "\\"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public void Resolve_does_not_throw_on_invalid_workingDir(string? workingDir)
    {
        FullPathResolver resolver = new(ProviderForDirectory(workingDir));
        resolver.Resolve("file.txt").Should().Be(Path.Combine(Environment.CurrentDirectory, "file.txt").Replace("/", "\\"));
    }

    [Test]
    public void Resolve_should_only_require_a_module_for_relative_paths()
    {
        ICurrentGitModuleProvider provider = Substitute.For<ICurrentGitModuleProvider>();
        IFullPathResolver resolver = new FullPathResolver(provider);

        resolver.Resolve(null).Should().BeNull();
        resolver.Resolve(@"C:\repo\file.txt").Should().Be(@"C:\repo\file.txt");
        provider.DidNotReceive().Get();

        IGitModule module = ProviderForDirectory(_workingDir).Get();
        provider.Get().Returns(module);
        resolver.Resolve("relative.txt").Should().Be(Path.Combine(_workingDir, "relative.txt"));
        provider.Received(1).Get();
    }

    private static ICurrentGitModuleProvider ProviderForDirectory(string? workingDir)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(workingDir);
        return new PinnedGitModuleProvider(module);
    }
}
