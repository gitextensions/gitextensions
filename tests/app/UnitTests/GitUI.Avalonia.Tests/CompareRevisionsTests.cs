using System.ComponentModel.Design;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using Microsoft.VisualStudio.Threading;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class CompareRevisionsTests
{
    private const string FirstFullSha = "<first-full-sha>";
    private const string FirstShortSha = "<first-short-sha>";
    private const string SecondFullSha = "<second-full-sha>";
    private const string BranchName = "compare-base";
    private const string TagName = "compare-tag";
    private const int ShortShaLength = 7;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    [TestCase(FirstFullSha, SecondFullSha)]
    [TestCase(FirstShortSha, "HEAD")]
    [TestCase(BranchName, "HEAD")]
    [TestCase(TagName, "HEAD")]
    [TestCase("HEAD~1", SecondFullSha)]
    public void RunCommand_compare_should_open_FormDiff_with_both_revisions(string firstArg, string secondArg)
    {
        using AppSettingsTestScope settings = new();
        using ReferenceRepository repository = new();
        string firstCommit = repository.CommitHash ?? throw new InvalidOperationException("The reference repository has no commit.");
        string secondCommit = repository.CreateCommit("second commit", "second content");
        repository.CreateBranch(BranchName, firstCommit);
        repository.CreateAnnotatedTag(TagName, firstCommit, "annotated tag");
        firstArg = ReplacePlaceholders(firstArg);
        secondArg = ReplacePlaceholders(secondArg);

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, repository.Module);
        (bool result, IReadOnlyList<Window> dialogs) = RunAndObserve(commands, ["ge", "compare", firstArg, secondArg]);

        result.Should().BeTrue();
        FormDiff form = dialogs.Should().ContainSingle().Which.Should().BeOfType<FormDiff>().Subject;
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();
        accessor.FirstId.Should().Be(ObjectId.Parse(firstCommit));
        accessor.SecondId.Should().Be(ObjectId.Parse(secondCommit));
        accessor.FirstCommit.Content.Should().Be(ExpectedDisplayString(firstArg, firstCommit));
        accessor.SecondCommit.Content.Should().Be(ExpectedDisplayString(secondArg, secondCommit));
        return;

        static string ExpectedDisplayString(string arg, string commit)
            => commit.StartsWith(arg, StringComparison.OrdinalIgnoreCase) ? ObjectId.Parse(commit).ToShortString() : arg;

        string ReplacePlaceholders(string arg)
            => arg switch
            {
                FirstFullSha => firstCommit,
                FirstShortSha => firstCommit[..ShortShaLength],
                SecondFullSha => secondCommit,
                _ => arg,
            };
    }

    [AvaloniaTest]
    [TestCase]
    [TestCase("HEAD")]
    [TestCase("HEAD", "HEAD", "HEAD")]
    public void RunCommand_compare_should_reject_the_wrong_number_of_revisions(params string[] revisions)
    {
        using AppSettingsTestScope settings = new();
        using ReferenceRepository repository = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, repository.Module);

        AssertRejected(commands, revisions, "Usage: compare <first> <second>");
    }

    [AvaloniaTest]
    [TestCase("missing-ref", true)]
    [TestCase("missing-ref", false)]
    [TestCase("0123456789abcdef0123456789abcdef01234567", true)]
    [TestCase("0123456789abcdef0123456789abcdef01234567", false)]
    [TestCase("HEAD^{tree}", true)]
    public void RunCommand_compare_should_reject_revisions_that_are_not_commits(string revision, bool isFirst)
    {
        using AppSettingsTestScope settings = new();
        using ReferenceRepository repository = new();
        if (revision == "HEAD^{tree}")
        {
            revision = repository.Module.GitExecutable.GetOutput("rev-parse HEAD^{tree}").Trim();
            ObjectId.TryParse(revision, out _).Should().BeTrue();
        }

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, repository.Module);
        AssertRejected(commands, isFirst ? [revision, "HEAD"] : ["HEAD", revision], $"No commit found matching: {revision}");
    }

    [AvaloniaTest]
    public void Help_should_list_the_two_revision_compare_command()
    {
        using AppSettingsTestScope settings = new();
        using ReferenceRepository repository = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, repository.Module);
        (bool result, IReadOnlyList<Window> dialogs) = RunAndObserve(commands, ["ge", "help"]);

        result.Should().BeTrue();
        FormCommandlineHelp help = dialogs.Should().ContainSingle().Which.Should().BeOfType<FormCommandlineHelp>().Subject;
        help.FindControl<TextBlock>("_NO_TRANSLATE_commands")!.Text.Should().Contain("compare first second");
    }

    private static void AssertRejected(GitUICommands commands, string[] revisions, string expectedError)
    {
        TextWriter previousError = Console.Error;
        using StringWriter error = new();
        try
        {
            Console.SetError(error);
            (bool result, IReadOnlyList<Window> dialogs) = RunAndObserve(commands, ["ge", "compare", .. revisions]);
            result.Should().BeFalse();
            dialogs.Should().BeEmpty();
            error.ToString().TrimEnd().Should().Be(expectedError);
        }
        finally
        {
            Console.SetError(previousError);
        }
    }

    private static (bool Result, IReadOnlyList<Window> Dialogs) RunAndObserve(GitUICommands commands, string[] arguments)
    {
        List<Window> dialogs = [];
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            dialogs.Add(window);
            Dispatcher.UIThread.Post(window.Close);
        });
        bool result = commands.RunCommand(arguments);
        return (result, dialogs);
    }
}
