using System.Text;
using GitCommands;
using GitExtensions.Extensibility;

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

    internal static void Run(string commands, Action<string, ArgumentString> run)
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

                writer.Write(commands);
            }

            string process = UsesWindowsSyntax ? ShellCatalog.GetCommandPrompt() : "/bin/sh";
            ArgumentString arguments = UsesWindowsSyntax ? $"/D /C {tempFile.Quote()}" : tempFile.Quote();
            run(process, arguments);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
