namespace GitCommands.DiffMergeTools;

internal sealed class Diffoniq : DiffMergeTool
{
    public override string ExeFileName => "Diffoniq.exe";

    public override bool IsMergeTool => false;

    public override string Name => "diffoniq";

    public override IEnumerable<string> SearchPaths => new[]
    {
        @"Diffoniq\",
    };
}
