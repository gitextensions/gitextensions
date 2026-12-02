using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class GitTestIsolationTests
{
    [Test]
    public void Git_should_resolve_noninteractive_editors_even_with_an_editor_in_the_fixture_config()
    {
        using GitModuleTestHelper repository = new();
        GitModule module = repository.Module;
        module.SetSetting("core.editor", "fixture-editor-must-not-run");
        module.SetSetting("sequence.editor", "fixture-sequence-editor-must-not-run");

        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        module.GitExecutable.GetOutput("var GIT_SEQUENCE_EDITOR").Trim().Should().Be("true");
    }

    [Test]
    public void Git_should_use_the_test_config_without_inheriting_owner_tools_or_credentials()
    {
        using GitModuleTestHelper repository = new();
        GitModule module = repository.Module;

        module.GitExecutable.GetOutput("config --global --get core.editor").Trim().Should().Be("true");
        module.GitExecutable.GetOutput("config --get diff.guitool").Trim().Should().Be("gitextensions-tests");
        module.GitExecutable.GetOutput("config --get merge.guitool").Trim().Should().Be("gitextensions-tests");
        ExecutionResult credentialHelper = module.GitExecutable.Execute("config --get-all credential.helper", throwOnErrorExit: false);
        credentialHelper.ExitCode.Should().Be(1);
        credentialHelper.StandardOutput.Should().BeEmpty();
        Environment.GetEnvironmentVariable("GIT_CONFIG_NOSYSTEM").Should().Be("1");
        Environment.GetEnvironmentVariable("GIT_TERMINAL_PROMPT").Should().Be("0");
    }

    [Test]
    public void Git_should_finish_collecting_stderr_before_reporting_a_fast_failure()
    {
        using GitModuleTestHelper repository = new();
        const string missingDirectory = "stderr-fixture-missing";
        Action runGit = () => repository.Module.GitExecutable.GetOutput($"-C {missingDirectory} status");

        for (int attempt = 0; attempt < 16; attempt++)
        {
            ExternalOperationException failure = runGit.Should().Throw<ExternalOperationException>().Which;
            failure.ExitCode.Should().Be(128);
            failure.Message.Should().Contain(missingDirectory);
        }
    }
}
