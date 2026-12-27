using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class TestAppBuilderTests
{
    [Test]
    public Task Headless_session_should_own_the_dispatcher_after_a_worker_accesses_it_during_startup()
        => DedicatedHeadlessTestSession.RunAsync(() =>
        {
            Dispatcher.UIThread.CheckAccess().Should().BeTrue();
            Window window = new();
            try
            {
                window.Dispatcher.Should().BeSameAs(Dispatcher.UIThread);
                window.Show();
                window.IsVisible.Should().BeTrue();
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        }, BuildAppWithLateCallback);

    private static AppBuilder BuildAppWithLateCallback()
    {
        AppBuilder builder = TestAppBuilder.BuildAvaloniaApp();
        Action initialize = builder.RuntimePlatformServicesInitializer!;
        return builder.UseRuntimePlatformSubsystem(() =>
        {
            // Model a previous test's worker between the headless session reset and platform initialization.
            Thread worker = new(() => _ = Dispatcher.UIThread);
            worker.Start();
            worker.Join();
            Dispatcher.UIThread.CheckAccess().Should().BeFalse();

            initialize();
        }, builder.RuntimePlatformServicesName!);
    }
}
