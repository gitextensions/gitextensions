namespace GitExtensions.Platform.Distribution;

/// <summary>
///  Who asks the user for a password when Git needs one.
/// </summary>
public enum AskPassMode
{
    /// <summary>Git's default: Git Credential Manager on Windows, Git's own prompt on macOS.</summary>
    GitDefault,

    /// <summary>The application's own prompt.</summary>
    Own,
}
