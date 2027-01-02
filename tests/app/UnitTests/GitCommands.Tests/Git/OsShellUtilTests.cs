using System.Text;
using GitCommands;
using GitExtensions.Extensibility;
using NSubstitute;

namespace GitCommandsTests.Git;
public class OsShellUtilTests
{
    private IExecutable _executable = null!;
    private IProcess _process = null!;

    [SetUp]
    public void SetUp()
    {
        _process = Substitute.For<IProcess>();
        _executable = Substitute.For<IExecutable>();
        _executable.Start(
            Arg.Any<ArgumentString>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>())
            .Returns(_process);

        OsShellUtil.TestAccessor.ExecutableFactory = _ => _executable;
    }

    [TearDown]
    public void TearDown()
    {
        _process?.Dispose();
        OsShellUtil.TestAccessor.ExecutableFactory = null;
    }

    [Test]
    public void Open_should_start_with_shell_execute()
    {
        OsShellUtil.Open("test.txt");

        _executable.Received(1).Start(
            Arg.Is<ArgumentString>(a => a.Length == 0),
            createWindow: false,
            redirectInput: false,
            redirectOutput: false,
            outputEncoding: null,
            useShellExecute: true,
            throwOnErrorExit: false,
            Arg.Any<CancellationToken>());
    }

    [Test]
    public void Open_should_fall_back_to_OpenAs_when_Start_throws()
    {
        int callCount = 0;
        _executable.Start(
            Arg.Any<ArgumentString>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                callCount++;
                if (callCount == 1)
                {
                    throw new InvalidOperationException("test");
                }

                return _process;
            });

        OsShellUtil.Open("test.txt");

        _executable.Received(2).Start(
            Arg.Any<ArgumentString>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
    }

    [Test]
    public void OpenAs_should_start_rundll32_with_correct_arguments()
    {
        OsShellUtil.OpenAs("test.txt");

        _executable.Received(1).Start(
            Arg.Is<ArgumentString>(a => ((string)a) == "shell32.dll,OpenAs_RunDLL test.txt"),
            createWindow: false,
            redirectInput: false,
            redirectOutput: true,
            Arg.Is<Encoding>(e => e == Encoding.UTF8),
            useShellExecute: false,
            throwOnErrorExit: true,
            Arg.Any<CancellationToken>());
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("file:///C:/Windows/win.ini")]
    [TestCase(@"\\server\share\file.txt")]
    [TestCase("file.txt")]
    [TestCase("ms-settings:about")]
    public void OpenUrlInDefaultBrowser_should_not_start_when_url_is_not_a_web_url(string? url)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(url);

        _executable.DidNotReceive().Start(
            Arg.Any<ArgumentString>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
    }

    [TestCase("https://example.com")]
    [TestCase("http://example.com")]
    [TestCase("mailto:user@example.com")]
    public void OpenUrlInDefaultBrowser_should_start_with_shell_execute(string url)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(url);

        _executable.Received(1).Start(
            Arg.Is<ArgumentString>(a => a.Length == 0),
            createWindow: false,
            redirectInput: false,
            redirectOutput: false,
            outputEncoding: null,
            useShellExecute: true,
            throwOnErrorExit: false,
            Arg.Any<CancellationToken>());
    }

    [Test]
    [Platform(Include = "Win")]
    public void SelectPathInFileExplorer_should_pass_quoted_path_with_select()
    {
        OsShellUtil.SelectPathInFileExplorer(@"C:\some\file.txt");

        _executable.Received(1).Start(
            Arg.Is<ArgumentString>(a => ((string)a) == @"/select, ""C:\some\file.txt"""),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
    }

    [Test]
    [Platform(Include = "Win")]
    public void OpenWithFileExplorer_should_quote_arguments_by_default()
    {
        string? program = null;
        OsShellUtil.TestAccessor.ExecutableFactory = command =>
        {
            program = command;
            return _executable;
        };

        OsShellUtil.OpenWithFileExplorer(@"C:\some\folder");

        program.Should().Be(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        _executable.Received(1).Start(
            Arg.Is<ArgumentString>(a => ((string)a) == @"""C:\some\folder"""),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
    }

    [Test]
    [Platform(Include = "Win")]
    public void OpenWithFileExplorer_should_not_quote_when_quote_is_false()
    {
        OsShellUtil.OpenWithFileExplorer(@"/select, ""C:\some\file.txt""", quote: false);

        _executable.Received(1).Start(
            Arg.Is<ArgumentString>(a => ((string)a) == @"/select, ""C:\some\file.txt"""),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
    }
}
