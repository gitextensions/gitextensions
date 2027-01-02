using GitUI.NBugReports;

namespace GitUITests.NBugReports;

public sealed class ExceptionExtensionsTests
{
    [Test]
    public void GetNestedMessages_should_indent_every_line_of_a_nested_message()
    {
        Exception exception = new("top", new Exception("first line\nsecond line"));

        string result = exception.GetNestedMessages();

        result.Should().Be(string.Join(Environment.NewLine, "top", "  first line", "  second line"));
    }

    [TestCase(1, new[] { "level 0" })]
    [TestCase(3, new[] { "level 0", "  level 1", "    level 2" })]
    [TestCase(4, new[] { "level 0", "  level 1", "    level 2", "      (more...)" })]
    [TestCase(6, new[] { "level 0", "  level 1", "    level 2", "      (more...)" })]
    public void GetNestedMessages_should_limit_the_indented_chain(int depth, string[] expectedLines)
    {
        Exception exception = new($"level {depth - 1}");
        for (int level = depth - 2; level >= 0; level--)
        {
            exception = new Exception($"level {level}", exception);
        }

        string result = exception.GetNestedMessages();

        result.Should().Be(string.Join(Environment.NewLine, expectedLines));
    }
}
