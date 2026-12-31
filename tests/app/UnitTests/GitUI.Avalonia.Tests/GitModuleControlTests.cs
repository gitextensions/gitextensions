using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using GitExtensions.Extensibility.Git;
using GitUI;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class GitModuleControlTests
{
    [AvaloniaTest]
    public void Window_and_module_handles_should_come_from_the_host_top_level()
    {
        using CommandControl control = new();
        ((IWin32Window)control).Handle.Should().Be(0);
        using InitializedTestForm owner = new() { Content = control };
        owner.Show();
        try
        {
            nint expected = owner.TryGetPlatformHandle()?.Handle ?? 0;
            ((IWin32Window)owner).Handle.Should().Be(expected);
            ((IWin32Window)control).Handle.Should().Be(expected);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Lazy_command_discovery_should_initialize_the_control_once_and_observe_repository_changes()
    {
        IGitUICommands initial = Substitute.For<IGitUICommands>();
        CommandHost host = new(initial);
        CommandControl control = new();
        host.Content = control;

        control.TryGetUICommandsDirect(out _).Should().BeFalse();
        control.UICommands.Should().BeSameAs(initial);
        control.UICommands.Should().BeSameAs(initial);
        control.Initializations.Should().Be(1);
        control.TryGetUICommandsDirect(out IGitUICommands? discovered).Should().BeTrue();
        discovered.Should().BeSameAs(initial);

        IGitUICommands replacement = Substitute.For<IGitUICommands>();
        host.ChangeCommands(replacement);
        control.RepositoryChanges.Should().Be(1);
        control.UICommands.Should().BeSameAs(replacement);
        control.Initializations.Should().Be(1);
    }

    [AvaloniaTest]
    public void Explicit_command_source_should_be_initialized_once_and_cannot_be_replaced()
    {
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        CommandControl control = new() { UICommandsSource = source };

        control.UICommandsSource.Should().BeSameAs(source);
        control.Initializations.Should().Be(1);
        Action replace = () => control.UICommandsSource = source;
        replace.Should().Throw<InvalidOperationException>();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Background_command_discovery_should_bind_once_on_the_dispatcher(bool joinFromOwner)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using CommandControl control = new();
        Func<Task> readBeforeAttachment = () => Task.Run(() => control.UICommandsSource);
        await readBeforeAttachment.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The UI Command Source is not available for this control.*");
        control.Initializations.Should().Be(0);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        CommandHost host = new(commands) { Content = control };
        bool boundOnDispatcher = false;
        control.UICommandsSourceSet += (_, _) => boundOnDispatcher = Dispatcher.UIThread.CheckAccess();
        TaskCompletionSource callersReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int callers = 0;
        TaskManager owner = ThreadHelper.CreateTaskManager();

#pragma warning disable VSTHRD103 // Exercise the owner's synchronous join path.
        IGitUICommandsSource[] sources = joinFromOwner
            ? owner.JoinableTaskFactory.Run(ReadBothAsync)
            : await ReadBothAsync();
#pragma warning restore VSTHRD103

        sources.Should().OnlyContain(source => ReferenceEquals(source, host));
        boundOnDispatcher.Should().BeTrue("the real logical tree and source callbacks belong to the native dispatcher");
        control.Initializations.Should().Be(1);
        control.TryGetUICommandsDirect(out IGitUICommands? discovered).Should().BeTrue();
        discovered.Should().BeSameAs(commands);

        Task<IGitUICommandsSource[]> ReadBothAsync()
            => Task.WhenAll(ReadSourceAsync(), ReadSourceAsync()).WaitAsync(TimeSpan.FromSeconds(10));

        Task<IGitUICommandsSource> ReadSourceAsync()
            => Task.Run(async () =>
            {
                if (Interlocked.Increment(ref callers) == 2)
                {
                    callersReady.TrySetResult();
                }

#pragma warning disable VSTHRD003 // Both worker calls release this test-only latch.
                await callersReady.Task;
#pragma warning restore VSTHRD003
                return control.UICommandsSource;
            });
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Runtime_load_should_wait_for_the_command_source_when_a_control_enters_the_tree(bool assignDirectly)
    {
        using CommandControl control = new();
        Window window = new() { Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.RuntimeLoads.Should().Be(0);

            window.Content = null;
            CommandHost host = new(Substitute.For<IGitUICommands>());
            if (assignDirectly)
            {
                control.UICommandsSource = host;
                window.Content = control;
            }
            else
            {
                host.Content = control;
                window.Content = host;
            }

            Dispatcher.UIThread.RunJobs();
            control.RuntimeLoads.Should().Be(1);
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class CommandControl : GitModuleControl
    {
        public CommandControl()
        {
            InitializeComplete();
        }

        public int Initializations { get; private set; }
        public int RepositoryChanges { get; private set; }
        public int RuntimeLoads { get; private set; }

        protected override void OnRuntimeLoad()
        {
            base.OnRuntimeLoad();
            _ = UICommands;
            RuntimeLoads++;
        }

        protected override void OnUICommandsSourceSet(IGitUICommandsSource source)
        {
            base.OnUICommandsSourceSet(source);
            Initializations++;
            source.UICommandsChanged += (_, _) => RepositoryChanges++;
        }
    }

    private sealed class CommandHost(IGitUICommands commands) : ContentControl, IGitUICommandsSource
    {
        public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged;

        public IGitUICommands UICommands { get; private set; } = commands;

        public void ChangeCommands(IGitUICommands replacement)
        {
            IGitUICommands previous = UICommands;
            UICommands = replacement;
            UICommandsChanged?.Invoke(this, new GitUICommandsChangedEventArgs(previous));
        }
    }
}
