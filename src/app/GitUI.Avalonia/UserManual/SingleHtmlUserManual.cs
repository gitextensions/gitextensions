namespace GitUI.UserManual;

public class SingleHtmlUserManual : IProvideUserManual
{
    private static string? _location;

    // Use the Avalonia installation alongside the running application, including side-by-side installs.
    public static string Location => _location ??= Path.Join(AppContext.BaseDirectory, "help");

    private readonly string _anchorName;

    public SingleHtmlUserManual(string anchorName)
        : this(anchorName, Location)
    {
    }

    internal SingleHtmlUserManual(string anchorName, string location)
    {
        _anchorName = anchorName;
        IndexPath = Path.Join(location, "index.html");
    }

    public string GetUrl()
    {
        // A full file URI lets the native desktop launcher distinguish the path from its fragment.
        UriBuilder builder = new(new Uri(IndexPath, UriKind.Absolute)) { Fragment = _anchorName };
        return builder.Uri.AbsoluteUri;
    }

    internal string IndexPath { get; }
}
