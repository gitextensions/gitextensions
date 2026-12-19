using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitUI.UserControls;
using GitUIPluginInterfaces;

namespace GitUITests.UserControls;

public sealed class GitBlameParserTest
{
    // Track the original setting value
    private bool _useHistogramDiffAlgorithm;
    private bool _detectCopyInFileOnBlame;
    private bool _detectCopyInAllOnBlame;
    private bool _ignoreWhitespaceOnBlame;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _useHistogramDiffAlgorithm = AppSettings.UseHistogramDiffAlgorithm;
        _detectCopyInFileOnBlame = AppSettings.DetectCopyInFileOnBlame;
        _detectCopyInAllOnBlame = AppSettings.DetectCopyInAllOnBlame;
        _ignoreWhitespaceOnBlame = AppSettings.IgnoreWhitespaceOnBlame;
        AppSettings.UseHistogramDiffAlgorithm.Value = false;
        AppSettings.DetectCopyInFileOnBlame.Value = false;
        AppSettings.DetectCopyInAllOnBlame.Value = false;
        AppSettings.IgnoreWhitespaceOnBlame.Value = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        AppSettings.UseHistogramDiffAlgorithm.Value = _useHistogramDiffAlgorithm;
        AppSettings.DetectCopyInFileOnBlame.Value = _detectCopyInFileOnBlame;
        AppSettings.DetectCopyInAllOnBlame.Value = _detectCopyInAllOnBlame;
        AppSettings.IgnoreWhitespaceOnBlame.Value = _ignoreWhitespaceOnBlame;
    }

    [Test]
    public void GetOriginalLineInPreviousCommit()
    {
        // Simulate "Blame previous revision" on line 2281
        // when blaming file FormBrowse.cs on commit 7edc265403b54dd8ea2b8402f8790219d8d42077
        // line content is: internal bool ExecuteCommand(Command cmd)

        string gitExtensionsRepoPath = Path.GetFullPath(@"..\..\..\..\..\..\..");

        GitModule gitModule = new(new GitExecutorProvider(new GitDirectoryResolver()), gitExtensionsRepoPath);

        // Revision corresponding to line 2281
        GitRevision selectedBlamedRevision = gitModule.GetRevision(ObjectId.Parse("52476f30670ba5338756b606841fb0a346fd6460"));

        // line content is still: internal bool ExecuteCommand(Command cmd)
        GetOriginalLineInPreviousCommit(2281).Should().Be(2192);

        // line content is still around: internal enum Command -> internal enum Commands
        GetOriginalLineInPreviousCommit(2090).Should().Be(2085);

        // line content from offset in diff
        //   kGitToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeys(Command.GitGitK).ToShortcutKeyDisplayString();
        //  ->
        //   kGitToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeys(Commands.GitGitK).ToShortcutKeyDisplayString();
        GetOriginalLineInPreviousCommit(824).Should().Be(824);

        int GetOriginalLineInPreviousCommit(int blamedLineNumber)
            => new GitBlameParser(new PinnedGitModuleProvider(gitModule))
                    .GetOriginalLineInPreviousCommit(selectedBlamedRevision, "GitUI/CommandsDialogs/FormBrowse.cs", blamedLineNumber);
    }
}
