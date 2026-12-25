using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using Size = Avalonia.Size;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
[Category("P8.6i.126")]
public sealed class NativeTabHeaderTests
{
    [AvaloniaTest]
    [TestCase("Avalonia__Port", false)]
    [TestCase("Avalonia__Port", true)]
    [TestCase("_master", false)]
    [TestCase("_master", true)]
    public void Workspace_tab_caption_should_fit_inside_its_actual_clip(string text, bool bold)
    {
        TabItem page = new()
        {
            Header = text,
            Content = new Border(),
            Classes = { "gitextensions-workspace-tab" },
        };
        FullBleedTabControl tabs = new()
        {
            Items = { page },
            SelectedIndex = 0,
            Classes = { "gitextensions-workspace-tabs" },
        };
        Window window = new()
        {
            Width = 640,
            Height = 240,
            Content = tabs,
            Classes = { "gitextensions-browse-window" },
        };
        try
        {
            window.Show();
            AccessText caption = page.GetVisualDescendants().OfType<AccessText>().Single();
            caption.FontFamily = new FontFamily("Segoe UI");
            caption.FontSize = 12;
            caption.FontWeight = bold ? FontWeight.Bold : FontWeight.Normal;
            window.UpdateLayout();
            DrawingGroup drawing = new();
            using (DrawingContext context = drawing.Open())
            {
                caption.Render(context);
            }

            Rect painted = drawing.GetBounds();
            TestContext.Out.WriteLine($"{text} ({caption.FontWeight}): paint {painted}, clip {caption.Bounds.Size}");
            caption.ClipToBounds.Should().BeTrue();
            painted.Width.Should().BeGreaterThan(0);
            painted.Left.Should().BeGreaterThanOrEqualTo(0);
            painted.Right.Should().BeLessThanOrEqualTo(caption.Bounds.Width);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("_File tree", "File tree")]
    [TestCase("A&B__C", "A&B_C")]
    public void Header_should_measure_the_displayed_mnemonic_caption(string source, string display)
    {
        AccessText text = new() { Text = source };
        NativeTabHeaderPanel panel = new() { Children = { text } };
        panel.Measure(Size.Infinity);
        double displayWidth = Math.Max(WinFormsTextMeasurer.MeasureSize(text, display).Width, text.DesiredSize.Width);
        panel.DesiredSize.Width.Should().Be(Math.Max(Math.Ceiling(displayWidth), WinFormsTextMeasurer.GetTabCaptionMinimumWidth(text)));
        if (source == "_File tree")
        {
            panel.DesiredSize.Width.Should().Be(45);
        }

        text.Text.Should().Be(source);
    }

    [AvaloniaTest]
    [TestCase(9, "i", 52)]
    [TestCase(9, "", 52)]
    [TestCase(9, "Diff", 52)]
    [TestCase(11, "i", 64)]
    [TestCase(11, "GPG", 64)]
    public void Image_free_header_should_reserve_native_average_character_minimum_and_centre_caption(int points, string caption, int nativeWidth)
    {
        TextBlock text = new() { FontFamily = new FontFamily("Segoe UI"), FontSize = points * 96d / 72, Text = caption };
        NativeTabHeaderPanel panel = new() { Children = { text } };
        panel.Measure(Size.Infinity);
        panel.Arrange(new Rect(panel.DesiredSize));
        double nativeCaptionWidth = Math.Ceiling(WinFormsTextMeasurer.MeasureSize(text, caption).Width);
        double captionWidth = Math.Max(nativeCaptionWidth, Math.Ceiling(text.DesiredSize.Width));
        double nativeMinimum = WinFormsTextMeasurer.GetTabCaptionMinimumWidth(text);
        panel.DesiredSize.Width.Should().Be(Math.Max(captionWidth, nativeMinimum));
        text.Bounds.Width.Should().Be(captionWidth);
        text.Bounds.X.Should().Be(Math.Floor((panel.DesiredSize.Width - captionWidth) / 2));
        panel.DesiredSize.Height.Should().BeGreaterThan(0, "empty native captions retain the control's font height");
        if (OperatingSystem.IsWindows())
        {
            (panel.DesiredSize.Width + 16).Should().Be(nativeWidth);
        }
    }

    [AvaloniaTest]
    [TestCase(9, "Commit", 84)]
    [TestCase(9, "Diff", 59)]
    [TestCase(9, "File tree", 81)]
    [TestCase(9, "GPG", 63)]
    [TestCase(9, "Output", 78)]
    [TestCase(11, "Commit", 93)]
    [TestCase(11, "File tree", 93)]
    public void Header_should_use_native_caption_advances_and_source_image_spacing(int points, string caption, int nativeWidth)
    {
        using RenderTargetBitmap bitmap = new(new PixelSize(16, 16));
        Image image = new() { Width = 16, Height = 16, Source = bitmap };
        TextBlock text = new() { FontFamily = new FontFamily("Segoe UI"), FontSize = points * 96d / 72, Text = caption };
        NativeTabHeaderPanel panel = new() { Children = { image, text } };
        panel.Measure(Size.Infinity);
        panel.Arrange(new Rect(panel.DesiredSize));
        double nativeCaptionWidth = Math.Ceiling(WinFormsTextMeasurer.MeasureSize(text, caption).Width);
        double captionWidth = Math.Max(nativeCaptionWidth, Math.Ceiling(text.DesiredSize.Width));
        double nativeMinimum = WinFormsTextMeasurer.GetTabCaptionMinimumWidth(text);
        panel.DesiredSize.Width.Should().Be(Math.Max(captionWidth + 16 + 8, nativeMinimum),
            "native minimum allocation also applies when the portable font fallback is wider");
        text.Bounds.Width.Should().Be(captionWidth);
        text.Bounds.X.Should().Be(24 + Math.Floor((panel.DesiredSize.Width - captionWidth - 24) / 2),
            "the source centers image and caption together inside the font-based minimum");
        if (OperatingSystem.IsWindows())
        {
            (Math.Max(nativeCaptionWidth + 16 + 8, nativeMinimum) + 16).Should().Be(nativeWidth,
                "native tab padding includes the outline rather than adding Avalonia's border again");
        }
    }

    [AvaloniaTest]
    public void Header_should_remeasure_fixed_size_icons_and_release_removed_children()
    {
        using RenderTargetBitmap bitmap = new(new PixelSize(16, 16));
        Image image = new() { Width = 16, Height = 16, Source = bitmap };
        TextBlock text = new() { Text = "Commit" };
        NativeTabHeaderPanel panel = new() { Children = { image, text } };
        panel.Measure(Size.Infinity);
        double withImage = panel.DesiredSize.Width;
        image.Source = null;
        panel.Measure(Size.Infinity);
        panel.DesiredSize.Width.Should().Be(withImage - 24);
        image.Source = bitmap;
        panel.Measure(Size.Infinity);
        panel.DesiredSize.Width.Should().Be(withImage);
        panel.Children.Remove(image);
        panel.Measure(Size.Infinity);
        panel.DesiredSize.Width.Should().Be(withImage - 24);
        image.Source = null;
        panel.IsMeasureValid.Should().BeTrue("removed children no longer own the header's allocation");
    }

    [AvaloniaTest]
    public void Browse_header_allocations_should_follow_translation_font_and_icon_changes_without_selection_reflow()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        FormBrowse form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TabItem page = form.CommitInfoTabPage;
            double before = page.Bounds.Width;
            page.Header = "Eine erheblich längere übersetzte Registerkarte";
            Dispatcher.UIThread.RunJobs();
            page.Bounds.Width.Should().BeGreaterThan(before);
            Rect translated = page.Bounds;
            form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
            Dispatcher.UIThread.RunJobs();
            page.Bounds.Should().Be(translated);
            page.FontSize = 20;
            Dispatcher.UIThread.RunJobs();
            page.Bounds.Width.Should().BeGreaterThan(translated.Width);
            NativeTabHeaderPanel panel = page.GetVisualDescendants().OfType<NativeTabHeaderPanel>().Single();
            Image image = panel.Children.OfType<Image>().Single();
            double withImage = panel.DesiredSize.Width;
            page.Icon = null;
            Dispatcher.UIThread.RunJobs();
            image.Source.Should().BeNull();
            panel.DesiredSize.Width.Should().Be(withImage - 24);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void File_History_should_use_the_shared_workspace_tab_header()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using FormFileHistory form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
        TabItem diff = form.FindControl<TabItem>("DiffTab")!;
        diff.GetVisualDescendants().OfType<NativeTabHeaderPanel>().Should().ContainSingle();
        diff.Padding.Should().Be(new Thickness(8, 6));
        Rect header = diff.Bounds;

        tabs.SelectedItem = diff;
        Dispatcher.UIThread.RunJobs();
        diff.Bounds.Should().Be(header);
    }
}
