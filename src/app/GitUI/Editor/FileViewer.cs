using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Drawing.Imaging;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using GitCommands;
using GitCommands.Patches;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitExtUtils.GitUI.Theming;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Properties;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using ICSharpCode.TextEditor.Util;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;

namespace GitUI.Editor;

[DefaultEvent("SelectedLineChanged")]
public partial class FileViewer : GitModuleControl
{
    /// <summary>
    /// Raised when the Escape key is pressed (and only when no selection exists, as the default behaviour of escape is to clear the selection).
    /// </summary>
    public event Action? EscapePressed;

    private readonly TranslationString _largeFileSizeWarning = new("This file is {0:N1} MB. Showing large files can be slow. Click to show anyway.");
    private readonly TranslationString _cannotViewImage = new("Cannot view image {0}");
    private readonly TranslationString _fileSizeInMb = new("MB");
    private readonly TranslationString _bytes = new("bytes");
    private readonly TranslationString _binaryFile = new("Binary file: {0}");
    private readonly TranslationString _binaryFileDetected = new("Binary file: {0} (Detected)");

    public event EventHandler<SelectedLineEventArgs>? SelectedLineChanged;
    public event EventHandler? HScrollPositionChanged;
    public event EventHandler? VScrollPositionChanged;
    public event EventHandler? BottomScrollReached;
    public event EventHandler? TopScrollReached;
    public event EventHandler? RequestDiffView;
    public new event EventHandler? TextChanged;
    public event EventHandler? TextLoaded;
    public event CancelEventHandler? ContextMenuOpening;
    public event EventHandler<EventArgs>? ExtraDiffArgumentsChanged;
    public event EventHandler<EventArgs>? PatchApplied;

    private readonly AsyncLoader _async;
    private readonly IFullPathResolver _fullPathResolver;
    private readonly TaskDialogPage _NO_TRANSLATE_resetSelectedLinesConfirmationDialog;
    private readonly ContinuousScrollEventManager _continuousScrollEventManager;

    // Cache for the configuration of a difftastic difftool
    private readonly Lock _difftasticCmdCacheLock = new();
    private readonly ConcurrentDictionary<string, Lazy<bool>> _difftasticCmdCache = [];

    private ViewMode _viewMode;
    private Encoding? _encoding;
    private Func<Task>? _deferShowFunc;
    private FileStatusItem? _viewItem;

    [GeneratedRegex(@"warning: .*has type .* expected .*", RegexOptions.ExplicitCapture)]
    private static partial Regex FileModeWarningRegex { get; }

    public FileViewer()
    {
        TreatAllFilesAsText = false;
        ShowEntireFile = false;
        NumberOfContextLines = AppSettings.NumberOfContextLines;
        InitializeComponent();

        InitializeComplete();

        UICommandsSourceSet += OnUICommandsSourceSet;

        internalFileViewer.MouseEnter += (_, e) => OnMouseEnter(e);
        internalFileViewer.MouseLeave += (_, e) => OnMouseLeave(e);
        internalFileViewer.MouseMove += (_, e) => OnMouseMove(e);
        internalFileViewer.KeyUp += (_, e) => OnKeyUp(e);
        internalFileViewer.EscapePressed += () => EscapePressed?.Invoke();

        _continuousScrollEventManager = new ContinuousScrollEventManager();
        _continuousScrollEventManager.BottomScrollReached += _continuousScrollEventManager_BottomScrollReached;
        _continuousScrollEventManager.TopScrollReached += _continuousScrollEventManager_TopScrollReached;

        PictureBox.MouseWheel += PictureBox_MouseWheel;
        internalFileViewer.SetContinuousScrollManager(_continuousScrollEventManager);

        TextLoaded += (sender, args) => AllowLinePatching = SupportLinePatching;
        _async = new AsyncLoader();
        _async.LoadingError +=
            (_, e) =>
            {
                if (!IsDisposed)
                {
                    ResetView(ViewMode.Text, null);
                    internalFileViewer.SetText("Unsupported file: \n\n" + e.Exception.ToString(), openWithDifftool: null /* not applicable */);
                    TextLoaded?.Invoke(this, null!);
                }
            };

        IgnoreWhitespace = AppSettings.IgnoreWhitespaceKind.GetValue(reload: !AppSettings.RememberIgnoreWhiteSpacePreference);
        OnIgnoreWhitespaceChanged();

        ignoreWhitespaceAtEol.Image = Images.WhitespaceIgnoreEol.AdaptLightness();
        ignoreWhitespaceAtEolToolStripMenuItem.Image = ignoreWhitespaceAtEol.Image;

        ignoreWhiteSpaces.Image = Images.WhitespaceIgnore.AdaptLightness();
        ignoreWhitespaceChangesToolStripMenuItem.Image = ignoreWhiteSpaces.Image;

        ignoreAllWhitespaces.Image = Images.WhitespaceIgnoreAll.AdaptLightness();
        ignoreAllWhitespaceChangesToolStripMenuItem.Image = ignoreAllWhitespaces.Image;

        ShowEntireFile = AppSettings.ShowEntireFile.GetValue(reload: !AppSettings.RememberShowEntireFilePreference);
        showEntireFileButton.Checked = ShowEntireFile;
        showEntireFileToolStripMenuItem.Checked = ShowEntireFile;
        diffAppearanceToolStripMenuItem.Visible = false;
        SetStateOfContextLinesButtons();

        _ = AppSettings.DiffDisplayAppearance.GetValue(reload: !AppSettings.RememberDiffDisplayAppearance);

        automaticContinuousScrollToolStripMenuItem.AdaptImageLightness();
        automaticContinuousScrollToolStripMenuItem.Checked = AppSettings.AutomaticContinuousScroll;

        showNonPrintChars.AdaptImageLightness();
        showNonprintableCharactersToolStripMenuItem.Image = showNonPrintChars.Image;
        bool showNonPrintingChars = AppSettings.ShowNonPrintingChars.GetValue(reload: !AppSettings.RememberShowNonPrintingCharsPreference);
        showNonPrintChars.Checked = showNonPrintingChars;
        showNonprintableCharactersToolStripMenuItem.Checked = showNonPrintingChars;
        ToggleNonPrintingChars(showNonPrintingChars);

        ShowSyntaxHighlightingInDiff = AppSettings.ShowSyntaxHighlightingInDiff.GetValue(reload: !AppSettings.RememberShowSyntaxHighlightingInDiff);
        showSyntaxHighlighting.AdaptImageLightness();
        showSyntaxHighlighting.Checked = ShowSyntaxHighlightingInDiff;
        showSyntaxHighlightingToolStripMenuItem.AdaptImageLightness();
        showSyntaxHighlightingToolStripMenuItem.Checked = ShowSyntaxHighlightingInDiff;
        automaticContinuousScrollToolStripMenuItem.Text = TranslatedStrings.ContScrollToNextFileOnlyWithAlt;

        showGitWordColoringToolStripMenuItem.AdaptImageLightness();

        IsReadOnly = true;

        internalFileViewer.MouseMove += (_, e) =>
        {
            if (!fileviewerToolbar.Visible)
            {
                fileviewerToolbar.Visible = true;
                fileviewerToolbar.Location = new Point(Width - fileviewerToolbar.Width - 40, 0);
                fileviewerToolbar.BringToFront();
            }
        };
        internalFileViewer.MouseLeave += (_, e) =>
        {
            if (GetChildAtPoint(PointToClient(MousePosition)) != fileviewerToolbar &&
                fileviewerToolbar is not null)
            {
                fileviewerToolbar.Visible = false;
            }
        };
        internalFileViewer.TextChanged += (sender, e) =>
        {
            internalFileViewer.AddTextHighlighting();

            TextChanged?.Invoke(sender, e);
        };
        internalFileViewer.HScrollPositionChanged += (sender, e) => HScrollPositionChanged?.Invoke(sender, e);
        internalFileViewer.VScrollPositionChanged += (sender, e) => VScrollPositionChanged?.Invoke(sender, e);
        internalFileViewer.SelectedLineChanged += (sender, e) => SelectedLineChanged?.Invoke(sender, e);
        internalFileViewer.DoubleClick += (_, args) => RequestDiffView?.Invoke(this, EventArgs.Empty);

        HotkeysEnabled = true;

        if (!IsDesignMode && ContextMenuStrip is null)
        {
            ContextMenuStrip = contextMenu;
        }

        contextMenu.Opening += (sender, e) =>
        {
            copyToolStripMenuItem.Enabled = internalFileViewer.GetSelectionLength() > 0;
            ContextMenuOpening?.Invoke(sender, e);
        };

        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);
        SupportLinePatching = false;

        _NO_TRANSLATE_resetSelectedLinesConfirmationDialog = new()
        {
            Text = TranslatedStrings.ResetSelectedLinesConfirmation,
            Caption = TranslatedStrings.ResetChangesCaption,
            Icon = TaskDialogIcon.Warning,
            Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
            DefaultButton = TaskDialogButton.Yes,
            SizeToContent = true,

            // Yes and No alone do not make the dialog cancelable, so Esc and the title bar's close
            // button would be ignored. Cancelling is evaluated as declining below.
            AllowCancel = true,
        };

        PictureBox.PaintFailed += (_, ex) => this.InvokeAndForget(() =>
        {
            // No further service for users who handle invalid image files. We have no info other than the bad Image in OnPaint.
            internalFileViewer.SetText($"{string.Format(_cannotViewImage.Text, "")}\n{ex.GetType().Name}: {ex.Message}", openWithDifftool: null);
            internalFileViewer.Visible = true;
            PictureBox.Visible = false;
        });
    }

    // Public properties

    [Browsable(false)]
    public byte[]? FilePreamble { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public new Font Font
    {
        get => internalFileViewer.Font;
        set => internalFileViewer.Font = value;
    }

    [DefaultValue(true)]
    [Category("Behavior")]
    public bool IsReadOnly
    {
        get => internalFileViewer.IsReadOnly;
        set
        {
            internalFileViewer.IsReadOnly = value;
            replaceToolStripMenuItem.Visible = !value;
        }
    }

    [DefaultValue(true)]
    [Category("Behavior")]
    public bool EnableAutomaticContinuousScroll
    {
        get => automaticContinuousScrollToolStripMenuItem.Visible;
        set => automaticContinuousScrollToolStripMenuItem.Visible = value;
    }

    [DefaultValue(null)]
    [Description("If true line numbers are shown in the textarea")]
    [Category("Appearance")]
    public bool? ShowLineNumbers
    {
        get => internalFileViewer.ShowLineNumbers;
        set => internalFileViewer.ShowLineNumbers = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    [NotNull]
    public Encoding? Encoding
    {
        get => _encoding ??= Module.FilesEncoding;
        set
        {
            _encoding = value;

            this.InvokeAndForget(() =>
            {
                if (_encoding is not null)
                {
                    encodingToolStripComboBox.Text = _encoding.EncodingName;
                }
                else
                {
                    encodingToolStripComboBox.SelectedIndex = -1;
                }
            });
        }
    }

    public void ScrollToTop()
    {
        internalFileViewer.ScrollToTop();
    }

    public void ScrollToBottom()
    {
        internalFileViewer.ScrollToBottom();
    }

    [DefaultValue(0)]
    [Browsable(false)]
    public int HScrollPosition
    {
        get => internalFileViewer.HScrollPosition;
        set => internalFileViewer.HScrollPosition = value;
    }

    [DefaultValue(0)]
    [Browsable(false)]
    public int VScrollPosition
    {
        get => internalFileViewer.VScrollPosition;
        set => internalFileViewer.VScrollPosition = value;
    }

    [Description("Use Git coloring with patch commands (always for git-word-diff, setting for normal patch).")]
    [DefaultValue(false)]
    public bool PatchUseGitColoring => showGitWordColoringToolStripMenuItem.Checked || AppSettings.UseGitColoring;

    [Description("Show Difftastic diff coloring.")]
    [DefaultValue(false)]
    public Lazy<bool> IsDifftasticEnabled
    {
        get
        {
            lock (_difftasticCmdCacheLock)
            {
                // GetEffectiveSettings() checks Windows only, this need to be checked for each instance
                if (_difftasticCmdCache.TryGetValue(Module.WorkingDir, out Lazy<bool>? isEnabled))
                {
                    return isEnabled;
                }

                isEnabled = _difftasticCmdCache[Module.WorkingDir] = new Lazy<bool>(() =>
                {
                    try
                    {
                        const string difftasticCmd = "difftool.difftastic.cmd";
                        return !string.IsNullOrEmpty(Module.GetEffectiveSetting(difftasticCmd));
                    }
                    catch (Exception exception)
                    {
                        Trace.WriteLine(exception);
                        return false;
                    }
                });

                return isEnabled;
            }
        }
    }

    // Private properties

    [Description("Sets what kind of whitespace changes shall be ignored in diffs")]
    [DefaultValue(IgnoreWhitespaceKind.None)]
    private IgnoreWhitespaceKind IgnoreWhitespace { get; set; }

    [Description("Show diffs with <n> lines of context.")]
    [DefaultValue(3)]
    private int NumberOfContextLines { get; set; }

    [Description("Show diffs with entire file.")]
    [DefaultValue(false)]
    private bool ShowEntireFile { get; set; }

    [Description("Treat all files as text.")]
    [DefaultValue(false)]
    private bool TreatAllFilesAsText { get; set; }

    [Description("Show syntax highlighting in diffs.")]
    [DefaultValue(true)]
    private bool ShowSyntaxHighlightingInDiff { get; set; }

    // Public methods

    public void SetGitBlameGutter(IEnumerable<GitBlameEntry> gitBlameEntries)
    {
        internalFileViewer.ShowGutterAvatars = AppSettings.BlameShowAuthorAvatar;

        if (AppSettings.BlameShowAuthorAvatar)
        {
            internalFileViewer.SetGitBlameGutter(gitBlameEntries);
        }
    }

    public void ClearBlameGutter()
    {
        internalFileViewer.ShowGutterAvatars = false;
    }

    public void ReloadHotkeys()
    {
        LoadHotkeys(HotkeySettingsName);
        stageSelectedLinesToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.StageLines);
        unstageSelectedLinesToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.UnstageLines);
        stageHunkToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.StageHunk);
        unstageHunkToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.UnstageHunk);
        resetSelectedLinesToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.ResetLines);
        resetHunkToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.ResetHunk);
        ignoreAllWhitespaceChangesToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.IgnoreAllWhitespace);
        increaseNumberOfLinesToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.IncreaseNumberOfVisibleLines);
        decreaseNumberOfLinesToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.DecreaseNumberOfVisibleLines);
        showEntireFileToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.ShowEntireFile);
        showSyntaxHighlightingToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.ShowSyntaxHighlighting);
        showGitWordColoringToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.ShowGitWordColoring);
        showDifftasticToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.ShowDifftastic);
        treatAllFilesAsTextToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.TreatFileAsText);
        findToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.Find);
        replaceToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.Replace);
        goToLineToolStripMenuItem.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(Command.GoToLine);

        UpdateTooltipWithShortcut(nextChangeButton, Command.NextChange);
        UpdateTooltipWithShortcut(previousChangeButton, Command.PreviousChange);
        UpdateTooltipWithShortcut(increaseNumberOfLines, Command.IncreaseNumberOfVisibleLines);
        UpdateTooltipWithShortcut(decreaseNumberOfLines, Command.DecreaseNumberOfVisibleLines);
        UpdateTooltipWithShortcut(showEntireFileButton, Command.ShowEntireFile);
        UpdateTooltipWithShortcut(showSyntaxHighlighting, Command.ShowSyntaxHighlighting);
        UpdateTooltipWithShortcut(ignoreAllWhitespaces, Command.IgnoreAllWhitespace);
    }

    public ToolStripSeparator AddContextMenuSeparator()
    {
        ToolStripSeparator separator = new();
        contextMenu.Items.Add(separator);
        return separator;
    }

    public ToolStripMenuItem AddContextMenuEntry(string text, EventHandler toolStripItem_Click)
    {
        ToolStripMenuItem toolStripItem = new(text);
        contextMenu.Items.Add(toolStripItem);
        toolStripItem.Click += toolStripItem_Click;
        return toolStripItem;
    }

    public void EnableScrollBars(bool enable)
    {
        internalFileViewer.EnableScrollBars(enable);
    }

    public ArgumentString GetExtraDiffArguments(bool isRangeDiff = false, bool isCombinedDiff = false)
    {
        return new ArgumentBuilder
        {
            { IgnoreWhitespace == IgnoreWhitespaceKind.AllSpace, "--ignore-all-space" },
            { IgnoreWhitespace == IgnoreWhitespaceKind.Change, "--ignore-space-change" },
            { IgnoreWhitespace == IgnoreWhitespaceKind.Eol, "--ignore-space-at-eol" },
            { ShowEntireFile, "--inter-hunk-context=9000 --unified=9000", $"--unified={NumberOfContextLines}" },

            // Handle zero context as showing no file changes, to get the summary only
            { isRangeDiff && NumberOfContextLines == 0, "--no-patch " },
            { TreatAllFilesAsText, "--text" },
            { !isCombinedDiff && AppSettings.DiffDisplayAppearance.Value == DiffDisplayAppearance.GitWordDiff, "--word-diff=color" },
        };
    }

    public (ArgumentString Args, string ExtraCacheKey) GetDifftasticArguments()
    {
        EnvironmentAbstraction env = new();
        StringBuilder extraCacheKey = new();

        // Difftastic coloring is always used (AppSettings.UseGitColoring is not used).
        // Allow user to override with difftool command line options.
        SetEnvironmentVariable("DFT_COLOR", "always");

        // DFT_BACKGROUND="dark" applies bold-bold colors, "light" corresponds better with Git colors
        SetEnvironmentVariable("DFT_BACKGROUND", "light");
        SetEnvironmentVariable("DFT_SYNTAX_HIGHLIGHT", ShowSyntaxHighlightingInDiff ? "on" : "off");
        int contextLines = ShowEntireFile ? 9000 : NumberOfContextLines;
        SetEnvironmentVariable("DFT_CONTEXT", contextLines.ToString());

        // Reasonable similar to IgnoreWhitespaceKind.Eol
        SetEnvironmentVariable("DFT_STRIP_CR", IgnoreWhitespace == IgnoreWhitespaceKind.None ? "off" : "on");

        // Guess a reasonable even column number from viewer width, so scrollbar is (barely) activated.
        // At least 2*(2+linenoLength) of the width is used for difftastic lineno.
        // DFT_WIDTH is also used when parsing in GE, must be in environment.
        int width = DifftasticWidth.ComputeSideBySideWidth(internalFileViewer.Width, DifftasticWidth.MeasureCharWidth(internalFileViewer.Font));
        SetEnvironmentVariable("DFT_WIDTH", width.ToString());

        // Also export to WSL environment.
        env.SetEnvironmentVariable("WSLENV", "DFT_COLOR:DFT_BACKGROUND:DFT_SYNTAX_HIGHLIGHT:DFT_CONTEXT:DFT_STRIP_CR:DFT_WIDTH");

        return (new ArgumentBuilder
        {
            "--tool=difftastic",
            { TreatAllFilesAsText, "--text" },
        },
        extraCacheKey.ToString());

        void SetEnvironmentVariable(string variable, string value)
        {
            env.SetEnvironmentVariable(variable, value);
            extraCacheKey.AppendFormat($";{variable}={value}");
        }
    }

    public ArgumentString GetExtraGrepArguments()
    {
        int numberOfContextLines = ShowEntireFile ? 100_000 : NumberOfContextLines;
        return new ArgumentBuilder
        {
            "-h",
            $"--context={numberOfContextLines}",
            { TreatAllFilesAsText, "--text" },
        };
    }

    public string GetSelectedText()
    {
        return internalFileViewer.GetSelectedText();
    }

    public int GetSelectionPosition()
    {
        return internalFileViewer.GetSelectionPosition();
    }

    public int GetSelectionLength()
    {
        return internalFileViewer.GetSelectionLength();
    }

    public int GetCaretPosition()
    {
        return internalFileViewer.GetCaretPosition();
    }

    public void GoToLine(int line)
    {
        internalFileViewer.GoToLine(line);
    }

    public int GetLineFromVisualPosY(int visualPosY)
    {
        return internalFileViewer.GetLineFromVisualPosY(visualPosY);
    }

    public int CurrentFileColumn => internalFileViewer.CurrentFileColumn;
    public int CurrentFileLine => internalFileViewer.CurrentFileLine();

    public void HighlightLines(int startLine, int endLine, Color color)
    {
        internalFileViewer.HighlightLines(startLine, endLine, color);
    }

    public void ClearHighlighting()
    {
        internalFileViewer.ClearHighlighting();
    }

    internal void DontMarkGutterSelectedLine()
    {
        internalFileViewer.DontMarkGutterSelectedLine();
    }

    public string GetText() => internalFileViewer.GetText();

    /// <summary>
    /// Present the text as a patch in the file viewer.
    /// </summary>
    /// <param name="item">The gitItem to present.</param>
    /// <param name="text">The patch text.</param>
    /// <param name="line">The line number to display.</param>
    /// <param name="openWithDifftool">The action to open the difftool.</param>
    public Task ViewPatchAsync(FileStatusItem item,
        string text,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item, item?.Item?.Name, text, line, openWithDifftool, ViewMode.Diff, useGitColoring: PatchUseGitColoring, cancellationToken);

    public Task ViewCombinedDiffAsync(FileStatusItem item,
        string text,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item, item?.Item?.Name, text, line, openWithDifftool, ViewMode.CombinedDiff, useGitColoring: AppSettings.UseGitColoring, cancellationToken);

    /// <summary>
    /// Present the text as a patch in the file viewer.
    /// </summary>
    /// <param name="fileName">The fileName to present.</param>
    /// <param name="text">The patch text.</param>
    /// <param name="openWithDifftool">The action to open the difftool.</param>
    public Task ViewFixedPatchAsync(string fileName,
        string text,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item: null, fileName, text, line: null, openWithDifftool, ViewMode.FixedDiff, cancellationToken: cancellationToken);

    public void ViewFixedPatch(string? fileName,
        string text,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
    {
        ThreadHelper.JoinableTaskFactory.Run(
            () => ViewFixedPatchAsync(fileName!, text, openWithDifftool, cancellationToken));
    }

    public Task ViewDifftasticAsync(string fileName,
        string text,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item: null, fileName, text, line: null, openWithDifftool: null, ViewMode.Difftastic, useGitColoring: true, cancellationToken);

    public Task ViewRangeDiffAsync(string fileName,
        string text,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item: null, fileName, text, line: null, openWithDifftool: null, ViewMode.RangeDiff, useGitColoring: true, cancellationToken);

    public Task ViewGrepAsync(FileStatusItem item,
        string text,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item, item?.Item?.Name, text, line: null, openWithDifftool: null, ViewMode.Grep, useGitColoring: true, cancellationToken);

    public void ViewText(string? fileName,
        string text,
        Action? openWithDifftool = null)
    {
        ThreadHelper.JoinableTaskFactory.Run(
            () => ViewTextAsync(fileName, text, openWithDifftool: openWithDifftool));
    }

    /// <summary>
    /// Present the text in the file viewer.
    /// </summary>
    /// <param name="fileName">The fileName to present.</param>
    /// <param name="text">The patch text.</param>
    /// <param name="line">The line to display.</param>
    /// <param name="openWithDifftool">The action to open the difftool.</param>
    /// <param name="checkGitAttributes">Check Git attributes to check for binary files.</param>
    public Task ViewTextAsync(string? fileName,
        string text,
        FileStatusItem? item = null,
        int? line = null,
        Action? openWithDifftool = null,
        bool checkGitAttributes = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ShowOrDeferAsync(
            text.Length,
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ResetView(ViewMode.Text, fileName, item: item);

                // Check for binary file. Using gitattributes could be misleading for a changed file,
                // but not much else can be done
                bool isBinary = (checkGitAttributes && FileHelper.IsBinaryFileName(Module, fileName))
                                || FileHelper.IsBinaryFileAccordingToContent(text);

                if (isBinary)
                {
                    try
                    {
                        DisplayAsHexDump(_binaryFile.Text, fileName!, text, openWithDifftool);
                    }
                    catch
                    {
                        internalFileViewer.SetText(string.Format(_binaryFileDetected.Text, fileName), openWithDifftool);
                    }
                }
                else
                {
                    // If the file seem to be a diff, color with escape sequences if they exist
                    bool useGitColoring = _viewMode.IsDiffView() && text.Contains('\u001b');
                    internalFileViewer.SetText(text, openWithDifftool, _viewMode, useGitColoring, contentIdentification: fileName);

                    if (line is not null)
                    {
                        GoToLine(line.Value);
                    }
                }

                TextLoaded?.Invoke(this, null!);
                return Task.CompletedTask;
            });
    }

    private void DisplayAsHexDump(string fileNameFormat, string filename, string data, Action? openWithDifftool)
    {
        StringBuilder summary = new StringBuilder()
            .AppendLine(string.Format(fileNameFormat, filename))
            .AppendLine();

        double mb = data.Length / (1024d * 1024);
        if (mb >= 0.1)
        {
            summary.Append($"{mb:N1}").Append(' ').Append(_fileSizeInMb.Text).Append(" / ");
        }

        summary.Append($"{data.Length:N0}").Append(' ').Append(_bytes.Text).AppendLine(":")
            .AppendLine();

        string hexData = ToHexDump(data, summary);

        internalFileViewer.SetText(hexData, openWithDifftool);
    }

    public Task ViewGitItemAsync(FileStatusItem item,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
    {
        return ViewGitItemAsync(item.Item, item.SecondRevision.ObjectId, item, line, openWithDifftool, cancellationToken);
    }

    public Task ViewGitItemAsync(GitItemStatus file,
        ObjectId objectId,
        int? line = null,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
    {
        return ViewGitItemAsync(file, objectId, item: null, line, openWithDifftool, cancellationToken);
    }

    /// <summary>
    /// View the git item with the TreeId.
    /// </summary>
    /// <param name="file">GitItem file, with TreeId.</param>
    /// <param name="objectId">Revision to present. Can be the zero <see cref="ObjectId"/> if file.TreeId is set.</param>
    /// <param name="item">Metadata for line patching and presentation.</param>
    /// <param name="line">The line to display.</param>
    /// <param name="openWithDifftool">difftool command</param>
    /// <returns>Task to view the item</returns>
    private Task ViewGitItemAsync(GitItemStatus file,
        ObjectId objectId,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
    {
        // set fields possibly not set from git-diff (etc); treeGuid and IsSubmodule.
        // (git-status does not report submodule, IsSubmodule is not set if not TreeId is)
        // treeId (blobId) is only recalculated if required.
        ObjectId blobId = GetUpdateTreeId(file, objectId, cancellationToken);

        return blobId.IsZero
            ? ViewFileAsync(file.Name, file.IsSubmodule, item, line, openWithDifftool, cancellationToken)
            : ViewItemAsync(
                file.Name,
                file.IsSubmodule,
                getImage: () => ThreadHelper.JoinableTaskFactory.Run(GetImageAsync),
                getFileText: GetFileText,
                getSubmoduleText: () => SubmoduleResources.GetSubmoduleText(Module, file.Name.TrimEnd('/'), blobId.ToString()),
                item: item,
                line: line,
                openWithDifftool: openWithDifftool,
                cancellationToken: cancellationToken);

        string GetFileText()
        {
            FilePreamble = [];
            return Module.GetFileText(blobId, Encoding, StripAnsiEscapeCodes(file.Name)) ?? "";
        }

        async Task<Image?> GetImageAsync()
        {
            try
            {
                using MemoryStream? stream = await Module.GetFileStreamAsync(blobId.ToString(), cancellationToken);
                if (stream is not null)
                {
                    return CreateImage(file.Name, stream);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }

            return null;
        }
    }

    /// <summary>
    /// Get contents in the file system async if not too big, otherwise ask user.
    /// </summary>
    /// <param name="fileName">The file/submodule path.</param>
    /// <param name="isSubmodule">If submodule.</param>
    /// <param name="item">Metadata for line patching and presentation.</param>
    /// <param name="line">The line to display.</param>
    /// <param name="openWithDifftool">Diff action.</param>
    /// <returns>Task.</returns>
    public Task ViewFileAsync(string fileName,
        bool isSubmodule = false,
        FileStatusItem? item = null,
        int? line = null,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? fullPath = _fullPathResolver.Resolve(fileName);
        Validates.NotNull(fullPath);
        DebugHelpers.Assert(Path.IsPathFullyQualified(fullPath), "Path must be resolved and fully qualified");

        // Do not evaluate GetUpdateTreeId() to get isSubmodule if not set.
        // For ViewGitItemAsync() this is already attempted, for other calls (where item is null)
        // a file should be provided
        // Especially, if GE is invoked as git-config core.editor when rebasing,
        // another Git command must not be called (will fail the rebase).
        if (!isSubmodule
            && (item is null || item.Item.TreeId.IsZero)
            && (fileName.EndsWith('/') || Directory.Exists(fullPath)))
        {
            if (!GitModule.IsValidGitWorkingDir(fullPath))
            {
                return ViewTextAsync(fileName, "Directory: " + fileName, cancellationToken: cancellationToken);
            }

            isSubmodule = true;
        }

        if (!isSubmodule && !File.Exists(fullPath))
        {
            return ViewTextAsync(fileName, $"File {fullPath} does not exist", cancellationToken: cancellationToken);
        }

        return ShowOrDeferAsync(
            fullPath,
            () => ViewItemAsync(
                fileName,
                isSubmodule,
                getImage: GetImage,
                getFileText: GetFileText,
                getSubmoduleText: () => SubmoduleResources.GetSubmoduleText(Module, fileName.TrimEnd('/'), ""),
                item: item,
                line: line,
                openWithDifftool,
                cancellationToken: cancellationToken));

        Image? GetImage()
        {
            try
            {
                using FileStream stream = File.OpenRead(fullPath);
                return CreateImage(fileName, stream);
            }
            catch
            {
                return null;
            }
        }

        string GetFileText()
        {
            string content = ReadFileText(fullPath, Encoding, out byte[] preamble);
            FilePreamble = preamble;
            return content;
        }
    }

    /// <summary>
    ///  Gets the text that <see cref="ViewGitItemAsync(FileStatusItem, int?, Action?, CancellationToken)"/> shows for <paramref name="file"/>, without showing it.
    /// </summary>
    /// <param name="file">The file, with or without its TreeId.</param>
    /// <param name="objectId">The revision of the file.</param>
    /// <param name="cancellationToken">The token to cancel the Git commands.</param>
    /// <returns>
    ///  The text, <see cref="string.Empty"/> if no text is shown (an image, or a file too large to be shown at once),
    ///  or <see langword="null"/> if the text is known only once shown (a submodule, a directory, a binary or unreadable file).
    /// </returns>
    internal async Task<string?> GetGitItemTextAsync(GitItemStatus file, ObjectId objectId, CancellationToken cancellationToken)
    {
        Encoding? encoding = Encoding;
        await TaskScheduler.Default;

        ObjectId blobId = GetUpdateTreeId(file, objectId, cancellationToken);
        if (file.IsSubmodule)
        {
            return null;
        }

        // An image is shown as a picture, which has no text to find.
        if (FileHelper.IsImage(file.Name))
        {
            return "";
        }

        long maxLength = GetMaxShownLength();
        string text;
        if (blobId.IsZero)
        {
            string? fullPath = _fullPathResolver.Resolve(file.Name);
            if (fullPath is null || !File.Exists(fullPath))
            {
                return null;
            }

            try
            {
                if (new FileInfo(fullPath).Length > maxLength)
                {
                    return "";
                }

                text = ReadFileText(fullPath, encoding, out _);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Showing the file reports the error.
                return null;
            }
        }
        else
        {
            text = Module.GetFileText(blobId, encoding, StripAnsiEscapeCodes(file.Name)) ?? "";
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (text.Length > maxLength)
        {
            return "";
        }

        // A binary file is shown as a hex dump, not as its text.
        return FileHelper.IsBinaryFileAccordingToContent(text) ? null : text;
    }

    /// <summary>
    ///  Gets the length above which a text is not shown before the user asks for it.
    /// </summary>
    private static long GetMaxShownLength()
    {
        // 0 means the file size limit is disabled
        int maxMb = AppSettings.MaxDiffFileSizeMb;
        return maxMb == 0 ? long.MaxValue : maxMb * 1024 * 1024;
    }

    private static string ReadFileText(string fullPath, Encoding? encoding, out byte[] preamble)
    {
        using FileStream stream = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = FileReader.OpenStream(stream, encoding);
        string content = reader.ReadToEnd();
        preamble = reader.CurrentEncoding.GetPreamble();
        return content;
    }

    /// <summary>
    ///  Tells whether to strip the escape sequences from the text of a blob.
    /// </summary>
    /// <remarks>
    ///  The escape sequences of a diff or patch file are kept, as they may be stored in the diff.
    ///  The view mode is not set yet, a similar check is done there.
    /// </remarks>
    private static bool StripAnsiEscapeCodes(string? fileName)
        => string.IsNullOrEmpty(fileName)
            || (!fileName.EndsWith(".diff", StringComparison.OrdinalIgnoreCase)
                && !fileName.EndsWith(".patch", StringComparison.OrdinalIgnoreCase));

    public Task ClearAsync() => ViewTextAsync("", "");

    public void Clear()
    {
        ThreadHelper.JoinableTaskFactory.Run(ClearAsync);
    }

    /// <summary>
    /// If the file viewer contents support line patches.
    /// </summary>
    public bool SupportLinePatching { get; private set; }

    /// <summary>
    /// Configuration to require that the form using the viewer reloads contents before allowing next line patch
    /// by clearing <see cref="AllowLinePatching" />
    /// Used for index/worktree where line patches modifies the diff.
    /// </summary>
    public bool LinePatchingBlocksUntilReload { private get; set; }

    /// <summary>
    /// Current state for line patching allowed for worktree/index
    /// Cleared when the file is reloaded.
    /// </summary>
    private bool AllowLinePatching { get; set; }

    public void SetFileLoader(ShowNextFileFnc fileLoader)
    {
        internalFileViewer.SetFileLoader(fileLoader);
    }

    public void CherryPickAllChanges()
    {
        if (!SupportLinePatching)
        {
            // Hotkey executed when menu is disabled
            return;
        }

        ApplySelectedLines(allFile: true, reverse: false);
    }

    // Protected

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UICommandsSourceSet -= OnUICommandsSourceSet;
            _async.Dispose();
            components?.Dispose();

            if (TryGetUICommandsDirect(out IGitUICommands? uiCommands))
            {
                uiCommands.PostSettings -= UICommands_PostSettings;
            }
        }

        base.Dispose(disposing);
    }

    protected override void DisposeUICommandsSource()
    {
        UICommandsSource.UICommandsChanged -= OnUICommandsChanged;
        base.DisposeUICommandsSource();
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();

        ReloadHotkeys();

        Font = AppSettings.FixedWidthFont;

        string[] encodings = [.. AppSettings.AvailableEncodings.Values.Select(e => e.EncodingName)];
        encodingToolStripComboBox.Items.AddRange(encodings);
        encodingToolStripComboBox.ResizeDropDownWidth(minWidth: 50, maxWidth: 250);
    }

    // Private methods

    private Task ViewPrivateAsync(FileStatusItem? item,
        string? fileName,
        string text,
        int? line,
        Action? openWithDifftool,
        ViewMode viewMode,
        bool useGitColoring = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ShowOrDeferAsync(
            text.Length,
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ResetView(viewMode, fileName, item: item, text: text);
                bool positionSet = internalFileViewer.SetText(text, openWithDifftool, _viewMode, useGitColoring, contentIdentification: fileName);
                if (line is not null)
                {
                    GoToLine(line.Value);
                }
                else if (!positionSet)
                {
                    internalFileViewer.GoToFirstChange(NumberOfContextLines);
                }

                TextLoaded?.Invoke(this, null!);
                return Task.CompletedTask;
            });
    }

    private StagedStatus ViewItemStagedStatus()
    {
        StagedStatus stagedStatus = _viewItem?.Item?.Staged ?? StagedStatus.Unknown;
        if (stagedStatus == StagedStatus.Unknown)
        {
            stagedStatus = GitModule.GetStagedStatus(_viewItem?.FirstRevision?.ObjectId ?? default,
                _viewItem?.SecondRevision?.ObjectId ?? default,
                _viewItem?.SecondRevision?.FirstParentId ?? default);
            if (_viewItem?.Item is not null)
            {
                _viewItem.Item.Staged = stagedStatus;
            }
        }

        return stagedStatus;
    }

    private void SetVisibilityDiffContextMenu(ViewMode viewMode)
    {
        // stage and reset has different implementation depending on the viewItem
        // For the user it looks the same and they expect the same menu item (and hotkey)
        bool isIndex = ViewItemStagedStatus() == StagedStatus.Index;
        stageSelectedLinesToolStripMenuItem.Visible = SupportLinePatching && !isIndex;
        bool supportLinePatchingWithIndex = SupportLinePatching && isIndex;
        unstageSelectedLinesToolStripMenuItem.Visible = supportLinePatchingWithIndex;
        stageHunkToolStripMenuItem.Visible = SupportLinePatching && !isIndex;
        unstageHunkToolStripMenuItem.Visible = supportLinePatchingWithIndex;
        resetSelectedLinesToolStripMenuItem.Visible = SupportLinePatching;
        resetHunkToolStripMenuItem.Visible = SupportLinePatching;

        // RangeDiff patch is undefined, could be new/old commit or to parents
        bool isCopyPatch = viewMode.IsNormalDiffView() && AppSettings.DiffDisplayAppearance.Value == DiffDisplayAppearance.Patch;
        copyPatchToolStripMenuItem.Visible = isCopyPatch;
        copyNewVersionToolStripMenuItem.Visible = isCopyPatch;
        copyOldVersionToolStripMenuItem.Visible = isCopyPatch;

        bool diffCanBeModified = viewMode.IsDiffView() && viewMode is not (ViewMode.FixedDiff or ViewMode.Difftastic);
        ignoreWhitespaceAtEolToolStripMenuItem.Visible = diffCanBeModified || viewMode is ViewMode.Difftastic;
        ignoreWhitespaceChangesToolStripMenuItem.Visible = diffCanBeModified;
        ignoreAllWhitespaceChangesToolStripMenuItem.Visible = diffCanBeModified;

        bool isPartialTextView = viewMode.IsPartialTextView();
        bool isPartialFlexibleView = isPartialTextView && viewMode is not ViewMode.FixedDiff;
        increaseNumberOfLinesToolStripMenuItem.Visible = isPartialFlexibleView;
        decreaseNumberOfLinesToolStripMenuItem.Visible = isPartialFlexibleView;
        showEntireFileToolStripMenuItem.Visible = isPartialFlexibleView;
        showSyntaxHighlightingToolStripMenuItem.Visible = isPartialFlexibleView;

        bool isDiffAppearanceVisible = viewMode is ViewMode.Diff or ViewMode.Difftastic;
        diffAppearanceToolStripMenuItem.Visible = isDiffAppearanceVisible;

        showGitWordColoringToolStripMenuItem.Enabled = isDiffAppearanceVisible;
        showGitWordColoringToolStripMenuItem.Checked = AppSettings.DiffDisplayAppearance.Value == DiffDisplayAppearance.GitWordDiff;
        showDifftasticToolStripMenuItem.Checked = AppSettings.DiffDisplayAppearance.Value == DiffDisplayAppearance.Difftastic;
        showPatchToolStripMenuItem.Checked = !(showGitWordColoringToolStripMenuItem.Checked || showDifftasticToolStripMenuItem.Checked);
        SetDifftasticEnabled();

        toolStripSeparator2.Visible = isPartialTextView;
        treatAllFilesAsTextToolStripMenuItem.Visible = isPartialTextView;

        // toolbar
        bool hasNextPreviousButton = isPartialTextView;
        nextChangeButton.Visible = hasNextPreviousButton;
        previousChangeButton.Visible = hasNextPreviousButton;
        toolStripSeparator3.Visible = hasNextPreviousButton;

        increaseNumberOfLines.Visible = isPartialFlexibleView;
        decreaseNumberOfLines.Visible = isPartialFlexibleView;
        toolStripSeparator4.Visible = isPartialFlexibleView;
        showEntireFileButton.Visible = isPartialFlexibleView;
        showSyntaxHighlighting.Visible = isPartialTextView;

        ignoreWhitespaceAtEol.Visible = diffCanBeModified || viewMode is ViewMode.Difftastic;
        ignoreWhiteSpaces.Visible = diffCanBeModified;
        ignoreAllWhitespaces.Visible = diffCanBeModified;

        return;

        void SetDifftasticEnabled()
        {
            if (!isDiffAppearanceVisible)
            {
                showDifftasticToolStripMenuItem.Enabled = false;
                return;
            }

            if (IsDifftasticEnabled.IsValueCreated)
            {
                showDifftasticToolStripMenuItem.Enabled = IsDifftasticEnabled.Value;
                return;
            }

            ThreadHelper.FileAndForget(async () =>
            {
                bool enabled = IsDifftasticEnabled.Value;

                await this.SwitchToMainThreadAsync();
                showDifftasticToolStripMenuItem.Enabled = enabled;
            });
        }
    }

    private void OnExtraDiffArgumentsChanged()
    {
        ExtraDiffArgumentsChanged?.Invoke(this, EventArgs.Empty);
    }

    private Task ShowOrDeferAsync(string fullPath, Func<Task> showFunc)
    {
        return ShowOrDeferAsync(GetFileLength(), showFunc);

        long GetFileLength()
        {
            try
            {
                DebugHelpers.Assert(Path.IsPathFullyQualified(fullPath), "Path must be resolved and fully qualified");
                if (File.Exists(fullPath))
                {
                    return new FileInfo(fullPath).Length;
                }
            }
            catch (Exception ex)
            {
                MessageBoxes.Show(this, $"{ex.Message}{Environment.NewLine}{fullPath}", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            // If the file does not exist, it doesn't matter what size we
            // return as nothing will be shown anyway.
            return 0;
        }
    }

    private async Task ShowOrDeferAsync(long contentLength, Func<Task> showFunc)
    {
        if (contentLength > GetMaxShownLength())
        {
            await ClearAsync();
            Refresh();
            _NO_TRANSLATE_lblShowPreview.Text = string.Format(_largeFileSizeWarning.Text, contentLength / (1024d * 1024));
            _NO_TRANSLATE_lblShowPreview.Show();
            _deferShowFunc = showFunc;
            return;
        }
        else
        {
            _NO_TRANSLATE_lblShowPreview.Hide();
            _deferShowFunc = null;
            await showFunc();
            return;
        }
    }

    private static Image CreateImage(string fileName, Stream stream)
    {
        if (IsIcon())
        {
            using Icon icon = new(stream);
            return icon.ToBitmap();
        }

        try
        {
            return new Bitmap(stream);
        }
        catch (ArgumentException)
        {
            stream.Position = 0;

            // Use WIC as fallback for formats GDI+ doesn't support (e.g. WebP).
            try
            {
                return CreateImageFromWic();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"The display of image '{fileName}' might require the Windows WIC WebP codec.\n{ex.Message}");
                throw;
            }
        }

        bool IsIcon()
        {
            return fileName.EndsWith(".ico", StringComparison.CurrentCultureIgnoreCase);
        }

        Bitmap CreateImageFromWic()
        {
            BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

            using MemoryStream pngStream = new();
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(decoder.Frames[0]);
            encoder.Save(pngStream);

            using Bitmap pngBitmap = new(pngStream);

            // Copy the bitmap, so we can dispose the MemoryStream (Bitmap(Stream) requires that it stays open).
            return new Bitmap(pngBitmap);
        }
    }

    private void OnIgnoreWhitespaceChanged()
    {
        switch (IgnoreWhitespace)
        {
            case IgnoreWhitespaceKind.None:
                ignoreWhitespaceAtEol.Checked = false;
                ignoreWhitespaceAtEolToolStripMenuItem.Checked = ignoreWhitespaceAtEol.Checked;
                ignoreWhiteSpaces.Checked = false;
                ignoreWhitespaceChangesToolStripMenuItem.Checked = ignoreWhiteSpaces.Checked;
                ignoreAllWhitespaces.Checked = false;
                ignoreAllWhitespaceChangesToolStripMenuItem.Checked = ignoreAllWhitespaces.Checked;
                break;
            case IgnoreWhitespaceKind.Eol:
                ignoreWhitespaceAtEol.Checked = true;
                ignoreWhitespaceAtEolToolStripMenuItem.Checked = ignoreWhitespaceAtEol.Checked;
                ignoreWhiteSpaces.Checked = false;
                ignoreWhitespaceChangesToolStripMenuItem.Checked = ignoreWhiteSpaces.Checked;
                ignoreAllWhitespaces.Checked = false;
                ignoreAllWhitespaceChangesToolStripMenuItem.Checked = ignoreAllWhitespaces.Checked;
                break;
            case IgnoreWhitespaceKind.Change:
                ignoreWhitespaceAtEol.Checked = true;
                ignoreWhitespaceAtEolToolStripMenuItem.Checked = ignoreWhitespaceAtEol.Checked;
                ignoreWhiteSpaces.Checked = true;
                ignoreWhitespaceChangesToolStripMenuItem.Checked = ignoreWhiteSpaces.Checked;
                ignoreAllWhitespaces.Checked = false;
                ignoreAllWhitespaceChangesToolStripMenuItem.Checked = ignoreAllWhitespaces.Checked;
                break;
            case IgnoreWhitespaceKind.AllSpace:
                ignoreWhitespaceAtEol.Checked = true;
                ignoreWhitespaceAtEolToolStripMenuItem.Checked = ignoreWhitespaceAtEol.Checked;
                ignoreWhiteSpaces.Checked = true;
                ignoreWhitespaceChangesToolStripMenuItem.Checked = ignoreWhiteSpaces.Checked;
                ignoreAllWhitespaces.Checked = true;
                ignoreAllWhitespaceChangesToolStripMenuItem.Checked = ignoreAllWhitespaces.Checked;
                break;
            default:
                throw new NotSupportedException("Unsupported value for IgnoreWhitespaceKind: " + IgnoreWhitespace);
        }

        AppSettings.IgnoreWhitespaceKind.Value = IgnoreWhitespace;
    }

    /// <summary>
    /// Reset internal status for the new file.
    /// </summary>
    /// <param name="viewMode">Requested mode to view.</param>
    /// <param name="fileName">Filename to present, for highlighting etc.</param>
    /// <param name="item">Metadata for linepatching.</param>
    /// <param name="text">Metadata for linepatching.</param>
    private void ResetView(ViewMode viewMode, string? fileName, FileStatusItem? item = null, string? text = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _viewMode = viewMode;
        _viewItem = item;
        if (_viewMode == ViewMode.Text
            && !string.IsNullOrEmpty(fileName)
            && (fileName.EndsWith(".diff", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".patch", StringComparison.OrdinalIgnoreCase)))
        {
            // Override the set view mode
            _viewMode = ViewMode.FixedDiff;
        }

        SupportLinePatching =

            // Diffs, currently requires that the file to update exists.
            // Combined diffs (merge commits, "@@@" headers) are display-only and cannot be applied.
            ((_viewMode.IsNormalDiffView() && _viewMode != ViewMode.CombinedDiff && (text?.Contains("@@") ?? false)
                    && AppSettings.DiffDisplayAppearance != DiffDisplayAppearance.GitWordDiff
                    && File.Exists(_fullPathResolver.Resolve(fileName)))

                // Added files, i.e. new or copied ones: patching only applies for an artificial
                // revision, or if the file does not exist
                || (item?.Item.IsAdded is true
                    && ((item.Item.Staged is StagedStatus.WorkTree or StagedStatus.Index)
                        || !File.Exists(_fullPathResolver.Resolve(fileName)))))

            // No patching allowed if no worktree
            && !Module.IsBareRepository();

        SetVisibilityDiffContextMenu(_viewMode);
        ClearImage();
        PictureBox.Visible = _viewMode == ViewMode.Image;
        internalFileViewer.Visible = _viewMode != ViewMode.Image;

        if (((ShowSyntaxHighlightingInDiff && _viewMode.IsPartialTextView()) || _viewMode == ViewMode.Text) && fileName is not null)
        {
            internalFileViewer.SetHighlightingForFile(fileName);
        }
        else
        {
            internalFileViewer.SetHighlighting("");
        }

        return;

        void ClearImage()
        {
            PictureBox.ImageLocation = "";

            if (PictureBox.Image is null)
            {
                return;
            }

            PictureBox.Image.Dispose();
            PictureBox.Image = null;
        }
    }

    private Task ViewItemAsync(string fileName,
        bool isSubmodule,
        Func<Image?> getImage,
        Func<string> getFileText,
        Func<string> getSubmoduleText,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FilePreamble = null;

        if (isSubmodule)
        {
            return _async.LoadAsync(
                getSubmoduleText,
                text => ThreadHelper.JoinableTaskFactory.Run(() => ViewTextAsync(fileName, text, item, line: null, openWithDifftool, cancellationToken: cancellationToken)));
        }
        else if (FileHelper.IsImage(fileName))
        {
            return _async.LoadAsync(getImage,
                        image =>
                        {
                            if (image is null)
                            {
                                ResetView(ViewMode.Text, fileName, item);
                                string text = getFileText();
                                DisplayAsHexDump(_cannotViewImage.Text, fileName, text, openWithDifftool);
                                return;
                            }

                            if (image.FrameDimensionsList.Length > 0)
                            {
                                FrameDimension frameDimension = new(image.FrameDimensionsList[0]);
                                if (image.GetFrameCount(frameDimension) > 1)
                                {
                                    image.SelectActiveFrame(frameDimension, 0);
                                    Bitmap firstFrame = new(image);
                                    image.Dispose();
                                    image = firstFrame;
                                }
                            }

                            ResetView(ViewMode.Image, fileName, item);
                            Size size = DpiUtil.Scale(image.Size);
                            if (size.Height > PictureBox.Size.Height || size.Width > PictureBox.Size.Width)
                            {
                                PictureBox.SizeMode = PictureBoxSizeMode.Zoom;
                            }
                            else
                            {
                                PictureBox.SizeMode = PictureBoxSizeMode.CenterImage;
                            }

                            PictureBox.Image = DpiUtil.Scale(image);
                            internalFileViewer.SetText("", openWithDifftool);
                        });
        }
        else
        {
            return _async.LoadAsync(
                getFileText,
                text => ThreadHelper.JoinableTaskFactory.Run(() => ViewTextAsync(fileName, text, item, line, openWithDifftool, checkGitAttributes: true, cancellationToken: cancellationToken)));
        }
    }

    private static string ToHexDump(string text, StringBuilder str, int columnWidth = 8, int columnCount = 2)
    {
        if (text.Length == 0)
        {
            return "";
        }

        // Do not freeze GE when selecting large binary files
        // Show only the header of the binary file to indicate contents and files incorrectly handled
        // Use a dedicated editor to view the complete file
        int limit = Math.Min(text.Length, columnWidth * columnCount * 256);
        int i = 0;

        while (i < limit)
        {
            int baseIndex = i;

            if (i != 0)
            {
                str.AppendLine();
            }

            // OFFSET
            str.Append($"{baseIndex:X4}   ");

            // BYTES
            for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
            {
                // space between columns
                if (columnIndex != 0)
                {
                    str.Append("  ");
                }

                for (int j = 0; j < columnWidth; j++)
                {
                    if (j != 0)
                    {
                        str.Append(' ');
                    }

                    str.Append(i < text.Length
                        ? ((byte)text[i]).ToString("X2")
                        : "  ");
                    i++;
                }
            }

            str.Append("   ");

            // ASCII
            i = baseIndex;
            for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
            {
                // space between columns
                if (columnIndex != 0)
                {
                    str.Append(' ');
                }

                for (int j = 0; j < columnWidth; j++)
                {
                    if (i < text.Length)
                    {
                        char c = text[i];
                        str.Append(char.IsControl(c) ? '.' : c);
                    }
                    else
                    {
                        str.Append(' ');
                    }

                    i++;
                }
            }
        }

        if (text.Length > limit)
        {
            str.AppendLine();
            str.Append("[Truncated]");
        }

        return str.ToString();
    }

    private void SetStateOfContextLinesButtons()
    {
        increaseNumberOfLines.Enabled = !ShowEntireFile;
        decreaseNumberOfLines.Enabled = !ShowEntireFile;
        increaseNumberOfLinesToolStripMenuItem.Enabled = !ShowEntireFile;
        decreaseNumberOfLinesToolStripMenuItem.Enabled = !ShowEntireFile;
    }

    private void ToggleNonPrintingChars(bool show)
    {
        internalFileViewer.EolMarkerStyle = show
            ? AppSettings.ShowEolMarkerAsGlyph
                ? ICSharpCode.TextEditor.Document.EolMarkerStyle.Glyph
                : ICSharpCode.TextEditor.Document.EolMarkerStyle.Text
            : ICSharpCode.TextEditor.Document.EolMarkerStyle.None;
        internalFileViewer.ShowSpaces = show;
        internalFileViewer.ShowTabs = show;
    }

    // Event handlers

    private void OnUICommandsChanged(object? sender, GitUICommandsChangedEventArgs? e)
    {
        if (e?.OldCommands is not null)
        {
            e.OldCommands.PostSettings -= UICommands_PostSettings;
        }

        IGitUICommandsSource? commandSource = sender as IGitUICommandsSource;
        if (commandSource?.UICommands is not null)
        {
            commandSource.UICommands.PostSettings += UICommands_PostSettings;
            UICommands_PostSettings(commandSource.UICommands, null);
        }

        Encoding = null;
    }

    private void UICommands_PostSettings(object? sender, GitUIPostActionEventArgs? e)
    {
        internalFileViewer.InvokeAndForget(() => internalFileViewer.VRulerPosition = AppSettings.DiffVerticalRulerPosition);
    }

    private void IgnoreWhitespaceAtEolToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (IgnoreWhitespace == IgnoreWhitespaceKind.Eol)
        {
            IgnoreWhitespace = IgnoreWhitespaceKind.None;
        }
        else
        {
            IgnoreWhitespace = IgnoreWhitespaceKind.Eol;
        }

        OnIgnoreWhitespaceChanged();
        OnExtraDiffArgumentsChanged();
    }

    private void IgnoreWhitespaceChangesToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (IgnoreWhitespace == IgnoreWhitespaceKind.Change)
        {
            IgnoreWhitespace = IgnoreWhitespaceKind.None;
        }
        else
        {
            IgnoreWhitespace = IgnoreWhitespaceKind.Change;
        }

        OnIgnoreWhitespaceChanged();
        OnExtraDiffArgumentsChanged();
    }

    private void IncreaseNumberOfLinesToolStripMenuItemClick(object sender, EventArgs e)
    {
        NumberOfContextLines++;
        AppSettings.NumberOfContextLines = NumberOfContextLines;
        OnExtraDiffArgumentsChanged();
    }

    private void DecreaseNumberOfLinesToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (NumberOfContextLines > 0)
        {
            NumberOfContextLines--;
        }
        else
        {
            NumberOfContextLines = 0;
        }

        AppSettings.NumberOfContextLines = NumberOfContextLines;
        OnExtraDiffArgumentsChanged();
    }

    private void ShowSyntaxHighlighting_Click(object sender, EventArgs e)
    {
        ShowSyntaxHighlightingInDiff = !ShowSyntaxHighlightingInDiff;
        showSyntaxHighlighting.Checked = ShowSyntaxHighlightingInDiff;
        showSyntaxHighlightingToolStripMenuItem.Checked = ShowSyntaxHighlightingInDiff;
        AppSettings.ShowSyntaxHighlightingInDiff.Value = ShowSyntaxHighlightingInDiff;
        OnExtraDiffArgumentsChanged();
    }

    private void ShowEntireFileToolStripMenuItemClick(object sender, EventArgs e)
    {
        ShowEntireFile = !ShowEntireFile;
        showEntireFileButton.Checked = ShowEntireFile;
        showEntireFileToolStripMenuItem.Checked = ShowEntireFile;
        SetStateOfContextLinesButtons();
        AppSettings.ShowEntireFile.Value = ShowEntireFile;
        OnExtraDiffArgumentsChanged();
    }

    private void ResetPatchAppearanceToolStripMenuItemClick(object sender, EventArgs e)
    {
        // The other settings toggle, this just resets the appearance
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        OnExtraDiffArgumentsChanged();
    }

    private void ToggleGitWordColoringToolStripMenuItemClick(object sender, EventArgs e)
    {
        AppSettings.DiffDisplayAppearance.Value = !showGitWordColoringToolStripMenuItem.Checked ? DiffDisplayAppearance.GitWordDiff : DiffDisplayAppearance.Patch;
        OnExtraDiffArgumentsChanged();
    }

    private void ToggleDifftasticToolStripMenuItemClick(object sender, EventArgs e)
    {
        AppSettings.DiffDisplayAppearance.Value = !showDifftasticToolStripMenuItem.Checked ? DiffDisplayAppearance.Difftastic : DiffDisplayAppearance.Patch;
        OnExtraDiffArgumentsChanged();
    }

    private void _continuousScrollEventManager_BottomScrollReached(object? sender, EventArgs e)
        => BottomScrollReached?.Invoke(sender, e);

    private void _continuousScrollEventManager_TopScrollReached(object? sender, EventArgs e)
        => TopScrollReached?.Invoke(sender, e);

    private void llShowPreview_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
        _NO_TRANSLATE_lblShowPreview.Hide();
        ThreadHelper.JoinableTaskFactory.Run(() => _deferShowFunc?.Invoke() ?? Task.CompletedTask);
    }

    private void PictureBox_MouseWheel(object? sender, MouseEventArgs e)
    {
        bool isScrollingTowardTop = e.Delta > 0;
        bool isScrollingTowardBottom = e.Delta < 0;

        if (isScrollingTowardTop)
        {
            _continuousScrollEventManager.RaiseTopScrollReached(sender!, e);
        }

        if (isScrollingTowardBottom)
        {
            _continuousScrollEventManager.RaiseBottomScrollReached(sender!, e);
        }
    }

    private void OnUICommandsSourceSet(object? sender, GitUICommandsSourceEventArgs e)
    {
        UICommandsSource.UICommandsChanged += OnUICommandsChanged;
        OnUICommandsChanged(UICommandsSource, null);
    }

    private void TreatAllFilesAsTextToolStripMenuItemClick(object sender, EventArgs e)
    {
        treatAllFilesAsTextToolStripMenuItem.Checked = !treatAllFilesAsTextToolStripMenuItem.Checked;
        TreatAllFilesAsText = treatAllFilesAsTextToolStripMenuItem.Checked;
        OnExtraDiffArgumentsChanged();
    }

    private void settingsButton_Click(object sender, EventArgs e)
    {
        UICommands.StartSettingsDialog(ParentForm, DiffViewerSettingsPage.GetPageReference());
    }

    private void IgnoreAllWhitespaceChangesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (IgnoreWhitespace == IgnoreWhitespaceKind.AllSpace)
        {
            IgnoreWhitespace = IgnoreWhitespaceKind.None;
        }
        else
        {
            IgnoreWhitespace = IgnoreWhitespaceKind.AllSpace;
        }

        OnIgnoreWhitespaceChanged();
        OnExtraDiffArgumentsChanged();
    }

    private void stageSelectedLinesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        StageSelectedLines();
    }

    private void unstageSelectedLinesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        UnstageSelectedLines();
    }

    private void stageHunkToolStripMenuItem_Click(object sender, EventArgs e)
    {
        StageHunk();
    }

    private void unstageHunkToolStripMenuItem_Click(object sender, EventArgs e)
    {
        UnstageHunk();
    }

    private void resetHunkToolStripMenuItem_Click(object sender, EventArgs e)
    {
        ResetHunk();
    }

    private void resetSelectedLinesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        ResetSelectedLines();
    }

    /// <summary>
    /// Update the current blob id for the GitItemStatus.
    /// TreeId is immutable for normal commits, must always be updated before use for Index.
    /// TreeId is irrelevant for worktree (if dirty), but this sets IsSubmodule
    /// (treeId is not updated if set already).
    /// TODO: add to GitModule, similar to GetFileBlobHash
    /// </summary>
    /// <param fileName="file">The GitStatusItem to update.</param>
    /// <param fileName="commitId">The commit to use..</param>
    /// <param fileName="cancellationToken">The cancellation token.</param>
    /// <returns>the current TreeId (normally blob id, could be commit id) to be used.
    /// For worktree null is always returned also if there is a treeid (that really applies to the index)</returns>
    public ObjectId GetUpdateTreeId(GitItemStatus file,
        ObjectId commitId,
        CancellationToken cancellationToken = default)
    {
        if (!file.TreeId.IsZero && !commitId.IsArtificial)
        {
            // current value is immutable (and IsSubmodule should have been set)
            return file.TreeId;
        }

        if (commitId == ObjectId.WorkTreeId && (!file.TreeId.IsZero || file.IsSubmodule))
        {
            // treeId already calculated, no point in doing it again.
            // (if treeId is set, it means that IsSubmodule is set).
            return default;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using IEnumerator<IObjectGitItem> enumerator = Module.GetTree(commitId, full: true, file.Name, cancellationToken).GetEnumerator();
        if (!enumerator.MoveNext())
        {
            // file not found in tree
            return default;
        }

        IObjectGitItem gitItem = enumerator.Current;
        if (enumerator.MoveNext())
        {
            // more than one item found
            return default;
        }

        file.IsSubmodule = gitItem.ObjectType == GitObjectType.Commit;
        file.TreeId = gitItem.ObjectId;
        return commitId == ObjectId.WorkTreeId ? default : file.TreeId;
    }

    /// <summary>
    /// Use implementation matching the current viewItem.
    /// </summary>
    private bool StageSelectedLines()
    {
        if (!SupportLinePatching)
        {
            // Hotkey executed when menu is disabled
            return false;
        }

        if (ViewItemStagedStatus() == StagedStatus.WorkTree)
        {
            StageSelectedLines(stage: true);
            return true;
        }

        ApplySelectedLines(allFile: false, reverse: false);
        return true;
    }

    private bool UnstageSelectedLines()
    {
        if (!SupportLinePatching || ViewItemStagedStatus() != StagedStatus.Index)
        {
            // Hotkey executed when menu is disabled
            return false;
        }

        StageSelectedLines(stage: false);
        return true;
    }

    private bool StageHunk()
    {
        StagedStatus stagedStatus = ViewItemStagedStatus();
        if (!SupportLinePatching || stagedStatus == StagedStatus.Index)
        {
            // Hotkey executed when menu is disabled
            return false;
        }

        if (stagedStatus == StagedStatus.WorkTree)
        {
            StageSelectedLines(stage: true, hunk: true);
            return true;
        }

        // Commits and stashes: apply the hunk to the index and worktree, like "Stage selected lines"
        ApplySelectedLines(allFile: false, reverse: false, hunk: true);
        return true;
    }

    private bool UnstageHunk()
    {
        if (!SupportLinePatching || ViewItemStagedStatus() != StagedStatus.Index)
        {
            // Hotkey executed when menu is disabled
            return false;
        }

        StageSelectedLines(stage: false, hunk: true);
        return true;
    }

    private bool ResetSelectedLines()
    {
        if (!SupportLinePatching)
        {
            // Hotkey executed when menu is disabled
            return false;
        }

        if (ViewItemStagedStatus() is StagedStatus.WorkTree or StagedStatus.Index)
        {
            ResetNoncommittedSelectedLines();
            return true;
        }

        ApplySelectedLines(allFile: false, reverse: true);
        return true;
    }

    private bool ResetHunk()
    {
        if (!SupportLinePatching)
        {
            // Hotkey executed when menu is disabled
            return false;
        }

        if (ViewItemStagedStatus() is StagedStatus.WorkTree or StagedStatus.Index)
        {
            ResetNoncommittedSelectedLines(hunk: true);
            return true;
        }

        ApplySelectedLines(allFile: false, reverse: true, hunk: true);
        return true;
    }

    /// <summary>
    /// Stage lines in WorkTree or Unstage lines in Index.
    /// </summary>
    /// <param fileName="stage"><see langword="true"/> if current commit is worktree and the lines are to be staged, <see langword="false"/> otherwise.</param>
    /// <param fileName="hunk"><see langword="true"/> to (un)stage the whole hunk at the caret instead of the selected lines, like "Stage Hunk" in git gui.</param>
    public void StageSelectedLines(bool stage, bool hunk = false)
    {
        if (!AllowLinePatching || _viewItem is null)
        {
            // reload not completed
            return;
        }

        string text = GetText();
        if (GetPatchRange(text, hunk) is not (int selectionPosition, int selectionLength))
        {
            return;
        }

        byte[]? patch;
        if (_viewItem.Item.IsNew)
        {
            Validates.NotNull(FilePreamble);

            ObjectId itemBlobId = GetUpdateTreeId(_viewItem.Item, _viewItem.SecondRevision.ObjectId);
            patch = PatchManager.GetSelectedLinesAsNewPatch(
                Module,
                _viewItem.Item.Name,
                text,
                selectionPosition,
                selectionLength,
                Encoding,
                reset: false,
                FilePreamble,
                itemBlobId.ToString());
        }
        else
        {
            patch = PatchManager.GetSelectedLinesAsPatch(
                text,
                selectionPosition,
                selectionLength,
                isIndex: !stage,
                Encoding,
                reset: false,
                _viewItem.Item.IsNew,
                _viewItem.Item.IsRenamed);
        }

        if (patch?.Length is not > 0)
        {
            return;
        }

        GitArgumentBuilder args = new("apply")
        {
            "--cached",
            "--index",
            "--whitespace=nowarn",
            { !stage, "--reverse" }
        };

        ProcessApplyOutput(args, patch, patchUpdateDiff: true);
    }

    /// <summary>
    /// Gets the text range to patch: the selected lines, or the whole hunk at the caret.
    /// </summary>
    /// <returns>The range, or <see langword="null"/> if <paramref name="hunk"/> is set and the caret is not in a hunk.</returns>
    private (int Position, int Length)? GetPatchRange(string text, bool hunk)
    {
        if (!hunk)
        {
            return (GetSelectionPosition(), GetSelectionLength());
        }

        // A new file is shown as its content only, i.e. a single hunk.
        // Use the caret, not the selection start: the caret may be at either end of a selection.
        return _viewItem?.Item.IsNew is true
            ? (0, text.Length)
            : PatchManager.GetHunkRange(text, GetCaretPosition());
    }

    /// <summary>
    /// Reset lines in Index or Worktree.
    /// </summary>
    /// <param fileName="hunk"><see langword="true"/> to reset the whole hunk at the caret instead of the selected lines.</param>
    public void ResetNoncommittedSelectedLines(bool hunk = false)
    {
        if (!AllowLinePatching || _viewItem is null)
        {
            // reload not completed
            return;
        }

        string text = GetText();
        if (GetPatchRange(text, hunk) is not (int selectionPosition, int selectionLength))
        {
            return;
        }

        // Reset only on an explicit confirmation, so that cancelling declines the destructive action
        _NO_TRANSLATE_resetSelectedLinesConfirmationDialog.Text = hunk
            ? TranslatedStrings.ResetHunkConfirmation
            : TranslatedStrings.ResetSelectedLinesConfirmation;
        if (TaskDialog.ShowDialog(Handle, _NO_TRANSLATE_resetSelectedLinesConfirmationDialog) != TaskDialogButton.Yes)
        {
            return;
        }

        byte[]? patch;
        bool currentItemStaged = _viewItem.SecondRevision.ObjectId == ObjectId.IndexId;
        if (_viewItem.Item.IsNew)
        {
            Validates.NotNull(FilePreamble);

            ObjectId itemBlobId = GetUpdateTreeId(_viewItem.Item, _viewItem.SecondRevision.ObjectId);
            patch = PatchManager.GetSelectedLinesAsNewPatch(
                Module,
                _viewItem.Item.Name,
                text,
                selectionPosition,
                selectionLength,
                Encoding,
                reset: true,
                FilePreamble,
                itemBlobId.ToString());
        }
        else if (currentItemStaged)
        {
            patch = PatchManager.GetSelectedLinesAsPatch(
                text,
                selectionPosition,
                selectionLength,
                isIndex: true,
                Encoding,
                reset: true,
                _viewItem.Item.IsNew,
                _viewItem.Item.IsRenamed);
        }
        else
        {
            patch = PatchManager.GetResetWorkTreeLinesAsPatch(
                text,
                selectionPosition,
                selectionLength,
                Encoding);
        }

        if (patch?.Length is not > 0)
        {
            return;
        }

        GitArgumentBuilder args = new("apply")
        {
            "--whitespace=nowarn",
            { currentItemStaged, "--reverse --index" }
        };

        ProcessApplyOutput(args, patch, patchUpdateDiff: true);
    }

    /// <summary>
    /// Cherry-pick/revert patches (not worktree).
    /// </summary>
    /// <param name="reverse"><see langword="true"/> if patches is to be reversed; otherwise <see langword="false"/>.</param>.
    /// <param name="hunk"><see langword="true"/> to apply the whole hunk at the caret instead of the selected lines.</param>
    private void ApplySelectedLines(bool allFile, bool reverse, bool hunk = false)
    {
        if (!AllowLinePatching || _viewItem is null)
        {
            // reload not completed
            return;
        }

        DebugHelpers.Assert(_viewItem.SecondRevision.ObjectId != ObjectId.WorkTreeId, "ApplySelectedLines() not supported for worktree");

        string text = GetText();
        (int Position, int Length)? range = allFile ? (0, text.Length) : GetPatchRange(text, hunk);
        if (range is not (int selectionStart, int selectionLength) || (allFile && selectionLength == 0))
        {
            return;
        }

        byte[]? patch;

        if (_viewItem.Item.IsNew)
        {
            Validates.NotNull(FilePreamble);

            ObjectId itemBlobId = reverse ? GetUpdateTreeId(_viewItem.Item, _viewItem.SecondRevision.ObjectId) : default;
            patch = PatchManager.GetSelectedLinesAsNewPatch(
                Module,
                _viewItem.Item.Name,
                text,
                selectionStart,
                selectionLength,
                Encoding,
                reset: reverse,
                FilePreamble,
                itemBlobId.ToString());
        }
        else if (!reverse)
        {
            patch = PatchManager.GetSelectedLinesAsPatch(
                text,
                selectionStart,
                selectionLength,
                isIndex: false,
                Encoding,
                reset: false,
                _viewItem.Item.IsNew,
                _viewItem.Item.IsRenamed);
        }
        else
        {
            patch = PatchManager.GetResetWorkTreeLinesAsPatch(
                text,
                selectionStart,
                selectionLength,
                Encoding);
        }

        if (patch?.Length is not > 0)
        {
            return;
        }

        GitArgumentBuilder args = new("apply")
        {
            "--3way",
            "--index",
            "--whitespace=nowarn"
        };

        ProcessApplyOutput(args, patch);
    }

    private void ProcessApplyOutput(GitArgumentBuilder args, byte[] patch, bool patchUpdateDiff = false)
    {
        // TODO Cleanup the handling and separate AllOutput to StandardOutput/StandardError
        ExecutionResult result = Module.GitExecutable.Execute(args, inputWriter => inputWriter.BaseStream.Write(patch), throwOnErrorExit: false);
        string output = result.AllOutput.Trim();
        if (OperatingSystem.IsWindows())
        {
            // remove file mode warnings
            output = output.RemoveLines(FileModeWarningRegex.IsMatch);
        }

        if (!result.ExitedSuccessfully && (patchUpdateDiff || !MergeConflictHandler.HandleMergeConflicts(UICommands, this, false, false)))
        {
            MessageBoxes.Show(this, $"{output}\n\n{Encoding.GetString(patch)}", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        else if (!result.ExitedSuccessfully || output.StartsWith("error: ") || output.StartsWith("warning: "))
        {
            // git-apply may fail on first attempt but succeed in subsequent attempts
            // Trace such occurrences that may be interesting, some of these should maybe be presented to the user
            Trace.WriteLineIf(!string.IsNullOrWhiteSpace(output), $"Patch output: {result.ExitCode}:{output} for: git {args}");
        }
        else if (!string.IsNullOrWhiteSpace(output))
        {
            Debug.WriteLine($"Patch output: {result.ExitCode}:{output} for: git {args}");
        }

        if (patchUpdateDiff && LinePatchingBlocksUntilReload)
        {
            AllowLinePatching = false;
        }

        PatchApplied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Copy selected text, excluding diff added/deleted information.
    /// </summary>
    /// <param name="sender">sender object.</param>
    /// <param name="e">event args.</param>
    private void CopyToolStripMenuItemClick(object sender, EventArgs e)
    {
        string code = internalFileViewer.GetSelectedText();

        if (string.IsNullOrEmpty(code))
        {
            return;
        }

        if (_viewMode.IsDiffView() && _viewMode != ViewMode.Difftastic)
        {
            int pos = internalFileViewer.GetSelectionPosition();
            string fileText = internalFileViewer.GetText();
            int hpos = fileText.IndexOf("\n@@");

            // if header is selected then don't remove diff extra chars
            // for range-diff, copy all info (hpos will never match)
            if (hpos <= pos)
            {
                if (pos > 0)
                {
                    // add artificial space if selected text is not starting from line beginning, it will be removed later
                    if (fileText[pos - 1] != '\n')
                    {
                        code = " " + code;
                    }
                }

                code = string.Join("\n", code.LazySplit('\n').Select(RemovePrefix));
            }
        }

        ClipboardUtil.TrySetText(code.AdjustLineEndings(Module.GetEffectiveSetting<AutoCRLFType>("core.autocrlf")));

        return;

        string RemovePrefix(string line)
        {
            string[] specials = internalFileViewer.GetFullDiffPrefixes();

            foreach (string special in specials.Where(line.StartsWith))
            {
                return line[special.Length..];
            }

            return line;
        }
    }

    /// <summary>
    /// Copy selected text as a patch.
    /// </summary>
    /// <param name="sender">sender object.</param>
    /// <param name="e">event args.</param>
    private void CopyPatchToolStripMenuItemClick(object sender, EventArgs e)
    {
        string selectedText = internalFileViewer.GetSelectedText();

        if (!string.IsNullOrEmpty(selectedText))
        {
            ClipboardUtil.TrySetText(selectedText);
            return;
        }

        string text = internalFileViewer.GetText();

        if (!string.IsNullOrEmpty(text))
        {
            ClipboardUtil.TrySetText(text);
        }
    }

    private void copyNewVersionToolStripMenuItem_Click(object sender, EventArgs e)
    {
        internalFileViewer.CopyNotStartingWith('-');
    }

    private void copyOldVersionToolStripMenuItem_Click(object sender, EventArgs e)
    {
        internalFileViewer.CopyNotStartingWith('+');
    }

    /// <summary>
    /// Go to next change
    /// For normal diffs, this is the next block of lines with a difference.
    /// For range-diff, it is the next commit summary header.
    /// </summary>
    private void NextChangeButtonClick(object sender, EventArgs e)
    {
        Focus();

        internalFileViewer.GoToNextChange(NumberOfContextLines);
    }

    private void PreviousChangeButtonClick(object sender, EventArgs e)
    {
        Focus();

        internalFileViewer.GoToPreviousChange(NumberOfContextLines);
    }

    private void ContinuousScrollToolStripMenuItemClick(object sender, EventArgs e)
    {
        automaticContinuousScrollToolStripMenuItem.Checked = !automaticContinuousScrollToolStripMenuItem.Checked;
        AppSettings.AutomaticContinuousScroll.Value = automaticContinuousScrollToolStripMenuItem.Checked;
    }

    private void ShowNonprintableCharactersToolStripMenuItemClick(object sender, EventArgs e)
    {
        showNonprintableCharactersToolStripMenuItem.Checked = !showNonprintableCharactersToolStripMenuItem.Checked;
        showNonPrintChars.Checked = showNonprintableCharactersToolStripMenuItem.Checked;

        ToggleNonPrintingChars(show: showNonprintableCharactersToolStripMenuItem.Checked);
        AppSettings.ShowNonPrintingChars.Value = showNonPrintChars.Checked;
    }

    private void FindToolStripMenuItemClick(object sender, EventArgs e)
    {
        internalFileViewer.Find(sender == replaceToolStripMenuItem && !IsReadOnly);
    }

    private void encodingToolStripComboBox_SelectedIndexChanged(object sender, EventArgs e)
    {
        Encoding encod;
        if (string.IsNullOrEmpty(encodingToolStripComboBox.Text))
        {
            encod = Module.FilesEncoding;
        }
        else
        {
            encod = AppSettings.AvailableEncodings.Values
                .FirstOrDefault(en => en.EncodingName == encodingToolStripComboBox.Text)
                    ?? Module.FilesEncoding;
        }

        if (!encod.Equals(Encoding))
        {
            Encoding = encod;
            OnExtraDiffArgumentsChanged();
        }
    }

    private void fileviewerToolbar_VisibleChanged(object sender, EventArgs e)
    {
        if (fileviewerToolbar.Visible)
        {
            if (Encoding is not null)
            {
                encodingToolStripComboBox.Text = Encoding.EncodingName;
            }
        }
    }

    private void goToLineToolStripMenuItem_Click(object sender, EventArgs e)
    {
        using FormGoToLine formGoToLine = new();
        formGoToLine.SetMaxLineNumber(internalFileViewer.MaxLineNumber);
        if (formGoToLine.ShowDialog(this) == DialogResult.OK)
        {
            GoToLine(formGoToLine.GetLineNumber());
        }
    }

    #region Hotkey commands

    public static readonly string HotkeySettingsName = "FileViewer";

    internal enum Command
    {
        Find = 0,
        Replace = 16,
        FindNextOrOpenWithDifftool = 8,
        FindPrevious = 9,
        GoToLine = 1,
        IncreaseNumberOfVisibleLines = 2,
        DecreaseNumberOfVisibleLines = 3,
        ShowEntireFile = 4,
        ShowSyntaxHighlighting = 17,
        ShowGitWordColoring = 18,
        ShowDifftastic = 19,
        TreatFileAsText = 5,
        NextChange = 6,
        PreviousChange = 7,
        NextOccurrence = 10,
        PreviousOccurrence = 11,
        StageLines = 12,
        UnstageLines = 13,
        ResetLines = 14,
        IgnoreAllWhitespace = 15,
        StageHunk = 20,
        UnstageHunk = 21,
        ResetHunk = 22,
    }

    protected override bool ExecuteCommand(int cmd)
    {
        Command command = (Command)cmd;

        switch (command)
        {
            case Command.Find: internalFileViewer.Find(replace: false); break;
            case Command.Replace:
                if (!IsReadOnly)
                {
                    internalFileViewer.Find(replace: true);
                }

                break;
            case Command.FindNextOrOpenWithDifftool: internalFileViewer.InvokeAndForget(() => internalFileViewer.FindNextAsync(searchForwardOrOpenWithDifftool: true)); break;
            case Command.FindPrevious: internalFileViewer.InvokeAndForget(() => internalFileViewer.FindNextAsync(searchForwardOrOpenWithDifftool: false)); break;
            case Command.GoToLine: return PerformClickIfAvailable(goToLineToolStripMenuItem);
            case Command.IncreaseNumberOfVisibleLines: return PerformClickIfAvailable(increaseNumberOfLinesToolStripMenuItem);
            case Command.DecreaseNumberOfVisibleLines: return PerformClickIfAvailable(decreaseNumberOfLinesToolStripMenuItem);
            case Command.ShowEntireFile: return PerformClickIfAvailable(showEntireFileToolStripMenuItem);
            case Command.ShowSyntaxHighlighting: return PerformClickIfAvailable(showSyntaxHighlightingToolStripMenuItem);
            case Command.ShowGitWordColoring: return PerformClickIfAvailable(showGitWordColoringToolStripMenuItem);
            case Command.ShowDifftastic: return PerformClickIfAvailable(showDifftasticToolStripMenuItem);
            case Command.TreatFileAsText: return PerformClickIfAvailable(treatAllFilesAsTextToolStripMenuItem);
            case Command.NextChange: return PerformClickIfAvailable(nextChangeButton);
            case Command.PreviousChange: return PerformClickIfAvailable(previousChangeButton);
            case Command.NextOccurrence: internalFileViewer.GoToNextOccurrence(); break;
            case Command.PreviousOccurrence: internalFileViewer.GoToPreviousOccurrence(); break;
            case Command.StageLines: return StageSelectedLines();
            case Command.UnstageLines: return UnstageSelectedLines();
            case Command.StageHunk: return StageHunk();
            case Command.UnstageHunk: return UnstageHunk();
            case Command.ResetLines: return ResetSelectedLines();
            case Command.ResetHunk: return ResetHunk();
            case Command.IgnoreAllWhitespace: return PerformClickIfAvailable(ignoreAllWhitespaceChangesToolStripMenuItem);
            default: return base.ExecuteCommand(cmd);
        }

        return true;

        static bool PerformClickIfAvailable(ToolStripItem item)
        {
            if (item.Enabled && item.Available)
            {
                item.PerformClick();
                return true;
            }

            // Don't handle the hotkey to let the control handle it if an action is bound to it
            return false;
        }
    }

    #endregion

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FileViewer _fileViewer;

        public TestAccessor(FileViewer fileViewer)
        {
            _fileViewer = fileViewer;
        }

        public ToolStripMenuItem CopyToolStripMenuItem => _fileViewer.copyToolStripMenuItem;

        public FileViewerInternal FileViewerInternal => _fileViewer.internalFileViewer;

        public IgnoreWhitespaceKind IgnoreWhitespace
        {
            get => _fileViewer.IgnoreWhitespace;
            set => _fileViewer.IgnoreWhitespace = value;
        }

        public bool ShowSyntaxHighlightingInDiff
        {
            get => _fileViewer.ShowSyntaxHighlightingInDiff;
            set => _fileViewer.ShowSyntaxHighlightingInDiff = value;
        }

        public TaskDialogPage ResetSelectedLinesConfirmationDialog => _fileViewer._NO_TRANSLATE_resetSelectedLinesConfirmationDialog;
        public ToolStripButton IgnoreWhitespaceAtEolButton => _fileViewer.ignoreWhitespaceAtEol;
        public ToolStripMenuItem IgnoreWhitespaceAtEolMenuItem => _fileViewer.ignoreWhitespaceAtEolToolStripMenuItem;

        public ToolStripButton IgnoreWhiteSpacesButton => _fileViewer.ignoreWhiteSpaces;
        public ToolStripMenuItem IgnoreWhiteSpacesMenuItem => _fileViewer.ignoreWhitespaceChangesToolStripMenuItem;

        public ToolStripButton IgnoreAllWhitespacesButton => _fileViewer.ignoreAllWhitespaces;
        public ToolStripMenuItem IgnoreAllWhitespacesMenuItem => _fileViewer.ignoreAllWhitespaceChangesToolStripMenuItem;

        internal bool ExecuteCommand(Command command) => _fileViewer.ExecuteCommand((int)command);

        internal void IgnoreWhitespaceAtEolToolStripMenuItem_Click(object sender, EventArgs e) => _fileViewer.IgnoreWhitespaceAtEolToolStripMenuItem_Click(sender, e);
        internal void IgnoreWhitespaceChangesToolStripMenuItemClick(object sender, EventArgs e) => _fileViewer.IgnoreWhitespaceChangesToolStripMenuItemClick(sender, e);
        internal void IgnoreAllWhitespaceChangesToolStripMenuItem_Click(object sender, EventArgs e) => _fileViewer.IgnoreAllWhitespaceChangesToolStripMenuItem_Click(sender, e);

        public void ViewPatch(string? fileName,
            string text,
            Action? openWithDifftool = null)
        {
            FileStatusItem f = new(new GitRevision(ObjectId.Random()),
                new GitRevision(ObjectId.Random()),
                new GitItemStatus(name: fileName ?? ""));
            FileViewer fileViewer = _fileViewer;
            ThreadHelper.JoinableTaskFactory.Run(
                () => fileViewer.ViewPatchAsync(f, text, line: null, openWithDifftool));
        }

        internal Task ShowOrDeferAsync(long contentLength, Func<Task> showFunc) => _fileViewer.ShowOrDeferAsync(contentLength, showFunc);

        public bool IsShowDeferred => _fileViewer._deferShowFunc is not null;
    }
}
