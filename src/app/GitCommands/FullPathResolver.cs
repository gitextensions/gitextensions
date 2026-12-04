using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;

namespace GitCommands;

/// <summary>
///  Resolves relative paths against the live or pinned repository supplied by the owner.
/// </summary>
public sealed class FullPathResolver : IFullPathResolver
{
    private readonly ICurrentGitModuleProvider _moduleProvider;

    /// <summary>
    ///  Creates a resolver without reading the repository until a relative path needs resolving.
    /// </summary>
    public FullPathResolver(ICurrentGitModuleProvider moduleProvider)
    {
        ArgumentNullException.ThrowIfNull(moduleProvider);
        _moduleProvider = moduleProvider;
    }

    /// <inheritdoc />
    /// <summary>
    /// Resolves the provided path (folder or file) against the current working directory.
    /// </summary>
    /// <param name="path">Folder or file path to resolve.</param>
    /// <returns>
    /// <paramref name="path" /> if <paramref name="path" /> is rooted; otherwise resolved path from working directory of the current repository.
    /// </returns>
    /// <exception cref="PathTooLongException">The resolved path is too long (greater than 248 characters).</exception>
    public string? Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (Path.IsPathRooted(path))
        {
            return path;
        }

        string workingDir = _moduleProvider.Get().WorkingDir;
        if (string.IsNullOrWhiteSpace(workingDir))
        {
            workingDir = Environment.CurrentDirectory;
        }

        string basePath = Path.GetFullPath(workingDir);
        if (!basePath.EndsWith(Path.DirectorySeparatorChar)
            && !basePath.EndsWith(Path.AltDirectorySeparatorChar))
        {
            basePath += Path.DirectorySeparatorChar;
        }

        return PathUtil.Resolve(basePath, path);
    }
}
