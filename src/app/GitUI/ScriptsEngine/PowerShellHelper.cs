using System.Text;
using GitCommands;
using GitExtensions.Extensibility;

namespace GitUI.ScriptsEngine;

public static class PowerShellHelper
{
    internal static void RunPowerShell(string command, string? argument, string workingDir, bool runInBackground)
    {
        const string filename = "powershell.exe";
        string arguments = GetArguments(command, argument, noExit: !runInBackground);
        EnvironmentConfiguration.SetEnvironmentVariables();

        IExecutable executable = new Executable(filename, workingDir);
        executable.Start(arguments, createWindow: !runInBackground);
    }

    /// <summary>
    ///  Builds the arguments for powershell.exe.
    ///  The script is passed as <c>-EncodedCommand</c> (Base64 of UTF-16LE) so that it reaches the PowerShell parser unchanged,
    ///  i.e. it is not re-tokenized by the Windows command-line parsing of powershell.exe.
    /// </summary>
    internal static string GetArguments(string command, string? argument, bool noExit)
    {
        string script = command + " " + argument;
        string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return (noExit ? "-NoExit " : "") + "-ExecutionPolicy Unrestricted -EncodedCommand " + encodedScript;
    }

    /// <summary>
    ///  Converts Windows command-line arguments (as quoted by <see cref="ScriptOptionsParser"/>) to PowerShell single-quoted string literals,
    ///  so that PowerShell receives the same values a native program would get in its argv.
    /// </summary>
    internal static string QuoteForPowerShell(string commandLineArguments)
        => string.Join(' ', SplitCommandLine(commandLineArguments).Select(QuoteLiteral));

    /// <summary>
    ///  Encloses <paramref name="value"/> in single quotes and doubles the contained single quotes
    ///  (including the typographic ones, which PowerShell treats as single quotes, too).
    /// </summary>
    private static string QuoteLiteral(string value)
    {
        StringBuilder literal = new(value.Length + 2);
        literal.Append('\'');
        foreach (char c in value)
        {
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
            {
                literal.Append(c);
            }

            literal.Append(c);
        }

        literal.Append('\'');
        return literal.ToString();
    }

    /// <summary>
    ///  Splits a command line into arguments following the Windows (MSVC runtime) rules.
    /// </summary>
    private static List<string> SplitCommandLine(string commandLine)
    {
        List<string> arguments = [];
        StringBuilder current = new();
        bool hasArgument = false;
        bool inQuotes = false;
        int index = 0;
        while (index < commandLine.Length)
        {
            char c = commandLine[index];
            if (c == '\\')
            {
                int backslashes = 0;
                while (index < commandLine.Length && commandLine[index] == '\\')
                {
                    ++backslashes;
                    ++index;
                }

                hasArgument = true;
                if (index < commandLine.Length && commandLine[index] == '"')
                {
                    // 2n backslashes + quote: n backslashes, the quote is processed as delimiter (next iteration)
                    // 2n+1 backslashes + quote: n backslashes and a literal quote
                    current.Append('\\', backslashes / 2);
                    if (backslashes % 2 == 1)
                    {
                        current.Append('"');
                        ++index;
                    }
                }
                else
                {
                    current.Append('\\', backslashes);
                }

                continue;
            }

            if (c == '"')
            {
                hasArgument = true;
                if (inQuotes && index + 1 < commandLine.Length && commandLine[index + 1] == '"')
                {
                    current.Append('"');
                    index += 2;
                    continue;
                }

                inQuotes = !inQuotes;
                ++index;
                continue;
            }

            if (!inQuotes && (c is ' ' or '\t'))
            {
                if (hasArgument)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    hasArgument = false;
                }

                ++index;
                continue;
            }

            current.Append(c);
            hasArgument = true;
            ++index;
        }

        if (hasArgument)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
