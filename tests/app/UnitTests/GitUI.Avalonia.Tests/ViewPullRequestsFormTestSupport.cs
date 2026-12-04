using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitUI;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.Editor;

namespace GitExtensionsTests;

// parity-scaffolding: Exercises pull-request controls, parsed patches and owned asynchronous work.
internal static class ViewPullRequestsFormTestSupport
{
    public static Accessor GetTestAccessor(this ViewPullRequestsForm form) => new(form);

    internal readonly struct Accessor(ViewPullRequestsForm form)
    {
        public ComboBox HostedRepositories => form.FindControl<ComboBox>("_selectHostedRepoCB")!;

        public ListBox PullRequests => form.FindControl<ListBox>("_pullRequestsList")!;

        public ListBox Discussion => form.FindControl<ListBox>("_discussionWB")!;

        public IReadOnlyList<GitItemStatus> DiffItems
            => form.FindControl<FileStatusList>("_fileStatusList")!.GitItemStatuses;

        public IReadOnlyList<string> PullRequestTitles
            => [.. PullRequests.Items.Cast<PullRequestRow>().Where(row => row.PullRequest is not null).Select(row => row.Title)];

        public IReadOnlyList<string> PullRequestDisplayTitles
            => [.. PullRequests.Items.Cast<PullRequestRow>().Select(row => row.Title)];

        public bool HostedRepositorySelectionEnabled => HostedRepositories.IsEnabled;

        public bool IsFirstLoad => FirstLoad(form);

        // parity-scaffolding: Lets the paired capture wait for the selected patch and its file row.
        public string DiffText => form.FindControl<FileViewer>("_diffViewer")!.TextEditor.Text;

        public bool CloseEnabled => form.FindControl<Control>("_closePullRequestBtn")!.IsEnabled;

        public bool PostEnabled => form.FindControl<Control>("_postComment")!.IsEnabled;

        public bool RefreshEnabled => form.FindControl<Control>("_refreshCommentsBtn")!.IsEnabled;

        public bool FetchEnabled => form.FindControl<Control>("_fetchBtn")!.IsEnabled;

        public bool AddAndFetchEnabled => form.FindControl<Control>("_addAndFetchBtn")!.IsEnabled;

        public Task LoadPullRequestsAsync(CancellationToken cancellationToken = default)
            => LoadRequestsAsync(form, cancellationToken);

        public Task JoinOperationsAsync(CancellationToken cancellationToken = default)
            => Loader(form).JoinPendingOperationsAsync(cancellationToken);

        public Task InitializeAsync(CancellationToken cancellationToken = default)
            => InitializeFormAsync(form, cancellationToken);

        public void ClosePullRequest()
            => form.FindControl<Button>("_closePullRequestBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void FetchPullRequest()
            => form.FindControl<Button>("_fetchBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void AddRemoteFetchAndCheckout()
            => form.FindControl<Button>("_addAndFetchBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void SelectPullRequest(IPullRequestInformation pullRequest)
        {
            PullRequestRow row = PullRequestRow.FromPullRequest(pullRequest);
            PullRequests.ItemsSource = new[] { row };
            PullRequests.SelectedItem = row;
        }

        public void SelectHostedRepository(int index) => HostedRepositories.SelectedIndex = index;

        public void ClearHostedRepositorySelection() => HostedRepositories.SelectedItem = null;

        public void ClearPullRequestSelection() => PullRequests.SelectedItem = null;

        public static IReadOnlyList<GitItemStatus> ParseDiffForTesting(string diff, string baseSha, string headSha)
            => ParseDiff(null, diff, baseSha, headSha).Items;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_isFirstLoad")]
    private static extern ref readonly bool FirstLoad(ViewPullRequestsForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_loader")]
    private static extern ref readonly AsyncLoader Loader(ViewPullRequestsForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadPullRequestsAsync")]
    private static extern Task LoadRequestsAsync(ViewPullRequestsForm form, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitializeAsync")]
    private static extern Task InitializeFormAsync(ViewPullRequestsForm form, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ParseDiff")]
    private static extern DiffSnapshot ParseDiff(ViewPullRequestsForm? form, string diff, string baseSha, string headSha);
}
