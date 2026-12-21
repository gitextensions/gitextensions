using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using GitCommands;
using GitExtUtils.GitUI;
using GitUIPluginInterfaces;
using ResourceManager;

namespace GitUI.UserControls.RevisionGrid.Columns;

internal sealed class DateColumnProvider : ColumnProvider
{
    // Culture-aware general date/time formats: "G" (default) includes seconds, "g" is its seconds-less counterpart.
    // The user opts in to "g" to keep the commit list compact (issue #11812).
    private const string DefaultDateColumnFormat = "G";
    private const string OmittedSecondsDateColumnFormat = "g";

    private readonly RevisionGridControl _grid;

    public DateColumnProvider(RevisionGridControl grid)
        : base("Date")
    {
        _grid = grid;

        int initialWidth = AppSettings.RelativeDate ? DpiUtil.Scale(130) : TextRenderer.MeasureText(DateTime.Now.ToString(GetDateFormat()), AppSettings.Font).Width;

        Column = new DataGridViewTextBoxColumn
        {
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            HeaderText = "Date",
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Width = initialWidth,
            MinimumWidth = DpiUtil.Scale(25)
        };
    }

    public override void ApplySettings()
    {
        Column.Visible = AppSettings.ShowDateColumn;
    }

    public override void OnCellPainting(DataGridViewCellPaintingEventArgs e, GitRevision revision, int rowHeight, in CellStyle style)
    {
        _grid.DrawColumnText(e, e.FormattedValue?.ToString()!, style.NormalFont, style.ForeColor, e.CellBounds);
    }

    public override void OnCellFormatting(DataGridViewCellFormattingEventArgs e, GitRevision revision)
    {
        DateTime dateTime = AppSettings.ShowAuthorDate
            ? revision.AuthorDate
            : revision.CommitDate;

        e.Value = FormatDate(dateTime);
        e.FormattingApplied = true;
    }

    /// <summary>
    ///  Formats a date for the commit list. The seconds are omitted only when the user opts in
    ///  (issue #11812); by default the full timestamp is shown.
    /// </summary>
    private static string FormatDate(DateTime dt, IFormatProvider? formatProvider = null)
    {
        if (dt == DateTime.MinValue || dt == DateTime.MaxValue)
        {
            return "";
        }

        if (AppSettings.RelativeDate)
        {
            return LocalizationHelpers.GetRelativeDateString(DateTime.Now, dt, displayWeeks: false);
        }

        return dt.ToString(GetDateFormat(formatProvider), formatProvider);
    }

    private static string GetDateFormat(IFormatProvider? formatProvider = null)
    {
        if (!AppSettings.OmitSecondsInRevisionGridDate)
        {
            return DefaultDateColumnFormat;
        }

        // A user-customised short time pattern (Region settings) may contain seconds: strip them with their separator.
        DateTimeFormatInfo format = DateTimeFormatInfo.GetInstance(formatProvider);
        string timePattern = RemoveSeconds(format.ShortTimePattern);
        return timePattern == format.ShortTimePattern
            ? OmittedSecondsDateColumnFormat
            : $"{format.ShortDatePattern} {timePattern}";
    }

    /// <summary>
    ///  Removes an unquoted <c>s</c>/<c>ss</c> specifier and the separator right before it.
    ///  Quoted ('...' or "...") and backslash-escaped literals are kept verbatim.
    /// </summary>
    private static string RemoveSeconds(string pattern)
    {
        StringBuilder result = new(pattern.Length);

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];

            if (c is '\'' or '"')
            {
                int end = pattern.IndexOf(c, i + 1);
                end = end < 0 ? pattern.Length - 1 : end;
                result.Append(pattern, i, end - i + 1);
                i = end;
            }
            else if (c == '\\' && i + 1 < pattern.Length)
            {
                result.Append(c).Append(pattern[++i]);
            }
            else if (c == 's')
            {
                while (i + 1 < pattern.Length && pattern[i + 1] == 's')
                {
                    i++;
                }

                int length = result.Length;
                while (length > 0 && (char.IsPunctuation(result[length - 1]) || char.IsWhiteSpace(result[length - 1]))
                    && result[length - 1] is not ('\'' or '"'))
                {
                    length--;
                }

                result.Length = length;
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    public override bool TryGetToolTip(DataGridViewCellMouseEventArgs e, GitRevision revision, [NotNullWhen(returnValue: true)] out string? toolTip)
    {
        if (revision.ObjectId.IsArtificial)
        {
            toolTip = default;
            return false;
        }

        if (revision.Author == revision.Committer && revision.AuthorDate == revision.CommitDate)
        {
            toolTip = $"{revision.AuthorDate:g} {revision.Author} authored and committed";
        }
        else
        {
            toolTip =
                $"{revision.AuthorDate:g} {revision.Author} authored\n" +
                $"{revision.CommitDate:g} {revision.Committer} committed";
        }

        return true;
    }

    internal static TestAccessor GetTestAccessor() => new();

    internal readonly struct TestAccessor
    {
        internal string FormatDate(DateTime dt, IFormatProvider? formatProvider = null)
            => DateColumnProvider.FormatDate(dt, formatProvider);
    }
}
