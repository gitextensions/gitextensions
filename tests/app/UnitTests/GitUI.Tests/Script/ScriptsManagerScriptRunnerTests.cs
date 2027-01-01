using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.ScriptsEngine;
using GitUIPluginInterfaces;
using NSubstitute;
using static GitUI.ScriptsEngine.ScriptsManager;

namespace GitUITests.Script;

[SetCulture("en-US")]
[SetUICulture("en-US")]
public class ScriptsManagerScriptRunnerTests
{
    private IGitUICommands _commands = null!;
    private IGitModule _module = null!;
    private IScriptOptionsProvider _scriptOptionsProvider = null!;

    [SetUp]
    public void Setup()
    {
        _module = Substitute.For<IGitModule>();
        _scriptOptionsProvider = Substitute.For<IScriptOptionsProvider>();

        _commands = Substitute.For<IGitUICommands>();
        _commands.Module.Returns(_module);
    }

    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, false)]
    public void Confirm_should_not_remember_declines_or_one_time_approvals(bool approved, bool remember)
    {
        ScriptRunner.TestAccessor session = new();
        ScriptInfo script = new();
        const string target = "custom:one";
        session.Confirm(script, target, () => (approved, remember)).Should().Be(approved);
        session.Confirm(script, target, () => (false, false)).Should().BeFalse();
    }

    [Test]
    public void Confirm_should_remember_only_the_same_script_and_expanded_target_in_one_session()
    {
        ScriptRunner.TestAccessor session = new();
        ScriptInfo script = new() { HotkeyCommandIdentifier = 1 };
        const string target = "custom:one";
        session.Confirm(script, target, () => (true, true)).Should().BeTrue();
        session.Confirm(script, "custom:two", () => (false, false)).Should().BeFalse();
        session.Confirm(new ScriptInfo { HotkeyCommandIdentifier = 2 }, target, () => (false, false)).Should().BeFalse();
        session.RetainUnchanged([new ScriptInfo { HotkeyCommandIdentifier = 1 }]);
        session.Confirm(script, target, () => throw new InvalidOperationException()).Should().BeTrue();
        new ScriptRunner.TestAccessor().Confirm(script, target, () => (false, false)).Should().BeFalse();
    }

    [Test]
    public void Confirm_should_revoke_approval_when_script_changes_even_if_target_is_unchanged()
    {
        ScriptRunner.TestAccessor session = new();
        ScriptInfo script = new() { Arguments = "{UserInput}" };
        const string target = "custom:one";
        session.Confirm(script, target, () => (true, true)).Should().BeTrue();
        script.Arguments = target;
        session.RetainUnchanged([script]);
        session.Confirm(script, target, () => (false, false)).Should().BeFalse();
        script.Arguments = "{UserInput}";
        session.Confirm(script, target, () => (false, false)).Should().BeFalse();
    }

    [TestCase("file:///C:/docs/manual.pdf")]
    [TestCase("custom:open")]
    public void OpenScriptTarget_should_not_open_declined_targets(string target)
    {
        Func<string, bool> confirm = Substitute.For<Func<string, bool>>();
        confirm(target).Returns(false);
        Action<string> open = Substitute.For<Action<string>>();

        ScriptRunner.TestAccessor.OpenScriptTarget(target, string.Empty, confirm, open, open).Should().BeFalse();

        confirm.Received(1)(target);
        open.DidNotReceiveWithAnyArgs()(target);
    }

    [Test]
    public void OpenScriptTarget_should_not_treat_custom_protocols_as_files()
    {
        const string target = "custom:open";
        Action<string> open = Substitute.For<Action<string>>();
        ScriptRunner.TestAccessor.OpenScriptTarget(target, string.Empty, _ => true, open, _ => throw new InvalidOperationException()).Should().BeTrue();
        open.Received(1)(target);
    }

    [TestCase("https://example.org/")]
    [TestCase("mailto:user@example.org")]
    public void OpenScriptTarget_should_open_browser_links_without_prompting(string target)
    {
        Action<string> open = Substitute.For<Action<string>>();
        ScriptRunner.TestAccessor.OpenScriptTarget(target, string.Empty, _ => throw new InvalidOperationException(), open, _ => throw new InvalidOperationException()).Should().BeTrue();
        open.Received(1)(target);
    }

    [Test]
    public void OpenScriptTarget_should_resolve_relative_files_before_approval_and_opening()
    {
        const string fileName = "user guide.txt";
        string first = Path.Join(Path.GetTempPath(), "first");
        string second = Path.Join(Path.GetTempPath(), "second");
        ScriptRunner.TestAccessor session = new();
        ScriptInfo script = new();
        List<string> prompts = [];
        List<string> opened = [];

        Open(first).Should().BeTrue();
        Open(first).Should().BeTrue();
        Open(second).Should().BeFalse();

        string firstFile = Path.Join(first, fileName);
        prompts.Should().Equal(firstFile, Path.Join(second, fileName));
        opened.Should().Equal(firstFile, firstFile);
        return;

        bool Open(string workingDir)
            => ScriptRunner.TestAccessor.OpenScriptTarget(
                target: fileName,
                workingDir: workingDir,
                confirm: target => session.Confirm(script, target, () =>
                {
                    prompts.Add(target);
                    return (workingDir == first, true);
                }),
                openTarget: _ => throw new InvalidOperationException(),
                openFile: opened.Add);
    }

    [Platform(Include = "Win")]
    [TestCase("file:///C:/docs/my%20manual.md", @"C:\docs\my manual.md")]
    [TestCase(@"C:\docs\manual.md", @"C:\docs\manual.md")]
    public void OpenScriptTarget_should_use_file_association_fallback_after_approval(string target, string expectedPath)
    {
        Action<string> openFile = Substitute.For<Action<string>>();
        ScriptRunner.TestAccessor.OpenScriptTarget(target, string.Empty, _ => true, _ => throw new InvalidOperationException(), openFile).Should().BeTrue();
        openFile.Received(1)(expectedPath);
    }

    // Regression test for https://github.com/gitextensions/gitextensions/issues/11892
    [Test]
    public void Parse_should_not_fail_if_arguments_null()
    {
        (string? arguments, bool abort, bool cancel) result = ScriptRunner.ParseUserInputs("script_name", arguments: null, _commands,
            owner: null!, scriptOptionsProvider: _scriptOptionsProvider);

        result.abort.Should().Be(false);
        result.cancel.Should().Be(false);
        result.arguments.Should().BeNull();
    }

    [Test]
    public void Parse_should_parse_distincts_userInput()
    {
        _commands.GetService<ISimplePromptCreator>().Returns(new SimplePromptCreatorForTest(("input label1", "value", "foo1"), ("input label2", "value2", "bar1"), (null!, string.Empty, "foo2")));
        (string? arguments, bool abort, bool cancel) result = ScriptRunner.ParseUserInputs("script_name", "{UserInput:input label1=value}_{{UserInput:input label2=value2}}_{UserInput}_{{UserInput}}", _commands,
            owner: null!, scriptOptionsProvider: _scriptOptionsProvider);

        result.abort.Should().Be(false);
        result.cancel.Should().Be(false);
        result.arguments.Should().Be(@"foo1_""bar1""_foo2_""foo2""");
    }

    [Test]
    public void Parse_should_parse_customized_userInput_without_default_value_specified()
    {
        _commands.GetService<ISimplePromptCreator>().Returns(new SimplePromptCreatorForTest(("input label1", string.Empty, "foo1")));
        (string? arguments, bool abort, bool cancel) result = ScriptRunner.ParseUserInputs("script_name", "{UserInput:input label1}", _commands,
            owner: null!, scriptOptionsProvider: _scriptOptionsProvider);

        result.abort.Should().Be(false);
        result.cancel.Should().Be(false);
        result.arguments.Should().Be(@"foo1");
    }

    [Test]
    public void Parse_should_parse_customized_userInputs_and_replace_all_with_same_label()
    {
        _commands.GetService<ISimplePromptCreator>().Returns(new SimplePromptCreatorForTest(("input label1", "value", "foo1")));
        (string? arguments, bool abort, bool cancel) result = ScriptRunner.ParseUserInputs("script_name", "{UserInput:input label1=value}_{UserInput:input label1}_{{UserInput:input label1}}", _commands,
            owner: null!, scriptOptionsProvider: _scriptOptionsProvider);

        result.abort.Should().Be(false);
        result.cancel.Should().Be(false);
        result.arguments.Should().Be(@"foo1_foo1_""foo1""");
    }

    [Test]
    public void Parse_should_parse_userInput_with_default_value_as_expression_containing_arguments_inside()
    {
        _module.GetRevision(default, Arg.Any<bool>(), Arg.Any<bool>()).Returns(new GitRevision(ObjectId.Parse("79b9792ca4db3d01d7c0f2cd95419dd53665ec41")));
        _commands.GetService<ISimplePromptCreator>().Returns(new SimplePromptCreatorForTest(("input label1", "file_79b9792ca4db3d01d7c0f2cd95419dd53665ec41.bak", "file_foo.bak")));
        (string? arguments, bool abort, bool cancel) result = ScriptRunner.ParseUserInputs("script_name", "{UserInput:input label1=file_{HEAD}.bak}", _commands,
            owner: null!, scriptOptionsProvider: _scriptOptionsProvider);

        result.abort.Should().Be(false);
        result.cancel.Should().Be(false);
        result.arguments.Should().Be(@"file_foo.bak");
    }

    private class SimplePromptCreatorForTest : ISimplePromptCreator
    {
        private readonly (string label, string defaultValue, string returnedValue)[] _values;
        private int _indexOfNextFakeValueReturned = 0;

        public SimplePromptCreatorForTest(params (string title, string defaultValue, string returnedValue)[] values)
        {
            _values = values;
        }

        public IUserInputPrompt Create(string? title, string? label, string? defaultValue)
        {
            if (_indexOfNextFakeValueReturned >= _values.Length)
            {
                throw new ArgumentException($"SimplePrompt expected to be called only {_values.Length} time(s): Test badly configured? Or implementation bug?!?");
            }

            (string label, string defaultValue, string returnedValue) value = _values[_indexOfNextFakeValueReturned];
            _indexOfNextFakeValueReturned++;

            label.Should().Be(value.label);
            defaultValue.Should().Be(value.defaultValue);

            return new UserInputForTest(value.returnedValue);
        }
    }

    private class UserInputForTest : IUserInputPrompt
    {
        private readonly string _returnValue;

        public string UserInput => _returnValue;

        public UserInputForTest(string returnValue)
        {
            _returnValue = returnValue;
        }

        public void Dispose()
        {
        }

        public DialogResult ShowDialog(IWin32Window owner) => DialogResult.OK;
    }

    [Test]
    public void Parse_should_parse_userFiles()
    {
        _commands.GetService<IFilePromptCreator>().Returns(new FilePromptCreatorForTest(@"C:\a_file_path\file.txt"));
        (string? arguments, bool abort, bool cancel) result = ScriptRunner.ParseUserInputs("script_name", "unquoted path:{UserFiles} - quoted path:{{UserFiles}}", _commands,
            owner: null!, scriptOptionsProvider: _scriptOptionsProvider);

        result.abort.Should().Be(false);
        result.cancel.Should().Be(false);
        result.arguments.Should().Be(@"unquoted path:C:\a_file_path\file.txt - quoted path:""C:\a_file_path\file.txt""");
    }

    private class FilePromptCreatorForTest : IFilePromptCreator
    {
        public string _returnValue;

        public FilePromptCreatorForTest(string returnValue)
        {
            _returnValue = returnValue;
        }

        public IUserInputPrompt Create() => new UserInputForTest(_returnValue);
    }
}
