using System.Globalization;
using GitExtensions.Platform.Credentials;

namespace GitExtensions.Platform.Git;

/// <summary>
///  Builds the Git configuration overrides inherited by Git processes from the application.
/// </summary>
public static class GitProcessEnvironment
{
    /// <summary>
    ///  Marks the index of the application's first credential configuration override.
    /// </summary>
    public const string CredentialConfigStart = "GITEXTENSIONS_CREDENTIAL_CONFIG_START";

    /// <summary>
    ///  Allows a credential helper launched by an interactive operation to unlock the keyring.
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
        overrides.Add("GIT_CONFIG_COUNT", (start + 2).ToString(CultureInfo.InvariantCulture));
        return overrides;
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

    internal static string QuoteForShell(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
}
