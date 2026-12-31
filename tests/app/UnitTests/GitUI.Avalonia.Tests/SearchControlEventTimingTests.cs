using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
[Category("P8.6i.126")]
public sealed class SearchControlEventTimingTests
{
    [AvaloniaTest]
    public void Disposing_the_search_control_twice_should_release_the_loader_once()
    {
        IDisposable search = new SearchControl<string>(_ => [], _ => { });

        search.Dispose();

        Assert.DoesNotThrow(search.Dispose);
    }

    [AvaloniaTest]
    public void Disposing_the_search_control_should_disconnect_pending_result_actions()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        using IDisposable lifetime = search;
        List<string> events = [];
        search.OnTextEntered += () => events.Add("entered");
        search.OnCancelled += () => events.Add("cancelled");
        ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
        results.ItemsSource = new[] { "candidate" };
        results.SelectedIndex = 0;
        results.IsVisible = true;
        TextBox input = search.FindControl<TextBox>("txtSearchBox")!;

        lifetime.Dispose();
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter });
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Escape });

        events.Should().BeEmpty();
        search.Text.Should().BeEmpty();
        results.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Text_changes_should_notify_the_owner_synchronously_once_after_the_value_changes(bool nativeTextBox)
    {
        SearchControl<string> search = new(_ => [], _ => { });
        using IDisposable lifetime = search;
        List<string> changes = [];
        search.TextChanged += (_, _) => changes.Add(search.Text);
        TextBox textBox = search.FindControl<TextBox>("txtSearchBox")!;

        SetText("first");
        changes.Should().Equal("first");
        SetText("second");
        changes.Should().Equal("first", "second");
        SetText("second");
        changes.Should().Equal(new[] { "first", "second" }, "assigning the same text does not raise a source change");

        Dispatcher.UIThread.RunJobs();
        changes.Should().Equal(new[] { "first", "second" }, "Avalonia's later rendered TextChanged must not duplicate the source notification");

        return;

        void SetText(string text)
        {
            if (nativeTextBox)
            {
                textBox.Text = text;
            }
            else
            {
                search.Text = text;
            }
        }
    }

    [AvaloniaTest]
    public void The_selected_candidate_should_keep_the_native_os_palette_in_dark_mode()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        using IDisposable lifetime = search;
        Window window = new() { Content = search, RequestedThemeVariant = ThemeVariant.Dark };
        ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
        results.ItemsSource = new[] { "portal.txt" };
        results.SelectedIndex = 0;
        results.IsVisible = true;
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            ContentPresenter row = results.ContainerFromIndex(0)!.GetVisualDescendants()
                .OfType<ContentPresenter>().Single(presenter => presenter.Name == "PART_ContentPresenter");
            AssertNativeSelection();
            window.MouseMove(row.TranslatePoint(row.Bounds.Center - row.Bounds.Position, window)!.Value);
            Dispatcher.UIThread.RunJobs();
            row.IsPointerOver.Should().BeTrue();
            AssertNativeSelection();

            void AssertNativeSelection()
            {
                results.SelectedIndex.Should().Be(0);
                row.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.FromRgb(0, 120, 215));
                row.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.White);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Selecting_a_candidate_should_notify_changed_text_before_the_original_entered_event()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        using IDisposable lifetime = search;
        List<string> events = [];
        search.TextChanged += (_, _) => events.Add("changed:" + search.Text);
        search.OnTextEntered += () => events.Add("entered:" + search.Text);
        ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
        results.ItemsSource = new[] { "candidate" };
        results.SelectedIndex = 0;

        search.FindControl<TextBox>("txtSearchBox")!.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyUpEvent,
            Key = Key.Enter,
        });

        events.Should().Equal("changed:candidate", "entered:candidate");
        results.IsVisible.Should().BeFalse();
        Dispatcher.UIThread.RunJobs();
        events.Should().Equal("changed:candidate", "entered:candidate");
    }
}
