using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;

namespace GitUI.Avalonia.Tests;

[TestFixture]
public sealed class FormExtensionsTests
{
    [Test]
    public void ForceActivate_should_do_nothing_for_a_null_target()
    {
        Window? target = null;

        Action activate = () => target.ForceActivate();

        activate.Should().NotThrow();
    }

    [AvaloniaTest]
    public void ForceActivate_should_bring_the_requested_window_forward_without_leaving_it_topmost()
    {
        Window target = new() { ShowActivated = false };
        Window other = new();
        List<bool> topmost = [];
        try
        {
            target.Show();
            other.Show();
            other.Activate();
            Dispatcher.UIThread.RunJobs();
            other.IsActive.Should().BeTrue();
            target.IsActive.Should().BeFalse();
            int activations = 0;
            target.Activated += (_, _) => activations++;
            target.PropertyChanged += (_, e) =>
            {
                if (e.Property == Window.TopmostProperty)
                {
                    topmost.Add(target.Topmost);
                }
            };

            target.ForceActivate();
            Dispatcher.UIThread.RunJobs();

            topmost.Should().Equal(true, false);
            target.IsActive.Should().BeTrue();

            // The headless backend delivers activation independently to each window.
            activations.Should().Be(1);
            other.Topmost.Should().BeFalse();
        }
        finally
        {
            other.Close();
            target.Close();
        }
    }
}
