namespace GitCommands.Git;

/// <summary>
///  Object filter modes for Git partial clones (<c>--filter=&lt;filter-spec&gt;</c>).
/// </summary>
public enum PartialCloneFilter
{
    /// <summary>
    ///  Download all objects (full clone; omits <c>--filter</c>).
    /// </summary>
    None = 0,

    /// <summary>
    ///  Omit all blobs and fetch them on demand (<c>--filter=blob:none</c>).
    /// </summary>
    Blobless,

    /// <summary>
    ///  Omit all trees and blobs and fetch them on demand (<c>--filter=tree:0</c>).
    /// </summary>
    Treeless,
}
