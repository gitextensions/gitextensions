using System.Diagnostics;

namespace GitUI.Compat;

/// <summary>Stages a file beside its destination until the writer completes.</summary>
internal sealed class StagedFile : IDisposable
{
    private readonly string _destination;

    public StagedFile(string destination)
    {
        _destination = destination;
        FileName = Path.Join(Path.GetDirectoryName(destination), $".gitextensions-{Guid.NewGuid():N}.tmp");
    }

    public string FileName { get; }

    public void Publish() => File.Move(FileName, _destination, overwrite: true);

    public void Dispose()
    {
        if (!File.Exists(FileName))
        {
            return;
        }

        try
        {
            File.Delete(FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not remove staged export {FileName}: {ex.Message}");
        }
    }
}
