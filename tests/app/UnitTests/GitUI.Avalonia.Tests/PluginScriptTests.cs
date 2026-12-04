using System.Reflection;
using Avalonia.Headless.NUnit;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitUI;
using GitUI.ScriptsEngine;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[NonParallelizable]
public class PluginScriptTests
{
    [Test]
    public void Default_script_options_should_keep_registered_options_with_a_provider_without_metadata_loaded()
    {
        _ = Substitute.For<IScriptOptionsProvider>();

        ScriptOptionsProviderBase.Default.Options.Should().Contain("SelectedRelativePaths", "LineNumber", "ColumnNumber");
        ScriptOptionsProviderBase.Default.GetValues("SelectedRelativePaths").Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Plugin_script_should_execute_loaded_plugin_and_notify_its_current_repository(bool switchDuringPlugin)
    {
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        plugin.Name.Returns("Portable Plugin");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        plugin.Execute(Arg.Any<GitUIEventArgs>()).Returns(_ =>
        {
            if (switchDuringPlugin)
            {
                commands.Module.Returns(Substitute.For<IGitModule>());
            }

            return true;
        });
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        commands.RepoChangedNotifier.Returns(notifier);
        ScriptInfo script = new()
        {
            Name = "Run portable plugin",
            Command = "{plugin:portable plugin}",
        };

        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Add(plugin);
        }

        try
        {
            bool result = ScriptsManager.ScriptRunner.RunScript(
                script,
                owner: null!,
                commands,
                Substitute.For<IScriptOptionsProvider>());

            result.Should().BeTrue();
            plugin.Received(1).Execute(Arg.Is<GitUIEventArgs>(args => args.GitUICommands == commands));
            notifier.Received(switchDuringPlugin ? 0 : 1).Notify();
        }
        finally
        {
            lock (PluginRegistry.Plugins)
            {
                PluginRegistry.Plugins.Remove(plugin);
            }
        }
    }

    [AvaloniaTest]
    public void Plugin_script_should_cancel_the_operation_when_the_plugin_closes_its_owner()
    {
        using InitializedTestForm owner = new();
        owner.Show();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        commands.RepoChangedNotifier.Returns(notifier);
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        plugin.Name.Returns("Closing Plugin");
        plugin.Execute(Arg.Any<GitUIEventArgs>()).Returns(_ =>
        {
            owner.Close();
            return true;
        });
        ScriptInfo script = new() { Name = "Run closing plugin", Command = "{plugin:closing plugin}" };

        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Add(plugin);
        }

        try
        {
            ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeFalse();
            plugin.Received(1).Execute(Arg.Is<GitUIEventArgs>(args => args.GitUICommands == commands));
            notifier.DidNotReceive().Notify();
            owner.IsVisible.Should().BeFalse();
        }
        finally
        {
            lock (PluginRegistry.Plugins)
            {
                PluginRegistry.Plugins.Remove(plugin);
            }
        }
    }

    [TestCase("confirmation", false, true)]
    [TestCase("confirmation", true, true)]
    [TestCase("confirmation", false, false)]
    [TestCase("labelled", false, true)]
    [TestCase("labelled", true, true)]
    [TestCase("plain", false, false)]
    [TestCase("files", false, true)]
    [TestCase("files", true, true)]
    public void Plugin_script_should_require_input_approval_from_the_opening_repository(string promptKind, bool switchRepository, bool approve)
    {
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        plugin.Name.Returns("Prompt Plugin");
        plugin.Execute(Arg.Any<GitUIEventArgs>()).Returns(true);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        WinFormsShims.IWin32Window owner = Substitute.For<WinFormsShims.IWin32Window>();
        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        commands.RepoChangedNotifier.Returns(notifier);
        ScriptInfo script = new()
        {
            Name = "Run prompt plugin",
            Command = "{plugin:prompt plugin}",
            AskConfirmation = promptKind == "confirmation",
            Arguments = promptKind switch
            {
                "labelled" => "{UserInput:label} {UserInput:next}",
                "plain" => "{UserInput}",
                "files" => "{UserFiles}",
                _ => string.Empty,
            },
        };

        WinFormsShims.IMessageBoxHost dialogHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        dialogHost.Show(owner, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Question, Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(_ => CompletePrompt(WinFormsShims.DialogResult.Yes, WinFormsShims.DialogResult.Cancel));
        IUserInputPrompt prompt = Substitute.For<IUserInputPrompt>();
        prompt.UserInput.Returns("value");
        prompt.ShowDialog(owner).Returns(_ => CompletePrompt(WinFormsShims.DialogResult.OK, WinFormsShims.DialogResult.None));
        PromptCreator promptCreator = new(prompt);
        commands.GetService(typeof(ISimplePromptCreator)).Returns(promptCreator);
        commands.GetService(typeof(IFilePromptCreator)).Returns(promptCreator);
        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Add(plugin);
        }

        WinFormsShims.ShimHost.MessageBoxHost = dialogHost;
        try
        {
            bool result = ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default);
            bool expected = approve && !switchRepository;
            result.Should().Be(expected);
            plugin.Received(expected ? 1 : 0).Execute(Arg.Any<GitUIEventArgs>());
            notifier.Received(expected ? 1 : 0).Notify();
            int inputCount = promptKind switch
            {
                "confirmation" => 0,
                "labelled" when !switchRepository => 2,
                _ => 1,
            };
            prompt.Received(inputCount).ShowDialog(owner);
        }
        finally
        {
            hostField.SetValue(null, previousHost);
            lock (PluginRegistry.Plugins)
            {
                PluginRegistry.Plugins.Remove(plugin);
            }
        }

        WinFormsShims.DialogResult CompletePrompt(WinFormsShims.DialogResult accepted, WinFormsShims.DialogResult dismissed)
        {
            if (switchRepository)
            {
                commands.Module.Returns(Substitute.For<IGitModule>());
            }

            return approve ? accepted : dismissed;
        }
    }

    private sealed class PromptCreator(IUserInputPrompt prompt) : ISimplePromptCreator, IFilePromptCreator
    {
        public IUserInputPrompt Create(string? title, string? label, string? defaultValue) => prompt;

        public IUserInputPrompt Create() => prompt;
    }
}
