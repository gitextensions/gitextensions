using GitCommands;
using GitExtensions.Platform.Terminal;
using GitUI.Properties;

namespace GitUI.Shells;

public class PwshShell : ShellDescriptor
{
    public PwshShell()
    {
        Name = "pwsh";
        Icon = Images.pwsh;

        // Cross-platform constraint: PowerShell installs without the .exe suffix on Linux and macOS.
        (ExecutableName, ExecutablePath, ExecutableCommandLine) = ShellCatalog.Locate(Name);
    }

    public override string GetChangeDirCommand(string path) => $"cd {path.QuoteNE()}";
}
