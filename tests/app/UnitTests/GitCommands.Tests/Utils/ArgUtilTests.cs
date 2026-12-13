using System.Buffers.Binary;
using System.CodeDom.Compiler;
using System.Text;
using GitCommands.Utils;

namespace GitCommandsTests.Utils;

public class ArgUtilTests
{
    [TestCase("\u007fELF", ExecutableKind.LinuxElf)]
    [TestCase("\u007fELFextra", ExecutableKind.LinuxElf)]
    [TestCase("#!/bin/sh", ExecutableKind.Script)]
    [TestCase("#!", ExecutableKind.Script)]
    [TestCase("", ExecutableKind.Unknown)]
    [TestCase("\u007fEL", ExecutableKind.Unknown)]
    [TestCase("#", ExecutableKind.Unknown)]
    [TestCase("MZ", ExecutableKind.Unknown)]
    [TestCase("text", ExecutableKind.Unknown)]
    public void DetectExecutable_should_identify_signatures(string contents, ExecutableKind expected)
    {
        using TempFileCollection tempFiles = new();
        string path = tempFiles.AddExtension("bin");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(contents));

        ArgUtil.DetectExecutable(path).Should().Be(expected);
    }

    [TestCase(64u, 68, true, ExecutableKind.WindowsPe)]
    [TestCase(100u, 104, true, ExecutableKind.WindowsPe)]
    [TestCase(64u, 68, false, ExecutableKind.Unknown)]
    [TestCase(63u, 68, true, ExecutableKind.Unknown)]
    [TestCase(65u, 68, true, ExecutableKind.Unknown)]
    [TestCase(uint.MaxValue, 68, true, ExecutableKind.Unknown)]
    public void DetectExecutable_should_validate_pe_signature_offset(uint offset, int length, bool validSignature, ExecutableKind expected)
    {
        using TempFileCollection tempFiles = new();
        string path = tempFiles.AddExtension("bin");
        byte[] contents = new byte[length];
        contents[0] = (byte)'M';
        contents[1] = (byte)'Z';
        BinaryPrimitives.WriteUInt32LittleEndian(contents.AsSpan(0x3C), offset);
        if (offset >= 64 && offset <= contents.Length - 4)
        {
            (validSignature ? "PE\0\0"u8 : "PE\0X"u8).CopyTo(contents.AsSpan((int)offset));
        }

        File.WriteAllBytes(path, contents);

        ArgUtil.DetectExecutable(path).Should().Be(expected);
    }

    [Test]
    public void DetectExecutable_should_propagate_file_access_errors()
    {
        using TempFileCollection tempFiles = new();
        string path = tempFiles.AddExtension("missing");

        Action detect = () => ArgUtil.DetectExecutable(path);

        detect.Should().Throw<FileNotFoundException>();
    }

    [TestCase("", "")]
    [TestCase(" \t ", "")]
    [TestCase("git", "git")]
    [TestCase("  git\t--version", "git")]
    [TestCase("git --version", "git")]
    [TestCase("\"C:\\Program Files\\tool.exe\" --arg", "C:\\Program Files\\tool.exe")]
    [TestCase("'C:\\Program Files\\tool.exe' --arg", "C:\\Program Files\\tool.exe")]
    [TestCase("/opt/my\\ tool --arg", "/opt/my tool")]
    [TestCase("\"/opt/my\\ tool\" --arg", "/opt/my tool")]
    [TestCase("prefix\" spaced\"' part'\\ name --arg", "prefix spaced part name")]
    [TestCase("\"/opt/it's a tool\" --arg", "/opt/it's a tool")]
    [TestCase("'/opt/a \"tool\"' --arg", "/opt/a \"tool\"")]
    [TestCase("\"unterminated command", "unterminated command")]
    [TestCase("\"\" --arg", "")]
    [TestCase("C:\\tools\\tool.exe --arg", "C:\\tools\\tool.exe")]
    [TestCase("C:\\tools\\", "C:\\tools\\")]
    public void ExtractCommand_should_extract_first_argument(string commandLine, string expected)
    {
        commandLine.ExtractCommand().Should().Be(expected);
    }

    [Test]
    public void ExtractCommand_should_reject_null()
    {
        Action extract = () => ArgUtil.ExtractCommand(null!);

        extract.Should().Throw<ArgumentNullException>().WithParameterName("commandLine");
    }
}
