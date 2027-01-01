using System.ComponentModel.Design;
using System.Text;
using CommonTestUtils;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.Editor;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using ICSharpCode.TextEditor;
using ICSharpCode.TextEditor.Document;
using NSubstitute;
using ResourceManager;

namespace GitUITests.Editor;

[Apartment(ApartmentState.STA)]
public class FileViewerTextTests
{
    private IServiceProvider _serviceProvider = null!;
    private IGitUICommandsSource _uiCommandsSource = null!;
    private FileViewer _fileViewer = null!;

    [SetUp]
    public void SetUp()
    {
        ServiceContainer serviceContainer = new();
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        scriptsManager.GetScripts().Returns([]);
        serviceContainer.AddService(scriptsManager);
        serviceContainer.AddService(Substitute.For<IHotkeySettingsLoader>());
        _serviceProvider = serviceContainer;

        _uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        _fileViewer = new FileViewer();
    }

    [TearDown]
    public void TearDown()
    {
        _fileViewer.Dispose();
    }

    /// <summary>
    /// When: some text is selected in a <see cref="FileViewer"/>.
    /// Assert: All occurrences of the selected text are highlighted.
    /// </summary>
    [Test]
    public void FileViewer_highlight_selected_text_when_enabled()
    {
        const string textToSelect = "Selected";
        const string selectedLinePrefix = "2:";
        const string sampleText =
                    "0\n" +
                    "1:Selected\n" +
                    "2:\n" +
                    "3:Selected\n" +
                    "4:";
        using GitModuleTestHelper testHelper = new();

        GitUICommands uiCommands = new(_serviceProvider, testHelper.Module);
        _uiCommandsSource.UICommands.Returns(x => uiCommands);
        _fileViewer.UICommandsSource = _uiCommandsSource;
        _fileViewer.GetTestAccessor().FileViewerInternal.SetText(sampleText, null);
        SelectionManager selectionManager = _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.TextArea.SelectionManager;

        // act
        selectionManager.SetSelection(new TextLocation(selectedLinePrefix.Length, 1), new TextLocation(selectedLinePrefix.Length + textToSelect.Length, 1));

        // assert
        selectionManager.SelectedText.Should().Be(textToSelect);
        selectionManager.SelectionCollection.Single().StartPosition.Line.Should().Be(1);
        int caretOffset = _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.TextArea.Caret.Offset;
        caretOffset.Should().Be(0, "Caret position should be in default state");

        _fileViewer.GetTestAccessor().FileViewerInternal.GoToNextOccurrence();
        caretOffset = _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.TextArea.Caret.Offset;
        caretOffset.Should().Be(4, $"Caret should have been moved to the first occurrence of '{textToSelect}'");

        _fileViewer.GetTestAccessor().FileViewerInternal.GoToNextOccurrence();
        caretOffset = _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.TextArea.Caret.Offset;
        caretOffset.Should().Be(18, "Caret should have been moved to the second occurence of '" + textToSelect + "'");

        _fileViewer.GetTestAccessor().FileViewerInternal.GoToPreviousOccurrence();
        caretOffset = _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.TextArea.Caret.Offset;
        caretOffset.Should().Be(4, "Caret should have been moved back to the first occurence of '" + textToSelect + "'");
    }

    [Test]
    public async Task ViewChangesAsync_should_decode_difftastic_utf8_output()
    {
        if (!IsExecutableInPath("difft"))
        {
            await TestContext.Progress.WriteLineAsync("difft is not available in PATH; Difftastic integration cannot be exercised.");
            return;
        }

        string[] variables = ["DFT_COLOR", "DFT_BACKGROUND", "DFT_SYNTAX_HIGHLIGHT", "DFT_CONTEXT", "DFT_STRIP_CR", "DFT_WIDTH", "WSLENV"];
        Dictionary<string, string?> previousValues = variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        DiffDisplayAppearance previousAppearance = AppSettings.DiffDisplayAppearance.Value;
        try
        {
            IGitModule module = Substitute.For<IGitModule>();
            module.WorkingDir.Returns("test-repository");
            module.GetEffectiveSetting("difftool.difftastic.cmd").Returns("difft");

            // Renders 'file é 中 😀'.
            const string expected = "file \u00e9 \u4e2d \U0001f600";
            string losslessOutput = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(expected));
            ExecutionResult result = new(Substitute.For<IExecutable>(), default, losslessOutput, "", 0);
            module.GetSingleDifftoolAsync(Arg.Any<ObjectId>(), Arg.Any<ObjectId>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
                .Returns(result);
            GitUICommands uiCommands = new(_serviceProvider, module);
            _uiCommandsSource.UICommands.Returns(uiCommands);
            _fileViewer.UICommandsSource = _uiCommandsSource;
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Difftastic;
            FileStatusItem item = new(new GitRevision(ObjectId.Random()), new GitRevision(ObjectId.Random()), new GitItemStatus("file.txt") { IsTracked = true });

            await _fileViewer.ViewChangesAsync(item, CancellationToken.None);

            _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.Document.TextContent.Should().Be(expected + '\n');
        }
        finally
        {
            AppSettings.DiffDisplayAppearance.Value = previousAppearance;
            foreach ((string name, string? value) in previousValues)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [Test]
    public void FileViewer_ShowSyntaxHighlightingInDiff_enabled_use_highlighting()
    {
        // a sample c sharp file diff
        const string sampleCsharpPatch =
@"diff --git a/GitUI/Editor/FileViewerInternal.cs b/GitUI/Editor/FileViewerInternal.cs
index 62a5c2f08..2bc482714 100644
--- a/GitUI/Editor/FileViewerInternal.cs
+++ b/GitUI/Editor/FileViewerInternal.cs
@@ -229 +229 @@ public void SetText(string text, Action openWithDifftool, bool isDiff = false)
-            int scrollPos = ScrollPos;
+            int scrollPos = VScrollPosition;";

        using GitModuleTestHelper testHelper = new();
        GitUICommands uiCommands = new(_serviceProvider, testHelper.Module);
        _uiCommandsSource.UICommands.Returns(x => uiCommands);
        _fileViewer.UICommandsSource = _uiCommandsSource;

        FileViewer.TestAccessor testAccessor = _fileViewer.GetTestAccessor();
        testAccessor.ShowSyntaxHighlightingInDiff = true;

        // act
        testAccessor.ViewPatch("FileViewerInternal.cs", sampleCsharpPatch);

        // assert
        IHighlightingStrategy csharpHighlighting = HighlightingManager.Manager.FindHighlighterForFile("anycsharpfile.cs");

        csharpHighlighting.Should().NotBe(HighlightingManager.Manager.DefaultHighlighting);

        _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.Document
            .HighlightingStrategy.Should().Be(csharpHighlighting);
    }

    [Test]
    public void FileViewer_ShowSyntaxHighlightingInDiff_disabled_do_not_use_highlighting()
    {
        // a sample c sharp file diff
        const string sampleCsharpPatch =
@"diff --git a/GitUI/Editor/FileViewerInternal.cs b/GitUI/Editor/FileViewerInternal.cs
index 62a5c2f08..2bc482714 100644
--- a/GitUI/Editor/FileViewerInternal.cs
+++ b/GitUI/Editor/FileViewerInternal.cs
@@ -229 +229 @@ public void SetText(string text, Action openWithDifftool, bool isDiff = false)
-            int scrollPos = ScrollPos;
+            int scrollPos = VScrollPosition;";

        using GitModuleTestHelper testHelper = new();
        GitUICommands uiCommands = new(_serviceProvider, testHelper.Module);
        _uiCommandsSource.UICommands.Returns(x => uiCommands);
        _fileViewer.UICommandsSource = _uiCommandsSource;

        FileViewer.TestAccessor testAccessor = _fileViewer.GetTestAccessor();
        testAccessor.ShowSyntaxHighlightingInDiff = false;

        // act
        testAccessor.ViewPatch("FileViewerInternal.cs", sampleCsharpPatch, null);

        // assert
        _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.Document.HighlightingStrategy.Should().Be(HighlightingManager.Manager.DefaultHighlighting);
    }

    [Test]
    public void FileViewer_given_non_text_use_default_highlighting()
    {
        // a sample c sharp file diff
        const string sampleBinaryPatch =
            @"diff --git a/binaryfile.bin b/binaryfile.bin
index b25b745..5194740 100644
Binary files a/binaryfile.bin and b/binaryfile.bin differ";

        using GitModuleTestHelper testHelper = new();
        GitUICommands uiCommands = new(_serviceProvider, testHelper.Module);
        _uiCommandsSource.UICommands.Returns(x => uiCommands);
        _fileViewer.UICommandsSource = _uiCommandsSource;

        FileViewer.TestAccessor testAccessor = _fileViewer.GetTestAccessor();

        // act
        testAccessor.ViewPatch("binaryfile.bin", sampleBinaryPatch, null);

        // assert
        testAccessor.FileViewerInternal.GetTestAccessor().TextEditor.Document.HighlightingStrategy.Should().Be(HighlightingManager.Manager.DefaultHighlighting);

        const string sampleRandomText = @"fldaksjflkdsjlfj";

        // act
        testAccessor.ViewPatch(null, sampleRandomText, null);

        // assert
        _fileViewer.GetTestAccessor().FileViewerInternal.GetTestAccessor().TextEditor.Document.HighlightingStrategy.Should().Be(HighlightingManager.Manager.DefaultHighlighting);
    }

    private static bool IsExecutableInPath(string executable)
    {
        string[] executableExtensions = OperatingSystem.IsWindows() ? ["", ".exe", ".cmd", ".bat", ".com"] : [""];
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            foreach (string extension in executableExtensions)
            {
                if (File.Exists(Path.Combine(directory.Trim(), executable + extension)))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
