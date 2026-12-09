using GitExtensions.Platform.Terminal;
using GitUI.Properties;

namespace GitUI.Shells;

public class BashShell : ShellDescriptor
{
    public const string ShellName = "bash";

    public BashShell()
    {
        Name = ShellName;
        Icon = Images.GitForWindows;

        // Cross-platform constraint: executable names omit the Windows suffix on Unix-like systems.
        (ExecutableName, ExecutablePath, ExecutableCommandLine) = ShellCatalog.LocateBash();
    }

    public override string GetChangeDirCommand(string path) => ShellCatalog.GetBashChangeDirCommand(path);
}
