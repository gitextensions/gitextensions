namespace GitCommands.DiffMergeTools;

internal sealed class Diffoniq : DiffMergeTool
{
    /// <inheritdoc />
    public override string ExeFileName => "Diffoniq.exe";

    /// <inheritdoc />
    public override bool IsMergeTool => false;

    /// <inheritdoc />
    public override string Name => "diffoniq";

    /// <inheritdoc />
    public override IEnumerable<string> SearchPaths => new[]
    {
        @"Diffoniq\",
    };
}
