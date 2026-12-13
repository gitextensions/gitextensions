using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.Theming;
using NSubstitute;
using SkiaSharp;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DiffRenderingTests
{
    [Test]
    public void Diff_services_should_preserve_original_prefix_and_command_configuration_contracts()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetEffectiveSetting(Arg.Any<string>()).Returns(string.Empty);
        bool reverseGitColoring = AppSettings.ReverseGitColoring.Value;
        try
        {
            AppSettings.ReverseGitColoring.Value = false;

            PatchHighlightService.GetGitCommandConfiguration(module, useGitColoring: false).Should().BeNull();
            IGitCommandConfiguration patchConfiguration = PatchHighlightService.GetGitCommandConfiguration(module, useGitColoring: true);
            patchConfiguration.Get("diff").Should().Contain(item => item.Key == "diff.colormoved" && item.Value == "dimmed-zebra");
            patchConfiguration.Get("diff").Should().Contain(item => item.Key == "color.diff.old" && item.Value == "red ");

            IGitCommandConfiguration rangeConfiguration = RangeDiffHighlightService.GetGitCommandConfiguration(module);
            rangeConfiguration.Get("range-diff").Should().Contain(item => item.Key == "color.diff.oldbold" && item.Value == "brightred ");

            string patch = string.Empty;
            string combined = string.Empty;
            string range = string.Empty;
            new PatchHighlightService(ref patch, useGitColoring: false).GetFullDiffPrefixes().Should().Equal(" ", "+", "-");
            new CombinedDiffHighlightService(ref combined, useGitColoring: false).GetFullDiffPrefixes().Should().Contain("++", "--");
            new RangeDiffHighlightService(ref range).GetFullDiffPrefixes().Should().Contain("    +-", "    -+");
        }
        finally
        {
            AppSettings.ReverseGitColoring.Value = reverseGitColoring;
        }
    }

    [Test]
    [Category("P8.6i.126")]
    public void Browse_patch_command_should_request_the_original_themed_reverse_line_colors()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetEffectiveSetting(Arg.Any<string>()).Returns(string.Empty);
        bool previousReverseGitColoring = AppSettings.ReverseGitColoring.Value;
        try
        {
            AppSettings.ReverseGitColoring.Value = true;
            IGitCommandConfiguration configuration = PatchHighlightService.GetGitCommandConfiguration(module, useGitColoring: true);
            configuration.Get("diff").Should().Contain(item => item.Key == "color.diff.old" && item.Value == "red reverse");
            configuration.Get("diff").Should().Contain(item => item.Key == "color.diff.new" && item.Value == "green reverse");
        }
        finally
        {
            AppSettings.ReverseGitColoring.Value = previousReverseGitColoring;
        }
    }

    [AvaloniaTest]
    public void Original_diff_service_constructors_should_populate_the_supplied_margin()
    {
        TextEditor editor = new();
        DiffViewerLineNumberControl margin = new(editor);
        string patch = "@@ -3 +7 @@\n-old\n+new\n";

        PatchHighlightService service = new(ref patch, useGitColoring: false, margin);

        margin.GetLineInfo(1).Should().Match<DiffLineInfo>(line => line.LeftLineNumber == 3 && line.LineType == DiffLineType.Minus);
        margin.GetLineInfo(2).Should().Match<DiffLineInfo>(line => line.RightLineNumber == 7 && line.LineType == DiffLineType.Plus);
        service.LinesInfo.Should().NotBeNull();
    }

    [Test]
    public void Range_diff_should_use_the_original_header_parser()
    {
        string text = "  1: unchanged\n  -: removed\n  text: context\n";

        RangeDiffHighlightService service = new(ref text);

        service.LinesInfo.DiffLines[1].LineType.Should().Be(DiffLineType.Header);
        service.LinesInfo.DiffLines[2].LineType.Should().Be(DiffLineType.Header);
        service.LinesInfo.DiffLines[3].LineType.Should().Be(DiffLineType.Context);
    }

    [Test]
    public void Patch_analyzer_should_map_replacement_insertion_and_multiple_hunks()
    {
        const string patch =
            "diff --git a/file.cs b/file.cs\n"
            + "@@ -10,3 +20,4 @@\n"
            + " context\n"
            + "-old value\n"
            + "+new value\n"
            + " tail\n"
            + "+inserted\n"
            + "\\ No newline at end of file\n"
            + "@@ -30,0 +40,2 @@\n"
            + "+first\n"
            + "+second\n"
            + "@@ -60,2 +70,0 @@\n"
            + "-obsolete one\n"
            + "-obsolete two\n";
        string text = patch;

        PatchHighlightService service = new(ref text, useGitColoring: false);
        DiffLineInfo[] lines = [.. service.LinesInfo.DiffLines.Values.OrderBy(line => line.LineNumInDiff)];

        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Minus && line.LeftLineNumber == 11);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Plus && line.RightLineNumber == 21);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Context && line.LeftLineNumber == 12 && line.RightLineNumber == 22);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Header && line.LineNumInDiff == 8);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Plus && line.RightLineNumber == 40);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Plus && line.RightLineNumber == 41);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Minus && line.LeftLineNumber == 60);
        lines.Should().ContainSingle(line => line.LineType == DiffLineType.Minus && line.LeftLineNumber == 61);
        service.LinesInfo.MaxLineNumber.Should().Be(61);
    }

    [Test]
    [TestCase("diff_added_moved.diff", DiffLineType.Minus)]
    [TestCase("diff_removed_moved.diff", DiffLineType.Plus)]
    public void Patch_analyzer_should_preserve_moved_and_changed_lines_from_the_original_fixtures(string sample, DiffLineType lineType)
    {
        DiffDisplayAppearance appearance = AppSettings.DiffDisplayAppearance;
        bool reverse = AppSettings.ReverseGitColoring;
        try
        {
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
            AppSettings.ReverseGitColoring.Value = true;
            System.Drawing.Color added = AppColor.AnsiTerminalGreenBackNormal.GetThemeColor();
            System.Drawing.Color removed = AppColor.AnsiTerminalRedBackNormal.GetThemeColor();
            string text = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Editor", "Diff", sample))
                .Replace(";200;255;200m", $";{added.R};{added.G};{added.B}m")
                .Replace(";255;200;200m", $";{removed.R};{removed.G};{removed.B}m");

            PatchHighlightService service = new(ref text, useGitColoring: true);

            service.LinesInfo.DiffLines[5].LineType.Should().Be(DiffLineType.Header);
            service.LinesInfo.DiffLines[8].LineType.Should().Be(lineType);
            service.LinesInfo.DiffLines[8].IsMovedLine.Should().BeTrue();
            service.LinesInfo.DiffLines[11].LineType.Should().Be(lineType);
            service.LinesInfo.DiffLines[11].IsMovedLine.Should().BeFalse();
            service.LinesInfo.DiffLines[12].IsMovedLine.Should().BeTrue();
            service.LinesInfo.DiffLines[15].LineType.Should().Be(DiffLineType.Context);
        }
        finally
        {
            AppSettings.DiffDisplayAppearance.Value = appearance;
            AppSettings.ReverseGitColoring.Value = reverse;
        }
    }

    [Test]
    public void Patch_highlighter_should_dim_common_spans_inside_a_replacement()
    {
        string text = "@@ -1 +1 @@\n-return alpha + beta;\n+return alpha + gamma;\n";

        PatchHighlightService service = new(ref text, useGitColoring: false);

        service.InlineMarkers.Should().Contain(marker => marker.IsRemoved && marker.Length >= "return alpha + ".Length);
        service.InlineMarkers.Should().Contain(marker => !marker.IsRemoved && marker.Length >= "return alpha + ".Length);
        service.InlineMarkers.Should().Contain(marker => marker.IsRemoved && marker.Length >= 1);
        service.InlineMarkers.Should().Contain(marker => !marker.IsRemoved && marker.Length >= 1);
    }

    [Test]
    public void Patch_highlighter_should_keep_an_anchor_for_an_inline_insertion()
    {
        string text = "@@ -1 +1 @@\n-abc\n+abXc\n";

        PatchHighlightService service = new(ref text, useGitColoring: false);

        service.InlineMarkers.Should().ContainSingle(marker => marker.IsAnchor && !marker.IsRemoved);
    }

    [Test]
    public void Git_word_diff_should_strip_ANSI_and_map_both_sides()
    {
        string text = "@@ -3 +7 @@\n\u001b[31mold\u001b[0m value \u001b[32mnew\u001b[0m\n";

        PatchHighlightService service = new(ref text, useGitColoring: true, isGitWordDiff: true);

        text.Should().Be("@@ -3 +7 @@\nold value new\n");
        DiffLineInfo wordLine = service.LinesInfo.DiffLines.Values.Single(line => line.LineType == DiffLineType.MinusPlus);
        wordLine.LeftLineNumber.Should().Be(3);
        wordLine.RightLineNumber.Should().Be(7);
        service.TextMarkers.Should().Contain(marker => marker.Kind == DiffMarkerKind.Removed);
        service.TextMarkers.Should().Contain(marker => marker.Kind == DiffMarkerKind.Added);
    }

    [Test]
    public void Combined_diff_should_only_number_the_result_side()
    {
        string text = "@@@ -1,1 -1,1 +4,2 @@@\n--removed\n++added\n  context\n";

        CombinedDiffHighlightService service = new(ref text, useGitColoring: false);

        service.LinesInfo.DiffLines.Values.Should().ContainSingle(
            line => line.LineType == DiffLineType.Minus && line.RightLineNumber == DiffLineInfo.NotApplicableLineNum);
        service.LinesInfo.DiffLines.Values.Should().ContainSingle(
            line => line.LineType == DiffLineType.Plus && line.RightLineNumber == 4);
        service.LinesInfo.DiffLines.Values.Should().ContainSingle(
            line => line.LineType == DiffLineType.Context && line.RightLineNumber == 5);
    }

    [AvaloniaTest]
    public void FileViewer_should_navigate_by_the_right_side_and_report_deleted_line_numbers()
    {
        FileViewer viewer = new();
        viewer.ViewPatch("@@ -10,2 +20,2 @@\n-old\n+new\n context\n");

        viewer.GoToLine(20);
        viewer.CurrentFileLine.Should().Be(20);

        viewer.GoToLine(10);
        viewer.CurrentFileLine.Should().Be(20);

        viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(2, 1);
        viewer.CurrentFileLine.Should().Be(10);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Diff_hunk_header_should_not_fill_the_whole_text_viewport()
    {
        bool reverseGitColoring = AppSettings.ReverseGitColoring.Value;
        try
        {
            AppSettings.ReverseGitColoring.Value = false;
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                FileViewer viewer = new();
                viewer.ViewPatch("@@ -1 +1 @@\n-old\n+new\n", useGitColoring: true);
                Window window = new()
                {
                    Width = 480,
                    Height = 240,
                    Content = viewer,
                    RequestedThemeVariant = theme,
                };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    using WriteableBitmap frame = window.CaptureRenderedFrame()
                        ?? throw new AssertionException("The diff editor did not render.");
                    TextView textView = viewer.TextEditor.TextArea.TextView;
                    VisualLine header = textView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == 1);
                    Point sample = textView.TranslatePoint(
                        new Point(textView.Bounds.Width - 20, header.VisualTop - textView.ScrollOffset.Y + (header.Height / 2)),
                        window) ?? throw new AssertionException("The hunk header is not visible.");
                    using MemoryStream stream = new();
                    frame.Save(stream, PngBitmapEncoderOptions.Default);
                    stream.Position = 0;
                    using SKBitmap bitmap = SKBitmap.Decode(stream);
                    SKColor expected = theme == ThemeVariant.Light
                        ? new SKColor(255, 255, 255)
                        : new SKColor(50, 50, 50);
                    bitmap.GetPixel((int)sample.X, (int)sample.Y).Should().Be(expected);
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            AppSettings.ReverseGitColoring.Value = reverseGitColoring;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Reverse_Git_diff_should_colour_hunk_text_and_keep_the_background_within_the_changed_text(bool dark)
    {
        using AppSettingsTestScope settings = new();
        FileViewer viewer = new();
        Window window = new() { Width = 500, Height = 240, Content = viewer };
        try
        {
            AppSettings.ThemeId = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
            AppSettings.ReverseGitColoring.Value = true;
            AvaloniaThemeSettings.ApplyAppSettings();
            viewer.ViewPatch("\x1b[36m@@ -1 +1 @@\x1b[0m\n\x1b[7;31m-removed words\x1b[0m\n\x1b[7;32m+added words\x1b[0m\n", useGitColoring: true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            using WriteableBitmap frame = window.CaptureRenderedFrame()
                ?? throw new AssertionException("The diff editor did not render.");
            TextView textView = viewer.TextEditor.TextArea.TextView;
            System.Drawing.Color cyan = AppColor.AnsiTerminalCyanForeNormal.GetThemeColor();
            AssertTextColor(1, AvaloniaThemeResources.ToMediaColor(cyan));
            Color foreground = dark ? Color.Parse("#F0F0F0") : Colors.Black;
            AssertTextColor(2, foreground);
            AssertTextColor(3, foreground);

            void AssertTextColor(int lineNumber, Color expected)
            {
                VisualLine line = textView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == lineNumber);
                line.Elements.Select(element => element.TextRunProperties.ForegroundBrush).OfType<ISolidColorBrush>()
                    .Should().Contain(brush => brush.Color == expected);
            }

            using MemoryStream encoded = new();
            frame.Save(encoded, PngBitmapEncoderOptions.Default);
            encoded.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(encoded);
            SKColor background = SamplePixel(1, textView.Bounds.Width - 20);
            SamplePixel(2, textView.Bounds.Width - 20).Should().Be(background);
            SamplePixel(3, textView.Bounds.Width - 20).Should().Be(background);
            SamplePixel(2, 4).Should().NotBe(background);
            SamplePixel(3, 4).Should().NotBe(background);

            SKColor SamplePixel(int lineNumber, double x)
            {
                VisualLine line = textView.VisualLines.Single(candidate => candidate.FirstDocumentLine.LineNumber == lineNumber);
                Point sample = textView.TranslatePoint(new Point(x, line.VisualTop - textView.ScrollOffset.Y + (line.Height / 2)), window)!.Value;
                return pixels.GetPixel((int)sample.X, (int)sample.Y);
            }
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public void Diff_margin_should_match_WinForms_two_column_geometry_and_monospace_markers()
    {
        FileViewer viewer = new();
        viewer.ViewPatch("@@ -100 +100 @@\n-old\n+new\n");
        Window window = new()
        {
            Width = 480,
            Height = 240,
            Content = viewer,
        };
        window.Show();
        try
        {
            // The isolated test window does not run the app startup hook that maps
            // the WinForms Consolas default to the platform monospace family.
            if (!OperatingSystem.IsWindows())
            {
                viewer.TextEditor.FontFamily = new FontFamily(OperatingSystem.IsMacOS() ? "Menlo" : "DejaVu Sans Mono");
            }

            Dispatcher.UIThread.RunJobs();

            TextEditor editor = viewer.TextEditor;
            DiffViewerLineNumberControl margin = editor.TextArea.LeftMargins
                .OfType<DiffViewerLineNumberControl>()
                .Single();
            FormattedText digit = CreateFormattedText(editor, "0");
            FormattedText space = CreateFormattedText(editor, " ");
            FormattedText x = CreateFormattedText(editor, "x");
            FormattedText plus = CreateFormattedText(editor, "+");
            FormattedText minus = CreateFormattedText(editor, "-");
            (double backgroundSplit, double rightNumberX) =
                DiffViewerLineNumberControl.GetTwoColumnGeometry(margin.Bounds.Width);

            int wideSpaceWidth = Math.Max(1, Math.Max(
                (int)Math.Round(space.Width, MidpointRounding.AwayFromZero),
                (int)Math.Round(x.Width, MidpointRounding.AwayFromZero)));
            margin.Bounds.Width.Should().Be(4 + (2 * wideSpaceWidth * 4),
                "the source multiplies an integer per-glyph WideSpaceWidth");
            backgroundSplit.Should().Be(margin.Bounds.Width / 2);
            rightNumberX.Should().Be(backgroundSplit + 2);
            plus.Width.Should().BeApproximately(minus.Width, 0.01);
            plus.Width.Should().BeApproximately(digit.Width, 0.01);
        }
        finally
        {
            window.Close();
        }
    }

    private static FormattedText CreateFormattedText(TextEditor editor, string text)
        => new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight),
            editor.FontSize,
            Brushes.Black);
}
