using CommonTestUtils;
using GitCommands.Git;
using GitUI;
using GitUI.CommandsDialogs;
using LibGit2Sharp;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public class FormPushTests
{
    private const string LocalBranch = "feature/filter-local";
    private const string PushColumn = "PushColumn";
    private const string RemoteBranch = "archive/filter-remote";
    private const string RemoteColumn = "RemoteColumn";

    // Created once for the fixture
    private ReferenceRepository _referenceRepository = null!;

    // Created once for each test
    private GitUICommands _commands = null!;

    [SetUp]
    public void SetUp()
    {
        _referenceRepository = new ReferenceRepository();
        _commands = new GitUICommands(GlobalServiceContainer.CreateDefaultMockServiceContainer(), _referenceRepository.Module);
    }

    [TearDown]
    public void TearDown()
    {
        _referenceRepository.Dispose();
    }

    [TestCase(PushColumn)]
    [TestCase("ForceColumn")]
    public void BranchFilter_should_find_local_and_remote_branches_and_preserve_checked_actions(string actionColumn)
    {
        const string localColumn = "LocalColumn";
        const string deleteColumn = "DeleteColumn";

        CreateTestBranches();

        RunFormTest(form =>
        {
            FormPush.TestAccessor accessor = form.GetTestAccessor();
            accessor.SelectMultipleBranchTab();
            DataGridView grid = accessor.BranchGrid;
            int unfilteredCount = grid.RowCount;
            IEnumerable<DataGridViewRow> rows = grid.Rows.Cast<DataGridViewRow>();

            accessor.BranchFilter.Text = "TER-lo";
            accessor.BranchFilterLabel.Visible.Should().BeTrue();
            accessor.BranchFilter.AccessibilityObject.Name.Should().Be(accessor.BranchFilterLabel.Text.Replace("&", string.Empty));
            DataGridViewRow local = rows.Should().ContainSingle().Which;
            local.Cells[localColumn].Value.Should().Be(LocalBranch);
            local.Cells[actionColumn].Value = true;

            accessor.BranchFilter.Text = "TER-re";
            DataGridViewRow remote = rows.Should().ContainSingle().Which;
            remote.Cells[RemoteColumn].Value.Should().Be(RemoteBranch);
            remote.Cells[deleteColumn].Value = true;

            accessor.BranchFilter.Text = "no-such-branch";
            rows.Should().BeEmpty();

            accessor.BranchFilter.Clear();
            rows.Should().HaveCount(unfilteredCount);
            rows.Single(row => Equals(row.Cells[localColumn].Value, LocalBranch)).Cells[actionColumn].Value.Should().Be(true);
            rows.Single(row => Equals(row.Cells[RemoteColumn].Value, RemoteBranch)).Cells[deleteColumn].Value.Should().Be(true);
        });
    }

    [Test]
    public void BranchGrid_should_draw_row_and_column_separators_through_remote_only_actions()
    {
        CreateTestBranches();
        RunFormTest(form =>
        {
            FormPush.TestAccessor accessor = form.GetTestAccessor();
            accessor.SelectMultipleBranchTab();
            DataGridView grid = accessor.BranchGrid;
            DataGridViewRow remoteOnly = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Cells[RemoteColumn].Value, RemoteBranch));
            DataGridViewCell actionCell = remoteOnly.Cells[PushColumn];
            grid.FirstDisplayedScrollingRowIndex = remoteOnly.Index;
            Rectangle cell = grid.GetCellDisplayRectangle(actionCell.ColumnIndex, remoteOnly.Index, cutOverflow: true);
            cell.Size.Should().Be(actionCell.Size, "both edges of the cell must be in view");
            using Bitmap rendering = new(grid.Width, grid.Height);
            grid.DrawToBitmap(rendering, grid.ClientRectangle);

            int middleX = cell.Left + (cell.Width / 2);
            int middleY = cell.Top + (cell.Height / 2);
            Color interior = rendering.GetPixel(middleX, middleY);
            rendering.GetPixel(cell.Right - 1, middleY).Should().NotBe(interior, "the column separator must remain visible");
            rendering.GetPixel(middleX, cell.Bottom - 1).Should().NotBe(interior, "the row separator must remain visible");
        });
    }

    // Note: the DataBindings between ForcePushTags and ForcePushBranches or ckForceWithLease (depending on Git version) do not function in this test environment
    [TestCase(false, false, false, ForcePushOptions.DoNotForce)]
    [TestCase(false, true, false, ForcePushOptions.Force)]
    [TestCase(false, false, true, ForcePushOptions.Force)] // ForcePushTag requires normal force as with-lease is not allowed for tags
    [TestCase(false, true, true, ForcePushOptions.Force)]
    [TestCase(true, false, false, ForcePushOptions.ForceWithLease)] // would be ForcePushOptions.DoNotForce if DataBindings were working
    [TestCase(true, true, false, ForcePushOptions.Force)]
    [TestCase(true, false, true, ForcePushOptions.Force)] // ForcePushBranches and ForcePushTags take precedence over ckForceWithLease
    [TestCase(true, true, true, ForcePushOptions.Force)] // ForcePushBranches and ForcePushTags take precedence over ckForceWithLease
    public void Should_choose_correct_force_push_option_for_checkbox_state(
        bool forcePushBranchWithLeaseChecked, bool forcePushBranchChecked, bool forcePushTagChecked, ForcePushOptions forcePushOption)
    {
        RunFormTest(
            form =>
            {
                FormPush.TestAccessor accessor = form.GetTestAccessor();

                accessor.ForcePushTags.Checked = forcePushTagChecked;
                accessor.ckForceWithLease.Checked = forcePushBranchWithLeaseChecked;
                accessor.ForcePushBranches.Checked = forcePushBranchChecked;

                accessor.GetForcePushOption().Should().Be(forcePushOption);
            });
    }

    private void CreateTestBranches()
    {
        _referenceRepository.CreateBranch(LocalBranch, "HEAD");
        _referenceRepository.CreateRemoteForBranch(LocalBranch);
        using Repository repository = new(_referenceRepository.Module.WorkingDir);
        repository.Refs.Add($"refs/remotes/origin/{RemoteBranch}", repository.Head.Tip.Id);
    }

    private void RunFormTest(Action<FormPush> testDriver)
    {
        RunFormTest(
            form =>
            {
                testDriver(form);
                return Task.CompletedTask;
            });
    }

    private void RunFormTest(Func<FormPush, Task> testDriverAsync)
    {
        UITest.RunForm(
            () =>
            {
                // False because we haven't performed any actions
                _commands.StartPushDialog(owner: null, pushOnShow: false, forceWithLease: false, out _).Should().BeFalse();
            },
            testDriverAsync);
    }
}
