using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using CommonTestUtils;
using GitUI.NBugReports;
using GitUIPluginInterfaces;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace GitExtensions.UITests.NBugReports;

public sealed class UserPluginFailureTests
{
    private const string _contractName = "PluginFailureTest.Contract";
    private const string _pluginName = "GitExtensions.PluginFailureTest";

    private const string _pluginSource = """
        using System;
        using System.Runtime.CompilerServices;
        using Contract;

        public static class Commands
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void Execute(object sender, EventArgs args) => GC.KeepAlive(Identity<ObjectId>(null));

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void ExecuteWithConstructor(object sender, EventArgs args) => GC.KeepAlive(new ObjectId());

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void RunCallback(Action callback)
            {
                callback();
                GC.KeepAlive(callback);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void ThrowOrdinaryError(object sender, EventArgs args) => throw new InvalidOperationException();

            private static T Identity<T>(T value) => value;
        }
        """;

    private readonly AssemblyLoadContext _loadContext = new(nameof(UserPluginFailureTests), isCollectible: true);
    private Type _commands = null!;

    [OneTimeSetUp]
    public void LoadPluginAgainstChangedContract()
    {
        using MemoryStream oldContract = Compile(_contractName, "namespace Contract; public sealed class ObjectId { }");
        using MemoryStream plugin = Compile(_pluginName, _pluginSource, MetadataReference.CreateFromStream(oldContract));
        using MemoryStream currentContract = Compile(_contractName, "namespace Contract; public readonly struct ObjectId { }");
        _loadContext.LoadFromStream(currentContract);

        // Discovery can resolve all the types. Only JIT compilation of the action sees the mismatch.
        _commands = _loadContext.LoadFromStream(plugin).GetTypes().Single();
    }

    [OneTimeTearDown]
    public void UnloadPlugin()
    {
        _loadContext.Unload();
    }

    [Test]
    public async Task MenuClick_should_not_attribute_host_linkage_error_to_plugin_caller()
    {
        Action<Action> forward = GetCommand<Action<Action>>("RunCallback");
        Exception error = await ClickMenuAsync((_, _) => forward(ThrowFromHost));
        error.Should().BeOfType<TypeLoadException>();
        new StackTrace(error).GetFrames().Select(frame => frame.GetMethod()?.Module.Assembly).Should().Contain(_commands.Assembly);

        UIReporter.TestAccessor.TryCreateUserPluginFailureReport(error, isTerminating: false, IsFixturePlugin).Should().BeNull();
    }

    [Test]
    public async Task MenuClick_should_not_treat_an_ordinary_plugin_error_as_a_linkage_error()
    {
        Exception error = await ClickMenuAsync(GetCommand<EventHandler>("ThrowOrdinaryError"));
        error.Should().BeOfType<InvalidOperationException>();

        UIReporter.TestAccessor.TryCreateUserPluginFailureReport(error, isTerminating: false, IsFixturePlugin).Should().BeNull();
    }

    [TestCase("Execute", typeof(TypeLoadException))]
    [TestCase("ExecuteWithConstructor", typeof(MissingMethodException))]
    public async Task MenuClick_should_report_plugin_linkage_error(string method, Type expectedType)
    {
        Exception error = await ClickMenuAsync(GetCommand<EventHandler>(method));
        error.Should().BeOfType(expectedType);
        if (error is TypeLoadException typeLoadError)
        {
            typeLoadError.TypeName.Should().Be("Contract.ObjectId");
        }

        TaskDialogPage page = UIReporter.TestAccessor.TryCreateUserPluginFailureReport(error, isTerminating: false, IsFixturePlugin)
            ?? throw new AssertionException("Expected an actionable warning for the incompatible plugin.");

        page.Icon.Should().Be(TaskDialogIcon.Warning);
        page.Heading.Should().Contain(_pluginName);
        page.Text.Should().Contain("Update or remove");
        (page.Expander?.Text).Should().Be(error.ToString());

        UIReporter.TestAccessor.TryCreateUserPluginFailureReport(error, isTerminating: true, IsFixturePlugin).Should().BeNull();
        UIReporter.TestAccessor.TryCreateUserPluginFailureReport(error, isTerminating: false, ManagedExtensibility.IsUserPluginAssembly).Should().BeNull();
    }

    private static Task<Exception> ClickMenuAsync(EventHandler command)
    {
        // Use a separate WinForms thread so the intentional exception never reaches the test runner's handler.
        TaskCompletionSource<Exception> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                completion.SetResult(RunMenuClick(command));
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return completion.Task.WaitAsync(AsyncTestHelper.UnexpectedTimeout);
    }

    private static MemoryStream Compile(string assemblyName, string source, params MetadataReference[] references)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location), .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

        MemoryStream output = new();
        EmitResult result = compilation.Emit(output);
        if (!result.Success)
        {
            output.Dispose();
            Assert.Fail(string.Join(Environment.NewLine, result.Diagnostics));
        }

        output.Position = 0;
        return output;
    }

    private TDelegate GetCommand<TDelegate>(string method)
        where TDelegate : Delegate
        => _commands.GetMethod(method)?.CreateDelegate<TDelegate>() ?? throw new AssertionException($"Fixture method not found: {method}");

    private bool IsFixturePlugin(Assembly assembly) => ReferenceEquals(assembly, _commands.Assembly);

    private static Exception RunMenuClick(EventHandler command)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException, threadScope: true);
        using ApplicationContext context = new();
        using ToolStripMenuItem menu = new("Create pull request");
        using System.Windows.Forms.Timer timer = new() { Interval = 1 };

        Exception? error = null;
        menu.Click += command;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            menu.PerformClick();
            context.ExitThread();
        };
        ThreadExceptionEventHandler handleThreadException = (_, e) =>
        {
            error = e.Exception;
            context.ExitThread();
        };
        Application.ThreadException += handleThreadException;
        try
        {
            timer.Start();
            Application.Run(context);
        }
        finally
        {
            Application.ThreadException -= handleThreadException;
        }

        return error ?? throw new AssertionException("Expected WinForms to report the menu command failure.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromHost()
        => throw new TypeLoadException($"Could not load type 'Contract.ObjectId' from assembly '{_pluginName}' due to value type mismatch.");
}
