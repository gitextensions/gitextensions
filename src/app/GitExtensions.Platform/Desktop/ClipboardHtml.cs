namespace GitExtensions.Platform.Desktop;

/// <summary>
///  Identifies the HTML format used on the desktop clipboard.
/// </summary>
public static class ClipboardHtml
{
    /// <summary>
    ///  The native name and data representation of the HTML format.
    /// </summary>
    public static (string Identifier, ClipboardHtmlFormat Format) Data { get; } = OperatingSystem.IsWindows()
        ? ("HTML Format", ClipboardHtmlFormat.WindowsHeader)
        : OperatingSystem.IsMacOS()
            ? ("public.html", ClipboardHtmlFormat.Text)
            : ("text/html", OperatingSystem.IsLinux() ? ClipboardHtmlFormat.Utf8Bytes : ClipboardHtmlFormat.Text);
}

/// <summary>
///  The representations used for transferred HTML.
/// </summary>
public enum ClipboardHtmlFormat
{
    Text,
    Utf8Bytes,
    WindowsHeader,
}
