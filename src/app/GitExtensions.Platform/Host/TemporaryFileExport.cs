using System.Diagnostics;

namespace GitExtensions.Platform.Host;

internal sealed class TemporaryFileExport : IDisposable
{
    private readonly DirectoryInfo _directory;
    private bool _retained;

    public TemporaryFileExport(string fileName, string? parentDirectory = null)
    {
        _directory = parentDirectory is null
            ? Directory.CreateTempSubdirectory("gitextensions-open-")
            : Directory.CreateDirectory(Path.Join(parentDirectory, $".gitextensions-{Guid.NewGuid():N}"));
        FileName = Path.Join(_directory.FullName, fileName);
    }

    public string FileName { get; }

    public string Retain()
    {
        _retained = true;
        return FileName;
    }

    public void Dispose()
    {
        if (_retained)
        {
            return;
        }

        try
        {
            File.Delete(FileName);
            _directory.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not remove the failed temporary export {0}: {1}", FileName, ex.Message);
        }
    }
}
