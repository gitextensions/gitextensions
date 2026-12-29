using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitExtUtils.GitUI.Theming;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.Theming;
using MediaColor = Avalonia.Media.Color;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class SourceHighlightingTests
{
    [AvaloniaTest]
    [TestCase(".CS", "C#", "public class Widget", "class", "#2D7C6D")]
    [TestCase(".cs", "C#", "#if DEBUG", "#", "#808080")]
    [TestCase(".cs", "C#", "/* block */", "*/", "#008000")]
    [TestCase(".cs", "C#", "#if DEBUG", "DEBUG", "#808080")]
    [TestCase(".cs", "C#", "public class Widget", "Widget", "#163F38", false, true)]
    [TestCase(".xml", "XML", "<Project Sdk=\"App\">", "<", "#8B008B")]
    [TestCase(".xml", "XML", "<Project Sdk=\"App\">", "Sdk", "#FF0000")]
    [TestCase(".csproj", "XML", "<Project Sdk=\"App\">", "Project", "#8B008B")]
    [TestCase(".json", "JSON", "{\"count\": 42}", "42", "#FF0000")]
    [TestCase(".js", "JavaScript", "let n = 42", "42", "#00008B")]
    [TestCase(".ts", "TypeScript", "let n = 42", "42", "#008080")]
    [TestCase(".py", "Python", "def greet():", "greet", "#191970")]
    [TestCase(".cpp", "C++", "int n = 42", "int", "#9400D3")]
    [TestCase(".h", "C++", "#include <string>", "string", "#A0522D")]
    [TestCase(".md", "Markdown", "# Title", "Title", "#00008B", true)]
    [TestCase(".ps1", "PowerShell", "Write-Host $count", "Write-Host", "#800080")]
    [TestCase(".html", "HTML", "<html><body>", "body", "#8B008B")]
    [TestCase(".css", "CSS", "p { content: \"value\"; }", "value", "#A52A2A")]
    [TestCase(".sql", "SQL", "SELECT count FROM users", "count", "#0000FF")]
    public void Viewer_should_use_the_original_syntax_tokens(
        string extension, string language, string text, string token, string expected, bool bold = false, bool italic = false)
    {
        using AppSettingsTestScope settings = new();
        using FileViewerInternal viewer = new();
        Window window = new() { Width = 600, Height = 150, Content = viewer };
        try
        {
            AppSettings.UseSystemVisualStyle.Value = true;
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            window.Show();
            viewer.Editor.FontWeight = FontWeight.Bold;
            viewer.Editor.FontStyle = FontStyle.Italic;
            viewer.Editor.Text = text;
            viewer.SetHighlightingForFile("sample" + extension);
            viewer.Editor.SyntaxHighlighting!.Name.Should().Be(language);
            TextView view = viewer.Editor.TextArea.TextView;
            int offset = text.IndexOf(token, StringComparison.Ordinal);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            VisualLineElement element = view.VisualLines.Single().Elements.Single(item =>
                item.RelativeTextOffset <= offset && item.RelativeTextOffset + item.DocumentLength > offset);
            ISolidColorBrush brush = (ISolidColorBrush)element.TextRunProperties.ForegroundBrush!;
            brush.Color.Should().Be(MediaColor.Parse(expected));
            element.TextRunProperties.Typeface.Weight.Should().Be(bold ? FontWeight.Bold : FontWeight.Normal);
            element.TextRunProperties.Typeface.Style.Should().Be(italic ? FontStyle.Italic : FontStyle.Normal);
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    [TestCase(".axaml")]
    [TestCase(".sh")]
    [TestCase(".txt")]
    [TestCase("")]
    public void Files_outside_the_source_catalog_should_clear_the_last_definition(string extension)
    {
        using FileViewerInternal viewer = new();
        viewer.SetHighlighting("C#");
        viewer.Editor.SyntaxHighlighting.Should().BeOfType<SourceHighlightingDefinition>();
        viewer.SetHighlightingForFile("sample" + extension);
        viewer.Editor.SyntaxHighlighting.Should().BeNull();
    }

    [AvaloniaTest]
    public async Task Diff_syntax_should_follow_live_theme_changes_and_keep_the_add_and_remove_markers()
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = new();
        Window window = new() { Content = viewer, Width = 680, Height = 380 };
        try
        {
            AppSettings.RememberShowSyntaxHighlightingInDiff.Value = true;
            AppSettings.ShowSyntaxHighlightingInDiff.Value = true;
            AppSettings.ThemeVariations = ThemeVariations.None;
            AppSettings.UseSystemVisualStyle.Value = true;
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            window.Show();
            await viewer.ViewFixedPatchAsync("sample.cs", "@@ -1,2 +1,2 @@\n public class Widget\n-old\n+new\n");
            FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
            DiffHighlightService service = editor.DiffHighlightService!;
            service.TextMarkers.Should().Contain(marker => marker.Offset == viewer.TextEditor.Document.GetLineByNumber(3).Offset
                && marker.Length == 4 && marker.BackColor == AppColor.AnsiTerminalRedBackNormal.GetThemeColor());
            service.TextMarkers.Should().Contain(marker => marker.Offset == viewer.TextEditor.Document.GetLineByNumber(4).Offset
                && marker.Length == 4 && marker.BackColor == AppColor.AnsiTerminalGreenBackNormal.GetThemeColor());
            KeywordColor().Should().Be(Colors.Blue);
            AppSettings.UseSystemVisualStyle.Value = false;
            AppSettings.ThemeId = ThemeId.DefaultDark;
            AvaloniaThemeSettings.ApplyAppSettings();
            System.Drawing.Color adapted = System.Drawing.Color.Blue.AdaptForeColor(System.Drawing.Color.WhiteSmoke.AdaptBackColor());
            KeywordColor().Should().Be(AvaloniaThemeResources.ToMediaColor(adapted));
            editor.DiffHighlightService.Should().BeSameAs(service);

            MediaColor KeywordColor()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                VisualLine line = viewer.TextEditor.TextArea.TextView.VisualLines.Single(item => item.FirstDocumentLine.LineNumber == 2);
                VisualLineElement keyword = line.Elements.Single(item => item.RelativeTextOffset == 1);
                return ((ISolidColorBrush)keyword.TextRunProperties.ForegroundBrush!).Color;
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
    public async Task Markdown_code_background_should_only_show_outside_diff_markers()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RememberShowSyntaxHighlightingInDiff.Value = true;
        AppSettings.ShowSyntaxHighlightingInDiff.Value = true;
        using FileViewer viewer = new();
        Window window = new() { Content = viewer, Width = 680, Height = 380 };
        try
        {
            window.Show();
            await viewer.ViewFixedPatchAsync("sample.md", "@@ -1,2 +1,2 @@\n-Inline `before`\n+Inline `after`\n Inline `code`\n");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView view = viewer.TextEditor.TextArea.TextView;
            Background(2).Should().BeNull();
            Background(3).Should().BeNull();
            Background(4).Should().NotBeNull();

            IBrush? Background(int lineNumber) => view.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == lineNumber)
                .Elements.Single(item => item.RelativeTextOffset <= 9 && item.RelativeTextOffset + item.DocumentLength > 9)
                .BackgroundBrush;
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Out_of_order_line_requests_should_recompute_multiline_spans_after_edits()
    {
        TextDocument document = new("/* first\nsecond\n*/\npublic class Widget {}");
        SourceHighlightingDefinition definition = (SourceHighlightingDefinition)SourceHighlightingDefinition.FindHighlighter("C#")!;
        using IHighlighter highlighter = definition.CreateHighlighter(document);
        HighlightingColor comment = highlighter.HighlightLine(2).Sections.First().Color;
        highlighter.GetColorStack(1).Should().NotBeEmpty();
        highlighter.HighlightLine(4).Sections.First().Color.Should().NotBe(comment);

        document.Remove(0, 2);
        highlighter.HighlightLine(2).Sections.First().Color.Should().NotBe(comment);
        highlighter.GetColorStack(1).Should().BeEmpty();
        document.Insert(0, "/*\n");
        highlighter.HighlightLine(3).Sections.First().Color.Should().Be(comment);
        document.Remove(0, document.GetLineByNumber(5).Offset);
        highlighter.GetColorStack(1).Should().BeEmpty();
        highlighter.HighlightLine(1).Sections.First().Color.Should().NotBe(comment);
    }
}
