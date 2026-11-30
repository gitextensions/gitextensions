using GitUI.Editor;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DifftasticWidthTests
{
    [TestCase(1500, 7.2f, 200)]
    [TestCase(500, 7.2f, 88)]
    [TestCase(1499, 7.5f, 198)]
    [TestCase(1500, 0f, 88)]
    [TestCase(1500, -1f, 88)]
    [TestCase(1050, 7.0f, 150)]
    public void ComputeSideBySideWidth_should_clamp_and_round_the_columns(int width, float cellWidth, int expected)
        => DifftasticWidth.ComputeSideBySideWidth(width, cellWidth).Should().Be(expected);

    [Test]
    public void MeasureCharWidth_should_return_zero_without_an_editor()
        => DifftasticWidth.MeasureCharWidth(editor: null).Should().Be(0f);
}
