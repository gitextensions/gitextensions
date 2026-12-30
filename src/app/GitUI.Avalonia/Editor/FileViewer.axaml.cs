using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Git;
using GitCommands.Patches;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Git;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.Editor.Diff;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using ResourceManager.Hotkey;
using Color = System.Drawing.Color;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Editor;

public partial class FileViewer : GitModuleControl
{
    private readonly DiffBackgroundRenderer _diffBackgroundRenderer;
    private readonly DiffTextColorizer _diffTextColorizer;
    private CancellationTokenRegistration _externalCancellationRegistration;

    // The commands source is assigned once, but Avalonia can reattach the same live control.
    private IGitUICommandsSource? _commandsSource;

    private bool _hotkeysLoaded;
    private bool _isDisposed;
    private bool _runtimeStateApplied;
    private bool _runtimeLoadInvoked;
    private Bitmap? _image;
    private Action? _openWithDifftool;
    private string? _fileName;
    private IGitUICommands? _settingsCommands;
    private bool _updatingEncoding;

    /// <summary>
    /// Raised when the Escape key is pressed (and only when no selection exists, as the default behaviour of escape is to clear the selection).
    /// </summary>
    public event Action? EscapePressed;

    /// <summary>Forwards mouse entry from the inner text area.</summary>
    public event EventHandler? MouseEnter;

    /// <summary>
    ///  Gets or sets the owning task factory so its synchronous joins can pump rendering work.
    /// </summary>
    internal JoinableTaskFactory? MainThreadFactory { get; set; }

    private readonly TranslationString _largeFileSizeWarning = new("This file is {0:N1} MB. Showing large files can be slow. Click to show anyway.");
    private readonly TranslationString _cannotViewImage = new("Cannot view image {0}");
    private readonly TranslationString _fileSizeInMb = new("MB");
    private readonly TranslationString _bytes = new("bytes");
    private readonly TranslationString _binaryFile = new("Binary file: {0}");
    private readonly TranslationString _binaryFileDetected = new("Binary file: {0} (Detected)");

    /// <summary>
    ///  Raised when the caret moves to a different line (zero-based, like WinForms).
    /// </summary>
    public event EventHandler<SelectedLineEventArgs>? SelectedLineChanged;

    public event EventHandler? HScrollPositionChanged;

    public event EventHandler? VScrollPositionChanged;

    /// <summary>
    ///  Raised when scrolling below the last line.
    /// </summary>
    public event EventHandler? BottomScrollReached;

    /// <summary>
    ///  Raised when scrolling above the first line.
    /// </summary>
    public event EventHandler? TopScrollReached;

    public event EventHandler? RequestDiffView;

    /// <summary>
    ///  Raised when the editable document text changes.
    /// </summary>
    public event EventHandler? TextChanged;

    /// <summary>
    ///  Raised after text content has been displayed.
    /// </summary>
    public event EventHandler? TextLoaded;

    public event System.ComponentModel.CancelEventHandler? ContextMenuOpening;

    /// <summary>
    ///  Raised when the selected file encoding changes and the consumer should reload content.
    /// </summary>
    public event EventHandler<EventArgs>? ExtraDiffArgumentsChanged;

    /// <summary>
    ///  Raised after a selected-line or whole-file patch has been applied.
    /// </summary>
    public event EventHandler<EventArgs>? PatchApplied;

    // The native loader posts results through the viewer's owning dispatcher.
    private readonly FileViewerAsyncLoader _async;
    private readonly IFullPathResolver _fullPathResolver;
    private readonly TaskDialogPage _NO_TRANSLATE_resetSelectedLinesConfirmationDialog;
    private readonly ContinuousScrollEventManager _continuousScrollEventManager = new();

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
        InitializeComponent();
        ignoreWhitespaceAtEol.Icon = Properties.Images.WhitespaceIgnoreEol.AdaptLightness();
        ((Image)ignoreWhitespaceAtEolToolStripMenuItem.Icon!).Source = ignoreWhitespaceAtEol.Icon;
        ignoreWhiteSpaces.Icon = Properties.Images.WhitespaceIgnore.AdaptLightness();
        ((Image)ignoreWhitespaceChangesToolStripMenuItem.Icon!).Source = ignoreWhiteSpaces.Icon;
        ignoreAllWhitespaces.Icon = Properties.Images.WhitespaceIgnoreAll.AdaptLightness();
        ((Image)ignoreAllWhitespaceChangesToolStripMenuItem.Icon!).Source = ignoreAllWhitespaces.Icon;
        Bitmap showWhitespaceImage = Properties.Images.ShowWhitespace.AdaptLightness();
        ((Image)showNonPrintChars.Content!).Source = showWhitespaceImage;
        ((Image)showNonprintableCharactersToolStripMenuItem.Icon!).Source = showWhitespaceImage;
        Bitmap syntaxHighlightingImage = ((Bitmap)((Image)showSyntaxHighlighting.Content!).Source!).AdaptLightness();
        ((Image)showSyntaxHighlighting.Content!).Source = syntaxHighlightingImage;
        ((Image)showSyntaxHighlightingToolStripMenuItem.Icon!).Source = syntaxHighlightingImage;

        _diffBackgroundRenderer = new DiffBackgroundRenderer(this);
        _diffTextColorizer = new DiffTextColorizer(this);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_diffBackgroundRenderer);

        // The source occurrence marker overrides syntax and diff foreground colors.
        TextEditor.TextArea.TextView.LineTransformers.Insert(0, _diffTextColorizer);
        internalFileViewer.AddHandler(InputElement.KeyDownEvent, TextEditor_KeyDown, RoutingStrategies.Tunnel);
        internalFileViewer.MouseEnter += (_, e) => MouseEnter?.Invoke(this, e);
        internalFileViewer.EscapePressed += () => ForwardEscapePressed(EscapePressed);
        internalFileViewer.MouseMove += (_, _) =>
        {
            if (!fileviewerToolbar.IsVisible)
            {
                fileviewerToolbar.IsVisible = true;
            }
        };
        internalFileViewer.MouseLeave += (_, e) =>
        {
            // AvaloniaEdit can raise PointerExited during selection capture while the pointer is still over the editor.
            if (e is PointerEventArgs pointerEvent
                && this.InputHitTest(pointerEvent.GetPosition(this)) is Visual hovered
                && hovered.GetSelfAndVisualAncestors().Any(v => v == fileviewerToolbar || v == TextEditor.TextArea))
            {
                return;
            }

            fileviewerToolbar.IsVisible = false;
        };
        internalFileViewer.TextChanged += (sender, e) =>
        {
            internalFileViewer.AddTextHighlighting();

            TextChanged?.Invoke(sender, e);
        };
        internalFileViewer.HScrollPositionChanged += (sender, e) => HScrollPositionChanged?.Invoke(sender, e);
        internalFileViewer.VScrollPositionChanged += (sender, e) => VScrollPositionChanged?.Invoke(sender, e);
        internalFileViewer.SelectedLineChanged += (sender, e) => SelectedLineChanged?.Invoke(sender, e);
        internalFileViewer.DoubleClick += (_, _) => RequestDiffView?.Invoke(this, EventArgs.Empty);
        _continuousScrollEventManager.TopScrollReached += _continuousScrollEventManager_TopScrollReached;
        _continuousScrollEventManager.BottomScrollReached += _continuousScrollEventManager_BottomScrollReached;
        internalFileViewer.SetContinuousScrollManager(_continuousScrollEventManager);
        _async = new FileViewerAsyncLoader(InvokeOnOwnerMainThreadAsync);
        _async.LoadingError +=
            (_, e) =>
            {
                if (!_isDisposed)
                {
                    ResetView(ViewMode.Text, null);
                    internalFileViewer.SetText("Unsupported file: \n\n" + e.Exception.ToString(), openWithDifftool: null /* not applicable */);
                    TextLoaded?.Invoke(this, null!);
                }
            };
        PictureBox.PointerWheelChanged += PictureBox_MouseWheel;
        AttachedToLogicalTree += (_, _) =>
        {
            if (!_isDisposed && _commandsSource is null && TryGetUICommandsDirect(out _))
            {
                OnUICommandsSourceSet(this, new GitUICommandsSourceEventArgs(UICommandsSource));
            }
        };
        DetachedFromLogicalTree += (_, _) =>
        {
            BindSettingsCommands(commands: null);
            if (_commandsSource is not null)
            {
                UICommandsSource.UICommandsChanged -= OnUICommandsChanged;
                _commandsSource = null;
            }

            _runtimeStateApplied = false;
            CancelPendingView();
            ClearImage();
        };

        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);

        NumberOfContextLines = AppSettings.NumberOfContextLines;
        IgnoreWhitespace = AppSettings.IgnoreWhitespaceKind.GetValue(
            reload: !AppSettings.RememberIgnoreWhiteSpacePreference);
        ShowEntireFile = AppSettings.ShowEntireFile.GetValue(
            reload: !AppSettings.RememberShowEntireFilePreference);
        _NO_TRANSLATE_resetSelectedLinesConfirmationDialog = new TaskDialogPage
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

        ImagePreview.PaintFailed += (_, ex) =>
        {
            IImage? source = ImagePreview.Source;
            Dispatcher.UIThread.Post(() =>
            {
                if (_isDisposed || !PictureBox.IsVisible || !ReferenceEquals(ImagePreview.Source, source))
                {
                    return;
                }

                // No further service for users who handle invalid image files. We have no info other than the bad Image in Render.
                internalFileViewer.SetText($"{string.Format(_cannotViewImage.Text, "")}\n{ex.GetType().Name}: {ex.Message}", openWithDifftool: null);
                TextEditor.IsVisible = true;
                PictureBox.IsVisible = false;
            });
        };

        stageSelectedLinesToolStripMenuItem.Click += stageSelectedLinesToolStripMenuItem_Click;
        unstageSelectedLinesToolStripMenuItem.Click += unstageSelectedLinesToolStripMenuItem_Click;
        stageHunkToolStripMenuItem.Click += stageHunkToolStripMenuItem_Click;
        unstageHunkToolStripMenuItem.Click += unstageHunkToolStripMenuItem_Click;
        resetSelectedLinesToolStripMenuItem.Click += resetSelectedLinesToolStripMenuItem_Click;
        resetHunkToolStripMenuItem.Click += resetHunkToolStripMenuItem_Click;
        copyToolStripMenuItem.Click += CopyToolStripMenuItemClick;
        copyPatchToolStripMenuItem.Click += CopyPatchToolStripMenuItemClick;
        copyNewVersionToolStripMenuItem.Click += copyNewVersionToolStripMenuItem_Click;
        copyOldVersionToolStripMenuItem.Click += copyOldVersionToolStripMenuItem_Click;
        increaseNumberOfLinesToolStripMenuItem.Click += IncreaseNumberOfLinesToolStripMenuItemClick;
        decreaseNumberOfLinesToolStripMenuItem.Click += DecreaseNumberOfLinesToolStripMenuItemClick;
        showEntireFileToolStripMenuItem.Click += ShowEntireFileToolStripMenuItemClick;
        showNonprintableCharactersToolStripMenuItem.Click += ShowNonprintableCharactersToolStripMenuItemClick;
        showSyntaxHighlightingToolStripMenuItem.Click += ShowSyntaxHighlighting_Click;
        ignoreWhitespaceAtEolToolStripMenuItem.Click += IgnoreWhitespaceAtEolToolStripMenuItem_Click;
        ignoreWhitespaceChangesToolStripMenuItem.Click += IgnoreWhitespaceChangesToolStripMenuItemClick;
        ignoreAllWhitespaceChangesToolStripMenuItem.Click += IgnoreAllWhitespaceChangesToolStripMenuItem_Click;
        findToolStripMenuItem.Click += FindToolStripMenuItemClick;
        replaceToolStripMenuItem.Click += FindToolStripMenuItemClick;
        goToLineToolStripMenuItem.Click += goToLineToolStripMenuItem_Click;
        showNonPrintChars.Click += ShowNonprintableCharactersToolStripMenuItemClick;
        showSyntaxHighlighting.Click += ShowSyntaxHighlighting_Click;

        // The source positions this undocked strip 40 device pixels from the right edge.
        NativeToolStrip.ConfigureOverlay(fileviewerToolbar, encodingToolStripComboBox);
        fileviewerToolbar.PropertyChanged += fileviewerToolbar_VisibleChanged;
        nextChangeButton.Click += NextChangeButtonClick;
        previousChangeButton.Click += PreviousChangeButtonClick;
        increaseNumberOfLines.Click += IncreaseNumberOfLinesToolStripMenuItemClick;
        decreaseNumberOfLines.Click += DecreaseNumberOfLinesToolStripMenuItemClick;
        showEntireFileButton.Click += ShowEntireFileToolStripMenuItemClick;
        ignoreWhitespaceAtEol.Click += IgnoreWhitespaceAtEolToolStripMenuItem_Click;
        ignoreWhiteSpaces.Click += IgnoreWhitespaceChangesToolStripMenuItemClick;
        ignoreAllWhitespaces.Click += IgnoreAllWhitespaceChangesToolStripMenuItem_Click;

        // Avalonia reserves release-driven Click for leaves, so the header dispatches its own.
        diffAppearanceToolStripMenuItem.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(diffAppearanceToolStripMenuItem).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed
                && (e.Source as ILogical)?.FindLogicalAncestorOfType<MenuItem>(includeSelf: true) == diffAppearanceToolStripMenuItem)
            {
                diffAppearanceToolStripMenuItem.Open();
                e.Handled = true;
            }
        };
        diffAppearanceToolStripMenuItem.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton is MouseButton.Left or MouseButton.Right
                && (e.Source as ILogical)?.FindLogicalAncestorOfType<MenuItem>(includeSelf: true) == diffAppearanceToolStripMenuItem
                && new Rect(diffAppearanceToolStripMenuItem.Bounds.Size).Contains(e.GetPosition(diffAppearanceToolStripMenuItem)))
            {
                diffAppearanceToolStripMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                e.Handled = true;
            }
        };
        diffAppearanceToolStripMenuItem.Click += ResetPatchAppearanceToolStripMenuItemClick;
        showPatchToolStripMenuItem.Click += ResetPatchAppearanceToolStripMenuItemClick;
        showGitWordColoringToolStripMenuItem.Click += ToggleGitWordColoringToolStripMenuItemClick;
        showDifftasticToolStripMenuItem.Click += ToggleDifftasticToolStripMenuItemClick;
        treatAllFilesAsTextToolStripMenuItem.Click += TreatAllFilesAsTextToolStripMenuItemClick;
        automaticContinuousScrollToolStripMenuItem.Click += ContinuousScrollToolStripMenuItemClick;
        settingsButton.Click += settingsButton_Click;
        contextMenu.Opening += (sender, e) =>
        {
            copyToolStripMenuItem.IsEnabled = internalFileViewer.GetSelectionLength() > 0;
            ContextMenuOpening?.Invoke(sender, e);
            if (e.Cancel)
            {
                return;
            }

            replaceToolStripMenuItem.IsVisible = !TextEditor.IsReadOnly;
            goToLineToolStripMenuItem.IsEnabled = MaxLineNumber > 0;
        };
        _NO_TRANSLATE_lblShowPreview.Click += llShowPreview_LinkClicked;
        encodingToolStripComboBox.SelectionChanged += encodingToolStripComboBox_SelectedIndexChanged;

        HotkeysEnabled = true;
        UICommandsSourceSet += OnUICommandsSourceSet;
        AttachedToVisualTree += (_, _) =>
        {
            // The Avalonia preview has no file or pointer to reveal the deferred link and diff toolbar.
            if (Design.IsDesignMode)
            {
                SetVisibilityDiffContextMenu(ViewMode.Diff);

                // The designer has no module to supply the initial encoding.
                Encoding[] samples = [.. GetAvailableEncodings().Take(2)];
                _encoding = samples.FirstOrDefault();
                encodingToolStripComboBox.ItemsSource = samples.Select(encoding => encoding.EncodingName).ToArray();
                UpdateEncodingSelection();
                fileviewerToolbar.IsVisible = true;
                _NO_TRANSLATE_lblShowPreview.IsVisible = true;
            }

            ApplyRuntimeStateIfVisible();
        };
        LayoutUpdated += (_, _) => ApplyRuntimeStateIfVisible();

        bool showNonPrintingChars = AppSettings.ShowNonPrintingChars.GetValue(
            reload: !AppSettings.RememberShowNonPrintingCharsPreference);
        ShowSyntaxHighlightingInDiff = AppSettings.ShowSyntaxHighlightingInDiff.GetValue(
            reload: !AppSettings.RememberShowSyntaxHighlightingInDiff);
        _ = AppSettings.DiffDisplayAppearance.GetValue(reload: !AppSettings.RememberDiffDisplayAppearance);
        TreatAllFilesAsText = false;
        automaticContinuousScrollToolStripMenuItem.IsChecked = AppSettings.AutomaticContinuousScroll;
        automaticContinuousScrollToolStripMenuItem.Header = TranslatedStrings.ContScrollToNextFileOnlyWithAlt;
        ToggleNonPrintingChars(showNonPrintingChars);
        UpdateSyntaxHighlightingToggleState();
        UpdateDiffOptionState();
        VRulerPosition = AppSettings.DiffVerticalRulerPosition;

        InitializeComplete();
    }

    // Avalonia Loaded can run for an editor in a hidden tab. Use the existing visibility boundary.
    protected override void OnLoad(EventArgs e)
    {
        ApplyRuntimeStateIfVisible();
    }

    // WinForms initializes viewers when their owning tab loads. Avalonia can attach a
    // hidden tab's editor early, so visual attachment alone is not a runtime-load signal.
    private void ApplyRuntimeStateIfVisible()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
        {
            return;
        }

        InitializeRuntimeState();
    }

    internal void InitializeRuntimeState()
    {
        if (Design.IsDesignMode || _isDisposed || _runtimeStateApplied)
        {
            return;
        }

        bool runtimeLoadInvoked = _runtimeLoadInvoked;
        if (!runtimeLoadInvoked)
        {
            OnRuntimeLoad();
            _runtimeLoadInvoked = true;
        }

        _ = TryGetUICommandsDirect(out IGitUICommands? commands)
            || (this.GetLogicalAncestors().OfType<GitModuleForm>().FirstOrDefault()?.TryGetUICommands(out commands) ?? false);
        if (commands is null)
        {
            return;
        }

        BindSettingsCommands(commands);
        if (runtimeLoadInvoked)
        {
            ReloadHotkeys();
        }

        _runtimeStateApplied = true;
    }

    // Public properties

    /// <summary>
    ///  Gets the preamble detected while reading the current working-tree file.
    /// </summary>
    public byte[]? FilePreamble { get; private set; }

    internal bool HasFileName => !string.IsNullOrEmpty(_fileName);

    public WinFormsShims.Font Font
    {
        get => internalFileViewer.Font;
        set => internalFileViewer.Font = value;
    }

    /// <summary>Gets or sets whether the editor can be changed.</summary>
    public bool IsReadOnly
    {
        get => internalFileViewer.IsReadOnly;
        set => internalFileViewer.IsReadOnly = value;
    }

    public bool EnableAutomaticContinuousScroll
    {
        get => automaticContinuousScrollToolStripMenuItem.IsVisible;
        set => automaticContinuousScrollToolStripMenuItem.IsVisible = value;
    }

    /// <summary>
    ///  Gets or sets whether ordinary document line numbers are shown. A <see langword="null" />
    ///  value keeps the original mode-dependent behavior.
    /// </summary>
    public bool? ShowLineNumbers
    {
        get => internalFileViewer.ShowLineNumbers;
        set => internalFileViewer.ShowLineNumbers = value;
    }

    /// <summary>
    ///  Gets or sets the encoding used for file and Git blob content.
    /// </summary>
    [NotNull]
    public Encoding? Encoding
    {
        get => _encoding ??= Module.FilesEncoding;
        set
        {
            _encoding = value;
            UpdateEncodingSelection();
        }
    }

    /// <summary>
    ///  Scrolls to the first line.
    /// </summary>
    public void ScrollToTop() => internalFileViewer.ScrollToTop();

    /// <summary>
    ///  Scrolls to the last line.
    /// </summary>
    public void ScrollToBottom() => internalFileViewer.ScrollToBottom();

    public int HScrollPosition
    {
        get => internalFileViewer.HScrollPosition;
        set => internalFileViewer.HScrollPosition = value;
    }

    public int VScrollPosition
    {
        get => internalFileViewer.VScrollPosition;
        set => internalFileViewer.VScrollPosition = value;
    }

    public bool PatchUseGitColoring => showGitWordColoringToolStripMenuItem.IsChecked == true || AppSettings.UseGitColoring;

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
    private IgnoreWhitespaceKind IgnoreWhitespace { get; set; }

    private int NumberOfContextLines { get; set; }

    private bool ShowEntireFile { get; set; }

    private bool TreatAllFilesAsText { get; set; }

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

    /// <summary>Reloads the configurable FileViewer hotkeys.</summary>
    public void ReloadHotkeys()
    {
        _ = TryGetUICommandsDirect(out IGitUICommands? commands)
            || (this.GetLogicalAncestors().OfType<GitModuleForm>().FirstOrDefault()?.TryGetUICommands(out commands) ?? false);
        if (commands?.GetService(typeof(IHotkeySettingsLoader)) is not IHotkeySettingsLoader)
        {
            return;
        }

        LoadHotkeys(HotkeySettingsName);
        stageSelectedLinesToolStripMenuItem.InputGesture = GetGesture(Command.StageLines);
        unstageSelectedLinesToolStripMenuItem.InputGesture = GetGesture(Command.UnstageLines);
        stageHunkToolStripMenuItem.InputGesture = GetGesture(Command.StageHunk);
        unstageHunkToolStripMenuItem.InputGesture = GetGesture(Command.UnstageHunk);
        resetSelectedLinesToolStripMenuItem.InputGesture = GetGesture(Command.ResetLines);
        resetHunkToolStripMenuItem.InputGesture = GetGesture(Command.ResetHunk);
        ignoreAllWhitespaceChangesToolStripMenuItem.InputGesture = GetGesture(Command.IgnoreAllWhitespace);
        increaseNumberOfLinesToolStripMenuItem.InputGesture = GetGesture(Command.IncreaseNumberOfVisibleLines);
        decreaseNumberOfLinesToolStripMenuItem.InputGesture = GetGesture(Command.DecreaseNumberOfVisibleLines);
        showEntireFileToolStripMenuItem.InputGesture = GetGesture(Command.ShowEntireFile);
        showSyntaxHighlightingToolStripMenuItem.InputGesture = GetGesture(Command.ShowSyntaxHighlighting);
        showGitWordColoringToolStripMenuItem.InputGesture = GetGesture(Command.ShowGitWordColoring);
        showDifftasticToolStripMenuItem.InputGesture = GetGesture(Command.ShowDifftastic);
        treatAllFilesAsTextToolStripMenuItem.InputGesture = GetGesture(Command.TreatFileAsText);
        findToolStripMenuItem.InputGesture = GetGesture(Command.Find);
        replaceToolStripMenuItem.InputGesture = GetGesture(Command.Replace);
        goToLineToolStripMenuItem.InputGesture = GetGesture(Command.GoToLine);

        UpdateTooltipWithShortcut(nextChangeButton, Command.NextChange);
        UpdateTooltipWithShortcut(previousChangeButton, Command.PreviousChange);
        UpdateTooltipWithShortcut(increaseNumberOfLines, Command.IncreaseNumberOfVisibleLines);
        UpdateTooltipWithShortcut(decreaseNumberOfLines, Command.DecreaseNumberOfVisibleLines);
        UpdateTooltipWithShortcut(showEntireFileButton, Command.ShowEntireFile);
        UpdateTooltipWithShortcut(showSyntaxHighlighting, Command.ShowSyntaxHighlighting);
        UpdateTooltipWithShortcut(ignoreAllWhitespaces, Command.IgnoreAllWhitespace);
        _hotkeysLoaded = true;

        return;

        KeyGesture? GetGesture(Command command)
            => KeysMapper.ToKeyGesture(Hotkeys.GetShortcutKey(command));
    }

    public Separator AddContextMenuSeparator()
    {
        // Avalonia context menus use Control items rather than WinForms ToolStripItem objects.
        Separator separator = new();
        contextMenu.Items.Add(separator);
        return separator;
    }

    public MenuItem AddContextMenuEntry(string text, EventHandler<RoutedEventArgs> toolStripItem_Click)
    {
        // Avalonia context menus use Control items rather than WinForms ToolStripItem objects.
        MenuItem toolStripItem = new() { Header = text };
        contextMenu.Items.Add(toolStripItem);
        toolStripItem.Click += toolStripItem_Click;
        return toolStripItem;
    }

    public void EnableScrollBars(bool enable)
    {
        internalFileViewer.EnableScrollBars(enable);
    }

    /// <summary>
    ///  Builds the user-selected context and whitespace arguments for Git diff.
    /// </summary>
    public ArgumentString GetExtraDiffArguments(bool isRangeDiff = false, bool isCombinedDiff = false)
    {
        return new ArgumentBuilder
        {
            { IgnoreWhitespace == IgnoreWhitespaceKind.AllSpace, "--ignore-all-space" },
            { IgnoreWhitespace == IgnoreWhitespaceKind.Change, "--ignore-space-change" },
            { IgnoreWhitespace == IgnoreWhitespaceKind.Eol, "--ignore-space-at-eol" },
            { ShowEntireFile, "--inter-hunk-context=9000 --unified=9000", $"--unified={NumberOfContextLines}" },

            // Handle zero context as showing no file changes, to get the summary only
            { isRangeDiff && NumberOfContextLines == 0, "--no-patch" },
            { TreatAllFilesAsText, "--text" },
            { !isCombinedDiff && AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.GitWordDiff, "--word-diff=color" },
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
        int width = DifftasticWidth.ComputeSideBySideWidth(
            (int)internalFileViewer.Bounds.Width,
            DifftasticWidth.MeasureCharWidth(TextEditor));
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

    /// <summary>Gets the selected viewer text.</summary>
    public string GetSelectedText() => internalFileViewer.GetSelectedText();

    /// <summary>Gets the selected range start.</summary>
    public int GetSelectionPosition() => internalFileViewer.GetSelectionPosition();

    /// <summary>Gets the selected range length.</summary>
    public int GetSelectionLength() => internalFileViewer.GetSelectionLength();

    /// <summary>
    ///  Gets the caret offset, which may be at either end of a selection.
    /// </summary>
    public int GetCaretPosition() => internalFileViewer.GetCaretPosition();

    /// <summary>
    ///  Moves the caret to the given one-based line and scrolls it into view.
    /// </summary>
    public void GoToLine(int line)
    {
        internalFileViewer.GoToLine(line);
    }

    /// <summary>
    ///  Gets the zero-based line index at a y position relative to this control,
    ///  or a value past the last line when no line is there (like WinForms).
    /// </summary>
    public int GetLineFromVisualPosY(int visualPosY)
    {
        return internalFileViewer.GetLineFromVisualPosY(visualPosY);
    }

    /// <summary>Gets the one-based column number of the caret.</summary>
    public int CurrentFileColumn => TextEditor.TextArea.Caret.Column;

    /// <summary>
    ///  Gets the one-based line number of the caret.
    /// </summary>
    public int CurrentFileLine
    {
        get
        {
            DiffLineInfo? lineInfo = internalFileViewer.LineNumbersControl.GetLineInfo(TextEditor.TextArea.Caret.Line - 1);
            if (lineInfo is null)
            {
                return TextEditor.TextArea.Caret.Line;
            }

            return lineInfo.RightLineNumber != DiffLineInfo.NotApplicableLineNum
                ? lineInfo.RightLineNumber
                : lineInfo.LeftLineNumber != DiffLineInfo.NotApplicableLineNum
                    ? lineInfo.LeftLineNumber
                    : TextEditor.TextArea.Caret.Line;
        }
    }

    /// <summary>
    ///  Adds a background highlight for an inclusive range of zero-based lines.
    /// </summary>
    public void HighlightLines(int startLine, int endLine, Color color)
    {
        internalFileViewer.HighlightLines(startLine, endLine, color);
    }

    /// <summary>
    ///  Removes all line highlights.
    /// </summary>
    public void ClearHighlighting()
    {
        internalFileViewer.ClearHighlighting();
    }

    internal void DontMarkGutterSelectedLine()
    {
        internalFileViewer.DontMarkGutterSelectedLine();
    }

    /// <summary>Gets the full viewer text.</summary>
    public string GetText() => internalFileViewer.GetText();

    /// <summary>
    /// Present the text as a patch in the file viewer.
    /// </summary>
    /// <param name="item">The gitItem to present.</param>
    /// <param name="text">The patch text.</param>
    /// <param name="line">The line number to display.</param>
    /// <param name="openWithDifftool">The action to open the difftool.</param>
    public Task ViewPatchAsync(
        FileStatusItem item,
        string text,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item, item.Item.Name, text, line, openWithDifftool, ViewMode.Diff, cancellationToken: cancellationToken);

    public Task ViewCombinedDiffAsync(
        FileStatusItem item,
        string text,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item, item.Item.Name, text, line, openWithDifftool, ViewMode.CombinedDiff, useGitColoring: AppSettings.UseGitColoring, cancellationToken);

    /// <summary>
    /// Present the text as a patch in the file viewer.
    /// </summary>
    /// <param name="fileName">The fileName to present.</param>
    /// <param name="text">The patch text.</param>
    /// <param name="openWithDifftool">The action to open the difftool.</param>
    public Task ViewFixedPatchAsync(
        string fileName,
        string text,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item: null, fileName, text, line: null, openWithDifftool, ViewMode.FixedDiff, cancellationToken: cancellationToken);

    /// <summary>
    ///  Shows a complete patch whose context and whitespace cannot be regenerated.
    /// </summary>
    public void ViewFixedPatch(
        string? fileName,
        string text,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
    {
        ThreadHelper.JoinableTaskFactory.Run(
            () => ViewFixedPatchAsync(fileName!, text, openWithDifftool, cancellationToken));
    }

    public Task ViewDifftasticAsync(
        string fileName,
        string text,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item: null, fileName, text, line: null, openWithDifftool: null, ViewMode.Difftastic, useGitColoring: true, cancellationToken);

    public Task ViewRangeDiffAsync(
        string fileName,
        string text,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item: null, fileName, text, line: null, openWithDifftool: null, ViewMode.RangeDiff, useGitColoring: true, cancellationToken);

    public Task ViewGrepAsync(
        FileStatusItem item,
        string text,
        CancellationToken cancellationToken = default)
        => ViewPrivateAsync(item, item.Item.Name, text, line: null, openWithDifftool: null, ViewMode.Grep, useGitColoring: true, cancellationToken);

    /// <summary>
    ///  Shows plain text synchronously for WinForms-shaped callers.
    /// </summary>
    public void ViewText(string? fileName, string text, Action? openWithDifftool = null)
    {
        ThreadHelper.JoinableTaskFactory.Run(
            () => ViewTextAsync(
                fileName,
                text,
                item: null,
                line: null,
                openWithDifftool,
                cancellationToken: CancellationToken.None));
    }

    /// <summary>
    /// Present the text in the file viewer.
    /// </summary>
    /// <param name="fileName">The fileName to present.</param>
    /// <param name="text">The patch text.</param>
    /// <param name="line">The line to display.</param>
    /// <param name="openWithDifftool">The action to open the difftool.</param>
    /// <param name="checkGitAttributes">Check Git attributes to check for binary files.</param>
    public Task ViewTextAsync(
        string? fileName,
        string text,
        FileStatusItem? item = null,
        int? line = null,
        Action? openWithDifftool = null,
        bool checkGitAttributes = false,
        CancellationToken cancellationToken = default)
    {
        CancellationToken viewToken = BeginView(cancellationToken);
        return ShowOrDeferAsync(
            text.Length,
            () => ShowTextAsync(fileName, text, item, line, openWithDifftool, checkGitAttributes, viewToken),
            viewToken);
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

    /// <summary>
    ///  Loads the blob or working-tree content represented by a file-status item.
    /// </summary>
    public Task ViewGitItemAsync(
        FileStatusItem item,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
        => ViewGitItemAsync(item.Item, item.SecondRevision.ObjectId, item, line, openWithDifftool, cancellationToken);

    /// <summary>
    ///  Loads the blob or working-tree content represented by a Git item.
    /// </summary>
    public Task ViewGitItemAsync(
        GitItemStatus file,
        ObjectId objectId,
        int? line = null,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
        => ViewGitItemAsync(file, objectId, item: null, line, openWithDifftool, cancellationToken);

    /// <summary>
    /// View the git item with the TreeId.
    /// </summary>
    /// <param name="file">GitItem file, with TreeId.</param>
    /// <param name="objectId">Revision to present. Can be the zero <see cref="ObjectId"/> if file.TreeId is set.</param>
    /// <param name="item">Metadata for line patching and presentation.</param>
    /// <param name="line">The line to display.</param>
    /// <param name="openWithDifftool">difftool command</param>
    /// <returns>Task to view the item</returns>
    private async Task ViewGitItemAsync(
        GitItemStatus file,
        ObjectId objectId,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
    {
        CancellationToken viewToken = BeginView(cancellationToken);

        // set fields possibly not set from git-diff (etc); treeGuid and IsSubmodule.
        // (git-status does not report submodule, IsSubmodule is not set if not TreeId is)
        // treeId (blobId) is only recalculated if required.
        await _async.LoadAsync(
            () => ViewGitItemCoreAsync(file, objectId, item, line, openWithDifftool, viewToken),
            viewToken);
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
    public Task ViewFileAsync(
        string fileName,
        bool isSubmodule = false,
        FileStatusItem? item = null,
        int? line = null,
        Action? openWithDifftool = null,
        CancellationToken cancellationToken = default)
    {
        CancellationToken viewToken = BeginView(cancellationToken);
        return _async.LoadAsync(
            () => ViewFileCoreAsync(fileName, isSubmodule, item, line, openWithDifftool, viewToken),
            viewToken);
    }

    /// <summary>
    ///  Clears the viewer.
    /// </summary>
    public Task ClearAsync() => ViewTextAsync(string.Empty, string.Empty, cancellationToken: CancellationToken.None);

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

    /// <summary>Configures cross-file search navigation.</summary>
    public void SetFileLoader(GetNextFileFnc fileLoader)
    {
        internalFileViewer.SetFileLoader(fileLoader);
    }

    /// <summary>Applies every displayed change from a revision or stash to the worktree/index.</summary>
    public void CherryPickAllChanges()
    {
        // Ignore hotkeys executed when menu is disabled
        if (SupportLinePatching)
        {
            ApplySelectedLines(allFile: true, reverse: false);
        }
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
            _isDisposed = true;
            UICommandsSourceSet -= OnUICommandsSourceSet;
            CancelPendingView();
            ClearImage();
            BindSettingsCommands(commands: null);
        }

        base.Dispose(disposing);
    }

    protected override void DisposeUICommandsSource()
    {
        UICommandsSource.UICommandsChanged -= OnUICommandsChanged;
        _commandsSource = null;
        base.DisposeUICommandsSource();
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();

        ReloadHotkeys();

        Font = AvaloniaFontSettings.FixedWidthFont;

        string[] encodings = [.. GetAvailableEncodings().Select(encoding => encoding.EncodingName)];
        encodingToolStripComboBox.ItemsSource = encodings;
        encodingToolStripComboBox.ResizeDropDownWidth(minWidth: 50, maxWidth: 250);
        UpdateEncodingSelection();
    }

    // Private methods
    private async Task ViewPrivateAsync(FileStatusItem? item,
        string? fileName,
        string text,
        int? line,
        Action? openWithDifftool,
        ViewMode viewMode,
        bool useGitColoring = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Read the native menu state and replace the active request on the owning UI thread.
        (CancellationToken viewToken, bool gitColoring) = await GetOnOwnerMainThreadAsync(
            () => (BeginView(cancellationToken), viewMode == ViewMode.Diff ? PatchUseGitColoring : useGitColoring),
            cancellationToken);
        await ShowOrDeferAsync(
            text.Length,
            () => InvokeOnOwnerMainThreadAsync(() =>
            {
                viewToken.ThrowIfCancellationRequested();
                ResetView(viewMode, fileName, item, openWithDifftool, text);
                string parsedText = text;
                int rightColumnStart = -1;

                // Get the highlight service, possibly clean escape sequences in the text and create highlight.
                DiffHighlightService highlightService = viewMode switch
                {
                    ViewMode.Diff => new PatchHighlightService(ref parsedText, gitColoring, AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.GitWordDiff),
                    ViewMode.FixedDiff => new PatchHighlightService(ref parsedText, text.Contains('\u001b'), isGitWordDiff: false),
                    ViewMode.CombinedDiff => new CombinedDiffHighlightService(ref parsedText, gitColoring),
                    ViewMode.Difftastic => new DifftasticHighlightService(ref parsedText, internalFileViewer.LineNumbersControl, out rightColumnStart),
                    ViewMode.RangeDiff => new RangeDiffHighlightService(ref parsedText),
                    ViewMode.Grep => new GrepHighlightService(ref parsedText, internalFileViewer.LineNumbersControl),
                    _ => throw new ArgumentException($"Unexpected viewMode: {viewMode}", nameof(viewMode)),
                };
                if (rightColumnStart >= 0)
                {
                    // Difftastic set the position (0 to hide)
                    VRulerPosition = rightColumnStart;
                }

                bool positionSet = SetDiffText(parsedText, highlightService, showLeftColumn: viewMode is not (ViewMode.RangeDiff or ViewMode.Grep));
                if (line is not null)
                {
                    GoToLine(line.Value);
                }
                else if (!positionSet)
                {
                    internalFileViewer.GoToFirstChange(NumberOfContextLines);
                }

                TextLoaded?.Invoke(this, EventArgs.Empty);
            }, viewToken),
            viewToken);
    }

    private StagedStatus ViewItemStagedStatus()
    {
        StagedStatus stagedStatus = _viewItem?.Item.Staged ?? StagedStatus.Unknown;
        if (stagedStatus == StagedStatus.Unknown)
        {
            stagedStatus = GitModule.GetStagedStatus(
                _viewItem?.FirstRevision?.ObjectId ?? default,
                _viewItem?.SecondRevision.ObjectId ?? default,
                _viewItem?.SecondRevision.FirstParentId ?? default);
            if (_viewItem?.Item is not null)
            {
                _viewItem.Item.Staged = stagedStatus;
            }
        }

        return stagedStatus;
    }

    private void SetVisibilityDiffContextMenu(ViewMode viewMode)
    {
        bool isPartialTextView = viewMode.IsPartialTextView();

        // stage and reset has different implementation depending on the viewItem
        // For the user it looks the same and they expect the same menu item (and hotkey)
        bool isIndex = ViewItemStagedStatus() == StagedStatus.Index;
        stageSelectedLinesToolStripMenuItem.IsVisible = SupportLinePatching && !isIndex;
        bool supportLinePatchingWithIndex = SupportLinePatching && isIndex;
        unstageSelectedLinesToolStripMenuItem.IsVisible = supportLinePatchingWithIndex;
        stageHunkToolStripMenuItem.IsVisible = SupportLinePatching && !isIndex;
        unstageHunkToolStripMenuItem.IsVisible = supportLinePatchingWithIndex;
        resetSelectedLinesToolStripMenuItem.IsVisible = SupportLinePatching;
        resetHunkToolStripMenuItem.IsVisible = SupportLinePatching;

        // RangeDiff patch is undefined, could be new/old commit or to parents
        bool canCopyVersions = viewMode.IsNormalDiffView()
                               && AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.Patch;
        copyPatchToolStripMenuItem.IsVisible = canCopyVersions;
        copyNewVersionToolStripMenuItem.IsVisible = canCopyVersions;
        copyOldVersionToolStripMenuItem.IsVisible = canCopyVersions;

        bool diffCanBeModified = viewMode.IsDiffView()
                                 && viewMode is not (ViewMode.FixedDiff or ViewMode.Difftastic);
        ignoreWhitespaceAtEolToolStripMenuItem.IsVisible = diffCanBeModified || viewMode == ViewMode.Difftastic;
        ignoreWhitespaceChangesToolStripMenuItem.IsVisible = diffCanBeModified;
        ignoreAllWhitespaceChangesToolStripMenuItem.IsVisible = diffCanBeModified;

        bool isPartialFlexibleView = isPartialTextView && viewMode != ViewMode.FixedDiff;
        increaseNumberOfLinesToolStripMenuItem.IsVisible = isPartialFlexibleView;
        decreaseNumberOfLinesToolStripMenuItem.IsVisible = isPartialFlexibleView;
        showEntireFileToolStripMenuItem.IsVisible = isPartialFlexibleView;
        showSyntaxHighlightingToolStripMenuItem.IsVisible = isPartialFlexibleView;

        bool isDiffAppearanceVisible = viewMode is ViewMode.Diff or ViewMode.Difftastic;
        diffAppearanceToolStripMenuItem.IsVisible = isDiffAppearanceVisible;
        showGitWordColoringToolStripMenuItem.IsEnabled = isDiffAppearanceVisible;
        SetDifftasticEnabled();

        toolStripSeparator2.IsVisible = isPartialTextView;
        treatAllFilesAsTextToolStripMenuItem.IsVisible = isPartialTextView;

        // toolbar
        bool hasNextPreviousButton = isPartialTextView;
        nextChangeButton.IsVisible = hasNextPreviousButton;
        previousChangeButton.IsVisible = hasNextPreviousButton;
        toolStripSeparator3.IsVisible = hasNextPreviousButton;

        increaseNumberOfLines.IsVisible = isPartialFlexibleView;
        decreaseNumberOfLines.IsVisible = isPartialFlexibleView;
        toolStripSeparator4.IsVisible = isPartialFlexibleView;
        showEntireFileButton.IsVisible = isPartialFlexibleView;
        showSyntaxHighlighting.IsVisible = isPartialTextView;

        ignoreWhitespaceAtEol.IsVisible = diffCanBeModified || viewMode is ViewMode.Difftastic;
        ignoreWhiteSpaces.IsVisible = diffCanBeModified;
        ignoreAllWhitespaces.IsVisible = diffCanBeModified;

        return;

        void SetDifftasticEnabled()
        {
            if (!isDiffAppearanceVisible || !TryGetUICommandsDirect(out _))
            {
                showDifftasticToolStripMenuItem.IsEnabled = false;
                return;
            }

            if (IsDifftasticEnabled.IsValueCreated)
            {
                showDifftasticToolStripMenuItem.IsEnabled = IsDifftasticEnabled.Value;
                return;
            }

            ThreadHelper.FileAndForget(async () =>
            {
                bool enabled = await Task.Run(() => IsDifftasticEnabled.Value);
                await this.SwitchToMainThreadAsync();
                showDifftasticToolStripMenuItem.IsEnabled = enabled;
            });
        }
    }

    private void OnExtraDiffArgumentsChanged()
    {
        ExtraDiffArgumentsChanged?.Invoke(this, EventArgs.Empty);
    }

    // The native viewer carries the request token through preview publication.
    private async Task ShowOrDeferAsync(string fullPath, Func<Task> showFunc, CancellationToken cancellationToken)
    {
        long contentLength = await GetFileLengthAsync();
        await ShowOrDeferAsync(contentLength, showFunc, cancellationToken);

        async Task<long> GetFileLengthAsync()
        {
            try
            {
                DebugHelpers.Assert(Path.IsPathFullyQualified(fullPath), "Path must be resolved and fully qualified");
                if (File.Exists(fullPath))
                {
                    IFileSystem? fileSystem = TryGetUICommandsDirect(out IGitUICommands? commands)
                        ? commands.GetService<IFileSystem>()
                        : null;
                    return fileSystem?.FileInfo.New(fullPath).Length ?? new FileInfo(fullPath).Length;
                }
            }
            catch (Exception ex)
            {
                // Avalonia needs the owner dispatcher to present a modal message from a file load.
                await InvokeOnOwnerMainThreadAsync(() => MessageBoxes.Show(
                    this, $"{ex.Message}{Environment.NewLine}{fullPath}", TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error), cancellationToken);
            }

            // If the file does not exist, it doesn't matter what size we
            // return as nothing will be shown anyway.
            return 0;
        }
    }

    private async Task ShowOrDeferAsync(long contentLength, Func<Task> showFunc, CancellationToken cancellationToken)
    {
        // 0 means the file size limit is disabled
        int maxMb = AppSettings.MaxDiffFileSizeMb;
        long maxLength = maxMb == 0 ? long.MaxValue : maxMb * 1024 * 1024;

        if (contentLength > maxLength)
        {
            await ShowTextAsync(
                fileName: null, string.Empty, item: null, line: null, openWithDifftool: null, checkGitAttributes: false, cancellationToken);
            await InvokeOnOwnerMainThreadAsync(() =>
            {
                Refresh();
                _NO_TRANSLATE_lblShowPreview.Content = string.Format(
                    _largeFileSizeWarning.Text,
                    contentLength / (1024d * 1024));
                _NO_TRANSLATE_lblShowPreview.IsVisible = true;
                _deferShowFunc = showFunc;
            }, cancellationToken);
            return;
        }

        await InvokeOnOwnerMainThreadAsync(() =>
        {
            _NO_TRANSLATE_lblShowPreview.IsVisible = false;
            _deferShowFunc = null;
        }, cancellationToken);
        await showFunc();
    }

    // Avalonia's bitmap decoder handles icons and ordinary images through one stream API.
    private static Bitmap CreateImage(string fileName, Stream stream)
    {
        try
        {
            return new Bitmap(stream);
        }
        catch (ArgumentException) when (fileName.EndsWith(".avif", StringComparison.OrdinalIgnoreCase))
        {
            stream.Position = 0;

            // Use libvips as fallback for formats Avalonia's Skia decoder doesn't support (e.g. AVIF).
            try
            {
                return CreateImageFromAvif();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"The display of image '{fileName}' failed in the bundled AVIF codec.\n{ex.Message}");
                throw;
            }
        }

        Bitmap CreateImageFromAvif()
        {
            using NetVips.Image image = NetVips.Image.HeifloadStream(stream, n: 1);
            using MemoryStream pngStream = new();
            image.PngsaveStream(pngStream);
            pngStream.Position = 0;

            // Avalonia's bitmap owns the decoded image, so we can dispose the MemoryStream.
            return new Bitmap(pngStream);
        }
    }

    private void OnIgnoreWhitespaceChanged()
    {
        UpdateDiffOptionState();
    }

    /// <summary>
    /// Reset internal status for the new file.
    /// </summary>
    /// <param name="viewMode">Requested mode to view.</param>
    /// <param name="fileName">Filename to present, for highlighting etc.</param>
    /// <param name="item">Metadata for linepatching.</param>
    /// <param name="text">Metadata for linepatching.</param>
    private void ResetView(
        ViewMode viewMode,
        string? fileName,
        FileStatusItem? item = null,
        Action? openWithDifftool = null,
        string? text = null)
    {
        _viewMode = viewMode;
        _fileName = fileName;
        _viewItem = item;
        _openWithDifftool = openWithDifftool;
        _deferShowFunc = null;
        _NO_TRANSLATE_lblShowPreview.IsVisible = false;

        // Override the set view mode
        if (_viewMode == ViewMode.Text
            && !string.IsNullOrEmpty(fileName)
            && (fileName.EndsWith(".diff", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".patch", StringComparison.OrdinalIgnoreCase)))
        {
            _viewMode = ViewMode.FixedDiff;
        }

        bool hasModule = TryGetUICommandsDirect(out _);
        string? fullPath = hasModule ? _fullPathResolver.Resolve(fileName) : null;
        SupportLinePatching =

            // Diffs, currently requires that the file to update exists.
            // Combined diffs (merge commits, "@@@" headers) are display-only and cannot be applied.
            ((_viewMode.IsNormalDiffView() && _viewMode != ViewMode.CombinedDiff
                    && (text?.Contains("@@", StringComparison.Ordinal) ?? false)
                    && AppSettings.DiffDisplayAppearance != DiffDisplayAppearance.GitWordDiff
                    && File.Exists(fullPath))

                // Added files, i.e. new or copied ones: patching only applies for an artificial
                // revision, or if the file does not exist
                || (item?.Item.IsAdded is true
                    && (item.Item.Staged is StagedStatus.WorkTree or StagedStatus.Index
                        || !File.Exists(fullPath))))

            // No patching allowed if no worktree
            && hasModule
            && !Module.IsBareRepository();
        AllowLinePatching = SupportLinePatching;

        ClearImage();
        PictureBox.IsVisible = _viewMode == ViewMode.Image;
        TextEditor.IsVisible = _viewMode != ViewMode.Image;
        ClearDiffHighlighting();
        SetVisibilityDiffContextMenu(_viewMode);
        ApplySyntaxHighlighting();
    }

    // Avalonia uses cancellable asynchronous loaders and applies the result on the owning dispatcher.
    private async Task ViewItemAsync(string fileName,
        bool isSubmodule,
        Func<Task<Bitmap?>> getImage,
        Func<Task<(string Text, byte[] Preamble)>> getFileText,
        Func<string> getSubmoduleText,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await InvokeOnOwnerMainThreadAsync(() => FilePreamble = null, cancellationToken);

        if (isSubmodule)
        {
            string text = await Task.Run(getSubmoduleText, cancellationToken);
            await ShowOrDeferAsync(
                text.Length,
                () => ShowTextAsync(fileName, text, item, line: null, openWithDifftool, checkGitAttributes: false, cancellationToken),
                cancellationToken);
        }
        else if (FileHelper.IsImage(fileName))
        {
            Bitmap? image = await getImage();
            if (image is not null)
            {
                await ShowImageAsync(fileName, item, image, openWithDifftool, cancellationToken);
                return;
            }

            (string text, byte[] preamble) = await getFileText();
            await InvokeOnOwnerMainThreadAsync(() =>
            {
                FilePreamble = preamble;
                ResetView(ViewMode.Text, fileName, item, openWithDifftool);
                DisplayAsHexDump(_cannotViewImage.Text, fileName, text, openWithDifftool);
                TextLoaded?.Invoke(this, EventArgs.Empty);
            }, cancellationToken);
        }
        else
        {
            (string text, byte[] preamble) = await getFileText();
            await InvokeOnOwnerMainThreadAsync(() => FilePreamble = preamble, cancellationToken);
            await ShowOrDeferAsync(
                text.Length,
                () => ShowTextAsync(fileName, text, item, line, openWithDifftool, checkGitAttributes: true, cancellationToken),
                cancellationToken);
        }
    }

    private static string ToHexDump(string text, StringBuilder str, int columnWidth = 8, int columnCount = 2)
    {
        if (text.Length == 0)
        {
            return string.Empty;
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

                    str.Append(i < text.Length ? ((byte)text[i]).ToString("X2") : "  ");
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
        increaseNumberOfLinesToolStripMenuItem.IsEnabled = !ShowEntireFile;
        decreaseNumberOfLinesToolStripMenuItem.IsEnabled = !ShowEntireFile;
        increaseNumberOfLines.IsEnabled = !ShowEntireFile;
        decreaseNumberOfLines.IsEnabled = !ShowEntireFile;
    }

    private void ToggleNonPrintingChars(bool show)
    {
        const string endOfLineGlyph = "¶";
        TextEditor.Options.ShowSpaces = show;
        TextEditor.Options.ShowTabs = show;
        TextEditor.Options.ShowEndOfLine = show;
        TextEditor.Options.EndOfLineCRLFGlyph = AppSettings.ShowEolMarkerAsGlyph ? endOfLineGlyph : "\\r\\n";
        TextEditor.Options.EndOfLineCRGlyph = AppSettings.ShowEolMarkerAsGlyph ? endOfLineGlyph : "\\r";
        TextEditor.Options.EndOfLineLFGlyph = AppSettings.ShowEolMarkerAsGlyph ? endOfLineGlyph : "\\n";
        showNonprintableCharactersToolStripMenuItem.IsChecked = show;
        SetToolbarChecked(showNonPrintChars, show);
    }

    // Event handlers
    private void OnUICommandsChanged(object? sender, GitUICommandsChangedEventArgs? e)
    {
        IGitUICommands? commands = (sender as IGitUICommandsSource)?.UICommands;
        BindSettingsCommands(commands);
        if (commands is not null)
        {
            UICommands_PostSettings(commands, null);
        }

        Encoding = null;
    }

    private void UICommands_PostSettings(object? sender, GitUIPostActionEventArgs? e)
    {
        Dispatcher.UIThread.Post(() => VRulerPosition = AppSettings.DiffVerticalRulerPosition);
    }

    private void IgnoreWhitespaceAtEolToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        IgnoreWhitespace = IgnoreWhitespace == IgnoreWhitespaceKind.Eol
            ? IgnoreWhitespaceKind.None
            : IgnoreWhitespaceKind.Eol;
        OnIgnoreWhitespaceChanged();
        OnExtraDiffArgumentsChanged();
    }

    private void IgnoreWhitespaceChangesToolStripMenuItemClick(object? sender, EventArgs e)
    {
        IgnoreWhitespace = IgnoreWhitespace == IgnoreWhitespaceKind.Change
            ? IgnoreWhitespaceKind.None
            : IgnoreWhitespaceKind.Change;
        OnIgnoreWhitespaceChanged();
        OnExtraDiffArgumentsChanged();
    }

    private void IncreaseNumberOfLinesToolStripMenuItemClick(object? sender, EventArgs e)
    {
        NumberOfContextLines++;
        AppSettings.NumberOfContextLines = NumberOfContextLines;
        OnExtraDiffArgumentsChanged();
    }

    private void DecreaseNumberOfLinesToolStripMenuItemClick(object? sender, EventArgs e)
    {
        NumberOfContextLines = Math.Max(0, NumberOfContextLines - 1);
        AppSettings.NumberOfContextLines = NumberOfContextLines;
        OnExtraDiffArgumentsChanged();
    }

    private void ShowSyntaxHighlighting_Click(object? sender, EventArgs e)
    {
        ShowSyntaxHighlightingInDiff = !ShowSyntaxHighlightingInDiff;
        UpdateSyntaxHighlightingToggleState();
        AppSettings.ShowSyntaxHighlightingInDiff.Value = ShowSyntaxHighlightingInDiff;
        ApplySyntaxHighlighting();
        OnExtraDiffArgumentsChanged();
    }

    private void ShowEntireFileToolStripMenuItemClick(object? sender, EventArgs e)
    {
        ShowEntireFile = !ShowEntireFile;
        AppSettings.ShowEntireFile.Value = ShowEntireFile;
        UpdateDiffOptionState();
        OnExtraDiffArgumentsChanged();
    }

    private void ResetPatchAppearanceToolStripMenuItemClick(object? sender, EventArgs e)
    {
        // Avalonia Click events also bubble from submenu items.
        if (e is RoutedEventArgs routedEvent && routedEvent.Source != sender)
        {
            return;
        }

        // The other settings toggle, this just resets the appearance
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        UpdateDiffOptionState();
        OnExtraDiffArgumentsChanged();
    }

    private void ToggleGitWordColoringToolStripMenuItemClick(object? sender, EventArgs e)
    {
        AppSettings.DiffDisplayAppearance.Value = AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.GitWordDiff
            ? DiffDisplayAppearance.Patch
            : DiffDisplayAppearance.GitWordDiff;
        UpdateDiffOptionState();
        OnExtraDiffArgumentsChanged();
    }

    private void ToggleDifftasticToolStripMenuItemClick(object? sender, EventArgs e)
    {
        AppSettings.DiffDisplayAppearance.Value = AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.Difftastic
            ? DiffDisplayAppearance.Patch
            : DiffDisplayAppearance.Difftastic;
        UpdateDiffOptionState();
        OnExtraDiffArgumentsChanged();
    }

    private void _continuousScrollEventManager_BottomScrollReached(object? sender, EventArgs e)
        => BottomScrollReached?.Invoke(sender, e);

    private void _continuousScrollEventManager_TopScrollReached(object? sender, EventArgs e)
        => TopScrollReached?.Invoke(sender, e);

    private void llShowPreview_LinkClicked(object? sender, EventArgs e)
    {
        Func<Task>? show = _deferShowFunc;
        _deferShowFunc = null;
        _NO_TRANSLATE_lblShowPreview.IsVisible = false;
        if (show is not null)
        {
            this.InvokeAndForget(show);
        }
    }

    private void PictureBox_MouseWheel(object? sender, PointerWheelEventArgs e)
        => e.Handled = RaiseContinuousScroll(e.Delta.Y, e.KeyModifiers);

    private void OnUICommandsSourceSet(object? sender, GitUICommandsSourceEventArgs e)
    {
        _commandsSource = e.GitUICommandsSource;
        UICommandsSource.UICommandsChanged += OnUICommandsChanged;
        OnUICommandsChanged(UICommandsSource, null);
        ApplyRuntimeStateIfVisible();
    }

    private void TreatAllFilesAsTextToolStripMenuItemClick(object? sender, EventArgs e)
    {
        TreatAllFilesAsText = !TreatAllFilesAsText;
        treatAllFilesAsTextToolStripMenuItem.IsChecked = TreatAllFilesAsText;
        OnExtraDiffArgumentsChanged();
    }

    private void settingsButton_Click(object? sender, EventArgs e)
    {
        if (TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            commands.StartSettingsDialog(GetOwner(), DiffViewerSettingsPage.GetPageReference());
        }
    }

    private void IgnoreAllWhitespaceChangesToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        IgnoreWhitespace = IgnoreWhitespace == IgnoreWhitespaceKind.AllSpace
            ? IgnoreWhitespaceKind.None
            : IgnoreWhitespaceKind.AllSpace;
        OnIgnoreWhitespaceChanged();
        OnExtraDiffArgumentsChanged();
    }

    private void stageSelectedLinesToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        StageSelectedLines();
    }

    private void unstageSelectedLinesToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        UnstageSelectedLines();
    }

    private void stageHunkToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        StageHunk();
    }

    private void unstageHunkToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        UnstageHunk();
    }

    private void resetHunkToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        ResetHunk();
    }

    private void resetSelectedLinesToolStripMenuItem_Click(object? sender, EventArgs e)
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
    public ObjectId GetUpdateTreeId(
        GitItemStatus file,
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
        }
        else
        {
            ApplySelectedLines(allFile: false, reverse: false);
        }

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
        }
        else
        {
            ApplySelectedLines(allFile: false, reverse: true);
        }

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
            byte[] filePreamble = FilePreamble ?? throw new InvalidOperationException("The new file preamble was not loaded.");
            ObjectId itemBlobId = GetUpdateTreeId(_viewItem.Item, _viewItem.SecondRevision.ObjectId);
            patch = PatchManager.GetSelectedLinesAsNewPatch(
                Module,
                _viewItem.Item.Name,
                text,
                selectionPosition,
                selectionLength,
                Encoding,
                reset: false,
                filePreamble,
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
            { !stage, "--reverse" },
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
        // reload not completed
        if (!AllowLinePatching || _viewItem is not { } viewItem)
        {
            return;
        }

        IGitModule module = Module;
        ITextSourceVersion reviewedVersion = TextEditor.Document.Version;
        string text = GetText();
        if (GetPatchRange(text, hunk) is not (int selectionPosition, int selectionLength))
        {
            return;
        }

        Encoding encoding = Encoding;

        // Reset only on an explicit confirmation, so that cancelling declines the destructive action
        _NO_TRANSLATE_resetSelectedLinesConfirmationDialog.Text = hunk
            ? TranslatedStrings.ResetHunkConfirmation
            : TranslatedStrings.ResetSelectedLinesConfirmation;
        if (TaskDialog.ShowDialog(GetOwner(), _NO_TRANSLATE_resetSelectedLinesConfirmationDialog) != TaskDialogButton.Yes)
        {
            return;
        }

        // The native dialog can dispatch a repository or diff refresh while it is open.
        if (_isDisposed
            || !AllowLinePatching
            || !ReferenceEquals(_viewItem, viewItem)
            || !ReferenceEquals(TextEditor.Document.Version, reviewedVersion)
            || !TryGetUICommandsDirect(out IGitUICommands? commands)
            || !ReferenceEquals(commands.Module, module))
        {
            return;
        }

        byte[]? patch;
        bool currentItemStaged = viewItem.SecondRevision.ObjectId == ObjectId.IndexId;
        if (viewItem.Item.IsNew)
        {
            byte[] filePreamble = FilePreamble ?? throw new InvalidOperationException("The new file preamble was not loaded.");
            ObjectId itemBlobId = GetUpdateTreeId(viewItem.Item, viewItem.SecondRevision.ObjectId);
            patch = PatchManager.GetSelectedLinesAsNewPatch(
                module,
                viewItem.Item.Name,
                text,
                selectionPosition,
                selectionLength,
                encoding,
                reset: true,
                filePreamble,
                itemBlobId.ToString());
        }
        else if (currentItemStaged)
        {
            patch = PatchManager.GetSelectedLinesAsPatch(
                text,
                selectionPosition,
                selectionLength,
                isIndex: true,
                encoding,
                reset: true,
                viewItem.Item.IsNew,
                viewItem.Item.IsRenamed);
        }
        else
        {
            patch = PatchManager.GetResetWorkTreeLinesAsPatch(
                text,
                selectionPosition,
                selectionLength,
                encoding);
        }

        if (patch?.Length is not > 0)
        {
            return;
        }

        GitArgumentBuilder args = new("apply")
        {
            "--whitespace=nowarn",
            { currentItemStaged, "--reverse --index" },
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

        string text = GetText();
        (int Position, int Length)? range = allFile ? (0, text.Length) : GetPatchRange(text, hunk);
        if (range is not (int selectionStart, int selectionLength) || (allFile && selectionLength == 0))
        {
            return;
        }

        byte[]? patch;
        if (_viewItem.Item.IsNew)
        {
            byte[] filePreamble = FilePreamble ?? throw new InvalidOperationException("The new file preamble was not loaded.");
            ObjectId itemBlobId = reverse
                ? GetUpdateTreeId(_viewItem.Item, _viewItem.SecondRevision.ObjectId)
                : default;
            patch = PatchManager.GetSelectedLinesAsNewPatch(
                Module,
                _viewItem.Item.Name,
                text,
                selectionStart,
                selectionLength,
                Encoding,
                reset: reverse,
                filePreamble,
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
            "--whitespace=nowarn",
        };
        ProcessApplyOutput(args, patch);
    }

    private void ProcessApplyOutput(GitArgumentBuilder args, byte[] patch, bool patchUpdateDiff = false)
    {
        // TODO Cleanup the handling and separate AllOutput to StandardOutput/StandardError
        ExecutionResult result = Module.GitExecutable.Execute(
            args,
            inputWriter => inputWriter.BaseStream.Write(patch),
            throwOnErrorExit: false,
            cancellationToken: CancellationToken.None);
        string output = result.AllOutput.Trim();

        // remove file mode warnings
        output = GitProcessEnvironment.FilterPatchFileModeWarnings(output, FileModeWarningRegex.IsMatch);

        if (!result.ExitedSuccessfully
            && (patchUpdateDiff || !MergeConflictHandler.HandleMergeConflicts(UICommands, GetOwner(), false, false)))
        {
            MessageBoxes.Show(
                GetOwner(),
                $"{output}{Environment.NewLine}{Environment.NewLine}{Encoding.GetString(patch)}",
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
        }
        else if (!result.ExitedSuccessfully
                 || output.StartsWith("error: ", StringComparison.Ordinal)
                 || output.StartsWith("warning: ", StringComparison.Ordinal))
        {
            // git-apply may fail on first attempt but succeed in subsequent attempts
            // Trace such occurrences that may be interesting, some of these should maybe be presented to the user
            System.Diagnostics.Trace.WriteLineIf(
                !string.IsNullOrWhiteSpace(output),
                $"Patch output: {result.ExitCode}:{output} for: git {args}");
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
    private void CopyToolStripMenuItemClick(object? sender, EventArgs e)
    {
        string code = GetSelectedText();
        if (string.IsNullOrEmpty(code))
        {
            return;
        }

        if (_viewMode.IsDiffView() && _viewMode != ViewMode.Difftastic)
        {
            int position = GetSelectionPosition();
            string fileText = GetText();
            int hunkPosition = fileText.IndexOf("\n@@", StringComparison.Ordinal);
            if (hunkPosition <= position)
            {
                // if header is selected then don't remove diff extra chars
                // for range-diff, copy all info (hpos will never match)
                // add artificial space if selected text is not starting from line beginning, it will be removed later
                if (position > 0 && fileText[position - 1] != '\n')
                {
                    code = " " + code;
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
    private void CopyPatchToolStripMenuItemClick(object? sender, EventArgs e)
    {
        string text = GetSelectedText();
        if (string.IsNullOrEmpty(text))
        {
            text = GetText();
        }

        if (!string.IsNullOrEmpty(text))
        {
            ClipboardUtil.TrySetText(text);
        }
    }

    private void copyNewVersionToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        internalFileViewer.CopyNotStartingWith('-');
    }

    private void copyOldVersionToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        internalFileViewer.CopyNotStartingWith('+');
    }

    /// <summary>
    /// Go to next change
    /// For normal diffs, this is the next block of lines with a difference.
    /// For range-diff, it is the next commit summary header.
    /// </summary>
    private void NextChangeButtonClick(object? sender, EventArgs e)
    {
        FocusViewer();
        internalFileViewer.GoToNextChange(NumberOfContextLines);
    }

    private void PreviousChangeButtonClick(object? sender, EventArgs e)
    {
        FocusViewer();
        internalFileViewer.GoToPreviousChange(NumberOfContextLines);
    }

    private void ContinuousScrollToolStripMenuItemClick(object? sender, EventArgs e)
    {
        AppSettings.AutomaticContinuousScroll.Value = !AppSettings.AutomaticContinuousScroll;
        automaticContinuousScrollToolStripMenuItem.IsChecked = AppSettings.AutomaticContinuousScroll;
    }

    private void ShowNonprintableCharactersToolStripMenuItemClick(object? sender, EventArgs e)
    {
        bool show = !TextEditor.Options.ShowEndOfLine;
        ToggleNonPrintingChars(show);
        AppSettings.ShowNonPrintingChars.Value = show;
    }

    private void FindToolStripMenuItemClick(object? sender, EventArgs e)
    {
        Find(sender == replaceToolStripMenuItem);
    }

    private void encodingToolStripComboBox_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_updatingEncoding || encodingToolStripComboBox.SelectedItem is not string encodingName)
        {
            return;
        }

        Encoding encoding = GetAvailableEncodings()
            .FirstOrDefault(candidate => candidate.EncodingName == encodingName)
            ?? Module.FilesEncoding;
        if (encoding.Equals(Encoding))
        {
            return;
        }

        Encoding = encoding;
        OnExtraDiffArgumentsChanged();
    }

    // Avalonia reports visibility changes through PropertyChanged.
    private void fileviewerToolbar_VisibleChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && fileviewerToolbar.IsVisible && TryGetUICommandsDirect(out _))
        {
            _ = Encoding;
            UpdateEncodingSelection();
        }
    }

    private void goToLineToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        using FormGoToLine formGoToLine = new();
        formGoToLine.SetMaxLineNumber(MaxLineNumber);
        if (formGoToLine.ShowDialog(ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window) == WinFormsShims.DialogResult.OK)
        {
            GoToLine(formGoToLine.GetLineNumber());
        }
    }

    /// <summary>Gets the persisted hotkey category name.</summary>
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
            case Command.Find:
                Find(replace: false);
                break;
            case Command.Replace:
                if (!IsReadOnly)
                {
                    Find(replace: true);
                }

                break;
            case Command.FindNextOrOpenWithDifftool:
                internalFileViewer.InvokeAndForget(() => internalFileViewer.FindNextAsync(searchForwardOrOpenWithDifftool: true));
                break;
            case Command.FindPrevious:
                internalFileViewer.InvokeAndForget(() => internalFileViewer.FindNextAsync(searchForwardOrOpenWithDifftool: false));
                break;
            case Command.GoToLine:
                return PerformClickIfAvailable(goToLineToolStripMenuItem);
            case Command.IncreaseNumberOfVisibleLines:
                return PerformClickIfAvailable(increaseNumberOfLinesToolStripMenuItem);
            case Command.DecreaseNumberOfVisibleLines:
                return PerformClickIfAvailable(decreaseNumberOfLinesToolStripMenuItem);
            case Command.ShowEntireFile:
                return PerformClickIfAvailable(showEntireFileToolStripMenuItem);
            case Command.ShowSyntaxHighlighting:
                return PerformClickIfAvailable(showSyntaxHighlightingToolStripMenuItem);
            case Command.ShowGitWordColoring:
                return PerformClickIfAvailable(showGitWordColoringToolStripMenuItem);
            case Command.ShowDifftastic:
                return PerformClickIfAvailable(showDifftasticToolStripMenuItem);
            case Command.TreatFileAsText:
                return PerformClickIfAvailable(treatAllFilesAsTextToolStripMenuItem);
            case Command.NextChange:
                return PerformClickIfAvailable(nextChangeButton);
            case Command.PreviousChange:
                return PerformClickIfAvailable(previousChangeButton);
            case Command.NextOccurrence:
                internalFileViewer.GoToNextOccurrence();
                break;
            case Command.PreviousOccurrence:
                internalFileViewer.GoToPreviousOccurrence();
                break;
            case Command.StageLines:
                return StageSelectedLines();
            case Command.UnstageLines:
                return UnstageSelectedLines();
            case Command.StageHunk:
                return StageHunk();
            case Command.UnstageHunk:
                return UnstageHunk();
            case Command.ResetLines:
                return ResetSelectedLines();
            case Command.ResetHunk:
                return ResetHunk();
            case Command.IgnoreAllWhitespace:
                return PerformClickIfAvailable(ignoreAllWhitespaceChangesToolStripMenuItem);
            default:
                return base.ExecuteCommand(cmd);
        }

        return true;

        static bool PerformClickIfAvailable(Control item)
        {
            if (item.IsEnabled && item.IsVisible)
            {
                // Avalonia uses local visibility and the native routed Click for menu and toolbar availability.
                item.RaiseEvent(new RoutedEventArgs(item is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
                return true;
            }

            // Don't handle the hotkey to let the control handle it if an action is bound to it
            return false;
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FileViewer _fileViewer;

        public TestAccessor(FileViewer fileViewer)
        {
            _fileViewer = fileViewer;
        }

        public MenuItem CopyToolStripMenuItem => _fileViewer.copyToolStripMenuItem;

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
        public Button IgnoreWhitespaceAtEolButton => _fileViewer.ignoreWhitespaceAtEol;
        public MenuItem IgnoreWhitespaceAtEolMenuItem => _fileViewer.ignoreWhitespaceAtEolToolStripMenuItem;

        public Button IgnoreWhiteSpacesButton => _fileViewer.ignoreWhiteSpaces;
        public MenuItem IgnoreWhiteSpacesMenuItem => _fileViewer.ignoreWhitespaceChangesToolStripMenuItem;

        public Button IgnoreAllWhitespacesButton => _fileViewer.ignoreAllWhitespaces;
        public MenuItem IgnoreAllWhitespacesMenuItem => _fileViewer.ignoreAllWhitespaceChangesToolStripMenuItem;

        internal bool ExecuteCommand(Command command) => _fileViewer.ExecuteCommand((int)command);

        internal void IgnoreWhitespaceAtEolToolStripMenuItem_Click(object? sender, EventArgs e) => _fileViewer.IgnoreWhitespaceAtEolToolStripMenuItem_Click(sender, e);
        internal void IgnoreWhitespaceChangesToolStripMenuItemClick(object? sender, EventArgs e) => _fileViewer.IgnoreWhitespaceChangesToolStripMenuItemClick(sender, e);
        internal void IgnoreAllWhitespaceChangesToolStripMenuItem_Click(object? sender, EventArgs e) => _fileViewer.IgnoreAllWhitespaceChangesToolStripMenuItem_Click(sender, e);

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

        // parity-scaffolding: exercises the original preview decision without allocating large test files.
        internal Task ShowOrDeferAsync(long contentLength, Func<Task> showFunc)
            => _fileViewer.ShowOrDeferAsync(contentLength, showFunc, CancellationToken.None);

        // parity-scaffolding: verifies the preview decision directly, alongside native viewer tests.
        public bool IsShowDeferred => _fileViewer._deferShowFunc is not null;
    }

    internal ThemeAwareTextEditor TextEditor => internalFileViewer.Editor;

    public int VRulerPosition
    {
        get => TextEditor.Options.ShowColumnRulers
            ? TextEditor.Options.ColumnRulerPositions.FirstOrDefault()
            : 0;
        set
        {
            TextEditor.Options.ShowColumnRulers = value > 0;
            TextEditor.Options.ColumnRulerPositions = value > 0 ? [value] : [];
        }
    }

    /// <summary>
    ///  Shows a unified diff (patch) text.
    /// </summary>
    public void ViewPatch(string? text)
    {
        ViewPatch(text, useGitColoring: false);
    }

    /// <summary>
    /// Shows a patch using Git's ANSI coloring, combined-diff parsing, or word-diff parsing.
    /// </summary>
    public void ViewPatch(string? text, bool useGitColoring, bool isCombinedDiff = false, bool isGitWordDiff = false)
    {
        CancelPendingView();
        ResetView(isCombinedDiff ? ViewMode.CombinedDiff : ViewMode.Diff, fileName: null, text: text);
        string parsedText = text ?? string.Empty;
        DiffHighlightService highlightService = isCombinedDiff
            ? new CombinedDiffHighlightService(ref parsedText, useGitColoring)
            : new PatchHighlightService(ref parsedText, useGitColoring, isGitWordDiff);
        if (!SetDiffText(parsedText, highlightService, showLeftColumn: true))
        {
            internalFileViewer.GoToFirstChange(NumberOfContextLines);
        }

        TextLoaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///  Shows plain text without diff coloring, like the WinForms text mode.
    /// </summary>
    public Task ViewTextAsync(string? fileName, string text, CancellationToken cancellationToken)
        => ViewTextAsync(fileName, text, item: null, line: null, openWithDifftool: null, checkGitAttributes: false, cancellationToken);

    private bool SetText(string? text)
    {
        return internalFileViewer.SetText(
            text ?? string.Empty,
            _openWithDifftool,
            _viewMode,
            useGitColoring: false,
            contentIdentification: _fileName);
    }

    private async Task ViewGitItemCoreAsync(
        GitItemStatus file,
        ObjectId objectId,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        CancellationToken viewToken)
    {
        ObjectId blobId = GetUpdateTreeId(file, objectId, viewToken);
        if (blobId.IsZero)
        {
            await ViewFileCoreAsync(file.Name, file.IsSubmodule, item, line, openWithDifftool, viewToken);
            return;
        }

        await ViewItemAsync(
            file.Name,
            file.IsSubmodule,
            getImage: () => LoadBlobImageAsync(file.Name, blobId, viewToken),
            getFileText: async () => (await LoadBlobTextAsync(file.Name, blobId, viewToken), []),
            getSubmoduleText: () => SubmoduleResources.GetSubmoduleText(Module, file.Name.TrimEnd('/'), blobId.ToString()),
            item: item,
            line: line,
            openWithDifftool: openWithDifftool,
            cancellationToken: viewToken);
    }

    private async Task ViewFileCoreAsync(
        string fileName,
        bool isSubmodule,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        CancellationToken viewToken)
    {
        viewToken.ThrowIfCancellationRequested();
        string? fullPath = _fullPathResolver.Resolve(fileName);
        ArgumentNullException.ThrowIfNull(fullPath);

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
                string text = "Directory: " + fileName;
                await ShowOrDeferAsync(
                    text.Length,
                    () => ShowTextAsync(fileName, text, item: null, line: null, openWithDifftool: null, checkGitAttributes: false, viewToken),
                    viewToken);
                return;
            }

            isSubmodule = true;
        }

        if (!isSubmodule && !File.Exists(fullPath))
        {
            string text = $"File {fullPath} does not exist";
            await ShowOrDeferAsync(
                text.Length,
                () => ShowTextAsync(fileName, text, item: null, line: null, openWithDifftool: null, checkGitAttributes: false, viewToken),
                viewToken);
            return;
        }

        await ShowOrDeferAsync(
            fullPath,
            () => ViewItemAsync(
                fileName,
                isSubmodule,
                getImage: () => LoadFileImageAsync(fileName, fullPath, viewToken),
                getFileText: () => LoadFileTextAsync(fullPath, viewToken),
                getSubmoduleText: () => SubmoduleResources.GetSubmoduleText(Module, fileName.TrimEnd('/'), ""),
                item: item,
                line: line,
                openWithDifftool: openWithDifftool,
                cancellationToken: viewToken),
            viewToken);
    }

    private async Task ShowTextAsync(
        string? fileName,
        string text,
        FileStatusItem? item,
        int? line,
        Action? openWithDifftool,
        bool checkGitAttributes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Check for binary file. Using gitattributes could be misleading for a changed file,
        // but not much else can be done
        bool isBinary = (checkGitAttributes && FileHelper.IsBinaryFileName(Module, fileName))
                        || FileHelper.IsBinaryFileAccordingToContent(text);

        await InvokeOnOwnerMainThreadAsync(() =>
        {
            ResetView(ViewMode.Text, fileName, item, openWithDifftool);
            if (isBinary)
            {
                try
                {
                    DisplayAsHexDump(_binaryFile.Text, fileName ?? string.Empty, text, openWithDifftool);
                }
                catch
                {
                    internalFileViewer.SetText(string.Format(_binaryFileDetected.Text, fileName), openWithDifftool);
                }
            }

            // If the file seem to be a diff, color with escape sequences if they exist
            else if (_viewMode == ViewMode.FixedDiff)
            {
                string parsedText = text;
                PatchHighlightService highlightService = new(ref parsedText, text.Contains('\u001b'), isGitWordDiff: false);
                SetDiffText(parsedText, highlightService, showLeftColumn: true);
            }
            else
            {
                SetText(text);
            }

            if (!isBinary && line is not null)
            {
                GoToLine(line.Value);
            }

            TextLoaded?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    private async Task ShowImageAsync(
        string fileName,
        FileStatusItem? item,
        Bitmap image,
        Action? openWithDifftool,
        CancellationToken cancellationToken)
    {
        Bitmap? imageToDispose = image;
        try
        {
            await InvokeOnOwnerMainThreadAsync(() =>
            {
                ResetView(ViewMode.Image, fileName, item, openWithDifftool);
                SetText(string.Empty);
                _image = imageToDispose;
                ImagePreview.Source = imageToDispose;
                imageToDispose = null;
            }, cancellationToken);
        }
        finally
        {
            imageToDispose?.Dispose();
        }
    }

    private async Task<string> LoadBlobTextAsync(string fileName, ObjectId blobId, CancellationToken cancellationToken)
    {
        // If the file blob seem to be a diff file, get also escape sequences, that possibly are stored in the diff
        // _viewMode is not set yet, similar check there
        bool stripAnsiEscapeCodes = string.IsNullOrEmpty(fileName)
            || (!fileName.EndsWith(".diff", StringComparison.OrdinalIgnoreCase)
                && !fileName.EndsWith(".patch", StringComparison.OrdinalIgnoreCase));
        return await Task.Run(
            () => Module.GetFileText(blobId, Encoding, stripAnsiEscapeCodes) ?? string.Empty,
            cancellationToken);
    }

    private async Task<Bitmap?> LoadBlobImageAsync(string fileName, ObjectId blobId, CancellationToken cancellationToken)
    {
        IGitModule module = Module;
        await TaskScheduler.Default.SwitchTo(alwaysYield: true);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using MemoryStream? stream = await module.GetFileStreamAsync(blobId.ToString(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return stream is null ? null : CreateImage(fileName, stream);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<Bitmap?> LoadFileImageAsync(string fileName, string fullPath, CancellationToken cancellationToken)
    {
        await TaskScheduler.Default.SwitchTo(alwaysYield: true);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using FileStream stream = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096, useAsync: true);
            using MemoryStream copy = new();
            await stream.CopyToAsync(copy, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            copy.Position = 0;
            return CreateImage(fileName, copy);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(string Text, byte[] Preamble)> LoadFileTextAsync(string fullPath, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096, useAsync: true);
        using StreamReader reader = EncodingFileReader.OpenStream(stream, Encoding);
        string content = await reader.ReadToEndAsync(cancellationToken);
        return (content, reader.CurrentEncoding.GetPreamble());
    }

    private CancellationToken BeginView(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        // The previous caller's callback cancels the current sequence token.
        // Remove it before publishing the replacement view token.
        _externalCancellationRegistration.Dispose();
        CancellationToken viewToken = _async.Next();
        _externalCancellationRegistration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(_async.CancelCurrent)
            : default;
        return viewToken;
    }

    private void CancelPendingView()
    {
        _externalCancellationRegistration.Dispose();
        _externalCancellationRegistration = default;

        // Avalonia can detach and later reattach this view.
        if (_isDisposed)
        {
            _async.Dispose();
        }
        else
        {
            _async.CancelCurrent();
        }

        _deferShowFunc = null;
        _NO_TRANSLATE_lblShowPreview.IsVisible = false;
    }

    private void ApplySyntaxHighlighting()
    {
        bool shouldHighlight = !string.IsNullOrEmpty(_fileName)
                               && (_viewMode == ViewMode.Text
                                   || (ShowSyntaxHighlightingInDiff && _viewMode.IsPartialTextView()));
        internalFileViewer.SetHighlightingForFile(shouldHighlight ? _fileName! : string.Empty);
    }

    private void BindSettingsCommands(IGitUICommands? commands)
    {
        if (ReferenceEquals(_settingsCommands, commands))
        {
            return;
        }

        if (_settingsCommands is not null)
        {
            _settingsCommands.PostSettings -= UICommands_PostSettings;
        }

        _settingsCommands = commands;
        if (_settingsCommands is not null)
        {
            _settingsCommands.PostSettings += UICommands_PostSettings;
        }
    }

    private void UpdateDiffOptionState()
    {
        showEntireFileToolStripMenuItem.IsChecked = ShowEntireFile;
        SetToolbarChecked(showEntireFileButton, ShowEntireFile);
        SetStateOfContextLinesButtons();

        bool ignoreEol = IgnoreWhitespace is IgnoreWhitespaceKind.Eol
            or IgnoreWhitespaceKind.Change
            or IgnoreWhitespaceKind.AllSpace;
        bool ignoreChanges = IgnoreWhitespace is IgnoreWhitespaceKind.Change
            or IgnoreWhitespaceKind.AllSpace;
        bool ignoreAll = IgnoreWhitespace == IgnoreWhitespaceKind.AllSpace;
        ignoreWhitespaceAtEolToolStripMenuItem.IsChecked = ignoreEol;
        ignoreWhitespaceChangesToolStripMenuItem.IsChecked = ignoreChanges;
        ignoreAllWhitespaceChangesToolStripMenuItem.IsChecked = ignoreAll;
        SetToolbarChecked(ignoreWhitespaceAtEol, ignoreEol);
        SetToolbarChecked(ignoreWhiteSpaces, ignoreChanges);
        SetToolbarChecked(ignoreAllWhitespaces, ignoreAll);
        showGitWordColoringToolStripMenuItem.IsChecked = AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.GitWordDiff;
        showDifftasticToolStripMenuItem.IsChecked = AppSettings.DiffDisplayAppearance == DiffDisplayAppearance.Difftastic;
        showPatchToolStripMenuItem.IsChecked = showGitWordColoringToolStripMenuItem.IsChecked != true
                                              && showDifftasticToolStripMenuItem.IsChecked != true;
        treatAllFilesAsTextToolStripMenuItem.IsChecked = TreatAllFilesAsText;
        AppSettings.IgnoreWhitespaceKind.Value = IgnoreWhitespace;
    }

    private void UpdateSyntaxHighlightingToggleState()
    {
        showSyntaxHighlightingToolStripMenuItem.IsChecked = ShowSyntaxHighlightingInDiff;
        SetToolbarChecked(showSyntaxHighlighting, ShowSyntaxHighlightingInDiff);
    }

    private static void SetToolbarChecked(Button button, bool isChecked)
    {
        if (isChecked)
        {
            if (!button.Classes.Contains("checked"))
            {
                button.Classes.Add("checked");
            }
        }
        else
        {
            button.Classes.Remove("checked");
        }
    }

    private void ClearImage()
    {
        ImagePreview.Source = null;
        _image?.Dispose();
        _image = null;
    }

    /// <summary>Shows the Find window for this editor.</summary>
    public void Find(bool replace)
    {
        internalFileViewer.Find(replace);
    }

    // AvaloniaEdit consumes Escape before it can bubble to the owning form.
    internal void ForwardEscapePressed(Action? handler)
    {
        if (handler is not null)
        {
            handler();
        }
        else if (TopLevel.GetTopLevel(this) is GitExtensionsFormBase owner)
        {
            owner.ProcessEditorEscape();
        }
    }

    /// <summary>Finds the next or previous occurrence using the current Find settings.</summary>
    public Task FindNextAsync(bool searchForwardOrOpenWithDifftool)
    {
        return internalFileViewer.FindNextAsync(searchForwardOrOpenWithDifftool);
    }

    private bool SetDiffText(string text, DiffHighlightService highlightService, bool showLeftColumn)
    {
        internalFileViewer.SetTextHighlightService(highlightService);
        _diffBackgroundRenderer.SetHighlightService(highlightService);
        _diffTextColorizer.SetHighlightService(highlightService);
        internalFileViewer.LineNumbersControl.DisplayLineNum(highlightService.LinesInfo, showLeftColumn);
        internalFileViewer.UpdateLineNumberVisibility();
        return SetText(text);
    }

    private void ClearDiffHighlighting()
    {
        internalFileViewer.SetTextHighlightService(TextHighlightService.Instance);
        _diffBackgroundRenderer.SetHighlightService(null);
        _diffTextColorizer.SetHighlightService(null);
        internalFileViewer.LineNumbersControl.Clear();
        internalFileViewer.UpdateLineNumberVisibility();
    }

    public int MaxLineNumber
    {
        get
        {
            if (internalFileViewer.DiffHighlightService is null)
            {
                return TextEditor.Document?.LineCount ?? 1;
            }

            IEnumerable<int> mappedLines = internalFileViewer.DiffHighlightService.LinesInfo.DiffLines.Values
                .SelectMany(line => new[] { line.LeftLineNumber, line.RightLineNumber })
                .Where(line => line != DiffLineInfo.NotApplicableLineNum);
            return mappedLines.DefaultIfEmpty(1).Max();
        }
    }

    /// <summary>
    ///  Redraws the text view, like the WinForms control method.
    /// </summary>
    public void Refresh()
    {
        TextEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        internalFileViewer.LineNumbersControl.InvalidateVisual();
    }

    private async Task InvokeOnOwnerMainThreadAsync(Action action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Dispatcher.CheckAccess())
        {
            action();
        }
        else if (MainThreadFactory is JoinableTaskFactory mainThreadFactory)
        {
            await mainThreadFactory.SwitchToMainThreadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            action();
        }
        else
        {
            await Dispatcher.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken);
        }
    }

    internal async Task<T> GetOnOwnerMainThreadAsync<T>(Func<T> action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Dispatcher.CheckAccess())
        {
            return action();
        }

        if (MainThreadFactory is JoinableTaskFactory mainThreadFactory)
        {
            await mainThreadFactory.SwitchToMainThreadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return action();
        }

        return await Dispatcher.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken);
    }

    /// <summary>Gets the number of document lines.</summary>
    public int TotalNumberOfLines => internalFileViewer.TotalNumberOfLines;

    private WinFormsShims.IWin32Window? GetOwner()
        => ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window;

    /// <summary>
    ///  Focuses the text editor hosted by this viewer.
    /// </summary>
    public void FocusViewer()
    {
        if (!TextEditor.TextArea.Focus())
        {
            Dispatcher.UIThread.Post(() => TextEditor.TextArea.Focus());
        }
    }

    // Avalonia's tunnel preserves WinForms ProcessCmdKey precedence over editor input.
    private void TextEditor_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!_hotkeysLoaded)
        {
            ReloadHotkeys();
        }

        if (ProcessHotkey(KeysMapper.ToKeys(e)))
        {
            e.Handled = true;
        }
    }

    private void UpdateEncodingSelection()
    {
        void Update()
        {
            _updatingEncoding = true;
            try
            {
                encodingToolStripComboBox.SelectedItem = _encoding?.EncodingName;
                if (_encoding is null)
                {
                    encodingToolStripComboBox.SelectedIndex = -1;
                }
            }
            finally
            {
                _updatingEncoding = false;
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Update();
        }
        else
        {
            Dispatcher.UIThread.Post(Update);
        }
    }

    private static IReadOnlyList<Encoding> GetAvailableEncodings()
    {
        if (AppSettings.AvailableEncodings.Count > 0)
        {
            return [.. AppSettings.AvailableEncodings.Values];
        }

        return
        [
            .. new Encoding[]
            {
                Encoding.Default,
                Encoding.ASCII,
                Encoding.Unicode,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            }.DistinctBy(encoding => encoding.WebName),
        ];
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddToolTip(nameof(nextChangeButton), "Next change");
        AddToolTip(nameof(previousChangeButton), "Previous change");
        AddToolTip(nameof(increaseNumberOfLines), "Increase the number of lines of context");
        AddToolTip(nameof(decreaseNumberOfLines), "Decrease the number of lines of context");
        AddToolTip(nameof(showEntireFileButton), "Show entire file");
        translation.AddTranslationItem(
            nameof(FileViewer),
            nameof(showNonPrintChars),
            "ToolTipText",
            "Show nonprinting characters");
        translation.AddTranslationItem(
            nameof(FileViewer),
            nameof(showSyntaxHighlighting),
            "ToolTipText",
            "Show syntax highlighting");
        AddToolTip(nameof(ignoreWhitespaceAtEol), "Ignore whitespace changes at end of line");
        AddToolTip(nameof(ignoreWhiteSpaces), "Ignore changes in amount of whitespace");
        AddToolTip(nameof(ignoreAllWhitespaces), "Ignore all whitespace changes");
        AddToolTip(nameof(settingsButton), "Settings");

        void AddToolTip(string name, string source)
            => translation.AddTranslationItem(nameof(FileViewer), name, "ToolTipText", source);
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        SetTranslatedToolTip(nextChangeButton, nameof(nextChangeButton), "Next change");
        SetTranslatedToolTip(previousChangeButton, nameof(previousChangeButton), "Previous change");
        SetTranslatedToolTip(increaseNumberOfLines, nameof(increaseNumberOfLines), "Increase the number of lines of context");
        SetTranslatedToolTip(decreaseNumberOfLines, nameof(decreaseNumberOfLines), "Decrease the number of lines of context");
        SetTranslatedToolTip(showEntireFileButton, nameof(showEntireFileButton), "Show entire file");
        SetTranslatedToolTip(showNonPrintChars, nameof(showNonPrintChars), "Show nonprinting characters");
        SetTranslatedToolTip(showSyntaxHighlighting, nameof(showSyntaxHighlighting), "Show syntax highlighting");
        SetTranslatedToolTip(ignoreWhitespaceAtEol, nameof(ignoreWhitespaceAtEol), "Ignore whitespace changes at end of line");
        SetTranslatedToolTip(ignoreWhiteSpaces, nameof(ignoreWhiteSpaces), "Ignore changes in amount of whitespace");
        SetTranslatedToolTip(ignoreAllWhitespaces, nameof(ignoreAllWhitespaces), "Ignore all whitespace changes");
        SetTranslatedToolTip(settingsButton, nameof(settingsButton), "Settings");
        automaticContinuousScrollToolStripMenuItem.Header = TranslatedStrings.ContScrollToNextFileOnlyWithAlt;
        if (_hotkeysLoaded)
        {
            // Framework constraint: Avalonia tooltips are translated explicitly, after the
            // hotkey suffix was first applied. Restore the source ToolStrip tooltip order.
            UpdateTooltipWithShortcut(nextChangeButton, Command.NextChange);
            UpdateTooltipWithShortcut(previousChangeButton, Command.PreviousChange);
            UpdateTooltipWithShortcut(increaseNumberOfLines, Command.IncreaseNumberOfVisibleLines);
            UpdateTooltipWithShortcut(decreaseNumberOfLines, Command.DecreaseNumberOfVisibleLines);
            UpdateTooltipWithShortcut(showEntireFileButton, Command.ShowEntireFile);
            UpdateTooltipWithShortcut(showSyntaxHighlighting, Command.ShowSyntaxHighlighting);
            UpdateTooltipWithShortcut(ignoreAllWhitespaces, Command.IgnoreAllWhitespace);
        }

        return;

        void SetTranslatedToolTip(Control control, string name, string source)
        {
            string text = translation.TranslateItem(
                nameof(FileViewer),
                name,
                "ToolTipText",
                () => source) ?? source;
            if (ToolTip.GetTip(control) is TextBlock textBlock)
            {
                textBlock.Text = text;
            }
            else
            {
                ToolTip.SetTip(control, new TextBlock { Text = text });
            }
        }
    }

    private bool RaiseContinuousScroll(double delta, KeyModifiers keyModifiers)
    {
        if (keyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return false;
        }

        if (delta > 0)
        {
            return _continuousScrollEventManager.RaiseTopScrollReached(keyModifiers);
        }

        if (delta < 0)
        {
            return _continuousScrollEventManager.RaiseBottomScrollReached(keyModifiers);
        }

        return false;
    }
}
