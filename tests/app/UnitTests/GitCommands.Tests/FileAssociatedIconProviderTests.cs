using System.IO.Abstractions;
using GitCommands;
using NSubstitute;

namespace GitCommandsTests;
public class FileAssociatedIconProviderTests
{
    private FileBase _file = null!;
    private IFileSystem _fileSystem = null!;
    private FileAssociatedIconProvider _iconProvider = null!;

    [SetUp]
    public void Setup()
    {
        _file = Substitute.For<FileBase>();
        _fileSystem = Substitute.For<IFileSystem>();
        _fileSystem.File.Returns(_file);
        _iconProvider = new FileAssociatedIconProvider(_fileSystem);
        _iconProvider.ResetCache();
    }

    [TestCase(null, null)]
    [TestCase("", "")]
    public void Get_should_return_null_if_path_null_or_empty(string? workingDirectory, string? relativeFilePath)
    {
        _iconProvider.Get(workingDirectory!, relativeFilePath!).Should().BeNull();
    }

    [Test]
    public void Get_should_return_null_for_extensionless_file()
    {
        _iconProvider.Get(@"c:\folder", "file").Should().BeNull();
    }

    [Test]
    public void Get_if_file_does_not_exist_create_temp()
    {
        const string folder = @"c:\non_existent_folder";
        const string file = @"file.txt";
        _file.Exists(file).Returns(false);

        _iconProvider.Get(folder, file).Should().BeNull();

        string tempPath = Path.Combine(Path.GetTempPath(), file);
        _file.Received(1).WriteAllText(tempPath, string.Empty);
    }

    [Test]
    public void Get_if_temp_file_cant_be_delete_ignore()
    {
        const string folder = @"c:\non_existent_folder";
        const string file = @"file.txt";
        _file.Exists(Arg.Any<string>()).Returns(false);
        _file.When(x => x.Delete(Arg.Any<string>()))
            .Do(x => throw new DivideByZeroException("boom"));

        _iconProvider.Get(folder, file).Should().BeNull();

        string tempPath = Path.Combine(Path.GetTempPath(), file);
        _file.Received(1).WriteAllText(tempPath, string.Empty);
    }

    [Test]
    public void Get_should_add_entry_for_extension_once()
    {
        _iconProvider = new FileAssociatedIconProvider(); // use real file system
        _iconProvider.ResetCache();

        string tempFile = Path.GetTempFileName();
        string? folder = Path.GetDirectoryName(tempFile);
        string file = Path.GetFileName(tempFile);

        _iconProvider.CacheCount.Should().Be(0);
        _iconProvider.Get(folder!, file);
        _iconProvider.Get(folder!, file);
        _iconProvider.Get(folder!, file);
        _iconProvider.Get(folder!, file);
        _iconProvider.CacheCount.Should().Be(1);

        try
        {
            File.Delete(tempFile);
        }
        catch
        {
            // do nothing
        }
    }

    [TestCase(".txt", true)]
    [TestCase(".TXT", true)]
    [TestCase(".ExecuteFunction_NotRegistered_4711", false)]
    [TestCase("", false)]
    public void IsRegisteredExtension_should_detect_registered_file_types(string extension, bool expected)
    {
        FileAssociatedIconProvider.IsRegisteredExtension(extension).Should().Be(expected);
    }

    [Test]
    public void Get_should_return_a_new_bitmap_owned_by_the_caller()
    {
        _iconProvider = new FileAssociatedIconProvider(); // use real file system
        _iconProvider.ResetCache();

        string tempFile = Path.GetTempFileName();
        string? folder = Path.GetDirectoryName(tempFile);
        string file = Path.GetFileName(tempFile);

        using Bitmap? first = _iconProvider.Get(folder!, file);
        first.Should().NotBeNull();
        first!.Dispose();

        // disposing a returned bitmap must not affect the cached one
        using Bitmap? second = _iconProvider.Get(folder!, file);
        second.Should().NotBeNull();
        second.Should().NotBeSameAs(first);
        second!.Width.Should().BeGreaterThan(0);

        try
        {
            File.Delete(tempFile);
        }
        catch
        {
            // do nothing
        }
    }
}
