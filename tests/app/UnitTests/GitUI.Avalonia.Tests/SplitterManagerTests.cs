using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using GitCommands.Settings;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Settings;
using GitUI;
using GitUI.Compat;
using NSubstitute;
using SplitContainer = GitUI.Compat.WinFormsControls.SplitContainer;

namespace GitExtensionsTests;

[TestFixture]
[Category("P8.6i.126")]
public sealed class SplitterManagerTests
{
    [AvaloniaTest]
    public void Font_scaled_grid_should_update_the_unmodified_default_and_keep_a_keyboard_adjustment_after_collapse()
    {
        Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("300,6,*") };
        GridSplitter splitter = new() { ResizeDirection = GridResizeDirection.Columns, Focusable = true };
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        GridSplitterTarget target = new(grid, FixedPanel.Panel1, designFontWidth: 7);
        Window window = new() { Content = grid, Width = 800, Height = 500 };
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            Layout();
            CheckDefault(1.5);
            target.Panel1Collapsed = true;
            window.SetRenderScaling(1);
            Layout();
            target.Panel1Collapsed = false;
            Layout();
            CheckDefault(1);

            double initialWidth = grid.ColumnDefinitions[0].ActualWidth;
            splitter.Focus().Should().BeTrue();
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            Layout();
            double adjustedWidth = grid.ColumnDefinitions[0].ActualWidth;
            adjustedWidth.Should().BeGreaterThan(initialWidth);
            target.Panel1Collapsed = true;
            window.SetRenderScaling(1.5);
            Layout();
            target.Panel1Collapsed = false;
            Layout();
            grid.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(adjustedWidth, 0.01);
        }
        finally
        {
            window.Close();
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        void CheckDefault(double scale)
        {
            int unit = WinFormsTextMeasurer.GetFontAutoScaleWidth(grid, scale);
            (grid.ColumnDefinitions[0].ActualWidth * scale).Should().BeApproximately(Math.Round(300d * unit / 7), 0.01);
            grid.ColumnDefinitions[1].ActualWidth.Should().Be(6);
        }
    }

    [AvaloniaTest]
    public void Grid_splitter_should_retain_a_distance_larger_than_its_unrealized_bounds()
    {
        IConfigValueStore store = Substitute.For<IConfigValueStore>();
        store.GetValue("Main_Distance").Returns("700");
        SplitContainer grid = new() { ColumnDefinitions = new ColumnDefinitions("*,6,*") };
        GridSplitter splitter = new() { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        SplitterManager manager = new(new SettingsSource<IConfigValueStore>(store));
        manager.AddSplitter(grid, "Main");

        manager.RestoreSplitters();

        manager.GetTestAccessor().Splitters.Single().IsRestorePending.Should().BeTrue();
        Window window = new() { Content = grid, Width = 1000, Height = 500 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            grid.ColumnDefinitions[0].Width.Should().Be(new GridLength(700));
            grid.ColumnDefinitions[0].ActualWidth.Should().Be(700);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Nested_splitters_should_preserve_each_owner_prefix_and_forward_the_default_distance()
    {
        Dictionary<string, string?> values = [];
        IConfigValueStore store = Substitute.For<IConfigValueStore>();
        store.GetValue(Arg.Any<string>()).Returns(call => values.GetValueOrDefault(call.Arg<string>()));
        store.When(config => config.SetValue(Arg.Any<string>(), Arg.Any<string?>()))
            .Do(call => values[call.ArgAt<string>(0)] = call.ArgAt<string?>(1));
        SplitterManager manager = new(new SettingsSource<IConfigValueStore>(store));
        NestedSplitterManager browse = new(manager, "Browse");
        NestedSplitterManager diff = new(browse, "Diff");
        SplitContainer browseSplitter = CreateSplitter();
        SplitContainer diffSplitter = CreateSplitter();
        browse.AddSplitter(browseSplitter, 175);
        diff.AddSplitter(diffSplitter, 245);
        Window window = new() { Content = new StackPanel { Children = { browseSplitter, diffSplitter } }, Width = 700, Height = 500 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            manager.RestoreSplitters();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            manager.SaveSplitters();

            values["Browse.Main_Distance"].Should().Be("175");
            values["Browse.Diff.Main_Distance"].Should().Be("245");
            values["Browse.Main_Distance"] = "225";
            values["Browse.Diff.Main_Distance"] = "290";

            manager.RestoreSplitters();

            browseSplitter.ColumnDefinitions[0].Width.Should().Be(new GridLength(225));
            diffSplitter.ColumnDefinitions[0].Width.Should().Be(new GridLength(290));
        }
        finally
        {
            window.Close();
        }

        static SplitContainer CreateSplitter()
        {
            SplitContainer grid = new() { Name = "Main", Height = 200, ColumnDefinitions = new ColumnDefinitions("*,6,*") };
            GridSplitter splitter = new() { ResizeDirection = GridResizeDirection.Columns };
            Grid.SetColumn(splitter, 1);
            grid.Children.Add(splitter);
            return grid;
        }
    }

    [Test]
    public void Delegating_splitter_target_should_round_trip_distance_and_size()
    {
        Dictionary<string, string?> values = [];
        IConfigValueStore store = Substitute.For<IConfigValueStore>();
        store.GetValue(Arg.Any<string>()).Returns(call => values.GetValueOrDefault(call.Arg<string>()));
        store.When(config => config.SetValue(Arg.Any<string>(), Arg.Any<string?>()))
            .Do(call => values[call.ArgAt<string>(0)] = call.ArgAt<string?>(1));
        SettingsSource settings = new SettingsSource<IConfigValueStore>(store);
        double distance = 275;
        double size = 600;

        SplitterManager manager = new(settings);
        manager.AddSplitter("MainSplitContainer", () => distance, value => distance = value, () => size);
        manager.SaveSplitters();

        values["MainSplitContainer_Distance"].Should().Be("275");
        values["MainSplitContainer_Size"].Should().Be("600");

        distance = 100;
        size = 600;
        SplitterManager restoredManager = new(settings);
        restoredManager.AddSplitter("MainSplitContainer", () => distance, value => distance = value, () => size);
        restoredManager.RestoreSplitters();

        distance.Should().Be(275);
    }
}
