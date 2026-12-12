using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CustomDiffMergeToolProviderTests
{
    [AvaloniaTest]
    public async Task Provider_should_put_the_default_tool_first_and_route_selected_tools()
    {
        bool showAvailableDiffTools = AppSettings.ShowAvailableDiffTools;
        CustomDiffMergeToolProvider provider = new();
        await provider.ClearAsync(isDiff: true);

        try
        {
            AppSettings.ShowAvailableDiffTools.Value = true;
            IGitModule module = Substitute.For<IGitModule>();
            module.GetEffectiveSetting(Arg.Any<string>(), Arg.Any<string>()).Returns("meld");
            module.GetCustomDiffMergeTools(isDiff: true, Arg.Any<CancellationToken>()).Returns(
                "'git difftool --tool=<tool>' may be set to one of the following:\n\t\tkdiff3\n\t\tmeld\n");

            MenuItem parent = new() { Header = "Open with difftool", InputGesture = new KeyGesture(Key.F3) };
            object? clickedSender = null;
            List<GitUI.CustomDiffMergeTool> menus =
            [
                new(parent, (sender, _) => clickedSender = sender),
            ];

            await provider.AwaitMenuUpdateAsync(module, menus, isDiff: true);

            MenuItem[] items = parent.Items.OfType<MenuItem>().ToArray();
            items.Should().HaveCount(3, "two tools and the disable command are menu items");
            items[0].Tag.Should().Be("meld", "the configured default tool is first");
            items[0].FontWeight.Should().Be(FontWeight.Bold);
            items[0].InputGesture.Should().Be(parent.InputGesture);
            items[1].Tag.Should().Be("kdiff3");

            items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            clickedSender.Should().BeSameAs(items[1]);

            items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            AppSettings.ShowAvailableDiffTools.Value.Should().BeFalse();
            parent.Items.Should().BeEmpty();
        }
        finally
        {
            AppSettings.ShowAvailableDiffTools.Value = showAvailableDiffTools;
            await provider.ClearAsync(isDiff: true);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Owner_managed_load_should_clear_existing_menu_items_on_the_dispatcher()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowAvailableDiffTools.Value = false;
        using JoinableTaskContext context = new();
        CustomDiffMergeToolProvider provider = new();
        MenuItem parent = new();
        parent.Items.Add(new MenuItem());
        bool? clearedOnDispatcher = null;
        ((INotifyCollectionChanged)parent.Items).CollectionChanged += (_, _) => clearedOnDispatcher = Dispatcher.UIThread.CheckAccess();
        IGitModule module = Substitute.For<IGitModule>();
        List<GitUI.CustomDiffMergeTool> menus = [new(parent, (_, _) => { })];

        await Task.Factory.StartNew(
            () =>
            {
                Dispatcher.UIThread.CheckAccess().Should().BeFalse("the File History owner can start this task on a worker");
                return provider.LoadCustomDiffMergeToolsAsync(
                    module, menus, isDiff: true, delay: 0, joinableTaskFactory: context.Factory, cancellationToken: CancellationToken.None);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();

        parent.Items.Should().BeEmpty();
        clearedOnDispatcher.Should().BeTrue();
    }

    [Test]
    public void GitUICommands_should_translate_revision_selection_for_the_module_difftool()
    {
        IGitModule module = Substitute.For<IGitModule>();
        GitUICommands commands = new(Substitute.For<IServiceProvider>(), module);
        GitRevision revision = new(ObjectId.Parse("2222222222222222222222222222222222222222"))
        {
            ParentIds = [ObjectId.Parse("1111111111111111111111111111111111111111")],
        };

        commands.OpenWithDifftool(
            owner: null,
            revisions: [revision],
            fileName: "src/file.txt",
            oldFileName: null,
            RevisionDiffKind.DiffAB,
            isTracked: true,
            customTool: "meld");

        module.Received(1).OpenWithDifftool(
            "src/file.txt",
            null,
            "1111111111111111111111111111111111111111",
            "2222222222222222222222222222222222222222",
            isTracked: true,
            customTool: "meld");
    }
}
