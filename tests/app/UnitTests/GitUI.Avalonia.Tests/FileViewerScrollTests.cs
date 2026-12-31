using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitUI;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.UserControls;
using SkiaSharp;
using Point = Avalonia.Point;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FileViewerScrollTests
{
    private const string Patch = "diff --git a/a.txt b/a.txt\nindex 9876543..0123456 100644\n--- a/a.txt\n+++ b/a.txt\n@@ -1,2 +1,2 @@\n-first\n+second\n third\n";

    [AvaloniaTest]
    public async Task CurrentFileLine_should_use_the_numbered_side_and_publish_zero_based_script_columns()
    {
        using ViewerFixture fixture = new(350);
        FileViewer viewer = fixture.Viewer;
        ScriptOptionsProvider provider = new(() => [], () => viewer.CurrentFileLine, () => viewer.CurrentFileColumn);
        await viewer.ViewFixedPatchAsync("same.patch", Patch.Replace("-1,2 +1,2", "-30,2 +70,2", StringComparison.Ordinal));
        fixture.Settle();
        viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(5, 1);
        provider.GetValues("LineNumber").Should().Equal("30");
        provider.GetValues("ColumnNumber").Should().Equal("0");
        viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(6, 3);
        provider.GetValues("LineNumber").Should().Equal("30");
        provider.GetValues("ColumnNumber").Should().Equal("2");
        viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(7, 4);
        provider.GetValues("LineNumber").Should().Equal("70");
        provider.GetValues("ColumnNumber").Should().Equal("3");

        await viewer.ViewTextAsync("one.txt", "single");
        provider.GetValues("LineNumber").Should().Equal("1");
        provider.GetValues("ColumnNumber").Should().Equal("0");
    }

    [AvaloniaTest]
    public async Task ViewFixedPatchAsync_should_capture_the_old_line_map_before_context_changes()
    {
        using ViewerFixture fixture = new(350);
        FileViewer viewer = fixture.Viewer;
        string first = Patch.Replace("-1,2 +1,2", "-30,2 +70,2", StringComparison.Ordinal);
        await viewer.ViewFixedPatchAsync("same.patch", first);
        fixture.Settle();
        viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(8, 4);
        string expanded = first.Replace("-30,2 +70,2 @@", "-28,4 +68,4 @@\n earlier\n before", StringComparison.Ordinal);
        await viewer.ViewFixedPatchAsync("same.patch", expanded);
        fixture.Settle();

        viewer.TextEditor.TextArea.Caret.Line.Should().Be(10);
        viewer.TextEditor.TextArea.Caret.Column.Should().Be(4);
        viewer.CurrentFileLine.Should().Be(71);
    }

    [AvaloniaTest]
    public async Task CurrentFileLine_should_use_the_first_visible_diff_row_when_the_caret_is_offscreen()
    {
        using ViewerFixture fixture = new(180);
        string patch = Patch + string.Concat(Enumerable.Repeat(" context\n", 50));
        await fixture.Viewer.ViewFixedPatchAsync("long.patch", patch);
        fixture.Settle();
        fixture.Viewer.TextEditor.TextArea.Caret.Line = 6;
        fixture.Scroll.Offset = new Vector(0, fixture.View.GetVisualTopByDocumentLine(18) + 1);
        fixture.Settle();

        fixture.View.VisualLines[0].FirstDocumentLine.LineNumber.Should().Be(18);
        fixture.Viewer.CurrentFileLine.Should().Be(12);
    }

    [AvaloniaTest]
    [TestCase("")]
    [TestCase("\n")]
    public void GoToNextChange_should_visit_an_isolated_change_on_the_last_line(string ending)
    {
        using ViewerFixture fixture = new(320);
        fixture.Viewer.ViewPatch(Patch + "@@ -10,0 +11 @@\n+tail" + ending);
        FileViewerInternal editor = fixture.Viewer.GetTestAccessor().FileViewerInternal;
        editor.GoToFirstChange(contextLines: 3);
        editor.Editor.TextArea.Caret.Line.Should().Be(6);
        editor.GoToNextChange(contextLines: 3);
        editor.Editor.TextArea.Caret.Line.Should().Be(10);
        editor.GoToPreviousChange(contextLines: 3);
        editor.Editor.TextArea.Caret.Line.Should().Be(6);
    }

    [AvaloniaTest]
    public void GoToFirstChange_should_leave_the_header_and_requested_context_in_the_viewport()
    {
        using ViewerFixture fixture = new(180);
        string context = string.Concat(Enumerable.Repeat(" context\n", 30));
        fixture.Viewer.ViewPatch(Patch.Replace("-first", context + "-first", StringComparison.Ordinal) + context);
        fixture.Settle();
        FileViewerInternal editor = fixture.Viewer.GetTestAccessor().FileViewerInternal;
        editor.VScrollPosition = 0;
        fixture.Settle();
        editor.GoToFirstChange(contextLines: 3);
        fixture.Settle();
        editor.Editor.TextArea.Caret.Line.Should().Be(36);
        fixture.View.VisualLines[0].FirstDocumentLine.LineNumber.Should().Be(32);
    }

    [AvaloniaTest]
    public async Task ViewFixedPatchAsync_should_leave_escape_codes_intact_while_opened_patch_files_decode_them()
    {
        using ViewerFixture fixture = new(320);
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        string colored = Patch.Replace("-first", "\u001b[31m-first\u001b[0m", StringComparison.Ordinal);
        FileViewerInternal editor = fixture.Viewer.GetTestAccessor().FileViewerInternal;
        await fixture.Viewer.ViewFixedPatchAsync("ansi.patch", colored);
        editor.DiffHighlightService!.IsUsingGitColoring().Should().BeFalse();
        editor.GetText().Should().Be(colored);
        await fixture.Viewer.ViewTextAsync("ansi.patch", colored);
        editor.DiffHighlightService!.IsUsingGitColoring().Should().BeTrue();
        editor.GetText().Should().Be(Patch);
    }

    [AvaloniaTest]
    public void SetText_should_apply_the_requested_service_and_clear_it_for_plain_text()
    {
        using FileViewerInternal editor = new();
        editor.IsReadOnly.Should().BeFalse();
        using FileViewer viewer = new();
        viewer.IsReadOnly.Should().BeTrue();
        editor.SetText(string.Empty, null, ViewMode.Diff, useGitColoring: false, contentIdentification: "empty.diff");
        editor.MaxLineNumber.Should().Be(0);
        string colored = Patch.Replace("-first", "\u001b[31m-first\u001b[0m", StringComparison.Ordinal);
        editor.SetText(colored, null, ViewMode.Diff, useGitColoring: true, contentIdentification: "a.txt");
        editor.GetText().Should().Be(Patch);
        editor.Editor.ShowLineNumbers.Should().BeFalse();
        editor.GetFullDiffPrefixes().Should().Equal(" ", "+", "-");
        editor.MaxLineNumber.Should().Be(2);
        editor.SetText("first\nsecond\nthird", null);
        editor.DiffHighlightService.Should().BeNull();
        editor.Editor.ShowLineNumbers.Should().BeTrue();
        editor.LineNumbersControl.GetLineInfo(5).Should().BeNull();
        editor.MaxLineNumber.Should().Be(3);
        Action unsupported = () => editor.SetText("text", null, ViewMode.Image, useGitColoring: false, contentIdentification: null);
        unsupported.Should().Throw<ArgumentException>().WithParameterName("viewMode");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void SetText_should_ignore_scroll_requests_when_the_short_diff_has_a_hidden_scrollbar(bool toBottom)
    {
        using ViewerFixture fixture = new(210);
        FileViewerInternal editor = fixture.Viewer.GetTestAccessor().FileViewerInternal;
        if (toBottom)
        {
            editor.ScrollToBottom();
        }
        else
        {
            editor.ScrollToTop();
        }

        bool positionSet = editor.SetText(Patch, null, ViewMode.Diff, useGitColoring: false, contentIdentification: null);
        fixture.Settle();
        fixture.Scroll.ScrollBarMaximum.Y.Should().BePositive();
        fixture.Bar.IsEffectivelyVisible.Should().BeFalse();
        positionSet.Should().BeFalse();
    }

    [AvaloniaTest]
    public async Task HighlightLines_should_ignore_an_invalid_range_instead_of_painting_a_partial_span()
    {
        using ViewerFixture fixture = new(240);
        await fixture.Viewer.ViewTextAsync("a.txt", "one\ntwo\nthree");
        fixture.Settle();
        fixture.Viewer.HighlightLines(1, 3, System.Drawing.Color.Magenta);
        fixture.Viewer.HighlightLines(2, 1, System.Drawing.Color.Magenta);
        ReadSecondRow().Should().NotBe(SKColors.Magenta);
        fixture.Viewer.HighlightLines(1, 2, System.Drawing.Color.Magenta);
        ReadSecondRow().Should().Be(SKColors.Magenta);
        fixture.Viewer.ClearHighlighting();
        ReadSecondRow().Should().NotBe(SKColors.Magenta);

        SKColor ReadSecondRow()
        {
            Point hit = fixture.View.TranslatePoint(new Point(200, fixture.View.DefaultLineHeight * 1.5), fixture.Host)!.Value;
            using WriteableBitmap frame = fixture.Host.CaptureRenderedFrame() ?? throw new AssertionException("Expected a rendered text editor.");
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap bitmap = SKBitmap.Decode(stream);
            return bitmap.GetPixel((int)hit.X, (int)hit.Y);
        }
    }

    [AvaloniaTest]
    [TestCase("FileViewer")]
    [TestCase("DiffText")]
    [TestCase("BlameFile")]
    [TestCase("BlameAuthor")]
    public void EscapePressed_should_forward_modified_escape_without_a_selection_and_reserve_the_owner_fallback_for_plain_escape(string target)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleControl content = target switch
        {
            "FileViewer" => new FileViewer(),
            "DiffText" => new CommitDiff(),
            _ => new BlameControl()
        };
        using InitializedTestForm owner = new() { Content = content, Width = 680, Height = 520 };
        owner.Show();
        FileViewer viewer = content as FileViewer ?? content.FindControl<FileViewer>(target)!;
        viewer.ViewPatch(Patch);
        owner.UpdateLayout();
        viewer.TextEditor.TextArea.Focus().Should().BeTrue();
        int count = 0;
        Action unsubscribe;
        switch (content)
        {
            case CommitDiff diff:
                diff.EscapePressed += OnEscape;
                unsubscribe = () => diff.EscapePressed -= OnEscape;
                break;
            case BlameControl blame:
                blame.EscapePressed += OnEscape;
                unsubscribe = () => blame.EscapePressed -= OnEscape;
                break;
            default:
                viewer.EscapePressed += OnEscape;
                unsubscribe = () => viewer.EscapePressed -= OnEscape;
                break;
        }

        viewer.TextEditor.Select(0, 4);
        owner.PressKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.Shift);
        count.Should().Be(0);
        viewer.TextEditor.SelectedText.Should().Be("diff");
        viewer.TextEditor.Select(0, 0);
        owner.PressKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.Shift);
        count.Should().Be(1);
        owner.IsVisible.Should().BeTrue();

        unsubscribe();
        owner.PressKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.Shift);
        owner.IsVisible.Should().BeTrue();
        owner.PressKey(Key.Escape, PhysicalKey.Escape);
        count.Should().Be(1);
        owner.IsVisible.Should().BeFalse();

        void OnEscape() => count++;
    }

    [AvaloniaTest]
    public void FileViewer_disposal_should_close_find_before_the_editor_detaches()
    {
        using ViewerFixture fixture = new(240);
        fixture.Viewer.Find(replace: false);
        FindAndReplaceForm form = fixture.Viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        form.IsVisible.Should().BeTrue();
        ((IDisposable)fixture.Viewer).Dispose();
        fixture.Viewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated.Should().BeFalse();
        form.IsVisible.Should().BeFalse();
        fixture.Host.Content = null;
        fixture.Settle();
        fixture.Viewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(210, 1.0)]
    [TestCase(320, 1.0)]
    [TestCase(210, 1.5)]
    [TestCase(320, 1.5)]
    public void Short_diff_should_scroll_beyond_the_header_and_keep_the_thumb_until_home(int height, double scale)
    {
        using ViewerFixture fixture = new(height, scale);
        ScrollViewer scroll = fixture.Scroll;
        TextView view = fixture.View;
        int lines = view.Document.LineCount;
        lines.Should().Be(9);
        view.DocumentHeight.Should().BeLessThan(scroll.Viewport.Height);
        double page = Math.Round(scroll.Viewport.Height * scale);
        double row = Math.Round(view.DefaultLineHeight * scale);
        int pageLines = 1 + (int)(page / row);
        double maximum = (((lines + (pageLines * 2 / 3)) * row) + 1 - page) / scale;
        maximum.Should().BePositive();
        scroll.ScrollBarMaximum.Y.Should().BeApproximately(maximum, 0.01);
        fixture.Bar.IsEffectivelyVisible.Should().BeFalse();

        fixture.Wheel(-1);
        double step = Math.Max(1, NativeTreeScrollAdapter.GetWheelScrollLines()) * view.DefaultLineHeight;
        view.VerticalOffset.Should().BeApproximately(Math.Min(step, maximum), 0.01);
        fixture.Bar.IsEffectivelyVisible.Should().BeTrue();
        fixture.Wheel(-100);
        scroll.Offset.Y.Should().BeApproximately(maximum, 0.01);
        view.VerticalOffset.Should().BeApproximately(maximum, 0.01);
        view.VisualLines.First().FirstDocumentLine.LineNumber.Should().Be(1 + (int)Math.Floor(maximum / view.DefaultLineHeight));
        fixture.Bar.Maximum.Should().BeApproximately(maximum, 0.01);
        fixture.Bar.ViewportSize.Should().BeApproximately(scroll.Viewport.Height, 0.01);
        fixture.Bar.SmallChange.Should().BeApproximately(view.DefaultLineHeight, 0.01);
        fixture.Bar.LargeChange.Should().BeApproximately(scroll.Viewport.Height, 0.01);
        Thumb thumb = fixture.Bar.GetVisualDescendants().OfType<Thumb>().Single();
        thumb.Bounds.Height.Should().BePositive();
        thumb.Bounds.Height.Should().BeLessThan(fixture.Bar.Bounds.Height);
        double track = page - (2 * Math.Round(17 * scale));
        double expectedThumb = track * page / (page + (maximum * scale));
        (thumb.Bounds.Height * scale).Should().BeApproximately(expectedThumb, 1);

        fixture.Wheel(100);
        view.VerticalOffset.Should().Be(0);
        fixture.Bar.IsEffectivelyVisible.Should().BeFalse();
        fixture.Wheel(-100);
        fixture.Host.Height = 900;
        fixture.Settle();
        scroll.ScrollBarMaximum.Y.Should().Be(0);
        view.VerticalOffset.Should().Be(0);
        fixture.Bar.IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false, 1.0)]
    [TestCase(true, 1.0)]
    [TestCase(true, 1.5)]
    public async Task Docked_author_view_should_keep_the_horizontal_bar_allowance_only_for_wide_text(bool wide, double scale)
    {
        using ViewerFixture fixture = new(210, scale);
        fixture.Viewer.EnableScrollBars(false);
        string line = wide ? new string('m', 200) : "author";
        await fixture.Viewer.ViewTextAsync("file.txt", string.Join('\n', Enumerable.Repeat(line, 33)));
        fixture.Settle();
        double page = Math.Round(fixture.View.Bounds.Height * scale);
        double row = Math.Round(fixture.View.DefaultLineHeight * scale);
        int pageLines = 1 + (int)(page / row);
        double largeChange = wide ? page - Math.Round(17 * scale) : page;
        double maximum = (((33 + (pageLines * 2 / 3)) * row) + 1 - largeChange) / scale;
        fixture.Scroll.ScrollBarMaximum.Y.Should().BeApproximately(maximum, 0.01);
        fixture.Wheel(-100);
        fixture.View.VerticalOffset.Should().BeApproximately(maximum, 0.01);
        fixture.Bar.IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Wheel_zoom_should_step_once_per_event_keep_scroll_at_home_and_reset_on_a_new_viewer()
    {
        using ViewerFixture fixture = new(210);
        fixture.Points.Should().BeApproximately(10, 0.001);
        fixture.Viewer.TextEditor.FontWeight = FontWeight.Bold;
        fixture.Viewer.TextEditor.FontStyle = FontStyle.Italic;
        double initialWidth = fixture.GutterWidth;
        fixture.Wheel(1, RawInputModifiers.Control);
        fixture.Points.Should().BeApproximately(11, 0.001);
        fixture.GutterWidth.Should().BeGreaterThan(initialWidth);
        fixture.Viewer.TextEditor.FontWeight.Should().Be(FontWeight.Normal);
        fixture.Viewer.TextEditor.FontStyle.Should().Be(FontStyle.Normal);
        fixture.Wheel(3, RawInputModifiers.Control);
        fixture.Points.Should().BeApproximately(12, 0.001);
        fixture.Wheel(-1, RawInputModifiers.Control);
        fixture.Points.Should().BeApproximately(11, 0.001);
        fixture.Viewer.ViewPatch(Patch);
        fixture.Settle();
        fixture.Points.Should().BeApproximately(11, 0.001);
        for (int i = 0; i < 7; i++)
        {
            fixture.Wheel(-1, RawInputModifiers.Control);
        }

        fixture.Points.Should().BeApproximately(6, 0.001);
        fixture.View.VerticalOffset.Should().Be(0);
        fixture.Wheel(1, RawInputModifiers.Control);
        fixture.Points.Should().BeApproximately(7, 0.001);
        using ViewerFixture other = new(210);
        other.Points.Should().BeApproximately(10, 0.001);
    }

    [AvaloniaTest]
    public void Dragging_the_thumb_home_should_keep_the_track_visible_until_release()
    {
        using ViewerFixture fixture = new(210);
        fixture.Wheel(-100);
        Thumb thumb = fixture.Bar.GetVisualDescendants().OfType<Thumb>().Single();
        Point start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), fixture.Host)!.Value;
        Point end = new(start.X, 0);
        fixture.Host.MouseDown(start, MouseButton.Left);
        fixture.Host.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Settle();
        fixture.View.VerticalOffset.Should().Be(0);
        fixture.Bar.IsEffectivelyVisible.Should().BeTrue();
        fixture.Host.MouseUp(end, MouseButton.Left);
        fixture.Settle();
        fixture.Bar.IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Zoom_should_remeasure_both_number_columns_and_the_existing_blame_gutter(double scale)
    {
        using ViewerFixture fixture = new(210, scale);
        FileViewer viewer = fixture.Viewer;
        viewer.TextEditor.FontFamily = new FontFamily("Consolas");
        AppSettings.BlameShowAuthorAvatar.Value = true;
        viewer.SetGitBlameGutter([new GitBlameEntry { AgeBucketColor = System.Drawing.Color.Green }]);
        BlameAuthorMargin authors = viewer.TextEditor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Single();
        DiffViewerLineNumberControl numbers = viewer.TextEditor.TextArea.LeftMargins.OfType<DiffViewerLineNumberControl>().Single();
        fixture.Settle();
        foreach (int points in new[] { 10, 11, 12, 11, 10, 9, 8, 7, 6 })
        {
            if (Math.Abs(fixture.Points - points) > 0.01)
            {
                fixture.Wheel(Math.Sign(points - fixture.Points), RawInputModifiers.Control);
            }

            fixture.Points.Should().BeApproximately(points, 0.001);
            double size = Math.Round(points * 4.0 / 3 * scale);
            int cell = (int)Math.Round(Math.Max(Width("x"), Width(" ")));
            (numbers.Bounds.Width * scale).Should().BeApproximately(4 + (4 * cell), 0.01);
            authors.Bounds.Width.Should().BeApproximately(fixture.View.DefaultLineHeight + 6, 0.01);
            viewer.TextEditor.TextArea.LeftMargins.Should().Contain(authors);

            double Width(string text) => WinFormsTextMeasurer.MeasureSize(
                viewer.TextEditor.FontFamily, FontStyle.Normal, FontWeight.Normal, size, text).Width;
        }
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.5)]
    public async Task Whole_line_wheel_should_capture_the_first_painted_row_and_return_all_the_way_home(double scale)
    {
        using ViewerFixture fixture = new(210, scale);
        int lines = Math.Max(1, NativeTreeScrollAdapter.GetWheelScrollLines());
        await fixture.Viewer.ViewTextAsync("file.txt", string.Join('\n', Enumerable.Range(1, lines + 40)));
        fixture.Viewer.TextEditor.FontFamily = new FontFamily("Consolas");
        fixture.Settle();
        FileViewerInternal editor = fixture.Viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
        FileViewerInternal.CurrentViewPositionCache positions = editor.GetTestAccessor().CurrentViewPositionCache;
        fixture.Wheel(-1);
        positions.Capture();
        positions.GetTestAccessor().ViewPosition.FirstVisibleLine.Should().Be(lines);
        fixture.Wheel(1);
        fixture.View.VerticalOffset.Should().Be(0);
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.5)]
    public async Task Synchronized_view_should_preserve_whole_pixels_and_the_source_programmatic_limit(double scale)
    {
        using ViewerFixture source = new(210, scale);
        using ViewerFixture peer = new(210, scale);
        string text = string.Join('\n', Enumerable.Repeat("line", 33));
        await source.Viewer.ViewTextAsync("source.txt", text);
        await peer.Viewer.ViewTextAsync("peer.txt", text);
        source.Settle();
        peer.Settle();
        source.Viewer.VScrollPosition = 61;
        peer.Viewer.VScrollPosition = source.Viewer.VScrollPosition;
        peer.Settle();
        (peer.View.VerticalOffset * scale).Should().BeApproximately(61, 0.001);
        source.Wheel(-100);
        peer.Viewer.VScrollPosition = source.Viewer.VScrollPosition;
        peer.Settle();
        (peer.View.VerticalOffset * scale).Should().BeApproximately((source.View.VerticalOffset * scale) - 1, 0.001);
        peer.Wheel(-1);
        peer.View.VerticalOffset.Should().BeApproximately(source.View.VerticalOffset, 0.001);
    }

    [AvaloniaTest]
    public void High_resolution_wheel_should_accumulate_per_editor_before_zooming()
    {
        using ViewerFixture first = new(210);
        using ViewerFixture second = new(210);
        double fraction = 0.5 / Math.Max(1, NativeTreeScrollAdapter.GetWheelScrollLines());
        first.Wheel(fraction, RawInputModifiers.Control);
        second.Wheel(fraction, RawInputModifiers.Control);
        first.Points.Should().BeApproximately(10, 0.001);
        second.Points.Should().BeApproximately(10, 0.001);
        first.Wheel(fraction, RawInputModifiers.Control);
        first.Points.Should().BeApproximately(11, 0.001);
        second.Points.Should().BeApproximately(10, 0.001);
    }

    [AvaloniaTest]
    public void Touchpad_magnification_should_apply_relative_changes_without_scrolling()
    {
        using ViewerFixture fixture = new(210);
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        Magnify(0.25);
        fixture.Points.Should().BeApproximately(12.5, 0.001);
        Magnify(-0.2);
        fixture.Points.Should().BeApproximately(10, 0.001);
        Magnify(-0.8);
        fixture.Points.Should().BeApproximately(6, 0.001);
        fixture.View.VerticalOffset.Should().Be(0);

        void Magnify(double delta)
        {
            PointerPointProperties properties = new(RawInputModifiers.None, PointerUpdateKind.Other);
            PointerDeltaEventArgs args = new(InputElement.PointerTouchPadGestureMagnifyEvent,
                fixture.View, pointer, fixture.Host, default, 0, properties, KeyModifiers.None, new Vector(0, delta));
            fixture.View.RaiseEvent(args);
            args.Handled.Should().BeTrue();
            fixture.Settle();
        }
    }

    [AvaloniaTest]
    public async Task Pinch_should_not_open_a_context_menu_and_the_next_single_contact_should_still_allow_holding()
    {
        using ViewerFixture fixture = new(210);
        Window host = fixture.Host;
        Point first = fixture.View.TranslatePoint(new Point(80, 80), host)!.Value;
        Point second = first + new Vector(120, 0);
        Point moved = first + new Vector(180, 0);
        int requests = 0;
        TaskCompletionSource holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Viewer.ContextMenuOpening += (_, e) =>
        {
            requests++;
            e.Cancel = true;
        };
        host.AddHandler(InputElement.HoldingEvent, (_, e) =>
        {
            if (e.HoldingState == HoldingState.Started)
            {
                holding.TrySetResult();
            }
        }, handledEventsToo: true);

        IHeadlessTouchPointer left = host.TouchBegin(first, RawInputModifiers.None);
        IHeadlessTouchPointer right = host.TouchBegin(second, RawInputModifiers.None);
        host.TouchMove(right, moved, RawInputModifiers.None);
        host.TouchEnd(right, moved, RawInputModifiers.None);
        host.TouchEnd(left, first, RawInputModifiers.None);
        await holding.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Points.Should().BeApproximately(15, 0.001);
        requests.Should().Be(0);

        holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IHeadlessTouchPointer single = host.TouchBegin(first, RawInputModifiers.None);
        try
        {
            await holding.Task.WaitAsync(TimeSpan.FromSeconds(5));
            requests.Should().BePositive();
        }
        finally
        {
            host.TouchEnd(single, first, RawInputModifiers.None);
        }
    }

    [AvaloniaTest]
    public void Pinch_should_use_the_initial_distance_until_contacts_lift()
    {
        using ViewerFixture fixture = new(210);
        PinchEventArgs pinch = new(1.1, default);
        fixture.View.RaiseEvent(pinch);
        pinch.Handled.Should().BeTrue();
        fixture.Points.Should().BeApproximately(11, 0.001);
        fixture.View.RaiseEvent(new PinchEventArgs(1.2, default));
        fixture.Points.Should().BeApproximately(12, 0.001);
        fixture.View.RaiseEvent(new PinchEndedEventArgs());
        fixture.View.RaiseEvent(new PinchEventArgs(0.75, default));
        fixture.Points.Should().BeApproximately(9, 0.001);
        fixture.View.RaiseEvent(new PinchEventArgs(0.25, default));
        fixture.Points.Should().BeApproximately(6, 0.001);
        fixture.View.RaiseEvent(new PinchEndedEventArgs());
        fixture.Settle();
        fixture.View.VerticalOffset.Should().Be(0);
    }

    private sealed class ViewerFixture : IDisposable
    {
        private readonly AppSettingsTestScope _settings = new();

        public ViewerFixture(double height, double scale = 1)
        {
            AppSettings.AutomaticContinuousScroll.Value = false;
            Viewer = new FileViewer();
            Host = new Window { Content = Viewer, Width = 640, Height = height };
            Host.Show();
            Host.SetRenderScaling(scale);
            Viewer.ViewPatch(Patch);
            Settle();
        }

        public Window Host { get; }

        public FileViewer Viewer { get; }

        public TextView View => Viewer.TextEditor.TextArea.TextView;

        public ScrollViewer Scroll => View.FindAncestorOfType<ScrollViewer>()!;

        public ScrollBar Bar => Scroll.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);

        public double Points => AvaloniaFontSettings.ToPoints(Viewer.TextEditor.FontSize);

        public double GutterWidth => Viewer.TextEditor.TextArea.LeftMargins.Where(item => item.IsVisible).Sum(item => item.Bounds.Width);

        public void Wheel(double delta, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Host.MouseWheel(View.TranslatePoint(new Point(40, 40), Host)!.Value, new Vector(0, delta), modifiers);
            Settle();
        }

        public void Settle()
        {
            Host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Host.UpdateLayout();
        }

        public void Dispose()
        {
            Host.Close();
            ((IDisposable)Viewer).Dispose();
            _settings.Dispose();
        }
    }
}
