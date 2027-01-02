using System.Diagnostics;
using System.Text;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using GitUI.ScriptsEngine;
using NSubstitute;

namespace GitUITests.Script;

public class PowerShellHelperTests
{
    private const string OutputMarker = "--8<--";

    private static readonly string[] _literalValues =
    [
        "dir with spaces\\file.txt",
        "a\"b",
        "a\\\"b",
        "it's",
        "it’s",
        "$env:PATH",
        "$(Write-Output injected)",
        "a;b",
        "-NoExit",
        "trailing backslash\\",
        "trailing backslashes\\\\",
    ];

    [TestCase(false, "-ExecutionPolicy Unrestricted -EncodedCommand ")]
    [TestCase(true, "-NoExit -ExecutionPolicy Unrestricted -EncodedCommand ")]
    public void GetArguments_should_pass_the_script_encoded(bool noExit, string expectedPrefix)
    {
        string arguments = PowerShellHelper.GetArguments("Write-Output", "'a b'", noExit);

        arguments.Should().StartWith(expectedPrefix);
        Encoding.Unicode.GetString(Convert.FromBase64String(arguments[expectedPrefix.Length..])).Should().Be("Write-Output 'a b'");
    }

    [TestCase("plain", "'plain'")]
    [TestCase("dir with spaces\\file.txt", "'dir with spaces\\file.txt'")]
    [TestCase("a\"b", "'a\"b'")]
    [TestCase("it's", "'it''s'")]
    [TestCase("it’s", "'it’’s'")]
    [TestCase("$env:PATH", "'$env:PATH'")]
    [TestCase("trailing backslash\\", "'trailing backslash\\'")]
    [TestCase("", "''")]
    public void ReplaceOption_should_quote_for_PowerShell(string value, string expected)
    {
        ScriptOptionsParser.ReplaceOption("WorkingDir", "{{WorkingDir}}", [value], forPowerShell: true).Should().Be(expected);
    }

    [Test]
    public void ReplaceOption_should_not_quote_unquoted_option_for_PowerShell()
    {
        ScriptOptionsParser.ReplaceOption("WorkingDir", "{WorkingDir}", ["a b"], forPowerShell: true).Should().Be("a b");
    }

    [Test]
    public void ReplaceOption_should_keep_backslash_of_raw_value_for_PowerShell()
    {
        // built-in options such as sSubject supply raw values, which must not be decoded
        ScriptOptionsParser.ReplaceOption("sSubject", "{{sSubject}}", ["a\\\"b"], forPowerShell: true).Should().Be("'a\\\"b'");
    }

    [Test]
    public void ReplaceOption_should_split_command_line_value_for_PowerShell()
    {
        // as returned by FormFilePrompt for {{UserFiles}}
        ScriptOptionsParser.ReplaceOption("UserFiles", "{{UserFiles}}", ["\"C:\\a b\\x.txt\" \"C:\\c.txt\""], forPowerShell: true, isCommandLine: true)
            .Should().Be("'C:\\a b\\x.txt' 'C:\\c.txt'");
    }

    [Test]
    public void ReplaceOption_should_unescape_escaped_value_for_PowerShell()
    {
        // as returned by ScriptOptionsProvider for {SelectedRelativePaths}
        ScriptOptionsParser.ReplaceOption("SelectedRelativePaths", "{{SelectedRelativePaths}}", ["a\\\"b", "c\\\\\\\"d"], forPowerShell: true, preEscaped: true)
            .Should().Be("'a\"b' 'c\\\"d'");
    }

    [TestCaseSource(nameof(_literalValues))]
    public async Task PowerShell_should_receive_SelectedRelativePaths_literally(string path)
    {
        ScriptOptionsProvider scriptOptionsProvider = new(getSelectedRelativePaths: () => [path], getCurrentLineNumber: () => null, getCurrentColumnNumber: () => null);

        (await RunWriteOutputAsync("{{SelectedRelativePaths}}", Substitute.For<IGitModule>(), scriptOptionsProvider)).Should().Equal(path);
    }

    [Test]
    public async Task PowerShell_should_receive_multiple_SelectedRelativePaths_literally()
    {
        string[] paths = ["dir with spaces\\file.txt", "a\"b", "it's"];
        ScriptOptionsProvider scriptOptionsProvider = new(getSelectedRelativePaths: () => paths, getCurrentLineNumber: () => null, getCurrentColumnNumber: () => null);

        (await RunWriteOutputAsync("{{SelectedRelativePaths}}", Substitute.For<IGitModule>(), scriptOptionsProvider)).Should().Equal(paths);
    }

    [TestCaseSource(nameof(_literalValues))]
    public async Task PowerShell_should_receive_WorkingDir_literally(string workingDir)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(workingDir);

        (await RunWriteOutputAsync("{{WorkingDir}}", module, ScriptOptionsProviderBase.Default)).Should().Equal(workingDir);
    }

    /// <summary>
    ///  Expands <paramref name="scriptArguments"/> like ScriptRunner does for a PowerShell script with command <c>Write-Output</c>,
    ///  runs powershell.exe with the arguments built by <see cref="PowerShellHelper.GetArguments"/> and returns the output lines.
    /// </summary>
    private static async Task<string[]> RunWriteOutputAsync(string scriptArguments, IGitModule module, IScriptOptionsProvider scriptOptionsProvider)
    {
        string powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powerShell))
        {
            Assert.Ignore("powershell.exe is not available.");
        }

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        (string? argument, bool abort) = ScriptOptionsParser.Parse(scriptArguments, commands, owner: null!, scriptOptionsProvider, forPowerShell: true);
        abort.Should().BeFalse();

        // Make the output independent of the console code page and of the output of a user profile
        const string command = $"[Console]::OutputEncoding = [Text.Encoding]::UTF8; Write-Output '{OutputMarker}'; Write-Output";
        string arguments = PowerShellHelper.GetArguments(command, argument, noExit: false);

        ProcessStartInfo startInfo = new(powerShell, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
#pragma warning disable RS0030 // The test launches powershell.exe from its full path to check how it splits the arguments.
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("powershell.exe did not start.");
#pragma warning restore RS0030
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        Task<string> standardOutputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> standardErrorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(standardOutputTask, standardErrorTask, process.WaitForExitAsync(timeout.Token));
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("powershell.exe did not finish within 60 seconds.");
        }

        string standardOutput = await standardOutputTask;

        // With redirected output, powershell.exe may serialize progress records as CLIXML to stderr; only error records matter
        string errors = await standardErrorTask;
        errors.Should().NotContain("S=\"Error\"");
        process.ExitCode.Should().Be(0, errors);

        string[] lines = standardOutput.TrimEnd('\r', '\n').Split(Environment.NewLine);
        int markerIndex = Array.IndexOf(lines, OutputMarker);
        markerIndex.Should().BeGreaterThanOrEqualTo(0, standardOutput);
        return lines[(markerIndex + 1)..];
    }
}
