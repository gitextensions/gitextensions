using System.Buffers;
using System.Text;

namespace GitCommands.Utils;

public static class ArgUtil
{
    /// <summary>
    ///  Detects ELF, Windows PE, and shebang script signatures in a file, including files accessible through a WSL UNC path.
    /// </summary>
    /// <param name="path">The file path as accessible to the current process.</param>
    /// <returns>The recognized format, or <see cref="ExecutableKind.Unknown"/> if no signature matches.</returns>
    /// <remarks>
    ///  This checks signatures only; it does not validate the full file or determine whether it is executable.
    ///  Scripts require an interpreter, and WSL symbolic links may need to be resolved inside WSL first.
    ///  File access errors are propagated to the caller.
    /// </remarks>
    public static ExecutableKind DetectExecutable(this string path)
    {
        if (!File.Exists(path))
        {
            return ExecutableKind.NotChecked;
        }

        using FileStream stream = File.OpenRead(path);
        using BinaryReader reader = new(stream);
        byte[] header = reader.ReadBytes(4);

        if (header.AsSpan().SequenceEqual("\u007fELF"u8))
        {
            return ExecutableKind.LinuxElf;
        }

        if (header.Length >= 2 && header[0] == '#' && header[1] == '!')
        {
            return ExecutableKind.Script;
        }

        if (header.Length >= 2 && header[0] == 'M' && header[1] == 'Z' && stream.Length >= 64)
        {
            stream.Position = 0x3C;
            uint peheaderOffset = reader.ReadUInt32();
            if (peheaderOffset >= 64 && peheaderOffset <= stream.Length - 4)
            {
                stream.Position = peheaderOffset;
                if (reader.ReadBytes(4).AsSpan().SequenceEqual("PE\0\0"u8))
                {
                    return ExecutableKind.WindowsPe;
                }
            }
        }

        return ExecutableKind.Unknown;
    }

    /// <summary>
    ///  Extracts the first argument from a command line, removing its enclosing quotes and escaped spaces.
    /// </summary>
    /// <param name="commandLine">The command line to parse.</param>
    /// <returns>The first argument, or an empty string if there is no argument.</returns>
    /// <remarks>
    ///  Single and double quotes can enclose parts of the argument. An unmatched quote extends to the end
    ///  of the command line. Backslashes are preserved except when immediately followed by a space.
    ///  This method does not perform shell expansion or otherwise interpret escape sequences.
    /// </remarks>
    public static string ExtractCommand(this string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);

        StringBuilder command = new();
        char quote = '\0';
        int index = 0;
        while (index < commandLine.Length && char.IsWhiteSpace(commandLine[index]))
        {
            ++index;
        }

        for (; index < commandLine.Length; ++index)
        {
            char current = commandLine[index];
            if (current == '\\' && index + 1 < commandLine.Length && commandLine[index + 1] == ' ')
            {
                command.Append(' ');
                ++index;
            }
            else if (quote != '\0' && current == quote)
            {
                quote = '\0';
            }
            else if (quote == '\0' && current is '\'' or '"')
            {
                quote = current;
            }
            else if (quote == '\0' && char.IsWhiteSpace(current))
            {
                break;
            }
            else
            {
                command.Append(current);
            }
        }

        return command.ToString();
    }
}
