using System.Net;
using System.Text;

namespace GitExtensions.Platform.Desktop;

/// <summary>
///  Formats a selected read-only grid row for the desktop clipboard.
/// </summary>
public static class ClipboardTable
{
    /// <summary>Gets the clipboard format for comma-separated cells.</summary>
    public static string CsvIdentifier { get; } = OperatingSystem.IsWindows()
        ? "Csv"
        : OperatingSystem.IsMacOS() ? "public.comma-separated-values-text" : "text/csv";

    /// <summary>Creates the text, CSV and HTML representations of one full row without headers.</summary>
    public static (string Text, string Csv, string Html) CreateRow(string?[] cells)
    {
        string text = string.Join('\t', cells.Select(cell => cell?.Replace('\t', ' ')));
        string csv = string.Join(',', cells.Select(Quote));
        StringBuilder html = new("<TABLE><TR>");
        foreach (string? value in cells)
        {
            html.Append("<TD>");
            if (value is not null)
            {
                bool space = false;
                foreach (char c in WebUtility.HtmlEncode(value))
                {
                    switch (c)
                    {
                        case ' ' when space:
                            html.Append("&nbsp;");
                            break;
                        case '\n':
                            html.Append("<br>");
                            break;
                        case '\r':
                            break;
                        default:
                            html.Append(c);
                            break;
                    }

                    space = c == ' ';
                }
            }

            html.Append("</TD>");
        }

        string fragment = html.Append("</TR></TABLE>").ToString();
        return (text, csv, ClipboardHtml.Data.Format == ClipboardHtmlFormat.WindowsHeader ? AddHeader(fragment) : fragment);

        static string? Quote(string? value)
            => value is not null && value.AsSpan().ContainsAny(',', '"') ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    private static string AddHeader(string fragment)
    {
        const string Start = "<HTML>\r\n<BODY>\r\n<!--StartFragment-->\r\n";
        const string End = "\r\n<!--EndFragment-->\r\n</BODY>\r\n</HTML>";
        int start = Header(0, 0, 0, 0).Length;
        int first = start + Start.Length;

        // CF_HTML offsets count UTF-8 bytes, including when a checkout path contains non-ASCII text.
        int last = first + Encoding.UTF8.GetByteCount(fragment);
        return Header(start, last + End.Length, first, last) + Start + fragment + End;

        static string Header(int start, int end, int first, int last)
            => FormattableString.Invariant($"Version:1.0\r\nStartHTML:{start:D8}\r\nEndHTML:{end:D8}\r\nStartFragment:{first:D8}\r\nEndFragment:{last:D8}\r\n");
    }
}
