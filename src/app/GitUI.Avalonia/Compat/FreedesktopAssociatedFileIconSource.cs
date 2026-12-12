using Avalonia.Media;
using Avalonia.Media.Imaging;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

internal sealed class FreedesktopAssociatedFileIconSource : IAssociatedFileIconSource
{
    private readonly FreedesktopFileIcon _icons;

    public FreedesktopAssociatedFileIconSource()
        : this(new FreedesktopFileIcon())
    {
    }

    internal FreedesktopAssociatedFileIconSource(IReadOnlyList<string> dataDirectories, IReadOnlyList<string> iconDirectories)
        : this(new FreedesktopFileIcon(dataDirectories, iconDirectories))
    {
    }

    private FreedesktopAssociatedFileIconSource(FreedesktopFileIcon icons)
        => _icons = icons;

    public IImage? Get(string workingDirectory, string relativeFilePath)
    {
        foreach (string path in _icons.FindCandidates(relativeFilePath))
        {
            try
            {
                return new Bitmap(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        return null;
    }

    internal string? GetMimeType(string fileName) => _icons.GetMimeType(fileName);

    internal IReadOnlyList<string> GetIconNames(string mimeType) => _icons.GetIconNames(mimeType);

    internal string? FindPng(string iconName) => _icons.FindPng(iconName);
}
