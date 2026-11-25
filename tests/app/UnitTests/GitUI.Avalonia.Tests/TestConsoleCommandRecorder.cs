using System.ComponentModel.Design;
using Avalonia.Controls;
using Avalonia.Threading;
using GitUI.ConsoleEmulation;
using NSubstitute;

namespace GitExtensionsTests;

internal sealed class TestConsoleCommandRecorder
{
    internal List<string> Arguments { get; } = [];

    internal static TestConsoleCommandRecorder Install(ServiceContainer services)
    {
        TestConsoleCommandRecorder recorder = new();
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(_ => recorder.CreateRunner());
        services.RemoveService(typeof(IConsoleEmulatorsRegistry));
        services.AddService(typeof(IConsoleEmulatorsRegistry), registry);
        return recorder;
    }

    private IConsoleCommandRunner CreateRunner()
    {
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new Border());
        runner.When(value => value.StartCommand(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>()))
            .Do(call =>
            {
                Arguments.Add(call.ArgAt<string>(1));
                Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0)));
            });
        return runner;
    }
}
