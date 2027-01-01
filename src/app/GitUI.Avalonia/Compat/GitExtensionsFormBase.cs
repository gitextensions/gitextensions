using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Extensibility.Translations.Xliff;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using GitUI.Properties;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace ResourceManager;

/// <summary>
/// Base class for all Git Extensions forms.
/// </summary>
/// <remarks>
/// Deriving from this class requires a call to <see cref="InitializeComplete"/> at
/// the end of the constructor to initialize translation and accessibility before opening.
/// </remarks>
public class GitExtensionsFormBase : Window, ITranslate, WinFormsShims.IWin32Window
{
    private readonly GitExtensionsControlInitialiser _initialiser;
    private WinFormsShims.DialogResult _dialogResult = WinFormsShims.DialogResult.None;
    private bool _isShownModally;
    private bool _runtimeLoadRaised;
    private bool _disposed;
    private Button? _acceptButton;
    private Button? _cancelButton;
    private IReadOnlyList<HotkeyCommand> _hotkeys = [];

    /// <summary>Creates a new <see cref="GitExtensionsFormBase"/> indicating position restore.</summary>
    public GitExtensionsFormBase()
    {
        _initialiser = new GitExtensionsControlInitialiser(this);

        // The AXAML preview also needs the application icon without a running desktop.
        Icon = Images.ApplicationIcon;
        if (IsDesignMode)
        {
            return;
        }

        // ApplicationForms tracks the open windows even without an Avalonia desktop lifetime.
        ShowInTaskbar = !ApplicationForms.GetWindows().Any();
        Activated += GitExtensionsFormBase_Activated;
        Deactivated += (_, e) => OnDeactivate(e);
        WinFormsKeyboardCues.ObserveDialogActions(this);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            // Avalonia activates the focused toggle on Enter before the form can invoke its default button.
            if (e.Source is CheckBox or RadioButton && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && AcceptButton is not null)
            {
                e.Handled = ProcessCmdKey(e.Key, e.KeyModifiers);
            }

            // The focused tab header can consume PageUp or PageDown before the form sees it.
            if (e.Key is Key.Tab or Key.PageUp or Key.PageDown
                && e.Source is Avalonia.Visual source
                && source.FindAncestorOfType<TabControl>(includeSelf: true) is { } tabs)
            {
                WinFormsShims.Keys keyData = KeysMapper.ToKeys(e);
                if ((keyData & WinFormsShims.Keys.Modifiers) == WinFormsShims.Keys.Control
                    || keyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.Shift | WinFormsShims.Keys.Tab))
                {
                    if (!ProcessCmdKey(e.Key, e.KeyModifiers))
                    {
                        tabs.SelectAdjacentTab(forward: e.Key == Key.PageDown || (e.Key == Key.Tab && !keyData.HasFlag(WinFormsShims.Keys.Shift)));
                    }

                    e.Handled = true;
                }
            }

            // Avalonia consumes Escape in an editable drop-down before the modal form sees it.
            if (_isShownModally && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
                && NativeComboBoxInteraction.HasOpenEditableDropDown(this))
            {
                e.Handled = ProcessCmdKey(e.Key, e.KeyModifiers);
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The window title, under its WinForms name so ported code compiles unchanged.</summary>
    public string? Text
    {
        get => Title;
        set => Title = value;
    }

    /// <summary>
    ///  The WinForms dialog result: assigning a value other than <c>None</c> while the window
    ///  is shown modally closes it, and <see cref="ShowDialog"/> returns the assigned value.
    ///  A nested dialog can return after a programmatic close has already ended this form's lifetime.
    /// </summary>
    public WinFormsShims.DialogResult DialogResult
    {
        get => _dialogResult;
        set
        {
            if (HasClosed)
            {
                return;
            }

            _dialogResult = value;
            if (value is not WinFormsShims.DialogResult.None && _isShownModally)
            {
                Close();
            }
        }
    }

    /// <summary>
    ///  Gets whether the form is in its modal show lifecycle.
    /// </summary>
    public bool Modal => _isShownModally || IsDialog;

    /// <summary>Records the result while a window close is already in progress.</summary>
    /// <remarks>
    ///  Use this from an <c>OnClosing</c> override. Assigning
    ///  <see cref="DialogResult"/> there would request another close and re-enter Avalonia's
    ///  closing pipeline.
    /// </remarks>
    protected void SetDialogResultOnClose(WinFormsShims.DialogResult value)
        => _dialogResult = value;

    /// <summary>The button activated by Enter; mapped to Avalonia's <see cref="Button.IsDefault"/>.</summary>
    public Button? AcceptButton
    {
        get => _acceptButton;
        set
        {
            if (_acceptButton is not null)
            {
                _acceptButton.IsDefault = false;
            }

            _acceptButton = value;
            if (value is not null)
            {
                value.IsDefault = true;
            }
        }
    }

    /// <summary>The button activated by Escape, under the WinForms property name.</summary>
    public Button? CancelButton
    {
        get => _cancelButton;
        set => _cancelButton = value;
    }

    /// <summary>Exposes native context-help availability through the portable footer and F1 route.</summary>
    public bool HelpButton { get; set; }

    /// <summary>Provides the native form's context-help event to portable dialogs.</summary>
    public event EventHandler<CancelEventArgs>? HelpButtonClicked;

    /// <summary>Occurs once the loaded form has received its initial focus.</summary>
    public event EventHandler? Shown;

    /// <summary>Setting focuses the control; <see langword="null"/> clears nothing (WinForms parity).</summary>
    public Avalonia.Input.InputElement? ActiveControl
    {
        get;
        set
        {
            field = value;
            FocusActiveControl();
        }
    }

    private void FocusActiveControl()
    {
        // WinForms selects a child when ActiveControl is a non-focusable container.
        if (ActiveControl is { } control && TopLevel.GetTopLevel(control) == this)
        {
            (control.Focusable ? control : Avalonia.Input.FocusManager.FindFirstFocusableElement(control))?.Focus();
        }
    }

    nint WinFormsShims.IWin32Window.Handle => TryGetPlatformHandle()?.Handle ?? 0;

    /// <summary>
    ///  Shows the window modally with WinForms blocking semantics: the call returns when the
    ///  window closes, pumping the UI with a nested dispatcher frame meanwhile.
    /// </summary>
    public WinFormsShims.DialogResult ShowDialog(WinFormsShims.IWin32Window? owner = null)
        => ShowDialogWithResult(owner, () => DialogResult, WinFormsShims.DialogResult.Cancel);

    /// <summary>Returns the form's own result when the modal owner is still open.</summary>
    protected TResult ShowDialogWithResult<TResult>(WinFormsShims.IWin32Window? owner, Func<TResult> readResult, TResult canceled)
        => ModalDialog.Show(owner, async ownerWindow =>
        {
            _isShownModally = true;
            try
            {
                await ModalDialog.ShowAsync<object>(this, ownerWindow);
                return readResult();
            }
            finally
            {
                _isShownModally = false;
            }
        }, canceled, dialog: this);

    protected override void OnOpened(EventArgs e)
    {
        // Avalonia exposes Opened rather than WinForms' separate Load and Shown hooks.
        // Preserve their one-shot ordering and overridable method boundaries for ported forms.
        bool raiseRuntimeLifecycle = !IsDesignMode && !_runtimeLoadRaised;
        if (raiseRuntimeLifecycle)
        {
            _runtimeLoadRaised = true;
            OnLoad(e);
        }

        base.OnOpened(e);

        // Avalonia's preview host opens the window; design mode must never start runtime work.
        // A native Opened subscriber can also close the window and release its runtime resources.
        if (raiseRuntimeLifecycle && !HasClosed)
        {
            OnRuntimeLoad(e);
            if (!HasClosed)
            {
                // A control assigned before Show cannot receive Avalonia focus until it is attached.
                FocusActiveControl();

                // WinForms chooses the first tab stop on entry even when no ActiveControl was assigned.
                if (ActiveControl is null && !IsKeyboardFocusWithin && Content is InputElement client)
                {
                    IInputElement? first = client is { Focusable: true, IsEffectivelyEnabled: true } && KeyboardNavigation.GetIsTabStop(client)
                        ? client
                        : Avalonia.Input.FocusManager.FindFirstFocusableElement(client);

                    // The Designer orders each container separately. A footer button at index zero
                    // must not precede the first edit inside an earlier panel.
                    if (first is Menu or MenuItem || (first is InputElement initial && initial.IsSet(InputElement.TabIndexProperty)))
                    {
                        first = InputAccessibility.FindFirstTabStop(client) ?? first;
                    }

                    // Initial focus is not keyboard navigation. The edit selection below must not reveal keyboard cues.
                    first?.Focus();
                }

                OnShown(e);

                // WinForms selects the initial text even when Load or Shown focused the edit programmatically.
                if (!HasClosed && FocusManager?.GetFocusedElement() is TextBox { AcceptsReturn: false, IsReadOnly: false } edit
                    && edit.SelectionStart == edit.SelectionEnd && edit.CaretIndex == 0)
                {
                    edit.SelectAll();
                }
            }
        }
    }

    // Avalonia supplies OnClosed and the ported forms retain the original OnFormClosed hook.
    protected override void OnClosed(EventArgs e)
    {
        // WinForms reports Cancel when a modal window closes without an explicit result.
        if (_isShownModally && DialogResult == WinFormsShims.DialogResult.None)
        {
            SetDialogResultOnClose(WinFormsShims.DialogResult.Cancel);
        }

        OnFormClosed(e);
    }

    // Avalonia clears PlatformImpl before invoking the derived close hooks.
    protected bool HasClosed => PlatformImpl is null;

    protected virtual void OnFormClosed(EventArgs e) => base.OnClosed(e);

    /// <summary>
    /// Checks if the form wants to handle the key and executes that hotkey
    /// (without propagating an unhandled key to the base class function as in <cref>ProcessCmdKey</cref>).
    /// </summary>
    public virtual bool ProcessHotkey(WinFormsShims.Keys keyData)
    {
        // Avalonia maps modifier-only and unsupported key events to None; None is not an assignable hotkey.
        if (IsDesignMode || !HotkeysEnabled || keyData == WinFormsShims.Keys.None)
        {
            return false;
        }

        HotkeyCommand? hotkey = _hotkeys.FirstOrDefault(hotkey => hotkey.KeyData == keyData);
        return hotkey is not null && ExecuteCommand(hotkey.CommandCode);
    }

    protected virtual void OnShown(EventArgs e)
        => Shown?.Invoke(this, e);

    // Avalonia exposes window activation as events. Forward them to the source-shaped overrides.
    protected virtual void OnActivated(EventArgs e)
    {
    }

    protected virtual void OnDeactivate(EventArgs e)
    {
    }

    private void GitExtensionsFormBase_Activated(object? sender, EventArgs e)
    {
        if (!IsDesignMode)
        {
            OnApplicationActivated();
            if (WindowState == WindowState.Minimized
                && Owner is null
                && AppSettings.WorkaroundActivateFromMinimize)
            {
                // Application occasionally requires explicit "restore" in Taskbar.
                // See https://github.com/gitextensions/gitextensions/pull/10119.
                System.Diagnostics.Trace.WriteLine("WindowState is unexpectedly Minimized in OnApplicationActivated(), restoring.");
                WindowState = WindowState.Normal;
            }
        }

        OnActivated(e);
    }

    /// <summary>
    ///  Called once when the window is first shown, like the WinForms
    ///  <c>GitExtensionsFormBase.OnRuntimeLoad</c> (which forms override to start work).
    /// </summary>
    protected virtual void OnRuntimeLoad(EventArgs e)
    {
    }

    protected virtual void OnLoad(EventArgs e)
    {
    }

    protected bool IsDesignMode => _initialiser.IsDesignMode;

    /// <summary>
    ///  Gets or sets a value that specifies if the hotkeys are used.
    /// </summary>
    protected bool HotkeysEnabled { get; set; }

    /// <summary>
    ///  Gets the currently loaded hotkeys.
    /// </summary>
    protected IReadOnlyList<HotkeyCommand>? Hotkeys => _hotkeys;

    /// <summary>
    ///  Loads hotkeys for the specified configuration setting.
    /// </summary>
    /// <param name="hotkeySettingsName">The setting name.</param>
    protected void LoadHotkeys(string hotkeySettingsName)
    {
        _hotkeys = GetHotkeys(hotkeySettingsName);
    }

    /// <summary>
    ///  Loads hotkeys for the specified configuration setting.
    /// </summary>
    /// <param name="hotkeySettingsName">The setting name.</param>
    protected IReadOnlyList<HotkeyCommand> GetHotkeys(string hotkeySettingsName)
    {
        if (!HotkeysEnabled || !TryGetUICommands(out IGitUICommands? commands))
        {
            return [];
        }

        return commands.GetService(typeof(IHotkeySettingsLoader)) is IHotkeySettingsLoader loader
            ? loader.LoadHotkeys(hotkeySettingsName)
            : [];
    }

    /// <summary>Overridden: Checks if a hotkey wants to handle the key before letting the message propagate</summary>
    protected virtual bool ProcessCmdKey(Key key, KeyModifiers keyModifiers)
    {
        WinFormsShims.Keys keyData = KeysMapper.ToKeys(key, keyModifiers);
        if (ProcessHotkey(keyData))
        {
            return true;
        }

        if (HelpButton && keyData == WinFormsShims.Keys.F1)
        {
            CancelEventArgs help = new();
            OnHelpButtonClicked(help);
            if (help.Cancel)
            {
                return true;
            }
        }

        if (keyData == WinFormsShims.Keys.Enter && AcceptButton is not null)
        {
            return PerformClick(AcceptButton);
        }

        if (CloseOnEscape && keyData == WinFormsShims.Keys.Escape)
        {
            if (CancelButton is not null)
            {
                return PerformClick(CancelButton);
            }

            Close();
            return true;
        }

        return false;

        static bool PerformClick(Button button)
        {
            // Avalonia RaiseEvent bypasses the enabled and visible checks in Button.PerformClick.
            if (button.IsEffectivelyEnabled && button.IsEffectivelyVisible)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }

            return true;
        }
    }

    // AvaloniaEdit handles Escape at the editor before it can reach the dialog's key route.
    internal void ProcessEditorEscape() => ProcessCmdKey(Key.Escape, KeyModifiers.None);

    protected WinFormsShims.Keys GetShortcutKeys<T>(T commandCode)
        where T : struct, Enum
        => _hotkeys.GetShortcutKey(commandCode);

    protected string GetShortcutKeyDisplayString<T>(T commandCode)
        where T : struct, Enum
        => _hotkeys.GetShortcutDisplay(commandCode);

    protected string GetShortcutKeyTooltipString<T>(T commandCode)
        where T : struct, Enum
        => _hotkeys.GetShortcutToolTip(commandCode);

    /// <summary>Override this method to handle form-specific Hotkey commands.</summary>
    protected virtual bool ExecuteCommand(int command)
    {
        return false;
    }

    /// <summary>
    ///  Attempts to find an instance of <see cref="IGitUICommands"/>.
    /// </summary>
    /// <param name="commands">
    ///  The instance of <see cref="IGitUICommands"/> directly assigned form
    ///  (if the form implements <see cref="IGitModuleForm"/>); <see langword="null"/>, otherwise.
    /// </param>
    /// <returns>
    ///  <see langword="true"/>, if an instance of <see cref="IGitUICommands"/> is found; <see langword="false"/>, otherwise.
    /// </returns>
    public virtual bool TryGetUICommands([NotNullWhen(returnValue: true)] out IGitUICommands? commands)
    {
        commands = null;
        return false;
    }

    internal bool HasRepositoryContext(IGitUICommands expectedCommands, IGitModule expectedModule)
        => !HasClosed && TryGetUICommands(out IGitUICommands? commands)
            && ReferenceEquals(expectedCommands, commands)
            && ReferenceEquals(expectedModule, commands.Module);

    protected bool FileOperationInProgress { get; private set; }

    // A native save or close prompt can pump another programmatic close for the same draft.
    protected void RunFileOperation(Action operation, WindowClosingEventArgs? closing = null)
    {
        if (FileOperationInProgress)
        {
            if (closing is not null)
            {
                closing.Cancel = true;
            }

            return;
        }

        FileOperationInProgress = true;
        try
        {
            operation();
        }
        finally
        {
            FileOperationInProgress = false;
        }
    }

    /// <summary>Performs post-initialisation tasks such as translation and DPI scaling.</summary>
    /// <remarks>
    /// <para>Subclasses must ensure this method is called in their constructor, ideally as the final statement.</para>
    /// <para>Requiring this extra life-cycle event allows preparing the UI after any call to <c>InitializeComponent</c>,
    /// but before it is show. Both the WinForms <c>Load</c> and <c>Shown</c> events occur too late for
    /// operations that effect layout.</para>
    /// </remarks>
    protected void InitializeComplete()
    {
        _initialiser.InitializeComplete();

        // Plain WinForms forms opt in individually, even though they share this Avalonia base.
        if (this is not GitUI.Compat.WinFormsControls.Form)
        {
            this.EnableRemoveWordHotkey();
        }
    }

    /// <summary>Controls the shared Escape-to-close behavior; the repository browser opts out.</summary>
    protected virtual bool CloseOnEscape => CancelButton is not null || (_isShownModally && NativeComboBoxInteraction.HasOpenEditableDropDown(this));

    /// <summary>Raises the native form's context-help event from portable input.</summary>
    protected virtual void OnHelpButtonClicked(CancelEventArgs e)
        => HelpButtonClicked?.Invoke(this, e);

    // Avalonia dispatches key commands through the routed key event.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ProcessCmdKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }

        // Avalonia's native IsCancel button ignores modifiers when it listens at the window.
        if (e.Key == Key.Escape && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Meta)) != KeyModifiers.None)
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    public virtual void AddTranslationItems(ITranslation translation)
    {
        AvaloniaTranslationUtils.AddTranslationItemsFromFields(GetType().Name, this, translation);
    }

    void IDisposable.Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TranslatedControl[] controls = this.GetLogicalDescendants().OfType<TranslatedControl>().ToArray();
        foreach (GitExtensionsFormBase child in OwnedWindows.Reverse().OfType<GitExtensionsFormBase>())
        {
            ((IDisposable)child).Dispose();
        }

        CloseInternal(this);
        foreach (TranslatedControl control in controls)
        {
            ((IDisposable)control).Dispose();
        }

        GC.SuppressFinalize(this);
    }

    // Avalonia's public Close raises cancellable Closing. Explicit disposal uses the native teardown directly.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CloseInternal")]
    private static extern void CloseInternal(Window window);

    public virtual void TranslateItems(ITranslation translation)
    {
        AvaloniaTranslationUtils.TranslateItemsFromFields(GetType().Name, this, translation);
    }

    protected void TranslateItem(string itemName, object item)
    {
        IDictionary<string, TranslationFile> translation = Translator.GetTranslation(AppSettings.CurrentTranslation);

        if (translation.Count == 0)
        {
            return;
        }

        // Avalonia may leave the Window name unset when the view is created from its class.
        string category = Name ?? GetType().Name;
        (string itemName, object item)[] itemsToTranslate = [(itemName, item)];

        foreach (KeyValuePair<string, TranslationFile> pair in translation)
        {
            AvaloniaTranslationUtils.TranslateItemsFromList(category, pair.Value, itemsToTranslate);
        }
    }

    /// <summary>
    /// Notifies whenever the application becomes active.
    /// </summary>
    protected virtual void OnApplicationActivated()
    {
    }
}
