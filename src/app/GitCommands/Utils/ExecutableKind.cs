namespace GitCommands.Utils;

/// <summary>
///  Identifies the recognized format of a file, not whether it can be executed.
/// </summary>
public enum ExecutableKind
{
    /// <summary>The file format could not be checked because inaccessible.</summary>
    NotChecked,

    /// <summary>The file format is not recognized.</summary>
    Unknown,

    /// <summary>The file has an ELF signature.</summary>
    LinuxElf,

    /// <summary>The file has a Windows PE signature.</summary>
    WindowsPe,

    /// <summary>The file starts with a script interpreter directive.</summary>
    Script
}
