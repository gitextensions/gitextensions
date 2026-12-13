using GitCommands;
using GitExtensions.Platform.Terminal;
using GitUI.Properties;

namespace GitUI.Shells;

public class PowerShellShell : ShellDescriptor
{
    public PowerShellShell()
    {
        Name = "powershell";
        Icon = Images.powershell;

        // Cross-platform constraint: retain the original choice while accepting a suffix-free executable off Windows.
        (ExecutableName, ExecutablePath, ExecutableCommandLine) = ShellCatalog.Locate(Name);
    }

    public override string GetChangeDirCommand(string path) => $"cd {path.QuoteNE()}";
}
