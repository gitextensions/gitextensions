using System.Data;
using GitUI.CommandsDialogs;

namespace GitUITests.CommandsDialogs;

[TestFixture]
public class FormPushFilterTests
{
    private const string LocalColumn = "Local";
    private const string LocalOnly = "feature/local-only";
    private const string RemoteColumn = "Remote";
    private const string RemoteOnly = "archive/100%o'brien]";
    private const string Tracked = "work/topic";

    [TestCase("cal-ON", LocalOnly)]
    [TestCase("CKED/pu", Tracked)]
    [TestCase("00%O'", RemoteOnly)]
    [TestCase("]", RemoteOnly)]
    [TestCase("%", RemoteOnly)]
    [TestCase("*")]
    [TestCase("[")]
    [TestCase("missing")]
    [TestCase("", LocalOnly, Tracked, RemoteOnly)]
    public void ApplyBranchFilter_should_match_literal_substrings_in_either_branch_name(string filter, params string[] expectedBranches)
    {
        using DataTable branches = new();
        branches.Columns.Add(LocalColumn);
        branches.Columns.Add(RemoteColumn);
        branches.Rows.Add(LocalOnly, string.Empty);
        branches.Rows.Add(Tracked, "tracked/published");
        branches.Rows.Add(DBNull.Value, RemoteOnly);

        FormPush.TestAccessor.ApplyBranchFilter(branches.DefaultView, filter);

        branches.DefaultView.Cast<DataRowView>().Select(row => row.Row.Field<string>(LocalColumn) ?? row.Row.Field<string>(RemoteColumn))
            .Should().Equal(expectedBranches);
    }
}
