using System.Text;
using GitCommands;

namespace GitExtensions.Platform.Terminal;

/// <summary>
///  Provides the command syntax and launch details for a temporary batch script.
/// </summary>
public static class BatchScript
{
    /// <summary>
    ///  Whether a generated script uses cmd.exe syntax.
    /// </summary>
    public static bool UsesWindowsSyntax => OperatingSystem.IsWindows();

    /// <summary>
    ///  Git used by application-generated maintenance scripts.
    /// </summary>
    public static string GitCommand => AppPlatform.IsFlatpak ? "/app/bin/git" : AppSettings.GitCommand;

    internal static void Run(string commands, Action<ScriptLaunch> run)
    {
        string extension = UsesWindowsSyntax ? ".cmd" : ".sh";
        string tempFile = Path.Join(Path.GetTempPath(), $"GitExtensions-{Guid.NewGuid():N}{extension}");
        FileStreamOptions streamOptions = new()
        {
            Access = FileAccess.Write,
            Mode = FileMode.CreateNew,
            Options = FileOptions.SequentialScan,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        FileStream stream = new(tempFile, streamOptions);
        try
        {
            using (stream)
            using (StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                if (UsesWindowsSyntax)
                {
                    writer.WriteLine("@prompt $G");
                }

                // The packaged Git wrapper otherwise forwards even an absolute /app/bin/git to host Git.
                if (AppPlatform.IsFlatpak)
                {
                    writer.WriteLine("export GITEXTENSIONS_HOST_GIT_SELECTED=0");
                }

                writer.Write(commands);
            }

            string process = UsesWindowsSyntax ? ShellCatalog.GetCommandPrompt() : "/bin/sh";
            string arguments = UsesWindowsSyntax ? $"/D /C {tempFile.Quote()}" : tempFile.Quote();
            run(ScriptLaunch.Generated(process, arguments));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
