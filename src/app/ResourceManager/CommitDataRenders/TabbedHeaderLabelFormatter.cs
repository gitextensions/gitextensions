using System.Net;

namespace ResourceManager.CommitDataRenders;

/// <summary>
/// Formats the commit information heading labels with tabs.
/// </summary>
public sealed class TabbedHeaderLabelFormatter : IHeaderLabelFormatter
{
    private readonly bool _singleTab;

    public TabbedHeaderLabelFormatter()
    {
    }

    /// <summary>Creates a formatter for a measured value column when requested.</summary>
    /// <param name="singleTab">Use one tab to mark each value.</param>
    public TabbedHeaderLabelFormatter(bool singleTab)
    {
        _singleTab = singleTab;
    }

    public string FormatLabel(string label, int desiredLength)
    {
        string caption = WebUtility.HtmlEncode(label) + ":";
        return _singleTab ? caption + "\t" : FillToLength(caption);

        string FillToLength(string input)
        {
            const int tabSize = 4;

            if (input.Length < desiredLength)
            {
                int l = desiredLength - input.Length;
                return input + new string('\t', l / tabSize);
            }

            return input;
        }
    }
}
