using GitCommands;
using GitCommands.Utils;
using GitUI.LeftPanel.ContextMenu;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitUITests.UserControls;

[SetCulture("en-US")]
[SetUICulture("en-US")]
public class GitRefsSortOrderContextMenuItemTests
{
    private Action _onSortOrderChanged = null!;
    private GitRefsSortOrderContextMenuItem _itemUnderTest = null!;

    [SetUp]
    public void Setup()
    {
        _onSortOrderChanged = Substitute.For<Action>();
        _itemUnderTest = new GitRefsSortOrderContextMenuItem(_onSortOrderChanged);
    }

    [TearDown]
    public void TearDown()
    {
        _itemUnderTest.Dispose();
    }

    [Test]
    public void Should_show_all_sort_options()
    {
        _itemUnderTest.HasDropDownItems.Should().BeTrue();
        _itemUnderTest.DropDownItems.Count.Should().Be(EnumHelper.GetValues<GitRefsSortOrder>().Length);
    }

    private static IEnumerable<TestCaseData> SortOrderOptions
    {
        get
        {
            foreach (GitRefsSortOrder order in EnumHelper.GetValues<GitRefsSortOrder>())
            {
                yield return new TestCaseData(order);
            }
        }
    }

    [TestCaseSource(nameof(SortOrderOptions))]
    public void Only_the_current_sort_option_is_selected(GitRefsSortOrder order)
    {
        GitRefsSortOrder original = AppSettings.RefsSortOrder;
        try
        {
            AppSettings.RefsSortOrder.Value = order;

            // invoke the requery method to reselect the proper sub item
            _itemUnderTest.GetTestAccessor().RaiseDropDownOpening();

            AssertOnlyCheckedItemIs(order);
        }
        finally
        {
            AppSettings.RefsSortOrder.Value = original;
        }
    }

    [Test]
    public void Clicking_an_item_sets_sort_in_service()
    {
        GitRefsSortOrder original = AppSettings.RefsSortOrder;
        try
        {
            // Reset to the default
            AppSettings.RefsSortOrder.Value = GitRefsSortOrder.Descending;

            foreach (ToolStripMenuItem item in _itemUnderTest.DropDownItems.Cast<ToolStripMenuItem>())
            {
                item.PerformClick();
                _onSortOrderChanged.Received(1).Invoke();
                _onSortOrderChanged.ClearReceivedCalls();
            }
        }
        finally
        {
            AppSettings.RefsSortOrder.Value = original;
        }
    }

    private void AssertOnlyCheckedItemIs(GitRefsSortOrder sortType)
    {
        ToolStripMenuItem matchingSubItem = _itemUnderTest.DropDownItems.Cast<ToolStripMenuItem>().Single(i => i!.Tag!.Equals(sortType));
        matchingSubItem.Checked.Should().BeTrue();

        foreach (ToolStripMenuItem otherItem in _itemUnderTest.DropDownItems.Cast<ToolStripMenuItem>().Except(new[] { matchingSubItem }))
        {
            otherItem.Checked.Should().BeFalse();
        }
    }
}
