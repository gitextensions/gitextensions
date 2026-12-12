using System.Collections;
using System.Globalization;
using System.Reflection;
using GitCommands;
using GitCommands.Utils;
using GitExtensions.Platform.Credentials;

namespace GitExtensions.Platform.Git;

/// <summary>
///  Builds the Git configuration overrides inherited by Git processes from the application.
/// </summary>
public static class GitProcessEnvironment
{
    internal const string PresetEditor = "GIT_EDITOR";
    internal const string VisualEditor = "VISUAL";
    internal const string AmbientEditor = "EDITOR";

    private const string ConfigCount = "GIT_CONFIG_COUNT";
    private static readonly Lock _sync = new();
    private static Dictionary<string, string?>? _savedOverrides;

    /// <summary>
    ///  Marks the index of the application's first credential configuration override.
    /// </summary>
    public const string CredentialConfigStart = "GITEXTENSIONS_CREDENTIAL_CONFIG_START";

    /// <summary>
    ///  Suppresses keyring unlocking when set to zero on an unattended Git process.
    /// </summary>
    public const string MayUnlockKeyring = "GITEXTENSIONS_KEYRING_MAY_UNLOCK";

    /// <summary>
    ///  Appends the two entries needed to replace Git's credential helpers when the system keyring is selected.
    /// </summary>
    /// <returns>The variables to set, or an empty dictionary for the platform default.</returns>
    public static IReadOnlyDictionary<string, string> BuildCredentialOverrides(
        bool useBuiltInStorage, string? originalCount, string? processPath, string? entryAssembly, string? appImage)
    {
        Dictionary<string, string> overrides = new(StringComparer.Ordinal);
        if (!AppPlatform.IsLinux || AppPlatform.IsFlatpak || !useBuiltInStorage)
        {
            return overrides;
        }

        string? command = BuildHelperCommand(processPath, entryAssembly, appImage);
        int start = 0;
        if (command is null || (originalCount is not null && !int.TryParse(originalCount, NumberStyles.None, CultureInfo.InvariantCulture, out start))
            || start > int.MaxValue - 2)
        {
            return overrides;
        }

        string first = start.ToString(CultureInfo.InvariantCulture);
        string second = (start + 1).ToString(CultureInfo.InvariantCulture);
        overrides.Add(CredentialConfigStart, first);
        overrides.Add($"GIT_CONFIG_KEY_{first}", "credential.helper");
        overrides.Add($"GIT_CONFIG_VALUE_{first}", string.Empty);
        overrides.Add($"GIT_CONFIG_KEY_{second}", "credential.helper");
        overrides.Add($"GIT_CONFIG_VALUE_{second}", command);
        overrides.Add(ConfigCount, (start + 2).ToString(CultureInfo.InvariantCulture));
        return overrides;
    }

    /// <summary>
    ///  Applies the Linux credential preference to Git processes started by the application.
    /// </summary>
    public static void ApplyCredentialSettings(bool useBuiltInStorage)
    {
        if (!AppPlatform.IsLinux || Assembly.GetEntryAssembly()?.GetName().Name != "GitExtensions.Avalonia")
        {
            return;
        }

        ApplyCredentialSettingsCore(useBuiltInStorage);
    }

    private static void ApplyCredentialSettingsCore(bool useBuiltInStorage)
    {
        lock (_sync)
        {
            if (_savedOverrides is not null)
            {
                RestoreOverrides(_savedOverrides);
                _savedOverrides = null;
            }

            IReadOnlyDictionary<string, string> overrides = BuildCredentialOverrides(useBuiltInStorage,
                Environment.GetEnvironmentVariable(ConfigCount), Environment.ProcessPath, Assembly.GetEntryAssembly()?.Location,
                Environment.GetEnvironmentVariable("APPIMAGE"));
            if (overrides.Count == 0)
            {
                return;
            }

            _savedOverrides = overrides.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
            foreach ((string name, string value) in overrides)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    /// <summary>
    ///  Restores the user's credential configuration for a separate terminal session.
    /// </summary>
    public static void RestoreTerminalEnvironment(IDictionary<string, string?> environment)
    {
        lock (_sync)
        {
            if (_savedOverrides is not null)
            {
                foreach ((string name, string? value) in _savedOverrides)
                {
                    if (value is null)
                    {
                        environment.Remove(name);
                    }
                    else
                    {
                        environment[name] = value;
                    }
                }
            }
        }

        GitAskPass.RestoreInheritedEnvironment(environment);
        environment.Remove(MayUnlockKeyring);
    }

    internal static void RestorePtyEnvironment(IDictionary<string, string> environment)
    {
        StringComparer comparer = AppPlatform.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Dictionary<string, string?> inherited = Environment.GetEnvironmentVariables()
            .Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value, comparer);
        Dictionary<string, string?> restored = new(inherited, comparer);
        RestoreTerminalEnvironment(restored);

        foreach (string name in inherited.Keys.Union(restored.Keys, comparer))
        {
            restored.TryGetValue(name, out string? value);
            if (!string.Equals(inherited.GetValueOrDefault(name), value, StringComparison.Ordinal))
            {
                // Porta.Pty uses an empty override to remove an inherited variable.
                environment[name] = value ?? string.Empty;
            }
        }
    }

    internal static string? GetEditor(string variable) => Environment.GetEnvironmentVariable(variable);

    internal static void SetAmbientEditor(string command) => Environment.SetEnvironmentVariable(AmbientEditor, command);

    internal static void ConfigureSequenceEditor(Dictionary<string, string> environment, string workingDirectory, string command)
    {
        const string variable = "GIT_SEQUENCE_EDITOR";
        environment.Add(variable, PortableSequenceEditor.GetCommand(command));
        environment.ForwardEnvironmentVariableToWsl(workingDirectory, variable);
    }

    internal static void ConfigureSsh(string path) => GitSshHelpers.SetGitSshEnvironmentVariable(path);

    internal static string FilterPatchFileModeWarnings(string output, Func<string, bool> matchesWarning)
        => OperatingSystem.IsWindows() ? output.RemoveLines(matchesWarning) : output;

    private static void RestoreOverrides(Dictionary<string, string?> previous)
    {
        Environment.SetEnvironmentVariable(ConfigCount, previous[ConfigCount]);
        foreach ((string name, string? value) in previous)
        {
            if (name != ConfigCount)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    private static string? BuildHelperCommand(string? processPath, string? entryAssembly, string? appImage)
    {
        string? executable = string.IsNullOrEmpty(appImage) ? processPath : appImage;
        if (executable is null || !Path.IsPathFullyQualified(executable) || executable.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
        {
            return null;
        }

        string command = QuoteForShell(executable);
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(entryAssembly) || !Path.IsPathFullyQualified(entryAssembly) || entryAssembly.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            {
                return null;
            }

            command += " " + QuoteForShell(entryAssembly);
        }

        return $"!{command} {CredentialService.Command}";
    }

    internal static class TestAccessor
    {
        internal static void ApplyCredentialSettings(bool useBuiltInStorage) => ApplyCredentialSettingsCore(useBuiltInStorage);
    }

    internal static string QuoteForShell(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
}
