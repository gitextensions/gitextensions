using System.ComponentModel.Design;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.ReleaseNotesGenerator;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ReleaseNotesGeneratorPluginTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.ReleaseNotesGeneratorTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void Release_notes_generator_form_should_construct_with_original_layout_and_translation_keys()
    {
        using ReleaseNotesGeneratorForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.Width.Should().Be(614);
        form.Height.Should().Be(547);
        form.MinWidth.Should().Be(614);
        form.MinHeight.Should().Be(454);
        form.FindControl<TextBox>("textBoxResult")!.IsReadOnly.Should().BeTrue();
        form.FindControl<Control>("groupBoxCopy")!.IsEnabled.Should().BeFalse();
        form.FindControl<Control>("groupBoxCopy")!.Classes.Should().Contain("gitextensions-native-group-border");
        form.FindControl<Button>("buttonGenerate")!.Width.Should().Be(105);
        form.FindControl<Button>("buttonCopyAsHtml")!.Width.Should().Be(125);

        translation.Received(1).AddTranslationItem(
            nameof(ReleaseNotesGeneratorForm), "$this", "Text", "Release Notes Generator");
        translation.Received(1).AddTranslationItem(
            nameof(ReleaseNotesGeneratorForm), "buttonGenerate", "Text", "Generate");
        translation.Received(1).AddTranslationItem(
            nameof(ReleaseNotesGeneratorForm), "groupBoxCopy", "Text", "Copy to clipboard");
        translation.Received(1).AddTranslationItem(
            nameof(ReleaseNotesGeneratorForm),
            "label11",
            "Text",
            "Clipboard will contain HTML code (plain text) and HTML format\r\nwhich can be pasted to programs like MS Word or LibreOffice Writer.");
        translation.DidNotReceive().AddTranslationItem(
            nameof(ReleaseNotesGeneratorForm),
            "_NO_TRANSLATE_textBoxGitLogArguments",
            Arg.Any<string>(),
            Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(
            nameof(ReleaseNotesGeneratorForm),
            "_NO_TRANSLATE_textBoxRevTo",
            Arg.Any<string>(),
            Arg.Any<string>());
    }

    [AvaloniaTest]
    public void Release_notes_generator_plugin_should_expose_its_embedded_icon()
    {
        ReleaseNotesGeneratorPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("49E7F2D6-AD79-489E-80A4-5CD212AE6DF3"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public void Release_notes_generator_form_should_generate_plain_text_and_encoded_html_from_git_log()
    {
        GitModule module = CreateRepository();
        string fromRevision = module.GitExecutable.GetOutput(new GitArgumentBuilder("rev-parse") { "HEAD" }).Trim();
        File.AppendAllText(Path.Combine(_workingDirectory, "readme.txt"), "second\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "Fix <tag> & output".Quote() }).Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        GitUIEventArgs eventArgs = new(ownerForm: null, commands);

        using ReleaseNotesGeneratorForm form = new(eventArgs);
        form.FindControl<TextBox>("textBoxRevFrom")!.Text = fromRevision;
        form.FindControl<TextBox>("_NO_TRANSLATE_textBoxRevTo")!.Text = "HEAD";
        form.FindControl<Button>("buttonGenerate")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        form.FindControl<TextBlock>("labelRevCount")!.Text.Should().Be("1");
        string result = form.FindControl<TextBox>("textBoxResult")!.Text ?? string.Empty;
        result.Should().Contain("Fix <tag> & output");
        form.FindControl<Control>("groupBoxCopy")!.IsEnabled.Should().BeTrue();
        CreateTextTable(form, new GitLogLineParser().Parse(result.Split('\n')), suppressEmptyLines: true, separateColumnWithTabInsteadOfSpaces: true)
            .Should().Contain("\tFix <tag> & output");
        CreateHtmlTable(form, new GitLogLineParser().Parse(result.Split('\n')))
            .Should().Contain("Fix &lt;tag&gt; &amp; output");
    }

    [AvaloniaTest]
    public async Task Release_notes_copy_should_keep_the_generated_range_after_the_inputs_change()
    {
        GitModule module = CreateRepository();
        string fromRevision = module.GetCurrentCheckout().ToString();
        module.GitExecutable.RunCommand("commit --allow-empty -m Release").Should().BeTrue();
        const string release = "release&next";
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { release }).Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using ReleaseNotesGeneratorForm form = new(new GitUIEventArgs(ownerForm: null, commands));
        using IDisposable clipboardHost = DialogTestSupport.UseNativeClipboard(form);
        form.Show();
        try
        {
            TextBox from = form.FindControl<TextBox>("textBoxRevFrom")!;
            TextBox to = form.FindControl<TextBox>("_NO_TRANSLATE_textBoxRevTo")!;
            TextBox output = form.FindControl<TextBox>("textBoxResult")!;
            TextBlock count = form.FindControl<TextBlock>("labelRevCount")!;
            Control copyGroup = form.FindControl<Control>("groupBoxCopy")!;
            Button generate = form.FindControl<Button>("buttonGenerate")!;
            Enter(from, fromRevision);
            Enter(to, release);
            form.ClickControl(generate);
            count.Text.Should().Be("1");
            output.Text.Should().Contain("Release");
            copyGroup.IsEnabled.Should().BeTrue();

            Enter(from, "HEAD");
            Enter(to, "HEAD");
            CreateTextTable(form, new GitLogLineParser().Parse(output.Text!.Split('\n')), suppressEmptyLines: true, separateColumnWithTabInsteadOfSpaces: true)
                .Should().Contain($"from '{fromRevision}' to '{release}'");
            IClipboard clipboard = form.Clipboard!;
            (await CopyAsync("buttonCopyOrigOutput")).Should().Be(output.Text);
            (await CopyAsync("buttonCopyAsTextTableTab")).Should().Contain("\tRelease");
            (await CopyAsync("buttonCopyAsTextTableSpace")).Should().Contain(" Release").And.NotContain("\tRelease");
            string? html = await CopyAsync("buttonCopyAsHtml");
            html.Should().Contain($"from '{fromRevision}' to 'release&amp;next'").And.Contain("Release");

            form.ClickControl(to);
            form.PressKey(Key.Enter, PhysicalKey.Enter);
            count.Text.Should().Be("0");
            output.Text.Should().BeEmpty();
            copyGroup.IsEnabled.Should().BeFalse();

            async Task<string?> CopyAsync(string field)
            {
                form.ClickControl(form.FindControl<Button>(field)!);
                await ClipboardOperations(form).JoinPendingOperationsAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
                return await clipboard.TryGetTextAsync();
            }

            void Enter(TextBox target, string text)
            {
                form.ClickControl(target);
                form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                form.KeyTextInput(text);
            }
        }
        finally
        {
            form.Close();
        }

        using ReleaseNotesGeneratorForm reopened = new(new GitUIEventArgs(ownerForm: null, commands));
        reopened.Show();
        try
        {
            reopened.FindControl<TextBox>("textBoxRevFrom")!.Text.Should().BeNullOrEmpty();
            reopened.FindControl<TextBox>("textBoxResult")!.Text.Should().BeNullOrEmpty();
            reopened.FindControl<Control>("groupBoxCopy")!.IsEnabled.Should().BeFalse();
            reopened.FindControl<Button>("buttonGenerate")!.IsDefault.Should().BeTrue();
            module.GetCurrentCheckout().Should().Be(head);
            module.GetRefs(RefsFilter.Tags).Select(reference => reference.LocalName).Should().Equal(release);
        }
        finally
        {
            reopened.Close();
        }
    }

    // parity-scaffolding: Waits for the real rich clipboard action.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_operations")]
    private static extern ref readonly TaskManager ClipboardOperations(ReleaseNotesGeneratorForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateTextTable")]
    private static extern string CreateTextTable(ReleaseNotesGeneratorForm form, IEnumerable<LogLine> logLines, bool suppressEmptyLines, bool separateColumnWithTabInsteadOfSpaces);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "CreateHtmlTable")]
    private static extern string CreateHtmlTable(ReleaseNotesGeneratorForm form, IEnumerable<LogLine> logLines);

    [Test]
    public void Html_fragment_should_preserve_plain_text_and_platform_rich_html_format()
    {
        const string fragment = "<p>Hallo</p>";
        string richFormat = OperatingSystem.IsWindows()
            ? "HTML Format"
            : OperatingSystem.IsMacOS()
                ? "public.html"
                : "text/html";

        using DataTransfer data = HtmlFragment.CreateHtmlFormatClipboardDataObject(fragment);

        data.Formats.Select(format => format.Identifier)
            .Should().Contain(DataFormat.Text.Identifier, richFormat);
        data.TryGetText().Should().Be(fragment);
        DataFormat richDataFormat = data.Formats.Single(format => format.Identifier == richFormat);
        string expectedRichText = OperatingSystem.IsWindows()
            ? HtmlFragment.CreateHtmlFormatClipboardText(fragment)
            : fragment;
        object? rawRichText = data.Items.Single().TryGetRaw(richDataFormat);
        if (OperatingSystem.IsLinux())
        {
            rawRichText.Should().BeEquivalentTo(Encoding.UTF8.GetBytes(expectedRichText));
        }
        else
        {
            rawRichText.Should().Be(expectedRichText);
        }

        if (OperatingSystem.IsWindows())
        {
            HtmlFragment.CreateHtmlFormatClipboardText(fragment).Should().Be(
                "Version:0.9\r\n" +
                "StartHTML:00000097\r\n" +
                "EndHTML:00000177\r\n" +
                "StartFragment:00000131\r\n" +
                "EndFragment:00000143\r\n" +
                "<html><body>\r\n" +
                "<!--StartFragment--><p>Hallo</p><!--EndFragment-->\r\n" +
                "</body></html>");
        }
    }

    [Test]
    public void Html_fragment_should_decode_cf_html_metadata()
    {
        const string fragment = "<p>Hällo</p>";
        string rawClipboardText = HtmlFragment.CreateHtmlFormatClipboardText(fragment);

        HtmlFragment decoded = new(rawClipboardText);

        decoded.Version.Should().Be("0.9");
        decoded.Fragment.Should().Be(fragment);
        decoded.Context.Should().Contain("<!--StartFragment-->" + fragment + "<!--EndFragment-->");
        decoded.SourceUrl.Should().BeNull();
    }

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "readme.txt"), "initial\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return module;
    }
}
