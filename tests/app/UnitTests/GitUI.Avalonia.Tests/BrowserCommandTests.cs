using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.BuildServerIntegration;
using GitUI.LeftPanel;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class BrowserCommandTests
{
    private const string Url = "https://example.test/repository";
    private readonly FieldInfo _shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
    private object? _previous;
    private WinFormsShims.IOsShell _shell = null!;

    [SetUp]
    public void SetUp()
    {
        _previous = _shellField.GetValue(null);
        _shell = Substitute.For<WinFormsShims.IOsShell>();
        _shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        WinFormsShims.ShimHost.OsShell = _shell;
    }

    [TearDown]
    public void TearDown() => _shellField.SetValue(null, _previous);

    [AvaloniaTest]
    public void Open_url_script_should_dispatch_its_expanded_argument()
    {
        using InitializedTestForm owner = new();
        owner.Show();
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        ScriptInfo script = new() { Name = "Open repository", Command = "{openurl}", Arguments = Url };

        ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeTrue();

        _shell.Received(1).TryLaunch(Url, WinFormsShims.OsShellLaunchKind.OpenUri);
    }

    [AvaloniaTest]
    public void Remote_browser_should_dispatch_only_the_http_fetch_url()
    {
        using RemoteBranchTree tree = new(new TreeViewItem(), Substitute.For<IGitUICommandsSource>(), null, Substitute.For<ICheckRefs>());
        RemoteRepoNode local = new(tree, "local", null, new Remote("local", Path.GetTempPath(), Url), isEnabled: true);
        RemoteRepoNode web = new(tree, "origin", null, new Remote("origin", Url, Url + "/push"), isEnabled: true);

        local.OpenRemoteUrlInBrowser();
        _shell.ReceivedCalls().Should().BeEmpty();
        web.OpenRemoteUrlInBrowser();

        _shell.Received(1).TryLaunch(Url, WinFormsShims.OsShellLaunchKind.OpenUri);
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void Build_column_should_dispatch_the_url_of_the_bound_revision(bool hasUrl)
    {
        IGitModule module = Substitute.For<IGitModule>();
        using RevisionGridControl grid = new();
        using BuildServerWatcher watcher = new(grid, grid, () => module);
        TextBlock cell = (TextBlock)watcher.ColumnProvider.CreateCell();
        GitRevision revision = new(ObjectId.Random());
        if (hasUrl)
        {
            revision.BuildStatus = new BuildInfo { Url = Url };
        }

        cell.DataContext = revision;
        cell.Text = "Build";
        Window host = new() { Content = cell, Width = 180, Height = 50 };
        try
        {
            host.Show();
            host.UpdateLayout();
            Point target = cell.TranslatePoint(new Point(4, cell.Bounds.Height / 2), host)!.Value;
            host.MouseMove(target);
            host.MouseDown(target, Avalonia.Input.MouseButton.Left);
            host.MouseUp(target, Avalonia.Input.MouseButton.Left);
            _shell.Received(hasUrl ? 1 : 0).TryLaunch(Url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            host.Close();
        }
    }
}
