using System.Windows.Forms;

namespace GitUI.Tests;

[TestFixture]
public sealed class FormExtensionsTests
{
    [Test]
    public void ForceActivate_should_do_nothing_for_a_null_target()
    {
        Form? target = null;

        Action activate = () => target.ForceActivate();

        activate.Should().NotThrow();
    }
}
