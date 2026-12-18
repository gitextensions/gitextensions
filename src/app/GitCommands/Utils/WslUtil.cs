using System.Text.RegularExpressions;

namespace GitCommands.Utils;

public static partial class WslUtil
{
    [GeneratedRegex(@"\$(?:LOCAL|REMOTE|BASE|MERGED)", RegexOptions.ExplicitCapture)]
    private static partial Regex DiffMergePlaceholderRegex { get; }

    /// <summary>
    ///  Adapts a Windows diff/merge tool command to be run by WSL git:
    ///  The leading drive is mapped to /mnt and the placeholders are converted by wslpath.
    ///  The <paramref name="commandLine"/> is not modified if it has already been adapted
    ///  or if does not contain a Windows executable.
    /// </summary>
    /// <param name="commandLine">The (Windows) command line.</param>
    /// <returns>The command for WSL.</returns>
    public static string AdaptDiffMergeToolCommandToWsl(string commandLine)
        => AdaptDiffMergeToolCommandToWsl(commandLine, commandLine => commandLine.ExtractCommand().DetectExecutable());

    private static string AdaptDiffMergeToolCommandToWsl(string commandLine, Func<string, ExecutableKind> detectExecutable)
    {
        const string wslPathAdaptCommand = "wslpath";
        if (string.IsNullOrEmpty(commandLine)
            || commandLine.Contains(wslPathAdaptCommand)
            || detectExecutable(commandLine) != ExecutableKind.WindowsPe)
        {
            return commandLine;
        }

        // Replace "D:" with "/mnt/d"
        int colonIndex = commandLine.IndexOf(':');
        if (colonIndex == (commandLine[0] is ('"' or '\'') ? 2 : 1))
        {
            int windowsDriveIndex = colonIndex - 1;
            commandLine = $"{commandLine[..windowsDriveIndex]}/mnt/{char.ToLower(commandLine[windowsDriveIndex])}{commandLine[(colonIndex + 1)..]}";
        }

        return DiffMergePlaceholderRegex.Replace(commandLine, @$"$({wslPathAdaptCommand} -aw ""$&"")").ToPosixPath()!;
    }

    /// <summary>
    /// Tells Windows to forward <paramref name="envVarNames"/> to WSL by means of also setting WSLENV
    /// if <paramref name="workingDir"/> is a WSL path.
    /// </summary>
    /// <param name="envVariables">The current set of environment variables to be adapted.</param>
    /// <param name="workingDir">The path of the affected repo in order to check whether it is WSL.</param>
    /// <param name="envVarNames">A list of environment variables to be forwarded to WSL.</param>
    public static void ForwardEnvironmentVariableToWsl(this Dictionary<string, string> envVariables, string workingDir, params string[] envVarNames)
    {
        if (!workingDir.IsWslPath())
        {
            return;
        }

        const string envVarNameWslEnvVarControl = "WSLENV";
        const char separator = ':';
        string wslEnvControlValue = string.Join(separator, envVarNames);
        if (envVariables.Remove(envVarNameWslEnvVarControl, out string? existingWslEnvValue))
        {
            wslEnvControlValue = $"{existingWslEnvValue}{separator}{wslEnvControlValue}";
        }

        envVariables.Add(envVarNameWslEnvVarControl, wslEnvControlValue);
    }

    internal static class TestAccessor
    {
        internal static string AdaptDiffMergeToolCommandToWsl(string commandLine, Func<string, ExecutableKind> detectExecutable)
            => WslUtil.AdaptDiffMergeToolCommandToWsl(commandLine, detectExecutable);
    }
}
