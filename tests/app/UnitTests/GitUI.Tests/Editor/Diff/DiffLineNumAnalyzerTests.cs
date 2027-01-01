using System.Diagnostics;
using GitCommands;
using GitExtUtils.GitUI.Theming;
using GitUI.Editor.Diff;
using GitUI.Theming;
using ICSharpCode.TextEditor;

namespace GitUITests.Editor.Diff;

[Apartment(ApartmentState.STA)]
public class DiffLineNumAnalyzerTests
{
    private static readonly string _testDataDir = Path.Combine(TestContext.CurrentContext.TestDirectory, "Editor", "Diff");
    private readonly string _sampleDiff;
    private readonly string _sampleAddedDiff;
    private readonly string _sampleRemovedDiff;
    private readonly string _sampleCombinedDiff;
    private readonly string _sampleGitWordDiff;
    private readonly string _sampleDifftastic;
    private readonly TextEditorControl _textEditor;
    private readonly DiffViewerLineNumberControl _diffViewerLineNumber;

    public DiffLineNumAnalyzerTests()
    {
        // File copied from https://github.com/libgit2/libgit2sharp/pull/1034/files
        _sampleDiff = File.ReadAllText(Path.Combine(_testDataDir, "Sample.diff"));
        _sampleAddedDiff = FixGitTerminalColors("diff_added_moved.diff");
        _sampleRemovedDiff = FixGitTerminalColors("diff_removed_moved.diff");
        _sampleCombinedDiff = File.ReadAllText(Path.Combine(_testDataDir, "SampleCombined.diff"));

        _sampleGitWordDiff = FixGitTerminalColors("SampleGitWord.diff");
        _sampleDifftastic = File.ReadAllText(Path.Combine(_testDataDir, "SampleDifftastic.diff"));
        _textEditor = new TextEditorControl();
        _diffViewerLineNumber = new(_textEditor.ActiveTextAreaControl.TextArea);

        return;

        static string FixGitTerminalColors(string filename)
        {
            // Adjust the colors to match the current theme. (See code comments for limitations.)
            Color added = AppColor.AnsiTerminalGreenBackNormal.GetThemeColor();
            Color removed = AppColor.AnsiTerminalRedBackNormal.GetThemeColor();

            return File.ReadAllText(Path.Combine(_testDataDir, filename))
            .Replace(@";200;255;200m", $";{added.R};{added.G};{added.B}m")
            .Replace(@";255;200;200m", $";{removed.R};{removed.G};{removed.B}m");
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        _textEditor.Dispose();
    }

    [Test]
    public void CanGetHeaders()
    {
        _textEditor.Text = _sampleDiff;
        DiffLinesInfo result = DiffLineNumAnalyzer.Analyze(_textEditor.Text, allTextMarkers: [], isCombinedDiff: true);
        List<int> headerLines = [5, 17];
        foreach (int header in headerLines)
        {
            result.DiffLines[header].LineType.Should().Be(DiffLineType.Header);
            result.DiffLines[header].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
            result.DiffLines[header].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        }
    }

    [Test]
    public void CanGetContextLines()
    {
        _textEditor.Text = _sampleDiff;
        DiffLinesInfo result = DiffLineNumAnalyzer.Analyze(_textEditor.Text, allTextMarkers: [], isCombinedDiff: false);

        GenericResultCheck(result);

        result.DiffLines[6].LineNumInDiff.Should().Be(6);
        result.DiffLines[6].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[6].LeftLineNumber.Should().Be(9);
        result.DiffLines[6].RightLineNumber.Should().Be(9);

        result.DiffLines[14].LineNumInDiff.Should().Be(14);
        result.DiffLines[14].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[14].LeftLineNumber.Should().Be(15);
        result.DiffLines[14].RightLineNumber.Should().Be(16);

        result.DiffLines[18].LineNumInDiff.Should().Be(18);
        result.DiffLines[18].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[18].LeftLineNumber.Should().Be(33);
        result.DiffLines[18].RightLineNumber.Should().Be(34);

        result.DiffLines[25].LineNumInDiff.Should().Be(25);
        result.DiffLines[25].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[25].LeftLineNumber.Should().Be(39);
        result.DiffLines[25].RightLineNumber.Should().Be(40);
    }

    [Test]
    public void CanGetMinusLines()
    {
        _textEditor.Text = _sampleDiff;
        DiffLinesInfo result = DiffLineNumAnalyzer.Analyze(_textEditor.Text, allTextMarkers: [], isCombinedDiff: false);

        GenericResultCheck(result);

        result.DiffLines[9].LineNumInDiff.Should().Be(9);
        result.DiffLines[9].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[9].LeftLineNumber.Should().Be(12);
        result.DiffLines[9].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);

        result.DiffLines[21].LineNumInDiff.Should().Be(21);
        result.DiffLines[21].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[21].LeftLineNumber.Should().Be(36);
        result.DiffLines[21].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
    }

    [Test]
    public void CanGetPlusLines()
    {
        _textEditor.Text = _sampleDiff;
        DiffLinesInfo result = DiffLineNumAnalyzer.Analyze(_textEditor.Text, allTextMarkers: [], isCombinedDiff: false);

        GenericResultCheck(result);

        result.DiffLines[12].LineNumInDiff.Should().Be(12);
        result.DiffLines[12].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[12].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[12].RightLineNumber.Should().Be(14);

        result.DiffLines[13].LineNumInDiff.Should().Be(13);
        result.DiffLines[13].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[13].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[13].RightLineNumber.Should().Be(15);

        result.DiffLines[22].LineNumInDiff.Should().Be(22);
        result.DiffLines[22].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[22].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[22].RightLineNumber.Should().Be(37);
    }

    [Test]
    public void CanGetLineNumbersForCombinedDiff()
    {
        _textEditor.Text = _sampleCombinedDiff;
        DiffLinesInfo result = DiffLineNumAnalyzer.Analyze(_textEditor.Text, allTextMarkers: [], isCombinedDiff: true);

        GenericResultCheck(result, allowNotApplicable: false);

        result.DiffLines[6].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[6].RightLineNumber.Should().Be(70);
        result.DiffLines[6].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[9].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[9].RightLineNumber.Should().Be(73);
        result.DiffLines[9].LineType.Should().Be(DiffLineType.Plus);

        result.DiffLines[19].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[19].RightLineNumber.Should().Be(83);
        result.DiffLines[19].LineType.Should().Be(DiffLineType.Plus);

        result.DiffLines[34].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[34].RightLineNumber.Should().Be(100);
        result.DiffLines[34].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[37].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[37].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[37].LineType.Should().Be(DiffLineType.Minus);

        result.DiffLines[38].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[38].RightLineNumber.Should().Be(103);
        result.DiffLines[38].LineType.Should().Be(DiffLineType.Plus);
    }

    [Test]
    public void CanGetAddedMovedDiffInfo()
    {
        GitCommands.Settings.DiffDisplayAppearance theme = AppSettings.DiffDisplayAppearance;
        AppSettings.DiffDisplayAppearance.Value = GitCommands.Settings.DiffDisplayAppearance.Patch;

        string text = _sampleAddedDiff;
        _ = new PatchHighlightService(ref text, useGitColoring: true, _diffViewerLineNumber);
        _textEditor.Text = text;
        DiffLinesInfo result = _diffViewerLineNumber.GetTestAccessor().Result;

        GenericResultCheck(result);

        result.DiffLines[5].LineType.Should().Be(DiffLineType.Header);

        result.DiffLines[6].LeftLineNumber.Should().Be(1);
        result.DiffLines[6].RightLineNumber.Should().Be(1);
        result.DiffLines[6].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[7].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[8].LeftLineNumber.Should().Be(3);
        result.DiffLines[8].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[8].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[8].IsMovedLine.Should().Be(true);
        result.DiffLines[8].LineSegment!.Offset.Should().Be(449);
        result.DiffLines[8].LineSegment!.Length.Should().Be(9);

        result.DiffLines[9].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[10].LineType.Should().Be(DiffLineType.Minus);

        result.DiffLines[11].LeftLineNumber.Should().Be(6);
        result.DiffLines[11].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[11].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[11].IsMovedLine.Should().Be(false);
        result.DiffLines[11].LineSegment!.Offset.Should().Be(500);
        result.DiffLines[11].LineSegment!.Length.Should().Be(21);

        result.DiffLines[12].LeftLineNumber.Should().Be(7);
        result.DiffLines[12].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[12].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[12].IsMovedLine.Should().Be(true);
        result.DiffLines[12].LineSegment!.Offset.Should().Be(522);
        result.DiffLines[12].LineSegment!.Length.Should().Be(30);

        result.DiffLines[13].LeftLineNumber.Should().Be(8);
        result.DiffLines[13].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[13].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[13].IsMovedLine.Should().Be(true);
        result.DiffLines[13].LineSegment!.Offset.Should().Be(553);
        result.DiffLines[13].LineSegment!.Length.Should().Be(37);

        result.DiffLines[14].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[14].IsMovedLine.Should().Be(true);

        result.DiffLines[15].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[16].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[17].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[18].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[19].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[20].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[21].LeftLineNumber.Should().Be(16);
        result.DiffLines[21].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[21].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[21].IsMovedLine.Should().Be(false);
        result.DiffLines[21].LineSegment!.Offset.Should().Be(856);
        result.DiffLines[21].LineSegment!.Length.Should().Be(21);

        result.DiffLines[22].LeftLineNumber.Should().Be(17);
        result.DiffLines[22].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[22].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[22].IsMovedLine.Should().Be(false);
        result.DiffLines[22].LineSegment!.Offset.Should().Be(878);
        result.DiffLines[22].LineSegment!.Length.Should().Be(14);

        result.DiffLines[23].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[23].RightLineNumber.Should().Be(9);
        result.DiffLines[23].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[23].IsMovedLine.Should().Be(false);
        result.DiffLines[23].LineSegment!.Offset.Should().Be(893);
        result.DiffLines[23].LineSegment!.Length.Should().Be(22);

        result.DiffLines[24].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[24].RightLineNumber.Should().Be(10);
        result.DiffLines[24].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[24].IsMovedLine.Should().Be(true);
        result.DiffLines[24].LineSegment!.Offset.Should().Be(916);
        result.DiffLines[24].LineSegment!.Length.Should().Be(9);

        result.DiffLines[25].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[25].RightLineNumber.Should().Be(11);
        result.DiffLines[25].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[25].IsMovedLine.Should().Be(true);
        result.DiffLines[25].LineSegment!.Offset.Should().Be(926);
        result.DiffLines[25].LineSegment!.Length.Should().Be(11);

        result.DiffLines[26].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[26].RightLineNumber.Should().Be(12);
        result.DiffLines[26].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[26].IsMovedLine.Should().Be(true);
        result.DiffLines[26].LineSegment!.Offset.Should().Be(938);
        result.DiffLines[26].LineSegment!.Length.Should().Be(28);

        result.DiffLines[27].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[27].RightLineNumber.Should().Be(13);
        result.DiffLines[27].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[27].IsMovedLine.Should().Be(true);
        result.DiffLines[27].LineSegment!.Offset.Should().Be(967);
        result.DiffLines[27].LineSegment!.Length.Should().Be(30);

        result.DiffLines[28].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[28].RightLineNumber.Should().Be(14);
        result.DiffLines[28].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[28].IsMovedLine.Should().Be(true);
        result.DiffLines[28].LineSegment!.Offset.Should().Be(998);
        result.DiffLines[28].LineSegment!.Length.Should().Be(37);

        result.DiffLines[29].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[30].LineType.Should().Be(DiffLineType.Context);

        AppSettings.DiffDisplayAppearance.Value = theme;
    }

    [Test]
    public void CanGetRemovedMovedDiffInfo()
    {
        GitCommands.Settings.DiffDisplayAppearance theme = AppSettings.DiffDisplayAppearance;
        AppSettings.DiffDisplayAppearance.Value = GitCommands.Settings.DiffDisplayAppearance.Patch;

        string text = _sampleRemovedDiff;
        _ = new PatchHighlightService(ref text, useGitColoring: true, _diffViewerLineNumber);
        _textEditor.Text = text;
        DiffLinesInfo result = _diffViewerLineNumber.GetTestAccessor().Result;

        GenericResultCheck(result);

        // Subset of tests for added
        result.DiffLines[5].LineType.Should().Be(DiffLineType.Header);

        result.DiffLines[7].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[7].IsMovedLine.Should().Be(false);

        result.DiffLines[8].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[8].IsMovedLine.Should().Be(true);

        result.DiffLines[9].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[9].IsMovedLine.Should().Be(true);

        result.DiffLines[10].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[10].IsMovedLine.Should().Be(true);

        result.DiffLines[11].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[11].IsMovedLine.Should().Be(false);

        result.DiffLines[12].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[12].IsMovedLine.Should().Be(true);

        result.DiffLines[13].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[13].IsMovedLine.Should().Be(true);

        result.DiffLines[14].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[14].IsMovedLine.Should().Be(true);

        result.DiffLines[15].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[20].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[21].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[21].IsMovedLine.Should().Be(false);

        result.DiffLines[22].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[22].IsMovedLine.Should().Be(true);

        result.DiffLines[23].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[23].IsMovedLine.Should().Be(true);

        result.DiffLines[24].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[24].IsMovedLine.Should().Be(true);

        result.DiffLines[25].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[25].IsMovedLine.Should().Be(true);

        result.DiffLines[26].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[26].IsMovedLine.Should().Be(true);

        result.DiffLines[27].LineType.Should().Be(DiffLineType.Minus);
        result.DiffLines[27].IsMovedLine.Should().Be(true);

        result.DiffLines[28].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[29].LineType.Should().Be(DiffLineType.Plus);
        result.DiffLines[30].LineType.Should().Be(DiffLineType.Context);
        result.DiffLines[31].LineType.Should().Be(DiffLineType.Header);

        AppSettings.DiffDisplayAppearance.Value = theme;
    }

    [Test]
    public void CanGetGitWordDiffInfo()
    {
        GitCommands.Settings.DiffDisplayAppearance theme = AppSettings.DiffDisplayAppearance;
        AppSettings.DiffDisplayAppearance.Value = GitCommands.Settings.DiffDisplayAppearance.GitWordDiff;

        string text = _sampleGitWordDiff;
        _ = new PatchHighlightService(ref text, useGitColoring: true, _diffViewerLineNumber);
        _textEditor.Text = text;
        DiffLinesInfo result = _diffViewerLineNumber.GetTestAccessor().Result;

        GenericResultCheck(result);

        result.DiffLines[5].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[5].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[5].LineType.Should().Be(DiffLineType.Header);

        result.DiffLines[9].LeftLineNumber.Should().Be(8);
        result.DiffLines[9].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[9].LineType.Should().Be(DiffLineType.MinusLeft);

        result.DiffLines[17].LeftLineNumber.Should().Be(16);
        result.DiffLines[17].RightLineNumber.Should().Be(14);
        result.DiffLines[17].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[18].LeftLineNumber.Should().Be(17);
        result.DiffLines[18].RightLineNumber.Should().Be(15);
        result.DiffLines[18].LineType.Should().Be(DiffLineType.MinusPlus);

        result.DiffLines[23].LeftLineNumber.Should().Be(22);
        result.DiffLines[23].RightLineNumber.Should().Be(20);
        result.DiffLines[23].LineType.Should().Be(DiffLineType.MinusPlus);

        // Git output dubious: Bad presentation
        result.DiffLines[25].LeftLineNumber.Should().Be(24);
        result.DiffLines[25].RightLineNumber.Should().Be(22);
        result.DiffLines[25].LineType.Should().Be(DiffLineType.Context);

        // Git output dubious: PlusRight that start intended
        result.DiffLines[26].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[26].RightLineNumber.Should().Be(23);
        result.DiffLines[26].LineType.Should().Be(DiffLineType.PlusRight);

        result.DiffLines[27].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[27].RightLineNumber.Should().Be(24);
        result.DiffLines[27].LineType.Should().Be(DiffLineType.PlusRight);

        // Git output dubious: Context that should be MinusLeft
        result.DiffLines[34].LeftLineNumber.Should().Be(31);
        result.DiffLines[34].RightLineNumber.Should().Be(29);
        result.DiffLines[34].LineType.Should().Be(DiffLineType.Context);

        AppSettings.DiffDisplayAppearance.Value = theme;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CanGetDifftasticInfo(bool reverseGitColoring)
    {
        string text = _sampleDifftastic;
        EnvironmentAbstraction env = new();
        env.SetEnvironmentVariable("DFT_WIDTH", "200"); // Matching the value when getting the sample
        bool theme = AppSettings.ReverseGitColoring;
        AppSettings.ReverseGitColoring.Value = reverseGitColoring;

        _ = new DifftasticHighlightService(ref text, _diffViewerLineNumber, out int vrulerpos);
        _textEditor.Text = text;
        DiffLinesInfo result = _diffViewerLineNumber.GetTestAccessor().Result;

        GenericResultCheck(result, allowNotApplicable: false);

        vrulerpos.Should().Be(97);

        result.DiffLines[5].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[5].RightLineNumber.Should().Be(16);
        result.DiffLines[5].LineType.Should().Be(DiffLineType.PlusRight);

        result.DiffLines[22].LeftLineNumber.Should().Be(51);
        result.DiffLines[22].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[22].LineType.Should().Be(DiffLineType.MinusLeft);

        result.DiffLines[29].LeftLineNumber.Should().Be(106);
        result.DiffLines[29].RightLineNumber.Should().Be(111);
        result.DiffLines[29].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[30].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[30].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[30].LineType.Should().Be(DiffLineType.Context);

        result.DiffLines[33].LeftLineNumber.Should().Be(109);
        result.DiffLines[33].RightLineNumber.Should().Be(114);
        result.DiffLines[33].LineType.Should().Be(DiffLineType.MinusPlus);

        result.DiffLines[34].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[34].RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[34].LineType.Should().Be(DiffLineType.MinusPlus);

        result.DiffLines[56].LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum);
        result.DiffLines[56].RightLineNumber.Should().Be(342);
        result.DiffLines[56].LineType.Should().Be(DiffLineType.PlusRight);

        AppSettings.ReverseGitColoring.Value = theme;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DifftasticHighlightService_should_not_trace_stacked_ansi_styles(bool wrappedLine)
    {
        string rawText = wrappedLine
            ? "FileViewer.cs --- C#\n\x1b[31;1m\x1b[2m... \x1b[0m\x1b[0mremoved"
            : "\x1b[1m\x1b[33mFileViewer.cs\x1b[39m\x1b[0m\x1b[2m --- C#\x1b[0m";
        string expectedText = wrappedLine ? "FileViewer.cs --- C#\nremoved" : "FileViewer.cs --- C#";
        using StringWriter traceOutput = new();
        using TextWriterTraceListener listener = new(traceOutput);
        Trace.Listeners.Add(listener);

        try
        {
            string text = rawText;
            _ = new DifftasticHighlightService(ref text, _diffViewerLineNumber, out _);

            text.Should().Be(expectedText + '\n');
            traceOutput.ToString().Should().NotContain("New start marker without explicit end");
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    // Disable test cases with chars spanning more than one column
    // [TestCase("e\u0301", 1)]
    // [TestCase("\U0001f469\u200d\U0001f4bb", 2)]
    // [TestCase("\u4e2d", 2)]
    [TestCase("caf\u00e9", 4)]
    [TestCase("\U0001f600", 2)]
    public void DifftasticHighlightService_should_align_unicode_columns_and_markers(string leftText, int width)
    {
        EnvironmentAbstraction env = new();
        string? previousWidth = env.GetEnvironmentVariable("DFT_WIDTH");
        env.SetEnvironmentVariable("DFT_WIDTH", "40");
        try
        {
            using TextEditorControl editor = new();
            DiffViewerLineNumberControl lineNumbers = new(editor.ActiveTextAreaControl.TextArea);
            string padding = new(' ', 18 - width);
            string baseline = $"x{new string(' ', 17)}";
            string text = $"header\n1 {baseline}2 original\n3 {leftText}{padding}4 \x1b[32mRIGHT\x1b[0m";

            DifftasticHighlightService service = new(ref text, lineNumbers, out int rightColumnStart);
            editor.Text = text;
            service.AddTextHighlighting(editor.Document);

            text.Should().Be($"header\n{baseline}original\n{leftText}{padding}RIGHT\n");
            rightColumnStart.Should().Be(18);
            DiffLineInfo line = lineNumbers.GetTestAccessor().Result.DiffLines[3];
            line.LeftLineNumber.Should().Be(3);
            line.RightLineNumber.Should().Be(4);
            editor.Document.MarkerStrategy.TextMarker.Should().ContainSingle(marker =>
                marker.Offset == text.IndexOf("RIGHT", StringComparison.Ordinal) && marker.Length == 5);
        }
        finally
        {
            env.SetEnvironmentVariable("DFT_WIDTH", previousWidth);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DifftasticHighlightService_should_remove_markers_inside_right_line_number(bool extendsIntoText)
    {
        EnvironmentAbstraction env = new();
        string? previousWidth = env.GetEnvironmentVariable("DFT_WIDTH");
        env.SetEnvironmentVariable("DFT_WIDTH", "40");
        try
        {
            using TextEditorControl editor = new();
            DiffViewerLineNumberControl lineNumbers = new(editor.ActiveTextAreaControl.TextArea);
            string padding = new(' ', 18);
            string rightText = extendsIntoText ? " \u001b[31m12 RIGHT\u001b[0m" : " \u001b[31m1\u001b[0m2 \u001b[32mRIGHT\u001b[0m";
            string text = $"header\n1 {padding}{rightText}";

            DifftasticHighlightService service = new(ref text, lineNumbers, out _);
            editor.Text = text;
            service.AddTextHighlighting(editor.Document);

            text.Should().Be($"header\n{padding}RIGHT\n");
            editor.Document.MarkerStrategy.TextMarker.Should().HaveCount(1);
            editor.Document.MarkerStrategy.TextMarker.Should().ContainSingle(marker =>
                marker.Offset == text.IndexOf("RIGHT", StringComparison.Ordinal) && marker.Length == 5);
        }
        finally
        {
            env.SetEnvironmentVariable("DFT_WIDTH", previousWidth);
        }
    }

    private static void GenericResultCheck(DiffLinesInfo result, bool allowNotApplicable = true)
    {
        foreach (DiffLineInfo line in result.DiffLines.Values)
        {
            if (line.IsMovedLine || line.LineType is (DiffLineType.Plus or DiffLineType.Minus))
            {
                line.LineSegment.Should().NotBeNull($" unexpected on line-in-diff {line.LineNumInDiff}, {line.LineType}");
            }

            if (line.LineType is not (DiffLineType.Plus or DiffLineType.Minus))
            {
                line.IsMovedLine.Should().Be(false, $" unexpected on line-in-diff {line.LineNumInDiff}, {line.LineType}");
            }

            if (line.LineType is DiffLineType.Grep || (allowNotApplicable && line.LineType is (DiffLineType.MinusLeft or DiffLineType.Minus or DiffLineType.MinusPlus or DiffLineType.Context)))
            {
                line.LeftLineNumber.Should().NotBe(DiffLineInfo.NotApplicableLineNum, $" unexpected on line-in-diff {line.LineNumInDiff}, {line.LineType}");
            }

            if (line.LineType is (DiffLineType.Minus or DiffLineType.Header or DiffLineType.Grep))
            {
                line.RightLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum, $" unexpected on line-in-diff {line.LineNumInDiff}, {line.LineType}");
            }

            if (line.LineType is (DiffLineType.Plus or DiffLineType.Header))
            {
                line.LeftLineNumber.Should().Be(DiffLineInfo.NotApplicableLineNum, $" unexpected on line-in-diff {line.LineNumInDiff}, {line.LineType}");
            }

            if (line.LineType is DiffLineType.Plus || (allowNotApplicable && line.LineType is (DiffLineType.PlusRight or DiffLineType.MinusPlus or DiffLineType.Context)))
            {
                line.RightLineNumber.Should().NotBe(DiffLineInfo.NotApplicableLineNum, $" unexpected on line-in-diff {line.LineNumInDiff}, {line.LineType}");
            }
        }
    }
}
