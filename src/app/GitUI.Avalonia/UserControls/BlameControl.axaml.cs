using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtUtils;
using GitUI.Avatars;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.HelperDialogs;
using GitUI.Properties;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using GitUIPluginInterfaces.RepositoryHosts;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Blame;

public sealed partial class BlameControl : GitModuleControl
{
    public event EventHandler<CommandEventArgs>? CommandClick;

    /// <summary>
    /// Raised when the Escape key is pressed (and only when no selection exists, as the default behaviour of escape is to clear the selection).
    /// </summary>
    public event Action? EscapePressed
    {
        // Direct subscription lets either editor route unclaimed plain Escape to the Avalonia owner.
        add
        {
            BlameAuthor.EscapePressed += value;
            BlameFile.EscapePressed += value;
        }

        remove
        {
            BlameAuthor.EscapePressed -= value;
            BlameFile.EscapePressed -= value;
        }
    }

    private readonly CancellationTokenSequence _blameLoader = new();
    private static readonly IAvatarProvider _noAuthorAvatarProvider = new StaticImageAvatarProvider(AvatarImage.Encode(Images.User80));
    private readonly IAvatarProvider _avatarProvider;
    private int _lineIndex = -1;
    private GitBlameLine? _lastBlameLine;
    private GitBlameLine? _clickedBlameLine;
    private GitBlameCommit? _highlightedCommit;
    private GitBlame? _blame;
    private WinFormsShims.ContextMenuStrip? _repositoryHostContextMenu;
    private readonly List<MenuItem> _repositoryHostMenuItems = [];
    private IRevisionGridInfo? _revisionGridInfo;
    private IRevisionGridFileUpdate? _revisionGridFileUpdate;
    private ObjectId? _blameId;
    private ObjectId? _requestedBlameId;
    private string? _fileName;
    private Encoding? _encoding;

    // Avalonia supplies pointer coordinates on input events rather than through a global MousePosition.
    private int? _lastAuthorPointerY;
    private int _lastTooltipX = int.MinValue;
    private int _lastTooltipY = int.MinValue;
    private GitBlameCommit? _tooltipCommit;
    private bool _changingScrollPosition;
    private static readonly TranslationString _blameActualPreviousRevision = new("&Blame previous revision");
    private static readonly TranslationString _blameVisiblePreviousRevision = new("&Blame previous visible revision");
    private readonly IGitRevisionSummaryBuilder _gitRevisionSummaryBuilder;
    private readonly IGitBlameParser _gitBlameParser;
    private bool _loading;
    private Control? _controlToMask;

    public BlameControl()
        : this(AvatarService.DefaultProvider)
    {
    }

    internal BlameControl(IAvatarProvider avatarProvider)
    {
        _avatarProvider = avatarProvider ?? throw new ArgumentNullException(nameof(avatarProvider));
        InitializeComponent();

        BlameAuthor.IsReadOnly = true;
        BlameAuthor.EnableScrollBars(false);
        UpdateShowLineNumbers();
        BlameAuthor.HScrollPositionChanged += BlameAuthor_HScrollPositionChanged;
        BlameAuthor.VScrollPositionChanged += BlameAuthor_VScrollPositionChanged;
        BlameAuthor.PointerMoved += BlameAuthor_MouseMove;
        BlameAuthor.PointerExited += BlameAuthor_MouseLeave;
        ToolTip.SetServiceEnabled(BlameAuthor, false);
        ToolTip.SetPlacement(BlameAuthor, PlacementMode.RightEdgeAlignedTop);
        BlameAuthor.SelectedLineChanged += SelectedLineChanged;
        BlameAuthor.RequestDiffView += ActiveTextAreaControlDoubleClick;
        BlameAuthor.DontMarkGutterSelectedLine();

        BlameFile.IsReadOnly = true;
        BlameFile.VScrollPositionChanged += BlameFile_VScrollPositionChanged;
        BlameFile.PointerMoved += BlameFile_MouseMove;
        BlameFile.SelectedLineChanged += SelectedLineChanged;
        BlameFile.EnableAutomaticContinuousScroll = false;

        CommitInfo.CommandClicked += commitInfo_CommandClicked;

        contextMenu.Opening += contextMenu_Opened;
        blameRevisionToolStripMenuItem.Click += blameRevisionToolStripMenuItem_Click;
        blamePreviousRevisionToolStripMenuItem.Click += blamePreviousRevisionToolStripMenuItem_Click;
        showChangesToolStripMenuItem.Click += showChangesToolStripMenuItem_Click;
        commitHashToolStripMenuItem.Click += copyCommitHashToClipboardToolStripMenuItem_Click;
        commitMessageToolStripMenuItem.Click += copyLogMessageToolStripMenuItem_Click;
        allCommitInfoToolStripMenuItem.Click += copyAllCommitInfoToClipboardToolStripMenuItem_Click;
        ActualThemeVariantChanged += (_, _) => RefreshThemeResources();

        InitializeComplete();

        _gitRevisionSummaryBuilder = new GitRevisionSummaryBuilder();
        _gitBlameParser = new GitBlameParser(() => UICommands.Module);
    }

    protected override void OnUICommandsSourceSet(IGitUICommandsSource source)
    {
        base.OnUICommandsSourceSet(source);

        // Avalonia can keep a hidden blame pane outside the visual tree; its two editors
        // still need the runtime settings and shortcuts WinForms initializes at load.
        if (!BlameAuthor.TryGetUICommandsDirect(out _))
        {
            BlameAuthor.UICommandsSource = source;
        }

        if (!BlameFile.TryGetUICommandsDirect(out _))
        {
            BlameFile.UICommandsSource = source;
        }
    }

    internal void InitializeNestedViewerRuntimeState()
    {
        BlameAuthor.InitializeRuntimeState();
        BlameFile.InitializeRuntimeState();
    }

    public void InitSplitterManager(NestedSplitterManager splitterManager)
    {
        NestedSplitterManager nested = new(splitterManager, Name ?? nameof(BlameControl));
        if (CommitInfo.IsVisible)
        {
            nested.AddSplitter(splitContainer1, FixedPanel.Panel1, defaultDistance: 26);
        }

        nested.AddSplitter(splitContainer2, defaultDistance: 26);
    }

    public void ConfigureRepositoryHostPlugin(IRepositoryHostPlugin? gitHoster)
    {
        foreach (MenuItem menuItem in _repositoryHostMenuItems)
        {
            contextMenu.Items.Remove(menuItem);
        }

        _repositoryHostMenuItems.Clear();
        _repositoryHostContextMenu?.Dispose();
        _repositoryHostContextMenu = null;
        if (gitHoster is null)
        {
            return;
        }

        // IRepositoryHostPlugin deliberately retains its WinForms-shaped headless menu
        // contract. Materialize only that bounded model here so providers remain UI-neutral.
        WinFormsShims.ContextMenuStrip sourceMenu = new();
        gitHoster.ConfigureContextMenu(sourceMenu);
        _repositoryHostContextMenu = sourceMenu;
        foreach (WinFormsShims.ToolStripItem sourceItem in sourceMenu.Items)
        {
            MenuItem menuItem = MaterializeRepositoryHostMenuItem(
                sourceItem,
                PluginIconProvider.GetIcon(gitHoster));
            _repositoryHostMenuItems.Add(menuItem);
            contextMenu.Items.Add(menuItem);
        }
    }

    private static MenuItem MaterializeRepositoryHostMenuItem(
        WinFormsShims.ToolStripItem sourceItem,
        Avalonia.Media.IImage? fallbackIcon = null)
    {
        MenuItem menuItem = new()
        {
            Header = AvaloniaTranslationUtils.ToAvaloniaMnemonics(sourceItem.Text),
            Tag = sourceItem,
        };
        if (!string.IsNullOrEmpty(sourceItem.Name))
        {
            menuItem.Name = sourceItem.Name;
        }

        Avalonia.Media.IImage? icon = sourceItem.Image?.PlatformImage as Avalonia.Media.IImage
            ?? fallbackIcon;
        if (icon is not null)
        {
            menuItem.Icon = new Image
            {
                Width = 16,
                Height = 16,
                Source = icon,
            };
        }

        if (sourceItem is WinFormsShims.ToolStripMenuItem sourceMenuItem)
        {
            foreach (WinFormsShims.ToolStripItem child in sourceMenuItem.DropDownItems)
            {
                menuItem.Items.Add(MaterializeRepositoryHostMenuItem(child));
            }
        }

        menuItem.Click += (_, _) => sourceItem.PerformClick();
        return menuItem;
    }

    public void UpdateShowLineNumbers()
    {
        BlameAuthor.ShowLineNumbers = AppSettings.BlameShowLineNumbers;
    }

    internal void CancelBackgroundTasks()
    {
        _blameLoader.CancelCurrent();
        _loading = false;
        _requestedBlameId = null;
        _controlToMask?.UnMask();
        _controlToMask = null;
        BlameAuthor.ClearBlameGutter();
    }

    public int CurrentFileColumn => BlameFile.CurrentFileColumn;

    public int CurrentFileLine => BlameFile.CurrentFileLine;

    public void HideCommitInfo()
    {
        CommitInfo.IsVisible = false;
        splitContainer1.RowDefinitions[0].Height = new GridLength(0);
        splitContainer1.RowDefinitions[1].Height = new GridLength(0);
        CommitInfo.CommandClicked -= commitInfo_CommandClicked;
    }

    public async Task LoadBlameAsync(
        GitRevision revision,
        IReadOnlyList<ObjectId>? children,
        string fileName,
        IRevisionGridInfo? revisionGridInfo,
        IRevisionGridFileUpdate? revisionGridFileUpdate,
        Control? controlToMask,
        Encoding encoding,
        int? initialLine = null,
        bool force = false,
        CancellationTokenSequence? cancellationTokenSequence = null,
        JoinableTaskFactory? joinableTaskFactory = null)
    {
        ObjectId objectId = revision.ObjectId;

        // refresh only when something changed
        ObjectId? activeBlameId = _loading ? _requestedBlameId : _blameId;
        if (!force && objectId == activeBlameId && fileName == _fileName && revisionGridInfo == _revisionGridInfo
            && _revisionGridFileUpdate == revisionGridFileUpdate && encoding == _encoding && (!_loading || initialLine is null))
        {
            if (initialLine is not null && !_loading)
            {
                BlameFile.GoToLine(initialLine.Value);
            }

            return;
        }

        CancellationToken ownerCancellationToken = cancellationTokenSequence?.Next() ?? default;
        CancellationToken loadCancellationToken = _blameLoader.Next();
        using CancellationTokenSource linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            ownerCancellationToken,
            loadCancellationToken);
        CancellationToken cancellationToken = linkedCancellation.Token;
        JoinableTaskFactory mainThreadFactory = joinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;
        _loading = true;
        _requestedBlameId = objectId;
        _blameId = null;
        _blame = null;

        int line = _clickedBlameLine?.OriginLineNumber ?? initialLine ?? (fileName == _fileName ? BlameFile.CurrentFileLine : 1);
        _revisionGridInfo = revisionGridInfo;
        _revisionGridFileUpdate = revisionGridFileUpdate;
        _fileName = fileName;
        _encoding = encoding;

        if (!ReferenceEquals(_controlToMask, controlToMask))
        {
            _controlToMask?.UnMask();
            _controlToMask = controlToMask;
        }

        controlToMask?.Mask();

        try
        {
            // Clear the contents of the viewer while loading
            BlameAuthor.ClearBlameGutter();
            await BlameAuthor.ClearAsync();
            await BlameFile.ClearAsync();

            // Avalonia can run with the default scheduler on the dispatcher.
            await TaskScheduler.Default.SwitchTo(alwaysYield: true);
            cancellationToken.ThrowIfCancellationRequested();
            GitBlame blame = Module.Blame(fileName, objectId.ToString(), encoding, lines: null, cancellationToken: cancellationToken);
            await mainThreadFactory.SwitchToMainThreadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _blame = blame;
            await ProcessBlame(fileName, revision, children, line, mainThreadFactory, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ExternalOperationException ex)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await mainThreadFactory.SwitchToMainThreadAsync();
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _blame = null;
            await BlameFile.ViewTextAsync(fileName, ex.Message);
        }
        finally
        {
            if (!loadCancellationToken.IsCancellationRequested)
            {
                // The latest request owns the native visual overlay, including on cancellation.
                await mainThreadFactory.SwitchToMainThreadAsync();
                if (!loadCancellationToken.IsCancellationRequested)
                {
                    _loading = false;
                    _requestedBlameId = null;
                    if (_blameId is null)
                    {
                        _blame = null;
                    }

                    _controlToMask?.UnMask();
                    _controlToMask = null;
                }
            }
        }
    }

    private void commitInfo_CommandClicked(object? sender, CommandEventArgs e)
    {
        CommandClick?.Invoke(sender, e);
    }

    private void BlameAuthor_MouseLeave(object? sender, PointerEventArgs e)
    {
        ToolTip.SetIsOpen(BlameAuthor, false);
        _lastAuthorPointerY = null;
        _tooltipCommit = null;
    }

    private void BlameAuthor_MouseMove(object? sender, PointerEventArgs e)
    {
        int pointerY = (int)e.GetPosition(BlameAuthor).Y;
        _lastAuthorPointerY = pointerY;
        UpdateBlameAuthorHover(pointerY);
    }

    // Native pointer movement and scrolling share hover behavior without synthesizing a pointer event.
    private void UpdateBlameAuthorHover(int pointerY)
    {
        if (!BlameFile.IsKeyboardFocusWithin)
        {
            BlameFile.Focus();
        }

        if (_blame is null)
        {
            return;
        }

        _lineIndex = BlameAuthor.GetLineFromVisualPosY(pointerY);

        GitBlameCommit? blameCommit = _lineIndex < _blame.Lines.Count
            ? _blame.Lines[_lineIndex].Commit
            : null;

        HighlightLinesForCommit(blameCommit);

        if (blameCommit is null)
        {
            return;
        }

        int newTooltipX = (int)splitContainer2.ColumnDefinitions[0].ActualWidth + 60;
        int newTooltipY = pointerY + (int)splitContainer1.RowDefinitions[0].ActualHeight + 20;

        if ((_tooltipCommit != blameCommit || Math.Abs(_lastTooltipX - newTooltipX) > 5 || Math.Abs(_lastTooltipY - newTooltipY) > 5)
            && BlameAuthor.TranslatePoint(default, this) is { } authorOrigin)
        {
            _tooltipCommit = blameCommit;
            _lastTooltipX = newTooltipX;
            _lastTooltipY = newTooltipY;

            // Avalonia tooltip offsets follow the author visual's upper-right edge.
            ToolTip.SetHorizontalOffset(BlameAuthor, newTooltipX - authorOrigin.X - BlameAuthor.Bounds.Width);
            ToolTip.SetVerticalOffset(BlameAuthor, newTooltipY - authorOrigin.Y);
            ToolTip.SetTip(BlameAuthor, blameCommit.ToString(_gitRevisionSummaryBuilder.BuildSummary));
            ToolTip.SetIsOpen(BlameAuthor, true);
        }
    }

    private void BlameFile_MouseMove(object? sender, PointerEventArgs e)
    {
        if (_blame is null)
        {
            return;
        }

        int lineIndex = BlameFile.GetLineFromVisualPosY((int)e.GetPosition(BlameFile).Y);

        // Track the hovered line for the context menu too (there is no MousePosition
        // to query when the menu opens).
        _lineIndex = lineIndex;

        GitBlameCommit? blameCommit = lineIndex < _blame.Lines.Count
            ? _blame.Lines[lineIndex].Commit
            : null;

        HighlightLinesForCommit(blameCommit);
    }

    private void HighlightLinesForCommit(GitBlameCommit? commit)
    {
        if (commit == _highlightedCommit)
        {
            return;
        }

        _highlightedCommit = commit;

        BlameAuthor.ClearHighlighting();
        BlameFile.ClearHighlighting();

        if (commit is null)
        {
            BlameAuthor.Refresh();
            BlameFile.Refresh();
            return;
        }

        Validates.NotNull(_blame);
        Color commitHighlightColor = GetThemeColor("GitExtensionsBlameHighlightBrush", SystemColors.ControlLight);

        int startLine = -1;
        int prevLine = -1;
        for (int i = 0; i < _blame.Lines.Count; i++)
        {
            if (ReferenceEquals(_blame.Lines[i].Commit, commit))
            {
                if (prevLine != i - 1 && startLine != -1)
                {
                    BlameAuthor.HighlightLines(startLine, prevLine, commitHighlightColor);
                    BlameFile.HighlightLines(startLine, prevLine, commitHighlightColor);
                    startLine = -1;
                }

                prevLine = i;
                if (startLine == -1)
                {
                    startLine = i;
                }
            }
        }

        if (startLine != -1)
        {
            BlameAuthor.HighlightLines(startLine, prevLine, commitHighlightColor);
            BlameFile.HighlightLines(startLine, prevLine, commitHighlightColor);
        }

        BlameAuthor.Refresh();
        BlameFile.Refresh();
    }

    private void SelectedLineChanged(object? sender, SelectedLineEventArgs e)
    {
        int selectedLine = e.SelectedLine;

        if (_blame is null || selectedLine < 0 || selectedLine >= _blame.Lines.Count)
        {
            return;
        }

        GitBlameLine newBlameLine = _blame.Lines[selectedLine];

        if (ReferenceEquals(_lastBlameLine?.Commit, newBlameLine.Commit))
        {
            return;
        }

        _lastBlameLine = newBlameLine;
        ObjectId objectId = _lastBlameLine.Commit.ObjectId;
        CommitInfo.Revision = _revisionGridInfo is null ? Module.GetRevision(objectId) : _revisionGridInfo.GetActualRevision(objectId);
    }

    private void BlameAuthor_HScrollPositionChanged(object? sender, EventArgs e)
    {
        BlameAuthor.HScrollPosition = 0;
    }

    private void BlameAuthor_VScrollPositionChanged(object? sender, EventArgs e)
    {
        if (!_changingScrollPosition)
        {
            _changingScrollPosition = true;
            BlameFile.VScrollPosition = BlameAuthor.VScrollPosition;
            _changingScrollPosition = false;
        }

        if (BlameAuthor.IsPointerOver && _lastAuthorPointerY is int pointerY)
        {
            UpdateBlameAuthorHover(pointerY);
        }
    }

    private void BlameFile_VScrollPositionChanged(object? sender, EventArgs e)
    {
        if (_changingScrollPosition)
        {
            return;
        }

        _changingScrollPosition = true;
        BlameAuthor.VScrollPosition = BlameFile.VScrollPosition;
        _changingScrollPosition = false;
    }

#pragma warning disable VSTHRD200 // Preserve the original processing member name.
    private async Task ProcessBlame(
        string? filename,
        GitRevision revision,
        IReadOnlyList<ObjectId>? children,
        int lineNumber,
        JoinableTaskFactory mainThreadFactory,
        CancellationToken cancellationToken = default)
    {
        (string gutter, string body, List<GitBlameEntry> gitBlameEntries) = BuildBlameContents(filename);
        cancellationToken.ThrowIfCancellationRequested();

        Validates.NotNull(_fileName);
        await Task.WhenAll(
            BlameAuthor.ViewTextAsync("committer.txt", gutter, cancellationToken),
            BlameFile.ViewTextAsync(_fileName, body, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        BlameFile.GoToLine(Math.Min(lineNumber, _blame!.Lines.Count));
        _clickedBlameLine = null;

        if (CommitInfo.IsVisible)
        {
            CommitInfo.SetRevisionWithChildren(revision, children);
        }

        if (AppSettings.BlameShowAuthorAvatar)
        {
            await LoadAvatarsAsync(gitBlameEntries, mainThreadFactory, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        BlameAuthor.SetGitBlameGutter(gitBlameEntries);
        _blameId = revision.ObjectId;
    }
#pragma warning restore VSTHRD200

    private async Task LoadAvatarsAsync(
        IReadOnlyList<GitBlameEntry> gitBlameEntries,
        JoinableTaskFactory mainThreadFactory,
        CancellationToken cancellationToken)
    {
        Validates.NotNull(_blame);

        int avatarSize = Math.Max(1, (int)Math.Ceiling(BlameAuthor.TextEditor.FontSize) + 1);
        GitBlameCommit? lastCommit = null;
        Dictionary<string, Task<byte[]?>> avatarRequests = new(StringComparer.OrdinalIgnoreCase);
        List<Task> updates = [];

        for (int index = 0; index < _blame.Lines.Count; index++)
        {
            GitBlameLine line = _blame.Lines[index];
            if (line.Commit == lastCommit)
            {
                continue;
            }

            string? authorEmail = line.Commit.AuthorMail?.Trim('<', '>');
            Task<byte[]?> request;
            if (authorEmail is null)
            {
                request = _noAuthorAvatarProvider.GetAvatarAsync(string.Empty, line.Commit.Author, avatarSize);
            }
            else if (avatarRequests.TryGetValue(authorEmail, out Task<byte[]?>? cachedRequest))
            {
                request = cachedRequest;
            }
            else
            {
                request = _avatarProvider.GetAvatarAsync(authorEmail, line.Commit.Author, avatarSize);
                avatarRequests.Add(authorEmail, request);
            }

            updates.Add(ApplyAvatarAsync(index, request));
            lastCommit = line.Commit;
        }

        await Task.WhenAll(updates);

        async Task ApplyAvatarAsync(int lineIndex, Task<byte[]?> request)
        {
            byte[]? imageData = await request.WaitAsync(cancellationToken);
            await mainThreadFactory.SwitchToMainThreadAsync(cancellationToken);
            if (lineIndex < gitBlameEntries.Count)
            {
                gitBlameEntries[lineIndex].Avatar = imageData;
            }
        }
    }

    private (string gutter, string body, List<GitBlameEntry> gitBlameDisplays) BuildBlameContents(string? filename)
    {
        Validates.NotNull(_blame);

        if (_blame.Lines.Count == 0)
        {
            return ("", "", new List<GitBlameEntry>(0));
        }

        StringBuilder body = new(capacity: 4096);

        GitBlameCommit? lastCommit = null;

        bool showAuthorAvatar = AppSettings.BlameShowAuthorAvatar;
        List<GitBlameEntry> gitBlameDisplays = showAuthorAvatar ? CalculateBlameGutterData(_blame.Lines) : [];

        // NOTE EOL white-space supports highlight on mouse-over.
        // Highlighting is done via text background colour.
        // If it could be done with a solid rectangle around the text,
        // the extra spaces added here could be omitted.
        string dateTimeFormat = AppSettings.BlameShowAuthorTime
            ? CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern + " " +
              CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern
            : CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;

        filename = filename?.ToPosixPath();

        int filePathLengthEstimate = _blame.Lines.Where(l => filename != l.Commit.FileName)
                                                 .Select(l => l.Commit.FileName.Length)
                                                 .DefaultIfEmpty(0)
                                                 .Max();
        int lineLengthEstimate = 25 + _blame.Lines.Max(l => l.Commit.Author?.Length ?? 0) + filePathLengthEstimate;
        int lineLength = Math.Max(80, lineLengthEstimate);
        StringBuilder lineBuilder = new(lineLength + 2);
        StringBuilder gutter = new(capacity: lineBuilder.Capacity * _blame.Lines.Count);
        string emptyLine = new(' ', lineLength);
        Dictionary<ObjectId, string> authorLineCache = [];
        for (int index = 0; index < _blame.Lines.Count; index++)
        {
            GitBlameLine line = _blame.Lines[index];
            if (line.Commit == lastCommit)
            {
                gutter.AppendLine(emptyLine);
            }
            else
            {
                if (!authorLineCache.TryGetValue(line.Commit.ObjectId, out string? authorLine))
                {
                    authorLine = BuildAuthorLine(line, lineBuilder, lineLength, dateTimeFormat, filename, AppSettings.BlameShowAuthor, AppSettings.BlameShowAuthorDate, AppSettings.BlameShowOriginalFilePath, AppSettings.BlameDisplayAuthorFirst);
                    authorLineCache.Add(line.Commit.ObjectId, authorLine);
                    lineBuilder.Clear();
                }

                gutter.Append(authorLine);
            }

            body.AppendLine(line.Text);

            lastCommit = line.Commit;
        }

        return (gutter.ToString(), body.ToString(), gitBlameDisplays);
    }

    private static string BuildAuthorLine(GitBlameLine line, StringBuilder authorLineBuilder, int lineLength, string dateTimeFormat,
        string? filename, bool showAuthor, bool showAuthorDate, bool showOriginalFilePath, bool displayAuthorFirst)
    {
        if (showAuthor && displayAuthorFirst)
        {
            authorLineBuilder.Append(line.Commit.Author);
            if (showAuthorDate)
            {
                authorLineBuilder.Append(" - ");
            }
        }

        if (showAuthorDate)
        {
            authorLineBuilder.Append(line.Commit.AuthorTime.ToString(dateTimeFormat));
        }

        if (showAuthor && !displayAuthorFirst)
        {
            if (showAuthorDate)
            {
                authorLineBuilder.Append(" - ");
            }

            authorLineBuilder.Append(line.Commit.Author);
        }

        if (showOriginalFilePath && filename != line.Commit.FileName)
        {
            authorLineBuilder.Append(" - ");
            authorLineBuilder.Append(line.Commit.FileName);
        }

        authorLineBuilder.Append(' ', Math.Max(0, lineLength - authorLineBuilder.Length)).AppendLine();

        return authorLineBuilder.ToString();
    }

    private Color[] GetAgeBucketGradientColors()
    {
        // Color chosen from: https://colorbrewer2.org/#type=sequential&scheme=Greens&n=7
        Color[] fallbacks =
        [
            Color.FromArgb(247, 252, 245),
            Color.FromArgb(199, 233, 192),
            Color.FromArgb(161, 217, 155),
            Color.FromArgb(116, 196, 118),
            Color.FromArgb(65, 171, 93),
            Color.FromArgb(35, 139, 69),
            Color.FromArgb(0, 68, 27),
        ];
        return [.. fallbacks.Select((fallback, index) => GetThemeColor($"GitExtensionsBlameAge{index}Brush", fallback))];
    }

    public DateTime ArtificialOldBoundary => DateTime.Now.AddYears(-3);

    private List<GitBlameEntry> CalculateBlameGutterData(IReadOnlyList<GitBlameLine> blameLines)
    {
        long mostRecentDate = DateTime.Now.Ticks;
        DateTime artificialOldBoundary = ArtificialOldBoundary;
        List<GitBlameEntry> gitBlameDisplays = new(blameLines.Count);

        long lessRecentDate = Math.Min(artificialOldBoundary.Ticks,
                                      blameLines.Select(l => l.Commit.AuthorTime)
                                                .Where(d => d != DateTime.MinValue)
                                                .DefaultIfEmpty(artificialOldBoundary)
                                                .Min()
                                                .Ticks);
        Color[] ageBucketGradientColors = GetAgeBucketGradientColors();
        long intervalSize = (mostRecentDate - lessRecentDate + 1) / ageBucketGradientColors.Length;
        foreach (GitBlameLine blame in blameLines)
        {
            long relativeTicks = Math.Max(0, blame.Commit.AuthorTime.Ticks - lessRecentDate);
            int ageBucketIndex = Math.Min((int)(relativeTicks / intervalSize), ageBucketGradientColors.Length - 1);
            GitBlameEntry gitBlameDisplay = new()
            {
                AgeBucketIndex = ageBucketIndex,
                AgeBucketColor = ageBucketGradientColors[ageBucketIndex]
            };
            gitBlameDisplays.Add(gitBlameDisplay);
        }

        return gitBlameDisplays;
    }

    private void ActiveTextAreaControlDoubleClick(object? sender, EventArgs e)
    {
        if (_lastBlameLine is not null
            && TryGetRevision(_lastBlameLine.Commit, out (GitRevision? SelectedRevision, string? Filename) blameInfo))
        {
            BlameRevision(_lastBlameLine.Commit.ObjectId, blameInfo.Filename!, _lastBlameLine);
        }
    }

    private int GetBlameLine()
    {
        if (_blame is null)
        {
            return -1;
        }

        // The hover handlers track the line under the pointer.
        return _lineIndex >= 0 && _lineIndex < _blame.Lines.Count ? _lineIndex : -1;
    }

    private void contextMenu_Opened(object sender, EventArgs e)
    {
        if (_repositoryHostContextMenu is not null)
        {
            _repositoryHostContextMenu.Tag = _fileName is not null
                && _blame is not null
                && _blameId is { IsZero: false }
                ? new GitBlameContext(_fileName, _lineIndex, GetBlameLine(), _blameId.Value)
                : null;
        }

        // Unlike WinForms, the menu can open before a blame is loaded; disable instead
        // of asserting.
        if (_fileName is null || _blame is null || _blameId is null
            || !TryGetRevision(GetBlameCommit(), out (GitRevision? SelectedRevision, string? Filename) blameinfo))
        {
            blameRevisionToolStripMenuItem.IsEnabled = false;

            // Ignore if current revision is not visible in grid but parent is.
            blamePreviousRevisionToolStripMenuItem.IsEnabled = false;
            return;
        }

        blameRevisionToolStripMenuItem.IsEnabled = true;

        // Get parent for the actual revision, the selected revision may have rewritten parents.
        // The menu will be slightly slower in this situation.
        if (RevisionHasParent(_revisionGridInfo?.GetActualRevision(blameinfo.SelectedRevision!)))
        {
            blamePreviousRevisionToolStripMenuItem.IsEnabled = true;
            blamePreviousRevisionToolStripMenuItem.Header = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_blameActualPreviousRevision.Text);
        }
        else
        {
            blamePreviousRevisionToolStripMenuItem.IsEnabled = RevisionHasParent(blameinfo.SelectedRevision);
            blamePreviousRevisionToolStripMenuItem.Header = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_blameVisiblePreviousRevision.Text);
        }

        return;

        bool RevisionHasParent(GitRevision? revision)
            => (revision?.HasParent is true) && (_revisionGridInfo?.GetRevision(revision!.FirstParentId) is not null);
    }

    private GitBlameCommit? GetBlameCommit()
    {
        int line = GetBlameLine();
        if (line < 0)
        {
            return null;
        }

        Validates.NotNull(_blame);

        return _blame.Lines[line].Commit;
    }

    private void copyLogMessageToolStripMenuItem_Click(object sender, EventArgs e)
    {
        CopyToClipboard(c => c.Summary);
    }

    private void CopyToClipboard(Func<GitBlameCommit, string> formatter)
    {
        GitBlameCommit? commit = GetBlameCommit();

        if (commit is null)
        {
            return;
        }

        ClipboardUtil.TrySetText(formatter(commit));
    }

    private void copyAllCommitInfoToClipboardToolStripMenuItem_Click(object sender, EventArgs e)
    {
        CopyToClipboard(c => c.ToString());
    }

    private void copyCommitHashToClipboardToolStripMenuItem_Click(object sender, EventArgs e)
    {
        CopyToClipboard(c => c.ObjectId.ToString());
    }

    private bool TryGetRevision(GitBlameCommit? blameCommit, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out (GitRevision? selectedRevision, string? filename) blameInfo)
    {
        if (blameCommit is null)
        {
            blameInfo = (null, null);
            return false;
        }

        blameInfo = (_revisionGridInfo?.GetRevision(blameCommit.ObjectId), blameCommit.FileName);
        return blameInfo.selectedRevision is not null;
    }

    private void blameRevisionToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (!TryGetRevision(GetBlameCommit(), out (GitRevision? SelectedRevision, string? Filename) blameInfo))
        {
            return;
        }

        BlameRevision(blameInfo.SelectedRevision!.ObjectId, blameInfo.Filename!, _lastBlameLine!);
    }

    private void blamePreviousRevisionToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (!TryGetRevision(GetBlameCommit(), out (GitRevision? SelectedRevision, string? Filename) blameInfo))
        {
            return;
        }

        GitRevision? selectedRevision = blameInfo.SelectedRevision;
        if ((blamePreviousRevisionToolStripMenuItem.Header as string) == AvaloniaTranslationUtils.ToAvaloniaMnemonics(_blameActualPreviousRevision.Text))
        {
            // Try get actual parent revision, get popup if it does not exist.
            // (The menu should be disabled if previous is not in grid).
            selectedRevision = _revisionGridInfo!.GetActualRevision(selectedRevision!);
        }

        // Origin line of commit selected is final line of the previous blame commit
        int finalLineNumberOfPreviousBlame = _lastBlameLine!.OriginLineNumber;
        int originalLineNumberOfPreviousBlame = _gitBlameParser.GetOriginalLineInPreviousCommit(selectedRevision!, blameInfo.Filename!, finalLineNumberOfPreviousBlame);

        GitBlameLine blameLine = new(_lastBlameLine.Commit, finalLineNumberOfPreviousBlame, originalLineNumberOfPreviousBlame, "Dummy Git blame line used only to store the good 'originLineNumber' value to display and select it");
        BlameRevision(selectedRevision!.FirstParentId, blameInfo.Filename!, blameLine);
    }

    /// <summary>
    /// Blame a specific revision
    /// </summary>
    /// <param name="commitId">the commit id to blame</param>
    /// <param name="filename">the relative path of the file to blame in this commit (because it could have been renamed)</param>
    private void BlameRevision(ObjectId commitId, string filename, GitBlameLine blameLine)
    {
        _clickedBlameLine = blameLine;

        if (_revisionGridFileUpdate is not null)
        {
            if (!_revisionGridFileUpdate.SelectFileInRevision(commitId, RelativePath.From(filename)))
            {
                MessageBoxes.RevisionFilteredInGrid(GetOwner(), commitId);
            }

            return;
        }

        using FormCommitDiff frm = new(UICommands, commitId);
        frm.ShowDialog(GetOwner());
    }

    private void showChangesToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        GitBlameCommit? commit = GetBlameCommit();

        if (commit is null)
        {
            return;
        }

        using FormCommitDiff frm = new(UICommands, commit.ObjectId);
        frm.ShowDialog(GetOwner());
    }

    private WinFormsShims.IWin32Window? GetOwner()
        => ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window;

    private Color GetThemeColor(string resourceKey, Color fallback)
    {
        if (Avalonia.Application.Current?.TryGetResource(resourceKey, ActualThemeVariant, out object? resource) == true
            && resource is Avalonia.Media.ISolidColorBrush brush)
        {
            Avalonia.Media.Color color = brush.Color;
            return Color.FromArgb(color.A, color.R, color.G, color.B);
        }

        return fallback;
    }

    private void RefreshThemeResources()
    {
        if (_blame is not null)
        {
            (_, _, List<GitBlameEntry> entries) = BuildBlameContents(_fileName);
            BlameAuthor.SetGitBlameGutter(entries);
        }

        GitBlameCommit? highlightedCommit = _highlightedCommit;
        _highlightedCommit = null;
        HighlightLinesForCommit(highlightedCommit);
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _blameLoader.Dispose();
        }

        base.Dispose(disposing);
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor
    {
        private readonly BlameControl _control;

        public TestAccessor(BlameControl control)
        {
            _control = control;
        }

        public GitBlame? Blame
        {
            get => _control._blame;
            set => _control._blame = value;
        }

        public FileViewer BlameFile => _control.BlameFile;

        public DateTime ArtificialOldBoundary => _control.ArtificialOldBoundary;

        public void BuildAuthorLine(GitBlameLine line, StringBuilder lineBuilder, int lineLength, string dateTimeFormat, string filename, bool showAuthor, bool showAuthorDate, bool showOriginalFilePath, bool displayAuthorFirst)
            => BlameControl.BuildAuthorLine(line, lineBuilder, lineLength, dateTimeFormat, filename, showAuthor, showAuthorDate, showOriginalFilePath, displayAuthorFirst);

        public (string gutter, string body, List<GitBlameEntry> avatars) BuildBlameContents(string filename) => _control.BuildBlameContents(filename);

        public List<GitBlameEntry> CalculateBlameGutterData(IReadOnlyList<GitBlameLine> blameLines)
            => _control.CalculateBlameGutterData(blameLines);
    }
}
