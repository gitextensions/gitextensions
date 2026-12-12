using GitExtensions.Platform.Terminal;
using GitUI.Properties;

namespace GitUI.Shells;

public class BashShell : ShellDescriptor
{
    private const string GitBashExe = "git-bash.exe"; // Bash with git in the path, should generally be in the git dir
    private const string BashExe = "bash.exe"; // Fallback to generic bash, should generally be in the git bin dir
    private const string ShExe = "sh.exe";     // Fallback to SH
    public const string ShellName = "bash";

    public BashShell()
    {
        Name = ShellName;
        Icon = Images.GitForWindows;

        // Try to find bash or sh below to set ExecutableCommandLine, as git-bash.exe cannot be connected to the built-in console.
        // Cross-platform constraint: the shared catalog uses suffix-free names on Unix-like systems.
        (ExecutableName, ExecutablePath, ExecutableCommandLine) = ShellCatalog.LocateBash(GitBashExe, BashExe, ShExe);
    }

    public override string GetChangeDirCommand(string path)
    {
        try
        {
            return ShellCatalog.GetBashChangeDirCommand(path);
        }
        catch
        {
            // no-op
        }

        return string.Empty;
    }
}
