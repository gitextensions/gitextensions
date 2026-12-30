using System.Collections.Concurrent;
using System.IO.Abstractions;

namespace GitCommands;

/// <summary>
/// Provides the ability to extract icons associated with file types.
/// </summary>
public interface IFileAssociatedIconProvider
{
    /// <summary>
    /// Retrieves the icon associated with the given file type.
    /// </summary>
    /// <param name="workingDirectory">The git repository working directory.</param>
    /// <param name="relativeFilePath">The relative path to the file.</param>
    /// <returns>
    ///  A new bitmap of the icon associated with the given file type, owned and to be disposed by the caller,
    ///  or <see langword="null"/>.
    /// </returns>
    Bitmap? Get(string workingDirectory, string relativeFilePath);
}

public sealed class FileAssociatedIconProvider : IFileAssociatedIconProvider
{
    private readonly IFileSystem _fileSystem;

    // Cache bitmaps instead of icons: each Icon holds a native HICON, which consumes GDI and USER handles.
    // If file names contain dots without having a real extension, almost every file yields a distinct "extension",
    // so cached icons could exhaust the per-process limit of 10,000 handles.
    private static readonly ConcurrentDictionary<string, Bitmap?> LoadedFileIcons = new(StringComparer.OrdinalIgnoreCase);

    public FileAssociatedIconProvider(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
    }

    public FileAssociatedIconProvider()
        : this(new FileSystem())
    {
    }

    private static readonly ConcurrentDictionary<string, bool> RegisteredExtensions = new(StringComparer.OrdinalIgnoreCase);

    // unit tests only
    internal int CacheCount => LoadedFileIcons.Count;

    /// <summary>
    ///  Determines whether a file type is registered in Windows, i.e. whether it can have an associated icon of its own.
    /// </summary>
    /// <remarks>
    ///  File names which contain dots without having a real extension yield many unregistered pseudo extensions.
    ///  Windows shows only its generic icon for them, so querying, caching and displaying an icon per such extension is wasted effort.
    /// </remarks>
    /// <param name="extension">The file extension including the leading dot.</param>
    /// <returns><see langword="true"/> if the extension is registered or if this cannot be determined.</returns>
    public static bool IsRegisteredExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        return RegisteredExtensions.GetOrAdd(extension, static ext =>
        {
            try
            {
                using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(ext);
                return key is not null;
            }
            catch
            {
                return true;
            }
        });
    }

    /// <summary>
    /// Retrieves the icon associated with the given file type.
    /// The retrieved icons are cached by extensions.
    /// </summary>
    /// <param name="workingDirectory">The git repository working directory.</param>
    /// <param name="relativeFilePath">The relative path to the file.</param>
    /// <returns>
    ///  A new bitmap of the icon associated with the given file type, owned and to be disposed by the caller,
    ///  or <see langword="null"/>.
    /// </returns>
    /// <remarks>
    /// The method takes two parameters to performance reasons - the full path is established
    /// only if the file type has not been processed already and the extensions is not cached.
    /// </remarks>
    public Bitmap? Get(string workingDirectory, string relativeFilePath)
    {
        string extension = Path.GetExtension(relativeFilePath);
        if (string.IsNullOrWhiteSpace(extension))
        {
            return null;
        }

        Bitmap? bitmap = LoadedFileIcons.GetOrAdd(extension, ext =>
        {
            string? tempFile = null;
            try
            {
                // if the file doesn't exist - create a blank temp file with the required extension
                // so we can call Icon.ExtractAssociatedIcon on it
                // this may have a slight overhead, however an alternative would be extracting
                // extensions from the registry and using p/invokes and WinAPI, which have
                // significantly higher maintenance overhead.

                string fullPath = Path.Combine(workingDirectory, relativeFilePath);
                if (!_fileSystem.File.Exists(fullPath))
                {
                    tempFile = CreateTempFile(Path.GetFileName(fullPath));
                    fullPath = tempFile;
                }

                using Icon? icon = Icon.ExtractAssociatedIcon(fullPath);
                return icon?.ToBitmap();
            }
            catch
            {
                return null;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempFile))
                {
                    DeleteFile(tempFile);
                }
            }
        });

        if (bitmap is null)
        {
            return null;
        }

        // Return a copy because a GDI+ image must not be used by several threads at the same time
        lock (bitmap)
        {
            return new Bitmap(bitmap);
        }
    }

    private string CreateTempFile(string fileName)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), fileName);
        _fileSystem.File.WriteAllText(tempFile, string.Empty);
        return tempFile;
    }

    private void DeleteFile(string path)
    {
        try
        {
            _fileSystem.File.Delete(path);
        }
        catch
        {
            // do nothing
        }
    }

    // unit tests only
    internal void ResetCache()
    {
        foreach (Bitmap? bitmap in LoadedFileIcons.Values)
        {
            bitmap?.Dispose();
        }

        LoadedFileIcons.Clear();
    }
}
