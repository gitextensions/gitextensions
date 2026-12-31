using System.Text.RegularExpressions;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using GitUI.Editor;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FSharpHighlightingTests
{
    private const string SyntaxName = "F#";

    [AvaloniaTest]
    [TestCase(".fs")]
    [TestCase(".fsi")]
    [TestCase(".fsx")]
    [TestCase(".fsscript")]
    public void SetHighlightingForFile_should_select_the_FSharp_definition(string extension)
    {
        using FileViewerInternal viewer = new();
        viewer.SetHighlightingForFile("sample" + extension);
        IHighlightingDefinition? definition = viewer.Editor.SyntaxHighlighting;
        definition.Should().NotBeNull();
        definition!.Name.Should().Be(SyntaxName);

        viewer.SetHighlighting(SyntaxName);

        viewer.Editor.SyntaxHighlighting.Should().BeSameAs(definition);
    }

    [AvaloniaTest]
    [TestCase("let product = List.fold (*) 1 xs", "xs", null)]
    [TestCase("(* outer (* inner *) still *) let x = 1", "still", "Green")]
    [TestCase("(* outer (* inner *) still *) let x = 1", "let", "Blue")]
    [TestCase("(* The \"foo\n   bar\" thing *)\nlet x = 1", "let", "Blue")]
    [TestCase("(* char '\"' here *)\nlet x = 1", "let", "Blue")]
    [TestCase("let q = '\"' in let x = 1", "let", "Blue", 1)]
    [TestCase("let q = '\\\"' in let x = 1", "let", "Blue", 1)]
    [TestCase("let q = '\\'' in let x = 1", "let", "Blue", 1)]
    [TestCase("let q = '\\\\' in let x = 1", "let", "Blue", 1)]
    [TestCase("let f (x: 'a) : 'b list = g x", "list", "#008b8b")]
    [TestCase("let s = $\"a {x} b\" in let y = 1", "b", "Maroon")]
    [TestCase("let s = $\"a {x} b\" in let y = 1", "let", "Blue", 1)]
    [TestCase("let s = $@\"C:\\\" in let y = 1", "let", "Blue", 1)]
    [TestCase("let s = @$\"C:\\\" in let y = 1", "let", "Blue", 1)]
    [TestCase("let s = $\"\"\"a \"b\" {x}\"\"\" in let y = 1", "let", "Blue", 1)]
    [TestCase("let s = \"\"\"a \"b\" c\"\"\"", "c", "Maroon")]
    [TestCase("#if DEBUG\nlet x = 1\n#endif", "DEBUG", "Sienna")]
    [TestCase("#if DEBUG\nlet x = 1\n#endif", "let", "Blue")]
    [TestCase("#r \"nuget: FSharp.Data\"", "nuget:", "Maroon")]
    [TestCase("let f (xs: #seq<int>) = xs", "seq", "Blue")]
    [TestCase("let add (x: int) (y: int) = x + y", "add", "#74531f")]
    [TestCase("List.map (fun x -> x) xs", "map", "#74531f")]
    [TestCase("let x = (1, ((2)))", "=", null)]
    [TestCase("let x = (1, ((2)))", ",", null)]
    [TestCase("let x = (1, ((2)))", "(", null, 1)]
    [TestCase("type Shape =", "Shape", "#008b8b")]
    [TestCase("exception ParseError of string", "ParseError", "#008b8b")]
    [TestCase("[<Obsolete(\"old\")>] let x = 1", "Obsolete", "#008b8b")]
    [TestCase("[<Obsolete(\"old\")>] let x = 1", "old", "Maroon")]
    [TestCase("[<Obsolete(\"old\")>] let x = 1", "let", "Blue")]
    [TestCase("[<DllImport(@\"C:\\dir\\\")>]\nlet x = 1", "let", "Blue")]
    [TestCase("[<Description(\"\"\"a\\\"\"\")>]\nlet x = 1", "let", "Blue")]
    [TestCase("[<Foo('\"')>]\nlet x = 1", "let", "Blue")]
    [TestCase("[<DllImport(\"kernel32\",\n    SetLastError = true)>]\nlet x = 1", "SetLastError", "#008b8b")]
    [TestCase("[<DllImport(\"kernel32\",\n    SetLastError = true)>]\nlet x = 1", "let", "Blue")]
    [TestCase("let inline f x = x lxor 1", "inline", "Blue")]
    [TestCase("let inline f x = x lxor 1", "lxor", "Blue")]
    [TestCase("member public x.Y = 1", "public", "Blue")]
    [TestCase("let method = object", "method", null)]
    [TestCase("let method = object", "object", null)]
    public void SetHighlightingForFile_should_keep_the_original_FSharp_syntax_roles(string text, string token, string? color, int occurrence = 0)
    {
        using FileViewerInternal viewer = new();
        viewer.SetHighlightingForFile("sample.fs");
        IHighlightingDefinition? definition = viewer.Editor.SyntaxHighlighting;
        definition.Should().NotBeNull();
        viewer.Editor.Text = text;
        TextDocument document = viewer.Editor.Document;
        string pattern = Regex.Escape(token);
        if (char.IsLetter(token[0]) && char.IsLetter(token[^1]))
        {
            pattern = $@"\b{pattern}\b";
        }

        MatchCollection matches = Regex.Matches(text, pattern);
        matches.Count.Should().BeGreaterThan(occurrence);
        int offset = matches[occurrence].Index;

        using DocumentHighlighter highlighter = new(document, definition!);
        HighlightedLine line = highlighter.HighlightLine(document.GetLineByOffset(offset).LineNumber);
        Color? actual = line.Sections.LastOrDefault(section => section.Offset <= offset && offset < section.Offset + section.Length)
            ?.Color.Foreground?.GetColor(null!);

        actual.Should().Be(color is null ? null : Color.Parse(color));
    }
}
