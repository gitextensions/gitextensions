using System.Diagnostics;
using GitCommands;

namespace GitExtensions.Platform.Credentials;

internal static class GitCredentialHelpers
{
    internal static IReadOnlyList<string> GetAvailable(string? workingDirectory)
    {
        const string gitCredentialHelperPrefix = "git-credential-";
        List<string> helpers = [];
        if (OperatingSystem.IsWindows())
        {
            helpers.AddRange(PathUtil.IsWslPath(workingDirectory)
                ? FindGitCredentialHelpers().Select(path => path.ToWslPath().Replace(" ", @"\ "))
                : FindGitCredentialHelpers().Select(GetCredentialHelperName));
        }

        helpers.AddRange(["oauth", "store", "cache"]);
        return helpers.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        static IEnumerable<string> FindGitCredentialHelpers()
        {
            try
            {
                string? gitDir = Path.GetDirectoryName(AppSettings.GitCommand);
                if (gitDir?.EndsWith("bin", StringComparison.OrdinalIgnoreCase) is true)
                {
                    gitDir = Path.GetDirectoryName(gitDir);
                }

                return !Directory.Exists(gitDir)
                    ? []
                    : Directory.GetFiles(gitDir, $"{gitCredentialHelperPrefix}*.exe", SearchOption.AllDirectories)
                        .Where(path => !path.Contains("git-credential-helper-selector", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception exception)
            {
                Trace.Write(exception);
                return [];
            }
        }

        static string GetCredentialHelperName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return name.StartsWith(gitCredentialHelperPrefix, StringComparison.OrdinalIgnoreCase)
                ? name[gitCredentialHelperPrefix.Length..]
                : path;
        }
    }
}
