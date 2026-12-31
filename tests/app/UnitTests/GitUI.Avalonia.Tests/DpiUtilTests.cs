using System.Drawing;
using System.Reflection;
using GitExtUtils.GitUI;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DpiUtilTests
{
    [Test]
    public void Original_DPI_overloads_should_normalize_source_dimensions_to_96_DPI()
    {
        InvokeScale(new Point(120, 150), 120).Should().Be(new Point(96, 120));
        InvokeScale(new Size(180, 120), 120).Should().Be(new Size(144, 96));
        InvokeScale(106.25F, 120).Should().Be(85F);
    }

    private static T InvokeScale<T>(T dimension, int originalDpi)
        where T : struct
    {
        MethodInfo? scale = typeof(DpiUtil).GetMethod(nameof(DpiUtil.Scale), [typeof(T), typeof(int)]);
        scale.Should().NotBeNull();
        return (T)scale!.Invoke(null, [dimension, originalDpi])!;
    }
}
