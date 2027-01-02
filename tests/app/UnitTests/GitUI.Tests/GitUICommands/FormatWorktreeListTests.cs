using GitUI;

namespace GitUITests.GitUICommandsTests;

public sealed class FormatWorktreeListTests
{
    [Test]
    public void FormatWorktreeList_should_list_all_items_up_to_the_maximum()
    {
        string[] items = ["a", "b", "c"];

        GitUICommands.TestAccessor.FormatWorktreeList(items, maxItems: 3, "\n").Should().Be("a\nb\nc");
    }

    [Test]
    public void FormatWorktreeList_should_count_the_items_left_out_on_the_last_line()
    {
        string[] items = ["a", "b", "c", "d", "e"];

        GitUICommands.TestAccessor.FormatWorktreeList(items, maxItems: 3, "\n\n")
            .Should().Be($"a\n\nb\n\n{string.Format(TranslatedStrings.WorktreesMore, 3)}");
    }
}
