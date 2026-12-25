using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Remotes;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using GitUIPluginInterfaces.RepositoryHosts;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.RepoHosting;

public partial class ViewPullRequestsForm : GitModuleForm
{
    #region Translation
    private readonly TranslationString _strFailedToFetchPullData = new("Failed to fetch pull data!");
    private readonly TranslationString _strFailedToLoadDiscussionItem = new("Failed to post discussion item!");
    private readonly TranslationString _strFailedToClosePullRequest = new("Failed to close pull request!");
    private readonly TranslationString _strFailedToLoadDiffData = new("Failed to load diff data!");
    private readonly TranslationString _strCouldNotLoadDiscussion = new("Could not load discussion!");
    private readonly TranslationString _strLoading = new(" : LOADING : ");
    private readonly TranslationString _strUnableUnderstandPatch = new("Error: Unable to understand patch");
    private readonly TranslationString _strRemoteAlreadyExist = new("ERROR: Remote with name {0} already exists but it points to a different repository!\r\nDetails: Is {1} expected {2}");
    private readonly TranslationString _strCouldNotAddRemote = new("Could not add remote with name {0} and URL {1}");
    private readonly TranslationString _strRemoteIgnore = new("Remote ignored");
    #endregion

    private GitProtocol _cloneGitProtocol;
    private IPullRequestInformation? _currentPullRequestInfo;
    private Dictionary<string, string>? _diffCache;
    private readonly IRepositoryHostPlugin _gitHoster = null!;
    private IReadOnlyList<IHostedRemote>? _hostedRemotes;
    private bool _isFirstLoad;
    private IReadOnlyList<IPullRequestInformation>? _pullRequestsInfo;

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    // Framework constraint: the Avalonia AsyncLoader owns TaskManager-backed execution.
    private readonly AsyncLoader _loader = new();
    private readonly CancellationTokenSequence _pullRequestsSequence = new();
    private readonly CancellationTokenSequence _detailsSequence = new();
    private readonly CancellationTokenSequence _discussionSequence = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private string _currentRemoteName = string.Empty;
    private IReadOnlyList<Remote> _moduleRemotes = [];
    private IReadOnlyList<HostedRemoteRow> _hostedRemoteRows = [];
    private readonly double[] _pullRequestColumnWidths = new double[5];
    private bool _pullRequestColumnsSizedToContent;

    [GeneratedRegex(@"(?:\n|^)diff --git ", RegexOptions.ExplicitCapture)]
    private static partial Regex DiffCommandRegex { get; }

    [GeneratedRegex("""^(?:a/(?<same>[^\r\n]+) (?<name>b/\k<same>)|(?:"a/(?:\\.|[^"\\\r\n])*"|a/[^\r\n]+?) (?<name>"b/(?:\\.|[^"\\\r\n])*"|b/[^\r\n]+))\r?(?:\n(?<value>.*))?$""", RegexOptions.Singleline | RegexOptions.ExplicitCapture)]
    private static partial Regex FilePartRegex { get; }

    [GeneratedRegex("""(?:\\(?<octal>[0-3][0-7]{2}))+|\\(?<character>["\\abfnrtv])""", RegexOptions.ExplicitCapture)]
    private static partial Regex QuotedPathEscapeRegex { get; }

    public ViewPullRequestsForm()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public ViewPullRequestsForm(IGitUICommands commands, IRepositoryHostPlugin gitHoster)
        : base(commands, enablePositionRestore: true)
    {
        _gitHoster = gitHoster;
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        _postCommentText.TextBoxFont = AvaloniaFontSettings.DefaultUiFont;

        if (TryGetUICommands(out _))
        {
            // Framework constraint: WinForms GitModuleControls discover their containing form;
            // Avalonia embedded controls receive the same command source explicitly.
            _fileStatusList.UICommandsSource = this;
            _diffViewer.UICommandsSource = this;
        }

        _pullRequestsList.ItemTemplate = new FuncDataTemplate<PullRequestRow>(
            CreatePullRequestRow,
            supportsRecycling: false);

        // The native discussion uses the system message-box font specified by the source stylesheet.
        // The source discussion stylesheet separates entries by one em.
        WinFormsShims.Font messageBoxFont = WinFormsShims.SystemFonts.MessageBoxFont!;
        _discussionWB.FontFamily = AvaloniaFontSettings.Resolve(messageBoxFont.Name);
        _discussionWB.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(messageBoxFont.Size);
        _discussionWB.Resources["DiscussionRowMargin"] = new Avalonia.Thickness(0, 0, 0, _discussionWB.FontSize);
        _discussionWB.FontStyle = FontStyle.Normal;
        _discussionWB.FontWeight = FontWeight.Normal;
        _discussionWB.ItemTemplate = new FuncDataTemplate<DiscussionRow>(
            CreateDiscussionRow,
            supportsRecycling: false);
        ResizeColumns([]);

        // Framework constraint: WinForms remeasures native header glyphs when the resolved theme changes.
        ActualThemeVariantChanged += (_, _) => ResizeColumnsToFitContent();
        WinFormsSplitContainerSizer.Attach(splitContainer2, sourceHeight: 511, sourceSplitterDistance: 146);
        WinFormsSplitContainerSizer.Attach(splitContainer3, sourceHeight: 331, sourceSplitterDistance: 116);

        _selectHostedRepoCB.SelectionChanged += _selectedOwner_SelectedIndexChanged;
        _pullRequestsList.SelectionChanged += _pullRequestsList_SelectedIndexChanged;

        // Framework constraint: the source end-scroll runs after WebBrowser.DocumentCompleted;
        // an Avalonia list can finish loading before its hidden tab is materialized, so re-run it when shown.
        _discussionWB.ObserveVisibility(tabControl1, tabPage2);
        _loader.LoadingError += (sender, ex) =>
        {
            MessageBoxes.Show(
                this,
                ex.Exception.ToString(),
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
            this.UnMask();
        };
        _pullRequestsList.SizeChanged += _pullRequestsList_Resize;
        _fileStatusList.SelectedIndexChanged += _fileStatusList_SelectedIndexChanged;
        _diffViewer.ExtraDiffArgumentsChanged += _fileStatusList_SelectedIndexChanged;
        _diffViewer.TopScrollReached += FileViewer_TopScrollReached;
        _diffViewer.BottomScrollReached += FileViewer_BottomScrollReached;
        _fetchBtn.Click += _fetchBtn_Click;
        _addAndFetchBtn.Click += _addAsRemoteAndFetch_Click;
        _closePullRequestBtn.Click += _closePullRequestBtn_Click;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        ViewPullRequestsForm_Load(this, e);

        // Framework constraint: WinForms activates the first eligible control by tab order.
        _selectHostedRepoCB.Focus();
    }

    private void ViewPullRequestsForm_Load(object sender, EventArgs e)
    {
        if (Design.IsDesignMode)
        {
            return;
        }

        _discussionWB.DocumentCompleted += _discussionWB_DocumentCompleted;

        this.Mask();

        // load all hosted repositories.
        // We do this now because we want to do it in the async part.
        _loader.FileAndForget(() => InitializeAsync(_lifetimeCancellation.Token));
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="e">The window-closed event data.</param>
    protected override void OnClosed(EventArgs e)
    {
        _lifetimeCancellation.Cancel();
        _pullRequestsSequence.CancelCurrent();
        _detailsSequence.CancelCurrent();
        _discussionSequence.CancelCurrent();
        _loader.JoinPendingOperations();
        _pullRequestsSequence.Dispose();
        _detailsSequence.Dispose();
        _discussionSequence.Dispose();
        _lifetimeCancellation.Dispose();
        base.OnClosed(e);
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        try
        {
            string currentRemote = await Task.Run(Module.GetCurrentRemote, cancellationToken);
            IReadOnlyList<Remote> remotes = await Module.GetRemotesAsync().WaitAsync(cancellationToken);

            // Load all hosted repositories.
            (IHostedRemote[] hostedRemotes, HostedRemoteRow[] hostedRemoteRows) = await Task.Run(
                () =>
                {
                    IHostedRemote[] remotesForModule = _gitHoster.GetHostedRemotesForModule().ToArray();
                    return (
                        remotesForModule,
                        remotesForModule.Select(HostedRemoteRow.Create).ToArray());
                },
                cancellationToken);

            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            _currentRemoteName = currentRemote;
            _moduleRemotes = remotes;
            _hostedRemotes = hostedRemotes;
            _hostedRemoteRows = hostedRemoteRows;
            _isFirstLoad = true;
            _selectHostedRepoCB.ItemsSource = hostedRemoteRows;

            foreach (HostedRemoteRow remote in hostedRemoteRows.Where(remote => remote.Error is not null))
            {
                MessageBoxes.Show(
                    this,
                    string.Format(TranslatedStrings.RemoteInError, remote.Error!.Message, remote.DisplayData),
                    _strRemoteIgnore.Text,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }

            SelectHostedRepositoryForCurrentRemote();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                MessageBoxes.Show(
                    this,
                    ex.ToString(),
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
        }
        finally
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(this.UnMask);
        }
    }

    private void _selectedOwner_SelectedIndexChanged(object sender, EventArgs e)
    {
        // if fails to load this remote, select the next one
        CancellationToken cancellationToken = _pullRequestsSequence.Next();
        _detailsSequence.CancelCurrent();
        _discussionSequence.CancelCurrent();
        ResetAllAndShowLoadingPullRequests();
        bool transferFocus = _selectHostedRepoCB.IsFocused || _selectHostedRepoCB.IsKeyboardFocusWithin;
        _selectHostedRepoCB.IsEnabled = false;
        if (transferFocus)
        {
            // Framework constraint: WinForms transfers focus to the next eligible control
            // when the active repository selector is disabled for the asynchronous load.
            _fetchBtn.Focus();
        }

        _loader.FileAndForget(() => LoadPullRequestsAsync(cancellationToken));
    }

    private void FileViewer_TopScrollReached(object? sender, EventArgs e)
    {
        _fileStatusList.SelectPreviousVisibleItem();
        _diffViewer.ScrollToBottom();
    }

    private void FileViewer_BottomScrollReached(object? sender, EventArgs e)
    {
        _fileStatusList.SelectNextVisibleItem();
        _diffViewer.ScrollToTop();
    }

    private async Task LoadPullRequestsAsync(CancellationToken cancellationToken)
    {
        HostedRemoteRow? selectedRemote = null;
        await _loader.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        selectedRemote = _selectHostedRepoCB.SelectedItem as HostedRemoteRow;

        if (selectedRemote?.Repository is null)
        {
            // If loading this remote failed, select the next one.
            _pullRequestsList.ItemsSource = Array.Empty<PullRequestRow>();
            ResizeColumnsToFitContent();
            _selectHostedRepoCB.IsEnabled = true;
            if (_isFirstLoad)
            {
                SelectNextHostedRepository();
            }

            return;
        }

        try
        {
            IReadOnlyList<IPullRequestInformation> pullRequests = await Task.Run(
                selectedRemote.Repository.GetPullRequests,
                cancellationToken);

            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            _selectHostedRepoCB.IsEnabled = true;
            SetPullRequestsData(pullRequests);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                MessageBoxes.Show(
                    this,
                    _strFailedToFetchPullData.Text + Environment.NewLine + ex.Message,
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
        }
    }

    private void SetPullRequestsData(IReadOnlyList<IPullRequestInformation>? infos)
    {
        if (_isFirstLoad)
        {
            if (infos?.Count is 0 && _hostedRemoteRows.Count > 0)
            {
                SelectNextHostedRepository();
                return;
            }
            else
            {
                _isFirstLoad = false;
            }
        }

        _pullRequestsInfo = infos;
        _pullRequestsList.ItemsSource = Array.Empty<PullRequestRow>();
        if (_pullRequestsInfo is null)
        {
            return;
        }

        LoadListView();
    }

    private void SelectHostedRepositoryForCurrentRemote()
    {
        string currentRemote = _currentRemoteName;

        // Local branches have no current remote, return value is empty string.
        // In this case we fallback to the first remote in the list.
        // Currently, local git repo with no remote will show error message and can not open this dialog.
        // So there will always be at least 1 remote when this dialog is open
        Remote? selectedRemote = _moduleRemotes.FirstOrDefault(
            remote => string.IsNullOrEmpty(currentRemote)
                || string.Equals(remote.Name, currentRemote, StringComparison.Ordinal));
        _cloneGitProtocol = selectedRemote is Remote currentGitRemote
            && !string.IsNullOrEmpty(currentGitRemote.FetchUrl)
            && currentGitRemote.FetchUrl.IsUrlUsingHttp()
            ? GitProtocol.Https
            : GitProtocol.Ssh;

        HostedRemoteRow? hostedRemote = _hostedRemoteRows.FirstOrDefault(
            remote => string.Equals(remote.Name, currentRemote, StringComparison.Ordinal));
        _selectHostedRepoCB.SelectedItem = hostedRemote ?? _hostedRemoteRows.FirstOrDefault();
    }

    private void SelectNextHostedRepository()
    {
        if (_selectHostedRepoCB.ItemCount == 0)
        {
            return;
        }

        int i = _selectHostedRepoCB.SelectedIndex + 1;
        if (i >= _selectHostedRepoCB.ItemCount)
        {
            return;
        }

        _selectHostedRepoCB.SelectedIndex = i;

        // Framework constraint: Avalonia raises SelectionChanged synchronously for the index assignment,
        // so the source's explicit second handler call would start duplicate provider work.
    }

    private void ResetAllAndShowLoadingPullRequests()
    {
        ResetDetails();
        _pullRequestsInfo = null;
        _pullRequestsList.ItemsSource = new[] { PullRequestRow.Placeholder(_strLoading.Text) };
    }

    private void LoadListView()
    {
        IReadOnlyList<IPullRequestInformation> pullRequests = _pullRequestsInfo
            ?? throw new InvalidOperationException("Pull request data has not been loaded.");
        PullRequestRow[] rows = pullRequests.Select(PullRequestRow.FromPullRequest).ToArray();
        _pullRequestsList.ItemsSource = rows;
        ResizeColumnsToFitContent();
        _pullRequestsList.SelectedIndex = rows.Length > 0 ? 0 : -1;
    }

    private void ResizeColumnsToFitContent()
    {
        ResizeColumns(_pullRequestsList.Items.Cast<PullRequestRow>().ToArray());
    }

    private void _pullRequestsList_SelectedIndexChanged(object sender, EventArgs e)
    {
        IPullRequestInformation? previousPullRequest = _currentPullRequestInfo;
        _currentPullRequestInfo = (_pullRequestsList.SelectedItem as PullRequestRow)?.PullRequest;
        if (_currentPullRequestInfo is null)
        {
            _detailsSequence.CancelCurrent();
            _discussionSequence.CancelCurrent();
            _discussionWB.ItemsSource = Array.Empty<DiscussionRow>();
            _diffViewer.ViewText(string.Empty, string.Empty);
            return;
        }

        if (ReferenceEquals(previousPullRequest, _currentPullRequestInfo))
        {
            return;
        }

        _detailsSequence.CancelCurrent();
        _discussionSequence.CancelCurrent();
        ResetDetails(clearPullRequest: false);
        _currentPullRequestInfo.HeadRepo.CloneProtocol = _cloneGitProtocol;
        LoadDiffPatch();
        LoadDiscussion();
    }

    private void _pullRequestsList_Resize(object sender, EventArgs e)
    {
        Grid header = (Grid)(columnHeaderId.Parent
            ?? throw new InvalidOperationException("The pull-request header is not attached to its column grid."));
        int fillColumn = _pullRequestColumnsSizedToContent ? 1 : 4;
        header.ColumnDefinitions = WinFormsListViewColumnSizer.CreateColumns(_pullRequestColumnWidths, fillColumn);
    }

    private void LoadDiscussion()
    {
        // TODO make this operation async (requires change to Git.hub submodule)
        if (_currentPullRequestInfo is not { } pullRequest)
        {
            return;
        }

        CancellationToken cancellationToken = _discussionSequence.Next();
        _discussionWB.ItemsSource = new[] { DiscussionRow.Placeholder(_strLoading.Text) };
        _loader.FileAndForget(() => LoadDiscussionAsync(pullRequest, cancellationToken));
    }

    private async Task LoadDiscussionAsync(
        IPullRequestInformation pullRequest,
        CancellationToken cancellationToken)
    {
        try
        {
            // The provider API is still synchronous, so keep this operation off the UI thread.
            IPullRequestDiscussion discussion = await Task.Run(
                pullRequest.GetDiscussion,
                cancellationToken);
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (!ReferenceEquals(_currentPullRequestInfo, pullRequest))
            {
                return;
            }

            LoadDiscussion(discussion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                MessageBoxes.Show(
                    this,
                    _strCouldNotLoadDiscussion.Text + Environment.NewLine + ex.Message,
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
                LoadDiscussion(null);
            }
        }
    }

    private void LoadDiscussion(IPullRequestDiscussion? discussion)
    {
        _discussionWB.ItemsSource = DiscussionHtmlCreator.CreateFor(discussion?.Entries);
        _discussionWB.NotifyDocumentCompleted();
    }

    private void _discussionWB_DocumentCompleted(object? sender, WebBrowserDocumentCompletedEventArgs e)
    {
        object? lastItem = _discussionWB.Items.Cast<object>().LastOrDefault();
        if (lastItem is null)
        {
            return;
        }

        _discussionWB.ScrollIntoView(lastItem);
        Dispatcher.UIThread.Post(
            () =>
            {
                ScrollViewer? scrollViewer = _discussionWB
                    .GetVisualDescendants()
                    .OfType<ScrollViewer>()
                    .FirstOrDefault();
                ItemsPresenter? itemsPresenter = _discussionWB
                    .GetVisualDescendants()
                    .OfType<ItemsPresenter>()
                    .FirstOrDefault();
                ListBoxItem? lastContainer = _discussionWB.ContainerFromIndex(_discussionWB.ItemCount - 1) as ListBoxItem;
                if (scrollViewer is null || itemsPresenter is null || lastContainer is null)
                {
                    return;
                }

                // Framework constraint: the source WebBrowser scrolls its body rectangle to the
                // end, including the final CSS entry margin. Preserve that trailing scroll range
                // even when Avalonia's items are shorter than the discussion viewport.
                itemsPresenter.MinHeight = Math.Max(
                    itemsPresenter.MinHeight,
                    scrollViewer.Viewport.Height + lastContainer.Margin.Bottom);
                scrollViewer.Offset = new Avalonia.Vector(scrollViewer.Offset.X, scrollViewer.Extent.Height);
            },
            DispatcherPriority.Loaded);
    }

    private async Task LoadDiffPatchAsync(
        IPullRequestInformation pullRequest,
        CancellationToken cancellationToken)
    {
        try
        {
            string content = await pullRequest.GetDiffDataAsync().WaitAsync(cancellationToken);
            DiffSnapshot snapshot = ParseDiff(content, pullRequest.BaseSha, pullRequest.HeadSha);

            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (!ReferenceEquals(_currentPullRequestInfo, pullRequest))
            {
                return;
            }

            _diffCache = snapshot.Patches;
            _fileStatusList.SetDiffs(snapshot.BaseRevision, snapshot.HeadRevision, snapshot.Items);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (InvalidDataException)
        {
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                MessageBoxes.Show(
                    this,
                    _strUnableUnderstandPatch.Text,
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
        }
        catch (Exception ex)
        {
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                MessageBoxes.Show(
                    this,
                    _strFailedToLoadDiffData.Text + Environment.NewLine + ex.Message,
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
        }
    }

    private void LoadDiffPatch()
    {
        if (_currentPullRequestInfo is not { } pullRequest)
        {
            return;
        }

        CancellationToken cancellationToken = _detailsSequence.Next();
        _loader.FileAndForget(() => LoadDiffPatchAsync(pullRequest, cancellationToken));
    }

    private void SplitAndLoadDiff(string diffData, string baseSha, string secondSha)
    {
        // baseSha is the sha of the merge to ("master") sha, the commit to be firstId
        DiffSnapshot snapshot = ParseDiff(diffData, baseSha, secondSha);
        _diffCache = snapshot.Patches;

        // Note: Commits in PR may not exist in the local repo
        _fileStatusList.SetDiffs(snapshot.BaseRevision, snapshot.HeadRevision, snapshot.Items);
    }

    private static DiffSnapshot ParseDiff(string diffData, string baseSha, string headSha)
    {
        GitRevision? baseRevision = ObjectId.TryParse(baseSha, out ObjectId baseId)
            ? new GitRevision(baseId)
            : null;
        if (!ObjectId.TryParse(headSha, out ObjectId headId))
        {
            throw new InvalidDataException("The pull request head revision is invalid.");
        }

        List<GitItemStatus> items = [];
        Dictionary<string, string> patches = [];
        string[] fileParts = DiffCommandRegex.Split(diffData);
        if (fileParts.Length == 1 && !string.IsNullOrWhiteSpace(diffData))
        {
            throw new InvalidDataException("The pull request patch could not be parsed.");
        }

        foreach (string part in fileParts.Skip(1))
        {
            Match match = FilePartRegex.Match(part);
            if (!match.Success)
            {
                throw new InvalidDataException("The pull request patch could not be parsed.");
            }

            // Hosted diffs carry Git's quoted paths and change metadata in the header itself.
            GitItemStatus item = new(name: DecodePatchPath(match.Groups["name"].Value, hasPrefix: true))
            {
                IsTracked = true,
                Staged = StagedStatus.None,
            };

            string patch = match.Groups["value"].Value;
            foreach (ReadOnlySpan<char> line in patch.AsSpan().EnumerateLines())
            {
                if (line.StartsWith("@@", StringComparison.Ordinal) || line is "GIT binary patch")
                {
                    break;
                }

                if (line.StartsWith("+++ b/", StringComparison.Ordinal) || line.StartsWith("+++ \"b/", StringComparison.Ordinal))
                {
                    item.Name = DecodePatchPath(line[4..].ToString(), hasPrefix: true);
                }
                else if (line.StartsWith("rename from ", StringComparison.Ordinal) || line.StartsWith("copy from ", StringComparison.Ordinal))
                {
                    bool isRename = line.StartsWith("rename", StringComparison.Ordinal);
                    item.IsRenamed = isRename;
                    item.IsCopied = !isRename;
                    item.OldName = DecodePatchPath(line[(isRename ? "rename from ".Length : "copy from ".Length)..].ToString(), hasPrefix: false);
                }
                else if (line.StartsWith("rename to ", StringComparison.Ordinal) || line.StartsWith("copy to ", StringComparison.Ordinal))
                {
                    int prefixLength = line.StartsWith("rename", StringComparison.Ordinal) ? "rename to ".Length : "copy to ".Length;
                    item.Name = DecodePatchPath(line[prefixLength..].ToString(), hasPrefix: false);
                }
                else if (line.StartsWith("new file mode ", StringComparison.Ordinal))
                {
                    item.IsNew = true;
                }
                else if (line.StartsWith("deleted file mode ", StringComparison.Ordinal))
                {
                    item.IsDeleted = true;
                }
            }

            item.IsChanged = !item.IsNew && !item.IsDeleted && !item.IsRenamed && !item.IsCopied;
            items.Add(item);
            patches.Add(item.Name, patch);
        }

        return new DiffSnapshot(baseRevision, new GitRevision(headId), items, patches);
    }

    // The host already decoded the patch as Unicode. Only octal bytes in quoted names need UTF-8 decoding.
    private static string DecodePatchPath(string path, bool hasPrefix)
    {
        path = path.TrimEnd('\t');
        bool quoted = path.StartsWith('"') && path.EndsWith('"');
        if (quoted)
        {
            path = path[1..^1];
        }

        if (hasPrefix)
        {
            path = path[2..];
        }

        return quoted ? QuotedPathEscapeRegex.Replace(path, match =>
        {
            CaptureCollection octals = match.Groups["octal"].Captures;
            return octals.Count > 0
                ? Encoding.UTF8.GetString([.. octals.Cast<Capture>().Select(octal => Convert.ToByte(octal.Value, 8))])
                : match.Groups["character"].Value[0] switch
                {
                    'a' => "\a",
                    'b' => "\b",
                    'f' => "\f",
                    'n' => "\n",
                    'r' => "\r",
                    't' => "\t",
                    'v' => "\v",
                    _ => match.Groups["character"].Value,
                };
        }) : path;
    }

    private void _fetchBtn_Click(object sender, EventArgs e)
    {
        if (_currentPullRequestInfo is not { } pullRequest)
        {
            return;
        }

        ArgumentString command = Module.FetchCmd(
            pullRequest.HeadRepo.CloneUrl,
            pullRequest.HeadRef,
            pullRequest.FetchBranch,
            fetchTags: false);

        // Avalonia routes the modal Git process through the host command boundary.
        if (!UICommands.StartGitCommandProcessDialog(this, command))
        {
            return;
        }

        UICommands.RepoChangedNotifier.Notify();
        Close();
    }

    private void _addAsRemoteAndFetch_Click(object sender, EventArgs e)
    {
        if (_currentPullRequestInfo is not { } pullRequest)
        {
            return;
        }

        UICommands.RepoChangedNotifier.Lock();
        try
        {
            string remoteName = pullRequest.Owner;
            string remoteUrl = pullRequest.HeadRepo.CloneUrl;
            string remoteRef = pullRequest.HeadRef;
            IHostedRemote? existingRemote = _hostedRemotes?.FirstOrDefault(
                remote => string.Equals(remote.Name, remoteName, StringComparison.Ordinal));
            if (existingRemote is not null)
            {
                IHostedRepository hostedRepository;
                try
                {
                    hostedRepository = existingRemote.GetHostedRepository();
                }
                catch (Exception ex)
                {
                    MessageBoxes.Show(
                        this,
                        string.Format(
                            TranslatedStrings.RemoteInError,
                            ex.Message,
                            existingRemote.DisplayData),
                        _strRemoteIgnore.Text,
                        WinFormsShims.MessageBoxButtons.OK,
                        WinFormsShims.MessageBoxIcon.Error);
                    return;
                }

                hostedRepository.CloneProtocol = _cloneGitProtocol;
                if (!string.Equals(hostedRepository.CloneUrl, remoteUrl, StringComparison.Ordinal))
                {
                    MessageBoxes.Show(
                        this,
                        string.Format(_strRemoteAlreadyExist.Text, remoteName, hostedRepository.CloneUrl, remoteUrl),
                        TranslatedStrings.Error,
                        WinFormsShims.MessageBoxButtons.OK,
                        WinFormsShims.MessageBoxIcon.Error);
                    return;
                }
            }
            else
            {
                string error = Module.AddRemote(remoteName, remoteUrl);
                if (!string.IsNullOrEmpty(error))
                {
                    MessageBoxes.Show(
                        this,
                        error,
                        string.Format(_strCouldNotAddRemote.Text, remoteName, remoteUrl),
                        WinFormsShims.MessageBoxButtons.OK,
                        WinFormsShims.MessageBoxIcon.Error);
                    return;
                }

                UICommands.RepoChangedNotifier.Notify();
            }

            ArgumentString fetchCommand = Module.FetchCmd(
                remoteName,
                remoteRef,
                $"{remoteName}/{remoteRef}",
                fetchTags: false);

            // Avalonia routes the modal Git process through the host command boundary.
            if (!UICommands.StartGitCommandProcessDialog(this, fetchCommand))
            {
                return;
            }

            UICommands.RepoChangedNotifier.Notify();
            ArgumentString checkoutCommand = Commands.Checkout(
                $"{remoteName}/{remoteRef}",
                LocalChangesAction.DontChange);
            if (UICommands.StartGitCommandProcessDialog(this, checkoutCommand))
            {
                UICommands.RepoChangedNotifier.Notify();
            }
        }
        finally
        {
            UICommands.RepoChangedNotifier.UnLock(false);
        }

        Close();
    }

    private void _fileStatusList_SelectedIndexChanged(object? sender, EventArgs e)
    {
        GitItemStatus? item = _fileStatusList.SelectedItem?.Item;
        if (item is null || _diffCache is null || !_diffCache.TryGetValue(item.Name, out string? patch))
        {
            return;
        }

        if (item.IsSubmodule)
        {
            _diffViewer.ViewText(item.Name, patch);
        }
        else
        {
            _diffViewer.ViewFixedPatch(item.Name, patch);
        }
    }

    private void _closePullRequestBtn_Click(object? sender, EventArgs e)
    {
        if (_currentPullRequestInfo is not { } pullRequest)
        {
            return;
        }

        _closePullRequestBtn.IsEnabled = false;
        CancellationToken cancellationToken = _pullRequestsSequence.Next();
        _loader.FileAndForget(() => ClosePullRequestAsync(pullRequest, cancellationToken));
    }

    private async Task ClosePullRequestAsync(
        IPullRequestInformation pullRequest,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(pullRequest.Close, cancellationToken);
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            _selectedOwner_SelectedIndexChanged(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await _loader.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!cancellationToken.IsCancellationRequested)
            {
                _closePullRequestBtn.IsEnabled = true;
                MessageBoxes.Show(
                    this,
                    _strFailedToClosePullRequest.Text + Environment.NewLine + ex.Message,
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
        }
    }

    private void ResetDetails(bool clearPullRequest = true)
    {
        if (clearPullRequest)
        {
            _currentPullRequestInfo = null;
        }

        _diffCache = null;
        _discussionWB.ItemsSource = Array.Empty<DiscussionRow>();
        _fileStatusList.ClearDiffs();
        _diffViewer.ViewText(string.Empty, string.Empty);
    }

    private Control CreatePullRequestRow(PullRequestRow? row, Avalonia.Controls.INameScope nameScope)
    {
        PullRequestRow item = row ?? PullRequestRow.Placeholder(string.Empty);
        return new Grid
        {
            ColumnDefinitions = WinFormsListViewColumnSizer.CreateColumns(_pullRequestColumnWidths, fillColumn: 1),
            Margin = new Avalonia.Thickness(0, 0, 4, 0),
            Children =
            {
                CreateCell(item.Id, 0, TextAlignment.Right),
                CreateCell(item.Title, 1),
                CreateCell(item.Owner, 2),
                CreateCell(item.Created, 3),
                CreateCell(item.Branch, 4),
            },
        };
    }

    private void ResizeColumns(IReadOnlyList<PullRequestRow> rows)
    {
        string[] headers =
        [
            columnHeaderId.Text,
            columnHeaderHeading.Text,
            columnHeaderBy.Text,
            columnHeaderCreated.Text,
            columnHeaderBranch.Text,
        ];
        _pullRequestColumnsSizedToContent = rows.Count > 0;
        for (int columnIndex = 0; columnIndex < _pullRequestColumnWidths.Length; columnIndex++)
        {
            bool sizeToHeader = rows.Count == 0;
            IEnumerable<string?> values = sizeToHeader
                ? [headers[columnIndex]]
                : rows.Select(row => columnIndex switch
                {
                    0 => row.Id,
                    1 => row.Title,
                    2 => row.Owner,
                    3 => row.Created,
                    4 => row.Branch,
                    _ => string.Empty,
                });

            // Framework constraint: native dark/custom ListView headers reserve two additional text pixels.
            _pullRequestColumnWidths[columnIndex] = WinFormsListViewColumnSizer.MeasureAutoSizedColumn(
                _pullRequestsList,
                values,
                sizeToHeader,
                firstColumn: columnIndex == 0,
                headerPadding: ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? 12 : 14);
        }

        Grid header = (Grid)(columnHeaderId.Parent
            ?? throw new InvalidOperationException("The pull-request header is not attached to its column grid."));
        int fillColumn = _pullRequestColumnsSizedToContent ? 1 : 4;
        header.ColumnDefinitions = WinFormsListViewColumnSizer.CreateColumns(_pullRequestColumnWidths, fillColumn);
    }

    private static Control CreateDiscussionRow(DiscussionRow? row, Avalonia.Controls.INameScope nameScope)
    {
        DiscussionRow item = row ?? DiscussionRow.Placeholder(string.Empty);
        StackPanel content = new();
        if (!string.IsNullOrEmpty(item.Author) || !string.IsNullOrEmpty(item.Created))
        {
            TextBlock author = new()
            {
                FontWeight = FontWeight.Bold,
                Text = item.Author,
            };
            if (item.Commit is null)
            {
                // The native discussion keeps the raw SystemColors used by the source HTML.
                author[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsNativeDiscussionAuthorBrush");
            }
            else
            {
                author[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsErrorForegroundBrush");
            }

            TextBlock created = new()
            {
                Text = item.Created,
                TextAlignment = TextAlignment.Right,
            };
            Grid.SetColumn(created, 1);
            Grid headingContent = new()
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { author, created },
            };
            if (!string.IsNullOrEmpty(item.Commit))
            {
                TextBlock commit = new()
                {
                    FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(7F),
                    Text = $"Commit:  {item.Commit}",
                };
                Grid.SetColumnSpan(commit, 2);
                Grid.SetRow(commit, 1);
                headingContent.RowDefinitions = new RowDefinitions("Auto,Auto");
                headingContent.Children.Add(commit);
            }

            Border heading = new()
            {
                BorderThickness = new Avalonia.Thickness(0, 0, 0, 1),
                Child = headingContent,
            };
            heading[!Border.BackgroundProperty] = new DynamicResourceExtension("GitExtensionsNativeDiscussionHeadingBrush");
            heading[!Border.BorderBrushProperty] = new DynamicResourceExtension("GitExtensionsNativeDiscussionTextBrush");
            content.Children.Add(heading);
        }

        content.Children.Add(new TextBlock
        {
            Text = item.Body,
            TextWrapping = TextWrapping.Wrap,
        });

        return new Border
        {
            BorderThickness = new Avalonia.Thickness(0),
            Padding = new Avalonia.Thickness(0),
            Child = content,
        };
    }

    private static TextBlock CreateCell(
        string text,
        int column,
        TextAlignment alignment = TextAlignment.Left)
    {
        TextBlock cell = new()
        {
            Classes = { "gitextensions-data-grid-cell" },
            Text = text,
            TextAlignment = alignment,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(cell, column);
        return cell;
    }
}
