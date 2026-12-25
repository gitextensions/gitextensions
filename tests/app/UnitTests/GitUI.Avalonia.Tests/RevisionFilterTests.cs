using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.Compat;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class RevisionFilterTests
{
    private string[] _revisionFilterDropdowns = null!;
    private bool _branchFilterEnabled;
    private bool _showCurrentBranchOnly;
    private bool _showOnlyFirstParent;
    private bool _showReflogReferences;
    private bool _showSimplifyByDecoration;
    private bool _hideMergeCommits;
    private bool _showFullHistory;
    private bool _showSimplifyMerges;

    [SetUp]
    public void SetUp()
    {
        _revisionFilterDropdowns = AppSettings.RevisionFilterDropdowns;
        _branchFilterEnabled = AppSettings.BranchFilterEnabled;
        _showCurrentBranchOnly = AppSettings.ShowCurrentBranchOnly;
        _showOnlyFirstParent = AppSettings.ShowOnlyFirstParent;
        _showReflogReferences = AppSettings.ShowReflogReferences;
        _showSimplifyByDecoration = AppSettings.ShowSimplifyByDecoration;
        _hideMergeCommits = AppSettings.HideMergeCommits;
        _showFullHistory = AppSettings.FullHistoryInFileHistory;
        _showSimplifyMerges = AppSettings.SimplifyMergesInFileHistory;

        AppSettings.RevisionFilterDropdowns = ["older"];
        AppSettings.BranchFilterEnabled.Value = false;
        AppSettings.ShowCurrentBranchOnly.Value = false;
        AppSettings.ShowOnlyFirstParent.Value = false;
        AppSettings.ShowReflogReferences.Value = false;
        AppSettings.ShowSimplifyByDecoration.Value = false;
        AppSettings.HideMergeCommits.Value = false;
        AppSettings.FullHistoryInFileHistory.Value = false;
        AppSettings.SimplifyMergesInFileHistory.Value = false;
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.RevisionFilterDropdowns = _revisionFilterDropdowns;
        AppSettings.BranchFilterEnabled.Value = _branchFilterEnabled;
        AppSettings.ShowCurrentBranchOnly.Value = _showCurrentBranchOnly;
        AppSettings.ShowOnlyFirstParent.Value = _showOnlyFirstParent;
        AppSettings.ShowReflogReferences.Value = _showReflogReferences;
        AppSettings.ShowSimplifyByDecoration.Value = _showSimplifyByDecoration;
        AppSettings.HideMergeCommits.Value = _hideMergeCommits;
        AppSettings.FullHistoryInFileHistory.Value = _showFullHistory;
        AppSettings.SimplifyMergesInFileHistory.Value = _showSimplifyMerges;
    }

    [AvaloniaTest]
    public void Quick_filter_should_include_presets_and_promote_applied_history()
    {
        FilterToolBar toolbar = CreateToolbar(out IRevisionGridFilter revisionGridFilter, out _);
        FilterToolBar.TestAccessor accessor = toolbar.GetTestAccessor();

        toolbar.GetRevisionFilters().Should().ContainInOrder(
            "older",
            @"--invert-grep --grep=""EXCLUDE_COMMIT_MESSAGE_REGEX_PATTERN""",
            @"--perl-regexp --author=""^(?!.*EXCLUDE_AUTHOR_REGEX_PATTERN)""",
            @"--exclude=refs/remotes/EXCLUDE_REMOTE_REGEX_PATTERN");

        FilterInfo filter = new()
        {
            ByMessage = true,
            Message = "new message",
        };
        revisionGridFilter.FilterChanged += Raise.EventWith(
            revisionGridFilter,
            new FilterChangedEventArgs(filter));

        toolbar.GetRevisionFilters()[0].Should().Be("new message");
        AppSettings.RevisionFilterDropdowns[0].Should().Be("new message");
        accessor.tstxtRevisionFilter.Text.Should().Be("new message");
        accessor.tsmiCommitFilter.IsChecked.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Branch_completion_should_filter_cached_refs_and_report_no_results()
    {
        FilterToolBar toolbar = CreateToolbar(out _, out IGitModule module);
        FilterToolBar.TestAccessor accessor = toolbar.GetTestAccessor();
        IReadOnlyList<IGitRef> refs =
        [
            new GitRef(module, ObjectId.Random(), "refs/heads/feature/filters"),
            new GitRef(module, ObjectId.Random(), "refs/heads/main"),
        ];
        toolbar.RefreshRevisionFunction(_ => refs);

        accessor.tscboBranchFilter.Text = "filter";
        toolbar.UpdateBranchFilterItems();

        accessor.tscboBranchFilter.ItemsSource!.Cast<string>().Should().Equal("feature/filters");

        accessor.tscboBranchFilter.Text = "absent";
        toolbar.UpdateBranchFilterItems();

        accessor.tscboBranchFilter.ItemsSource!.Cast<string>().Should().Equal(TranslatedStrings.NoResultsFound);
        accessor.tscboBranchFilter.Text.Should().Be("absent");
    }

    [AvaloniaTest]
    public void Branch_validation_should_keep_valid_tokens_and_ignore_missing_revisions()
    {
        FilterToolBar toolbar = CreateToolbar(out IRevisionGridFilter revisionGridFilter, out IGitModule module);
        FilterToolBar.TestAccessor accessor = toolbar.GetTestAccessor();
        IReadOnlyList<IGitRef> refs =
        [
            new GitRef(module, ObjectId.Random(), "refs/heads/main"),
        ];
        toolbar.RefreshRevisionFunction(_ => refs);
        List<string?> warnings = [];
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.Title.Should().Be(TranslatedStrings.NonexistingGitRevision);
            warnings.Add(window.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
            UpstreamTaskDialogObserver.Click(window, TaskDialogButton.OK.Text!);
        });
        accessor.tscboBranchFilter.Text = "main missing feature/* --first-parent main..topic";

        accessor.ApplyCustomBranchFilter(checkBranch: true);

        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        warnings.Should().Equal(string.Format(TranslatedStrings.IgnoringReference, "missing"));
        revisionGridFilter.Received(1).SetAndApplyBranchFilter("main feature/* --first-parent main..topic");
        accessor._isApplyingFilter.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Advanced_filter_primary_action_should_open_dialog_when_inactive()
    {
        FilterToolBar toolbar = CreateToolbar(out IRevisionGridFilter revisionGridFilter, out _);

        toolbar.GetTestAccessor().tsbtnAdvancedFilter.RaiseEvent(new RoutedEventArgs(SplitButton.ClickEvent));

        revisionGridFilter.Received(1).ShowRevisionFilterDialog();
    }

    [AvaloniaTest]
    public void Advanced_filter_dialog_should_load_enable_and_save_the_original_filter_matrix()
    {
        FilterInfo filter = new()
        {
            ByDateFrom = true,
            DateFrom = new DateTime(2026, 7, 1),
            ByAuthor = true,
            Author = " Nikola ",
            ByMessage = true,
            Message = "message",
            ByCommitsLimit = true,
            CommitsLimit = 120,
            ByPathFilter = true,
            PathFilter = "src/",
            ByBranchFilter = true,
            BranchFilter = "main",
            ShowOnlyFirstParent = true,
            HideMergeCommits = true,
        };
        FormRevisionFilter form = new(Substitute.For<IGitUICommands>(), filter);
        try
        {
            FormRevisionFilter.TestAccessor accessor = form.GetTestAccessor();

            form.Show();

            form.FindControl<CheckBox>("SinceCheck")!.IsChecked.Should().BeTrue();
            DatePicker since = form.FindControl<DatePicker>("Since")!;
            since.SelectedDate?.Date.Should().Be(new DateTime(2026, 7, 1));
            foreach (DatePicker picker in new[] { since, form.FindControl<DatePicker>("Until")! })
            {
                Button face = picker.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_FlyoutButton");
                TextBlock caption = face.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "LongDate");
                caption.Text.Should().Be(picker.SelectedDate!.Value.Date.ToLongDateString());
                face.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Should().ContainSingle();
            }

            since.SelectedDate = since.SelectedDate!.Value.AddDays(1);
            since.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "LongDate")
                .Text.Should().Be(new DateTime(2026, 7, 2).ToLongDateString());
            form.FindControl<TextBox>("Author")!.IsEnabled.Should().BeTrue();
            form.FindControl<TextBox>("Message")!.IsEnabled.Should().BeTrue();
            form.FindControl<TextBox>("PathFilter")!.IsEnabled.Should().BeTrue();
            form.FindControl<TextBox>("BranchFilter")!.IsEnabled.Should().BeTrue();
            form.FindControl<CheckBox>("ReflogCheck")!.IsChecked = true;
            form.FindControl<CheckBox>("CurrentBranchOnlyCheck")!.IsEnabled.Should().BeFalse();
            form.FindControl<CheckBox>("BranchFilterCheck")!.IsEnabled.Should().BeFalse();

            form.FindControl<CheckBox>("ReflogCheck")!.IsChecked = false;
            form.FindControl<TextBox>("Author")!.Text = "  updated author  ";
            form.FindControl<CheckBox>("DiffContentCheck")!.IsChecked = true;
            form.FindControl<TextBox>("DiffContent")!.Text = "  changed line  ";
            accessor.FullHistoryCheck.IsChecked = true;
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            FilterInfo raw = filter with { IsRaw = true };
            raw.Author.Should().Be("updated author");
            raw.ByDiffContent.Should().BeTrue();
            raw.DiffContent.Should().Be("changed line");
            raw.ShowFullHistory.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Advanced_filter_should_enable_simplify_merges_only_with_full_history_without_losing_the_choice()
    {
        FilterInfo filter = new() { ShowFullHistory = false, ShowSimplifyMerges = true };
        FormRevisionFilter form = new(Substitute.For<IGitUICommands>(), filter);
        try
        {
            FormRevisionFilter.TestAccessor accessor = form.GetTestAccessor();
            form.Show();

            accessor.SimplifyMergesCheck.IsEnabled.Should().BeFalse();
            accessor.SimplifyMergesCheck.IsChecked.Should().BeTrue();
            accessor.FullHistoryCheck.IsChecked = true;
            accessor.SimplifyMergesCheck.IsEnabled.Should().BeTrue();
            accessor.FullHistoryCheck.IsChecked = false;
            accessor.SimplifyMergesCheck.IsEnabled.Should().BeFalse();
            accessor.SimplifyMergesCheck.IsChecked.Should().BeTrue();

            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            (filter with { IsRaw = true }).ShowSimplifyMerges.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Filter_surfaces_should_reuse_the_original_translation_identities()
    {
        FilterToolBar toolbar = new();
        ITranslation toolbarTranslation = Substitute.For<ITranslation>();
        toolbar.AddTranslationItems(toolbarTranslation);

        toolbarTranslation.Received(1).AddTranslationItem(
            "FormBrowse",
            "tsmiAdvancedFilter",
            "Text",
            "&Advanced filter");
        toolbarTranslation.Received(1).AddTranslationItem(
            "FormBrowse",
            "tsmiResetAllFilters",
            "Text",
            "&Reset revision filters");

        FormRevisionFilter form = new();
        ITranslation formTranslation = Substitute.For<ITranslation>();
        form.AddTranslationItems(formTranslation);

        formTranslation.Received(1).AddTranslationItem(
            nameof(FormRevisionFilter),
            "$this",
            "Text",
            "Filter");
        formTranslation.Received(1).AddTranslationItem(
            nameof(FormRevisionFilter),
            "_since",
            "Text",
            "&Since");
        formTranslation.Received(1).AddTranslationItem(
            nameof(FormRevisionFilter),
            "_diffContentToolTip",
            "Text",
            "SLOW");
        formTranslation.Received(1).AddTranslationItem(
            nameof(FormRevisionFilter),
            "SimplifyMergesCheck",
            "Text",
            "Simplify mer&ges");
    }

    private static FilterToolBar CreateToolbar(
        out IRevisionGridFilter revisionGridFilter,
        out IGitModule module)
    {
        IGitModule gitModule = Substitute.For<IGitModule>();
        gitModule.IsValidGitWorkingDir().Returns(true);
        revisionGridFilter = Substitute.For<IRevisionGridFilter>();
        FilterToolBar toolbar = new();
        toolbar.Bind(() => gitModule, revisionGridFilter);
        module = gitModule;
        return toolbar;
    }
}
