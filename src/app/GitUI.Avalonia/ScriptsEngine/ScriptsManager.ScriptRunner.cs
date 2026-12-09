using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Platform;
using GitExtUtils;
using GitUI.HelperDialogs;

namespace GitUI.ScriptsEngine;

partial class ScriptsManager
{
    /// <summary>Runs scripts.</summary>
    internal static partial class ScriptRunner
    {
        private const string PluginPrefix = "plugin:";
        private const string NavigateToPrefix = "navigateTo:";
        private const string userInput = "UserInput";
        private const string userFiles = "UserFiles";

        // Regex that ensure that in the default value, there is the same number of '{' than '}' to find the right end of the default value expression.
        [GeneratedRegex(@"\{UserInput:(?<label>[^}=]+)(=(?<defaultValue>[^{}]*(({[^{}]+})+[^{}]*)*))?\}", RegexOptions.ExplicitCapture)]
        private static partial Regex UserInputRegex { get; }

        [GeneratedRegex(@"\{plugin.(?<name>.+)\}", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
        private static partial Regex PluginRegex { get; }

        public static bool RunScript(ScriptInfo script, IWin32Window owner, IGitUICommands commands, IScriptOptionsProvider scriptOptionsProvider)
        {
            try
            {
                return RunScriptInternal(script, owner, commands, scriptOptionsProvider);
            }
            catch (ExternalOperationException ex) when (ex is not UserExternalOperationException)
            {
                throw new UserExternalOperationException($"{TranslatedStrings.ScriptErrorFailedToExecute}: '{script.GetDisplayName()}'", ex);
            }
        }

        internal static (string? arguments, bool abort, bool cancel) ParseUserInputs(
            string scriptName,
            string? arguments,
            IGitUICommands uiCommands,
            IWin32Window owner,
            IScriptOptionsProvider scriptOptionsProvider)
            => ParseUserInputs(scriptName, arguments, uiCommands, owner, scriptOptionsProvider, static () => true);

        // A native input sequence can stop between prompts when its view changes repositories.
        private static (string? arguments, bool abort, bool cancel) ParseUserInputs(
            string scriptName,
            string? arguments,
            IGitUICommands uiCommands,
            IWin32Window owner,
            IScriptOptionsProvider scriptOptionsProvider,
            Func<bool> isCurrent)
        {
            if (arguments is null)
            {
                return (arguments: null, abort: false, cancel: false);
            }

            string userInputCaption = string.Format(TranslatedStrings.ScriptUserInputCaption, scriptName);

            // Specific handling of "UserInput" because the value entered should replace only "UserInput" with same label
            Match match;
            while ((match = UserInputRegex.Match(arguments)).Success)
            {
                Group defaultValueMatch = match.Groups["defaultValue"];
                (string? arguments, bool abort) defaultValue = defaultValueMatch is null
                    ? (string.Empty, false)
                    : ScriptOptionsParser.Parse(defaultValueMatch.Value ?? string.Empty, uiCommands, owner, scriptOptionsProvider);

                if (!isCurrent())
                {
                    return (arguments: null, abort: false, cancel: false);
                }

                if (defaultValue.abort)
                {
                    return (arguments: null, abort: true, cancel: false);
                }

                string label = match.Groups["label"].Value;
                using IUserInputPrompt prompt = uiCommands.GetRequiredService<ISimplePromptCreator>()
                    .Create(userInputCaption, label, defaultValue.arguments);
                DialogResult result = prompt.ShowDialog(owner);
                if (!isCurrent())
                {
                    return (arguments: null, abort: false, cancel: false);
                }

                if (result != DialogResult.OK)
                {
                    return (arguments: null, abort: false, cancel: true);
                }

                arguments = ScriptOptionsParser.ReplaceOption($"UserInput:{label}", arguments, [prompt.UserInput]);
                arguments = ScriptOptionsParser.ReplaceOption(match.Value[1..^1], arguments, [prompt.UserInput]);
            }

            if (ScriptOptionsParser.Contains(arguments, userInput))
            {
                using IUserInputPrompt prompt = uiCommands.GetRequiredService<ISimplePromptCreator>()
                    .Create(userInputCaption, label: null, defaultValue: string.Empty);
                DialogResult result = prompt.ShowDialog(owner);
                if (!isCurrent())
                {
                    return (arguments: null, abort: false, cancel: false);
                }

                if (result != DialogResult.OK)
                {
                    return (arguments: null, abort: false, cancel: true);
                }

                arguments = ScriptOptionsParser.ReplaceOption(userInput, arguments, [prompt.UserInput]);
            }

            if (ScriptOptionsParser.Contains(arguments, userFiles))
            {
                using IUserInputPrompt prompt = uiCommands.GetRequiredService<IFilePromptCreator>().Create();
                DialogResult result = prompt.ShowDialog(owner);
                if (!isCurrent())
                {
                    return (arguments: null, abort: false, cancel: false);
                }

                if (result != DialogResult.OK)
                {
                    return (arguments: null, abort: false, cancel: true);
                }

                arguments = ScriptOptionsParser.ReplaceOption(userFiles, arguments, [prompt.UserInput]);
            }

            return (arguments, abort: false, cancel: false);
        }

        private static bool RunScriptInternal(
            ScriptInfo script,
            IWin32Window owner,
            IGitUICommands uiCommands,
            IScriptOptionsProvider scriptOptionsProvider)
        {
            if (string.IsNullOrEmpty(script.Command))
            {
                return false;
            }

            IGitModule module = uiCommands.Module;
            IBrowseRepo? browse = uiCommands.BrowseRepo;
            Visual? initiatingView = owner as Visual;
            TopLevel? root = TopLevel.GetTopLevel(initiatingView);
            string? arguments = script.Arguments;
            if (!string.IsNullOrEmpty(arguments) && browse is null)
            {
                string? selectedRevisionOption = ScriptOptionsParser.Options.FirstOrDefault(
                    option => ScriptOptionsParser.DependsOnSelectedRevision(option)
                              && ScriptOptionsParser.Contains(arguments, option));
                if (selectedRevisionOption is not null)
                {
                    throw new UserExternalOperationException(
                        $"{TranslatedStrings.ScriptText}: '{script.GetDisplayName()}'{Environment.NewLine}'{selectedRevisionOption}' {TranslatedStrings.ScriptErrorOptionWithoutRevisionGridText}",
                        new ExternalOperationException(script.Command, arguments, module.WorkingDir));
                }
            }

            if (script.AskConfirmation
                && MessageBoxes.Show(
                    owner,
                    $"{TranslatedStrings.ScriptConfirmExecute}: '{script.GetDisplayName()}'?",
                    TranslatedStrings.ScriptText,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return false;
            }

            string originalCommand = script.Command;
            (arguments, bool abort, bool cancelled) = ParseUserInputs(
                script.GetDisplayName() ?? "<_nameless_script_>",
                script.Arguments,
                uiCommands,
                owner,
                scriptOptionsProvider,
                IsCurrent);

            if (!IsCurrent())
            {
                return false;
            }

            if (cancelled)
            {
                MessageBoxes.Show(owner, TranslatedStrings.ScriptUserCanceledRun, script.GetDisplayName(), MessageBoxButtons.OK);
                return false;
            }

            (string? argument, abort) = abort
                ? (null, true)
                : ScriptOptionsParser.Parse(arguments, uiCommands, owner, scriptOptionsProvider);
            if (!IsCurrent())
            {
                return false;
            }

            if (abort)
            {
                throw new UserExternalOperationException(
                    $"{TranslatedStrings.ScriptText}: '{script.GetDisplayName()}'{Environment.NewLine}{TranslatedStrings.ScriptErrorOptionWithoutRevisionText}",
                    new ExternalOperationException(script.Command, arguments, module.WorkingDir));
            }

            if (originalCommand.Equals("{openurl}", StringComparison.CurrentCultureIgnoreCase))
            {
                OsShellUtil.OpenUrlInDefaultBrowser(argument);

                return true;
            }

            string command = ExpandCommandVariables(OverrideCommandWhenNecessary(originalCommand), module);

            // A DLL launch uses dotnet as the executable and needs the entry assembly before the script arguments.
            if (IsGitExtensionsCommand(originalCommand)
                && string.Equals(Path.GetFileNameWithoutExtension(command), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                string? entry = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrEmpty(entry))
                {
                    throw new ExternalOperationException(originalCommand, string.Empty, AppContext.BaseDirectory);
                }

                argument = string.IsNullOrEmpty(argument) ? entry.Quote() : $"{entry.Quote()} {argument}";
            }

            if (script.IsPowerShell)
            {
                PowerShellHelper.RunPowerShell(command, argument, module.WorkingDir, script.RunInBackground);

                // 'RunPowerShell' always runs the script detached (yet).
                // Hence currently, it does not make sense to trigger the 'RepoChangedNotifier' if '!scriptInfo.RunInBackground'.
                return true;
            }

            if (command.StartsWith(PluginPrefix))
            {
                command = command.Replace(PluginPrefix, string.Empty);

                lock (PluginRegistry.Plugins)
                {
                    foreach (IGitPlugin plugin in PluginRegistry.Plugins)
                    {
                        if (string.Equals(plugin.Name, command, StringComparison.CurrentCultureIgnoreCase))
                        {
                            GitUIEventArgs eventArgs = new(owner, uiCommands);
                            if (plugin.Execute(eventArgs) && IsCurrent())
                            {
                                uiCommands.RepoChangedNotifier.Notify();
                            }

                            // A plugin can close the initiating window before the caller resumes.
                            return root is null || IsCurrent();
                        }
                    }
                }

                return false;
            }

            if (command.StartsWith(NavigateToPrefix))
            {
                if (browse is null)
                {
                    return false;
                }

                command = command.Replace(NavigateToPrefix, string.Empty);
                if (!string.IsNullOrEmpty(command))
                {
                    ExecutionResult result = new Executable(command, module.WorkingDir).Execute(argument);
                    string? revisionRef = result.StandardOutput.Split('\n').FirstOrDefault();
                    if (revisionRef is not null && IsCurrent())
                    {
                        browse.GoToRef(revisionRef, true);
                    }
                }

                return true;
            }

            if (!script.RunInBackground)
            {
                bool success = FormProcess.ShowDialog(owner, uiCommands, argument, module.WorkingDir, null, true, process: command);
                if (!success)
                {
                    return false;
                }

                if (IsCurrent())
                {
                    uiCommands.RepoChangedNotifier.Notify();
                }

                // Close all can arrive while the script runs in the process dialog.
                return root is null || IsCurrent();
            }
            else
            {
                // It is totally valid to have a command without an argument, e.g.:
                //    Command  : myscript.cmd
                //    Arguments: <blank>
                new Executable(command, module.WorkingDir).Start(argument ?? string.Empty);
            }

            return true;

            // Native file prompts yield, and plugins or repository subscribers can replace the owner.
            bool IsCurrent()
            {
                if (!ReferenceEquals(module, uiCommands.Module) || !ReferenceEquals(browse, uiCommands.BrowseRepo)
                    || (root is not null && (initiatingView is not { IsEffectivelyVisible: true }
                        || !ReferenceEquals(root, TopLevel.GetTopLevel(initiatingView)))))
                {
                    return false;
                }

                return owner switch
                {
                    GitModuleControl control when control.TryGetUICommandsDirect(out IGitUICommands? current) => ReferenceEquals(uiCommands, current),
                    GitModuleForm form when form.TryGetUICommands(out IGitUICommands? current) => ReferenceEquals(uiCommands, current),
                    _ => true,
                };
            }
        }

        private static string ExpandCommandVariables(string originalCommand, IGitModule module)
            => originalCommand.Replace("{WorkingDir}", module.WorkingDir);

        private static string OverrideCommandWhenNecessary(string originalCommand)
        {
            // Make sure we are able to run git, even if git is not in the path
            if (originalCommand.Equals("git", StringComparison.CurrentCultureIgnoreCase)
                || originalCommand.Equals("{git}", StringComparison.CurrentCultureIgnoreCase))
            {
                return AppSettings.GitCommand;
            }

            if (IsGitExtensionsCommand(originalCommand))
            {
                // The shared executable-path guard expects a Windows application name.
                return AppPlatform.IsWindows
                    ? AppSettings.GetGitExtensionsFullPath()
                    : Environment.ProcessPath ?? throw new ExternalOperationException(originalCommand, string.Empty, AppContext.BaseDirectory);
            }

            // Prefix should be {plugin:pluginname},{plugin=pluginname}
            Match match = PluginRegex.Match(originalCommand);
            return match.Success && match.Groups.Count > 1
                ? $"{PluginPrefix}{match.Groups["name"].Value.ToLower()}"
                : originalCommand;
        }

        // Use the original command names for both native executable and managed entry point launches.
        private static bool IsGitExtensionsCommand(string originalCommand)
            => originalCommand.Equals("gitextensions", StringComparison.CurrentCultureIgnoreCase)
                || originalCommand.Equals("{gitextensions}", StringComparison.CurrentCultureIgnoreCase)
                || originalCommand.Equals("gitex", StringComparison.CurrentCultureIgnoreCase)
                || originalCommand.Equals("{gitex}", StringComparison.CurrentCultureIgnoreCase);
    }
}
