using GitCommands;
using GitExtensions.Platform.Terminal;
using GitUI.Properties;

namespace GitUI.Shells;

public class CmdShell : ShellDescriptor
{
    public CmdShell()
    {
        Name = "cmd";
        Icon = Images.cmd;

        (ExecutableName, ExecutablePath, ExecutableCommandLine) = ShellCatalog.Locate(Name, windowsOnly: true);
    }

    public override string GetChangeDirCommand(string path) => $"cd /D {path.QuoteNE()}";
}
