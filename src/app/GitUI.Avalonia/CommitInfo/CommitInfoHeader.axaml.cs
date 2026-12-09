using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform;
using GitExtUtils;
using GitUI.Compat;
using GitUIPluginInterfaces;
using ResourceManager;
using ResourceManager.CommitDataRenders;

namespace GitUI.CommitInfo;

public partial class CommitInfoHeader : GitModuleControl
{
    private readonly IDateFormatter _dateFormatter = new DateFormatter();
    private readonly ILinkFactory _linkFactory = new LinkFactory();
    private readonly ICommitDataManager _commitDataManager;
    private readonly ICommitDataHeaderRenderer _commitDataHeaderRenderer;

    public event EventHandler<CommandEventArgs>? CommandClicked;

    internal string? SelectedLinkUri => rtbRevisionHeader.SelectedLinkUri;

    public CommitInfoHeader()
    {
        InitializeComponent();

        // WinForms raises the source handler before its default Copy action. Avalonia's
        // SelectableTextBlock consumes Ctrl+C in the bubble route, including an empty
        // selection; tunnel preserves the source's unconditional helper copy exactly once.
        rtbRevisionHeader.AddHandler(KeyDownEvent, rtbRevisionHeader_KeyDown, RoutingStrategies.Tunnel);
        rtbRevisionHeader.LinkClicked += rtbRevisionHeader_LinkClicked;
        rtbRevisionHeader.PointerPressed += rtbRevisionHeader_MouseDown;
        InitializeComplete();

        TabbedHeaderLabelFormatter labelFormatter = new(singleTab: !AppPlatform.IsWindows);
        TabbedHeaderRenderStyleProvider headerRenderer = new();

        _commitDataManager = new CommitDataManager(() => Module);
        _commitDataHeaderRenderer = new CommitDataHeaderRenderer(labelFormatter, _dateFormatter, headerRenderer, _linkFactory);

        // The source XHTML loader inserts SelectedRtf for its first author link, clearing
        // explicit paragraph tabs. Both painting and ContentsResized use half-inch defaults.
        const int richEditDefaultTabInterval = 48;
        const int richEditFormattingInset = 1; // Borderless RichEdit's EM_GETRECT origin, not public Padding.
        rtbRevisionHeader.NativeFormattingInset = richEditFormattingInset;
        rtbRevisionHeader.NativeContentOverhang = richEditFormattingInset * 2;
        rtbRevisionHeader.SetTabStops([], [], richEditDefaultTabInterval);
    }

    // Avalonia constraint: ContextMenu is the native counterpart of ContextMenuStrip.
    public void SetContextMenuStrip(ContextMenu contextMenuStrip)
    {
        rtbRevisionHeader.ContextMenu = contextMenuStrip;
    }

    public void ShowCommitInfo(GitRevision revision, IReadOnlyList<ObjectId>? children)
    {
        this.InvokeAndForget(() =>
        {
            CommitData data = _commitDataManager.CreateFromRevision(revision, children);
            string header = _commitDataHeaderRenderer.Render(data, showRevisionsAsLinks: CommandClicked is not null);

            rtbRevisionHeader.Clear();

            // Non-Windows text shaping uses one measured tab stop for the translated labels.
            rtbRevisionHeader.SetXHTMLText(header, alignLabelColumn: !AppPlatform.IsWindows);
            rtbRevisionHeader.SelectionStart = 0; // scroll up
            rtbRevisionHeader.SelectionEnd = 0;   // scroll up

            // The original header/table AutoSize around the RichEdit contents rectangle
            // and visible avatar. Leave the parent unconstrained so its final row fits.
            LoadAuthorImage(revision);
        });
    }

    public string GetPlainText()
    {
        return _commitDataHeaderRenderer.GetPlainText(rtbRevisionHeader.GetPlainText());
    }

    private void LoadAuthorImage(GitRevision? revision)
    {
        bool showAvatar = AppSettings.ShowAuthorAvatarInCommitInfo;
        avatarControl.IsVisible = showAvatar;

        if (!showAvatar)
        {
            return;
        }

        if (revision is null)
        {
            avatarControl.LoadImage(null, null);
            return;
        }

        avatarControl.LoadImage(revision.AuthorEmail ?? revision.CommitterEmail, revision.Author ?? revision.Committer);
    }

    private void rtbRevisionHeader_KeyDown(object sender, KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Key != Key.C || sender is not XhtmlTextBlock rtb)
        {
            return;
        }

        // Override RichTextBox Ctrl-c handling to copy plain text
        ClipboardUtil.TrySetText(rtb.GetSelectionPlainText());
        e.Handled = true;
    }

    private void rtbRevisionHeader_LinkClicked(object sender, LinkClickedEventArgs e)
    {
        try
        {
            _linkFactory.ExecuteLink(e.LinkUri, commandEventArgs => CommandClicked?.Invoke(sender, commandEventArgs));
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(this, ex.Message, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // Avalonia constraint: pointer button state is carried by PointerPressedEventArgs.
    private void rtbRevisionHeader_MouseDown(object sender, PointerPressedEventArgs e)
    {
        PointerPointProperties properties = e.GetCurrentPoint(rtbRevisionHeader).Properties;
        if (properties.IsXButton1Pressed)
        {
            DoCommandClick("navigatebackward");
        }
        else if (properties.IsXButton2Pressed)
        {
            DoCommandClick("navigateforward");
        }

        void DoCommandClick(string command)
        {
            CommandClicked?.Invoke(this, new CommandEventArgs(command, null));
        }
    }

    // Avalonia sizes the native text during layout and only has routed input to detach.
    protected override void DisposeCustomResources()
    {
        rtbRevisionHeader.RemoveHandler(KeyDownEvent, rtbRevisionHeader_KeyDown);
        rtbRevisionHeader.LinkClicked -= rtbRevisionHeader_LinkClicked;
        rtbRevisionHeader.PointerPressed -= rtbRevisionHeader_MouseDown;
        base.DisposeCustomResources();
    }
}
