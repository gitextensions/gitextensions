using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Diagnostics;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.UserControls.RevisionGrid;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.UserControls;

internal sealed partial class FilterToolBar : TranslatedControl
{
    private const string TranslationCategory = nameof(FormBrowse);
    private const int MaxFilterItems = 30;
    internal const string ReflogButtonName = nameof(tsbShowReflog);

    private static readonly (string Name, string Property, string Text)[] TranslationItems =
    [
        (nameof(tsbtnAdvancedFilter), "ToolTipText", "Advanced filter"),
        (nameof(toolStripLabel1), "Text", "&Branches:"),
        (nameof(toolStripLabel1), "ToolTipText", "Branch filter"),
        (nameof(tsddbtnBranchFilter), "Text", "Branch type"),
        (nameof(tslblRevisionFilter), "Text", "&Filter:"),
        (nameof(tslblRevisionFilter), "ToolTipText", "Text filter"),
        (nameof(tsddbtnRevisionFilter), "Text", "Filter type"),
        (nameof(tsmiResetPathFilters), "Text", "Reset &path filter"),
        (nameof(tsmiResetAllFilters), "Text", "&Reset revision filters"),
        (nameof(tsmiAdvancedFilter), "Text", "&Advanced filter"),
        (nameof(tsmiShowBranchesAll), "Text", "&All branches"),
        (nameof(tsmiShowBranchesAll), "ToolTipText", "Show all branches"),
        (nameof(tsmiShowBranchesCurrent), "Text", "&Current branch only"),
        (nameof(tsmiShowBranchesCurrent), "ToolTipText", "Show current branch only"),
        (nameof(tsmiShowBranchesFiltered), "Text", "&Filtered branches"),
        (nameof(tsmiShowBranchesFiltered), "ToolTipText", "Show filtered branches"),
        (nameof(tsmiBranchLocal), "Text", "&Local"),
        (nameof(tsmiBranchRemote), "Text", "&Remote"),
        (nameof(tsmiBranchTag), "Text", "&Tag"),
        (nameof(tsmiCommitFilter), "Text", "Commit &message"),
        (nameof(tsmiCommitterFilter), "Text", "&Committer"),
        (nameof(tsmiAuthorFilter), "Text", "&Author"),
        (nameof(tsmiDiffContainsFilter), "Text", "&Diff contains (SLOW)"),
        (nameof(tssbtnShowBranches), "Text", "&All branches"),
        (nameof(tssbtnShowBranches), "ToolTipText", "Show all branches"),
    ];

    private readonly List<string> _revisionFilters;

    private static readonly string[] _noResultsFound = [TranslatedStrings.NoResultsFound];
    private Func<IGitModule>? _getModule;
    private IRevisionGridFilter? _revisionGridFilter;
    private bool _isApplyingFilter;
    private bool _filterBeingChanged;
    private bool _updatingSuggestions;
    private Func<RefsFilter, IReadOnlyList<IGitRef>>? _getRefs;
    private string? _tslblRevisionFilterToolTip;
    private readonly (FontFamily Family, double Size, FontStyle Style, FontWeight Weight) _defaultOwnerFont;

    public FilterToolBar()
    {
        InitializeComponent();
        _defaultOwnerFont = (innerStackPanel.FontFamily, innerStackPanel.FontSize, innerStackPanel.FontStyle, innerStackPanel.FontWeight);

        // Select an option until we get a filter bound.
        SelectShowBranchesFilterOption(selectedIndex: 0);

        innerStackPanel.PreferredSizeChanged += (_, _) =>
        {
            // A constrained DesiredSize can stay unchanged when the source preferred size grows.
            // Relay that change through this wrapper's template caches to its actual owner row.
            InvalidateMeasure();
            Control? ancestor = innerStackPanel.GetVisualParent() as Control;
            while (ancestor is not null && ReferenceEquals(ancestor.TemplatedParent, this))
            {
                ancestor.InvalidateMeasure();
                ancestor = ancestor.GetVisualParent() as Control;
            }

            if (Parent is Control host)
            {
                host.InvalidateMeasure();
                if (host.Parent is GitUI.Compat.WinFormsControls.ToolStripPanel row)
                {
                    row.InvalidateMeasure();
                }
            }
        };

        tsbtnAdvancedFilter.Click += tsbtnAdvancedFilter_ButtonClick;
        tsmiResetPathFilters.Click += tsmiDisablePathFilters_Click;
        tsmiResetAllFilters.Click += tsmiDisableAllFilters_Click;
        tsmiAdvancedFilter.Click += tsmiAdvancedFilter_Click;
        tsbShowReflog.Click += tsmiShowReflog_Click;
        tssbtnShowBranches.Click += tssbtnShowBranches_Click;
        tsmiShowBranchesAll.Click += tsmiShowBranchesAll_Click;
        tsmiShowBranchesCurrent.Click += tsmiShowBranchesCurrent_Click;
        tsmiShowBranchesFiltered.Click += tsmiShowBranchesFiltered_Click;
        tsmiShowOnlyFirstParent.Click += tsmiShowOnlyFirstParent_Click;

        // ComboBox toggles its popup on release. Run the source Click afterward so
        // an opening press cannot be undone by the framework's release handler.
        tscboBranchFilter.AddHandler(PointerReleasedEvent, tscboBranchFilter_Click, handledEventsToo: true);
        tscboBranchFilter.DropDownOpened += tscboBranchFilter_DropDown;
        tscboBranchFilter.KeyUp += tscboBranchFilter_KeyUp;
        tscboBranchFilter.PropertyChanged += tscboBranchFilter_TextChanged;
        tscboBranchFilter.TextUpdate += tscboBranchFilter_TextUpdate;
        tstxtRevisionFilter.KeyUp += tstxtRevisionFilter_KeyUp;
        tsmiBranchLocal.Click += (_, _) => UpdateBranchFilterItems();
        tsmiBranchRemote.Click += (_, _) => UpdateBranchFilterItems();
        tsmiBranchTag.Click += (_, _) => UpdateBranchFilterItems();
        tsmiCommitFilter.PropertyChanged += revisionFilterBox_CheckedChanged;
        tsmiCommitterFilter.PropertyChanged += revisionFilterBox_CheckedChanged;
        tsmiAuthorFilter.PropertyChanged += revisionFilterBox_CheckedChanged;
        tsmiDiffContainsFilter.PropertyChanged += revisionFilterBox_CheckedChanged;

        _revisionFilters = AppSettings.RevisionFilterDropdowns
            .Union([
                @"--invert-grep --grep=""EXCLUDE_COMMIT_MESSAGE_REGEX_PATTERN""",
                @"--perl-regexp --author=""^(?!.*EXCLUDE_AUTHOR_REGEX_PATTERN)""",
                @"--exclude=refs/remotes/EXCLUDE_REMOTE_REGEX_PATTERN",
            ], StringComparer.Ordinal)
            .ToList();
        RefreshRevisionFilterItems();

        InitializeComplete();

        foreach (TemplatedControl button in new TemplatedControl[]
        {
            tsbtnAdvancedFilter, tssbtnShowBranches, tsddbtnBranchFilter, tsddbtnRevisionFilter,
        })
        {
            MenuFlyout? menu = button switch
            {
                SplitButton split => split.Flyout as MenuFlyout,
                DropDownButton dropDown => dropDown.Flyout as MenuFlyout,
                _ => null,
            };
            if (menu is not null)
            {
                WinFormsToolStripMenuSizer.ConfigureToolbarDropDown(menu, button);
            }
        }
    }

    /// <summary>
    ///  Gets or sets the source owner's overflow button while retaining the same filter items.
    /// </summary>
    public Button OverflowButton
    {
        get => innerStackPanel.OverflowButton;
        set => innerStackPanel.OverflowButton = value;
    }

    // Avalonia does not notify when an equal style value becomes a local assignment.
    // The source owner's explicit font API must still override its independent menu font.

    /// <summary>
    ///  Gets or sets the wrapper font family and explicitly assigned source owner font.
    /// </summary>
    public new FontFamily FontFamily
    {
        get => base.FontFamily;
        set
        {
            base.FontFamily = value;
            RefreshOwnerFont(FontFamilyProperty);
        }
    }

    /// <summary>
    ///  Gets or sets the wrapper font size and explicitly assigned source owner font.
    /// </summary>
    public new double FontSize
    {
        get => base.FontSize;
        set
        {
            base.FontSize = value;
            RefreshOwnerFont(FontSizeProperty);
        }
    }

    /// <summary>
    ///  Gets or sets the wrapper font style and explicitly assigned source owner font.
    /// </summary>
    public new FontStyle FontStyle
    {
        get => base.FontStyle;
        set
        {
            base.FontStyle = value;
            RefreshOwnerFont(FontStyleProperty);
        }
    }

    /// <summary>
    ///  Gets or sets the wrapper font weight and explicitly assigned source owner font.
    /// </summary>
    public new FontWeight FontWeight
    {
        get => base.FontWeight;
        set
        {
            base.FontWeight = value;
            RefreshOwnerFont(FontWeightProperty);
        }
    }

    /// <summary>
    ///  Clears an authored property and restores the source menu font when clearing typography.
    /// </summary>
    /// <param name="property">The authored property to clear.</param>
    public new void ClearValue(AvaloniaProperty property)
    {
        base.ClearValue(property);
        RefreshOwnerFont(property);
    }

    /// <summary>
    ///  Clears an authored property and restores the source menu font when clearing typography.
    /// </summary>
    /// <typeparam name="T">The property's value type.</typeparam>
    /// <param name="property">The authored property to clear.</param>
    public new void ClearValue<T>(StyledProperty<T> property)
    {
        base.ClearValue(property);
        RefreshOwnerFont(property);
    }

    /// <summary>
    ///  Gets the native horizontal owner used by the Browse ToolStripPanel allocation.
    /// </summary>
    internal NativeToolStrip Strip => innerStackPanel;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        RefreshOwnerFont(change.Property);
    }

    private void RefreshOwnerFont(AvaloniaProperty property)
    {
        if (innerStackPanel is null || _defaultOwnerFont.Size <= 0
            || (property != FontFamilyProperty && property != FontSizeProperty
                && property != FontStyleProperty && property != FontWeightProperty))
        {
            return;
        }

        // The Avalonia wrapper inherits the application's control style, whereas an
        // unassigned source ToolStrip keeps its menu font. Only an explicit owner
        // assignment crosses this framework boundary; clearing it restores the default.
        bool local = this.GetDiagnostic(property).Priority == BindingPriority.LocalValue;
        if (property == FontFamilyProperty)
        {
            innerStackPanel.FontFamily = local ? FontFamily : _defaultOwnerFont.Family;
        }
        else if (property == FontSizeProperty)
        {
            innerStackPanel.FontSize = local ? FontSize : _defaultOwnerFont.Size;
        }
        else if (property == FontStyleProperty)
        {
            innerStackPanel.FontStyle = local ? FontStyle : _defaultOwnerFont.Style;
        }
        else if (property == FontWeightProperty)
        {
            innerStackPanel.FontWeight = local ? FontWeight : _defaultOwnerFont.Weight;
        }
    }

    private IRevisionGridFilter RevisionGridFilter
        => _revisionGridFilter ?? throw new InvalidOperationException($"{nameof(Bind)} is not called.");

    /// <summary>
    ///  Applies the preset branch filters, such as "show all", "show current", and "show filtered".
    /// </summary>
    private void ApplyPresetBranchesFilter(Action filterAction)
    {
        _filterBeingChanged = true;

        // Action the filter
        filterAction();
        _filterBeingChanged = false;
    }

    /// <summary>
    ///  Applies custom branch filters supplied via the filter textbox.
    /// </summary>
    private void ApplyCustomBranchFilter(bool checkBranch = true)
    {
        if (_isApplyingFilter)
        {
            return;
        }

        _isApplyingFilter = true;
        try
        {
            // The user has accepted the filter
            _filterBeingChanged = false;

            // Apply the textbox contents, no check if the (multiple) options is in tscboBranchFilter.Items (or that the list is generated)
            string filter = tscboBranchFilter.Text == TranslatedStrings.NoResultsFound
                ? string.Empty
                : tscboBranchFilter.Text?.Trim() ?? string.Empty;
            if (checkBranch && !string.IsNullOrWhiteSpace(filter))
            {
                List<string> newFilter = [];
                IReadOnlyList<IGitRef> refs = _getRefs?.Invoke(RefsFilter.NoFilter) ?? GetModule().GetRefs(RefsFilter.NoFilter);

                // Split at whitespace (char[])null is default) but with split options.
                // Ignore quoting, Git revisions do not allow spaces.
                foreach (string branch in filter.Split(
                             (char[]?)null,
                             StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    bool wildcardBranchFilter = branch.IndexOfAny(Delimiters.WildcardBranchSearchValues) >= 0;
                    if (branch.StartsWith("--", StringComparison.Ordinal)
                        || refs.Any(gitRef => gitRef.LocalName == branch)
                        || branch.Contains("..", StringComparison.Ordinal))
                    {
                        // Added as git-log option or revision filter
                    }
                    else if (wildcardBranchFilter)
                    {
                        // Added as --branches= option
                    }
                    else
                    {
                        string gitRef = branch.StartsWith('^') ? branch[1..] : branch;
                        if (GetModule().RevParse(gitRef).IsZero)
                        {
                            TaskDialogPage page = new()
                            {
                                Heading = string.Format(TranslatedStrings.IgnoringReference, branch),
                                Caption = TranslatedStrings.NonexistingGitRevision,
                                Buttons = { TaskDialogButton.OK },
                                Icon = TaskDialogIcon.Warning,
                                SizeToContent = true,
                            };
                            TaskDialog.ShowDialog(
                                ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window,
                                page);
                            continue;
                        }
                    }

                    newFilter.Add(branch);
                }

                filter = string.Join(" ", newFilter);
            }

            RevisionGridFilter.SetAndApplyBranchFilter(filter);
        }
        finally
        {
            _isApplyingFilter = false;
        }
    }

    private void ApplyRevisionFilter()
    {
        if (_isApplyingFilter)
        {
            return;
        }

        _isApplyingFilter = true;
        try
        {
            RevisionGridFilter.SetAndApplyRevisionFilter(new RevisionFilter(
                tstxtRevisionFilter.Text?.Trim() ?? string.Empty,
                tsmiCommitFilter.IsChecked,
                tsmiCommitterFilter.IsChecked,
                tsmiAuthorFilter.IsChecked,
                tsmiDiffContainsFilter.IsChecked));
        }
        finally
        {
            _isApplyingFilter = false;
        }
    }

    public void Bind(Func<IGitModule> getModule, IRevisionGridFilter revisionGridFilter)
    {
        ArgumentNullException.ThrowIfNull(getModule);
        ArgumentNullException.ThrowIfNull(revisionGridFilter);
        if (_revisionGridFilter is not null)
        {
            throw new InvalidOperationException($"{nameof(Bind)} must be invoked only once.");
        }

        _getModule = getModule;
        _revisionGridFilter = revisionGridFilter;
        _revisionGridFilter.FilterChanged += revisionGridFilter_FilterChanged;
    }

    public void ClearQuickFilters()
    {
        tscboBranchFilter.Text = string.Empty;
        tstxtRevisionFilter.Text = string.Empty;
    }

    // Avalonia leaves a detached toolbar and its native popup handlers under the window's ownership.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_revisionGridFilter is not null)
            {
                _revisionGridFilter.FilterChanged -= revisionGridFilter_FilterChanged;
            }

            _getRefs = null;
            Strip.Dispose();
        }

        base.Dispose(disposing);
    }

    private IGitModule GetModule()
    {
        if (_getModule is null)
        {
            throw new InvalidOperationException($"{nameof(Bind)} is not called.");
        }

        return _getModule() ?? throw new ArgumentException($"Require a valid instance of {nameof(IGitModule)}");
    }

    private void InitBranchSelectionFilter(FilterChangedEventArgs e)
    {
        // Note: it is a weird combination, and it is mimicking the implementations in RevisionGridControl.
        // Refer to it for more details.
        if (e.ShowFilteredBranches)
        {
            // Show filtered branches
            // Keep value if other filter
            tscboBranchFilter.Text = e.BranchFilter;
        }

        if (e.ShowCurrentBranchOnly)
        {
            // Show current branch only
            SelectShowBranchesFilterOption(selectedIndex: 1);
        }
        else if (e.ShowFilteredBranches)
        {
            SelectShowBranchesFilterOption(selectedIndex: 2);
        }
        else
        {
            // Show all branches
            SelectShowBranchesFilterOption(selectedIndex: 0);
        }
    }

    public void InitToolStripStyles(Avalonia.Media.Color toolForeColor, Avalonia.Media.Color toolBackColor)
    {
        Avalonia.Media.SolidColorBrush foreground = new(toolForeColor);
        Avalonia.Media.SolidColorBrush background = new(toolBackColor);
        tsddbtnRevisionFilter.Foreground = foreground;
        tsddbtnRevisionFilter.Background = background;
        tscboBranchFilter.Foreground = foreground;

        // Native ComboBox hosts use SystemColors.Window, not the transparent strip.
        // Resolve the same known color through the live portable theme boundary.
        tscboBranchFilter[!BackgroundProperty] = new DynamicResourceExtension("GitExtensionsWindowBackgroundBrush");
        tstxtRevisionFilter.Foreground = foreground;
        tstxtRevisionFilter[!BackgroundProperty] = new DynamicResourceExtension("GitExtensionsWindowBackgroundBrush");
    }

    private void SelectShowBranchesFilterOption(int selectedIndex)
    {
        (MenuItem Item, Avalonia.Media.IImage Icon)[] options =
        [
            (tsmiShowBranchesAll, Properties.Images.BranchLocal),
            (tsmiShowBranchesCurrent, Properties.Images.BranchFilter),
            (tsmiShowBranchesFiltered, Properties.Images.BranchFilter),
        ];
        if ((uint)selectedIndex >= (uint)options.Length)
        {
            selectedIndex = 0;
        }

        (MenuItem item, Avalonia.Media.IImage icon) = options[selectedIndex];
        SetBranchMode(item, icon);
    }

    /// <summary>
    ///  Sets the branches filter.
    ///  No check that the branches exist (must be checked already, expected to be called from left panel).
    /// </summary>
    /// <param name="filter">The branches to filter separated by whitespace.</param>
    public void SetBranchFilter(string? filter)
    {
        tscboBranchFilter.Text = filter;
        ApplyCustomBranchFilter(checkBranch: false);
    }

    private static void SetInputGesture(
        MenuItem menuItem,
        IReadOnlyList<HotkeyCommand> hotkeys,
        RevisionGridControl.Command command)
    {
        WinFormsShims.Keys keys = hotkeys.FirstOrDefault(hotkey => hotkey.CommandCode == (int)command)?.KeyData
            ?? WinFormsShims.Keys.None;
        menuItem.InputGesture = KeysMapper.ToKeyGesture(keys);
    }

    /// <summary>
    /// If focus on branch filter, focus revision filter otherwise branch filter.
    /// </summary>
    public void SetFocus()
    {
        if (tstxtRevisionFilter.IsFocused)
        {
            tscboBranchFilter.Focus();
        }
        else
        {
            tstxtRevisionFilter.Focus();
        }
    }

    /// <summary>
    ///  Sets the revision filter.
    /// </summary>
    /// <param name="filter">The filter to apply.</param>
    public void SetRevisionFilter(string? filter)
    {
        if (string.IsNullOrEmpty(tstxtRevisionFilter.Text) && string.IsNullOrEmpty(filter))
        {
            // The current filter is empty and the new filter is empty. No-op
            return;
        }

        tstxtRevisionFilter.Text = filter;
        ApplyRevisionFilter();
    }

    /// <summary>
    /// Update the function to get refs for branch dropdown filter
    /// </summary>
    /// <param name="getRefs">Function to get refs, expected to be cached</param>
    public void RefreshRevisionFunction(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs)
    {
        _getRefs = getRefs ?? throw new ArgumentNullException(nameof(getRefs));
        tscboBranchFilter.ItemsSource = Array.Empty<string>();
    }

    /// <summary>
    /// Update the tscboBranchFilter dropdown items matching the current filter.
    /// This is called when dropdown clicked or text is manually changed
    /// (so tscboBranchFilter.Items is not necessarily available when set externally
    /// from the left panel or FormBrowse).
    /// </summary>
    private void UpdateBranchFilterItems()
    {
        if (_getModule is null || !GetModule().IsValidGitWorkingDir())
        {
            IsEnabled = false;
            return;
        }

        IsEnabled = true;

        // Options are interpreted as the refs the search should be limited too
        // If neither option is selected all refs will be queried also including stash and notes
        RefsFilter filter = (tsmiBranchLocal.IsChecked ? RefsFilter.Heads : RefsFilter.NoFilter)
            | (tsmiBranchRemote.IsChecked ? RefsFilter.Remotes : RefsFilter.NoFilter)
            | (tsmiBranchTag.IsChecked ? RefsFilter.Tags : RefsFilter.NoFilter);
        string currentText = tscboBranchFilter.Text ?? string.Empty;
        string[] matches = (_getRefs?.Invoke(filter) ?? GetModule().GetRefs(filter))
            .Select(gitRef => gitRef.Name)
            .Where(branch => branch.Contains(currentText, StringComparison.InvariantCultureIgnoreCase))
            .ToArray();

        _updatingSuggestions = true;
        try
        {
            tscboBranchFilter.ItemsSource = matches.Length == 0
                ? _noResultsFound
                : matches;
            tscboBranchFilter.ResizeDropDownWidth();
            tscboBranchFilter.Text = currentText;
            tscboBranchFilter.IsDropDownOpen = true;
        }
        finally
        {
            _updatingSuggestions = false;
        }
    }

    public void SetShortcutKeys(Action<MenuItem, RevisionGridControl.Command> setShortcutString)
    {
        setShortcutString(tsmiResetPathFilters, RevisionGridControl.Command.ResetRevisionPathFilter);
        setShortcutString(tsmiResetAllFilters, RevisionGridControl.Command.ResetRevisionFilter);
        setShortcutString(tsmiAdvancedFilter, RevisionGridControl.Command.RevisionFilter);
    }

    private void PromoteRevisionFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)
            || (_revisionFilters.Count > 0 && _revisionFilters[0] == filter))
        {
            return;
        }

        _revisionFilters.Remove(filter);
        _revisionFilters.Insert(0, filter);
        AppSettings.RevisionFilterDropdowns = [.. _revisionFilters.Take(MaxFilterItems)];
        RefreshRevisionFilterItems();
        tstxtRevisionFilter.Text = filter;
    }

    private void RefreshRevisionFilterItems()
    {
        tstxtRevisionFilter.ItemsSource = _revisionFilters.ToArray();
        tstxtRevisionFilter.ResizeDropDownWidth();
    }

    private void SetBranchMode(MenuItem source, Avalonia.Media.IImage icon)
    {
        tssbtnShowBranches.Content = source.Header;
        tssbtnShowBranches.Icon = icon;
        ToolTip.SetTip(tssbtnShowBranches, ToolTip.GetTip(source));
    }

    private void revisionGridFilter_FilterChanged(object? sender, FilterChangedEventArgs e)
    {
        _isApplyingFilter = true;
        try
        {
            tsmiShowOnlyFirstParent.IsChecked = e.ShowOnlyFirstParent;
            tsbShowReflog.IsChecked = e.ShowReflogReferences;
            InitBranchSelectionFilter(e);

            List<(string Filter, MenuItem MenuItem)> revisionFilters =
            [
                (e.MessageFilter, tsmiCommitFilter),
                (e.CommitterFilter, tsmiCommitterFilter),
                (e.AuthorFilter, tsmiAuthorFilter),
                (e.DiffContentFilter, tsmiDiffContainsFilter),
            ];

            // If there is no filter in filterInfo, clear text but retain checks
            tstxtRevisionFilter.Text = string.Empty;
            if (revisionFilters.Any(item => !string.IsNullOrWhiteSpace(item.Filter)))
            {
                foreach ((string filter, MenuItem menuItem) in revisionFilters)
                {
                    // Check the first menuitem that matches and following identical filters
                    bool selected = !string.IsNullOrWhiteSpace(filter)
                        && (string.IsNullOrWhiteSpace(tstxtRevisionFilter.Text)
                            || filter == tstxtRevisionFilter.Text);
                    menuItem.IsChecked = selected;
                    if (selected)
                    {
                        tstxtRevisionFilter.Text = filter;
                    }
                }
            }

            // Add to dropdown and settings, unless already included
            PromoteRevisionFilter(tstxtRevisionFilter.Text?.Trim() ?? string.Empty);

            // Native ToolStripItem only shows nonempty ToolTipText. An empty
            // Avalonia string would still create a popup, so clear its tip.
            ToolTip.SetTip(
                tsbtnAdvancedFilter,
                string.IsNullOrEmpty(e.FilterSummary) ? null : e.FilterSummary);
            tsbtnAdvancedFilter.Icon = e.HasFilter
                ? Properties.Images.FunnelExclamation
                : Properties.Images.FunnelPencil;
            tsmiResetPathFilters.IsEnabled = !string.IsNullOrEmpty(e.PathFilter);
            tsmiResetAllFilters.IsEnabled = e.HasFilter;
        }
        finally
        {
            _isApplyingFilter = false;
        }
    }

    private void revisionFilterBox_CheckedChanged(object sender, EventArgs e)
    {
        // Avalonia exposes the menu check transition through the native property.
        if (e is AvaloniaPropertyChangedEventArgs args && args.Property == MenuItem.IsCheckedProperty
            && !string.IsNullOrWhiteSpace(tstxtRevisionFilter.Text))
        {
            ApplyRevisionFilter();
        }
    }

    private void tsbtnAdvancedFilter_ButtonClick(object? sender, EventArgs e)
    {
        if (!tsmiResetAllFilters.IsEnabled)
        {
            RevisionGridFilter.ShowRevisionFilterDialog();
        }
        else
        {
            tsbtnAdvancedFilter.Flyout?.ShowAt(tsbtnAdvancedFilter);
        }
    }

    private void tstxtRevisionFilter_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyRevisionFilter();
        }
    }

    private void tscboBranchFilter_Click(object sender, EventArgs e)
    {
        if (e is PointerReleasedEventArgs pointer
            && (pointer.InitialPressMouseButton != MouseButton.Left
                || pointer.Source is not Avalonia.Visual source
                || (!ReferenceEquals(source, tscboBranchFilter)
                    && !source.GetVisualAncestors().Contains(tscboBranchFilter))))
        {
            // Selecting a popup row must retain ComboBox's normal selection/close route.
            return;
        }

        if (!tscboBranchFilter.IsDropDownOpen)
        {
            tscboBranchFilter.IsDropDownOpen = true;
        }
    }

    private void tscboBranchFilter_DropDown(object sender, EventArgs e)
    {
        // Avalonia also raises DropDownOpened after the editor update opens the popup.
        if (!_updatingSuggestions)
        {
            UpdateBranchFilterItems();
        }
    }

    private void tscboBranchFilter_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyCustomBranchFilter(checkBranch: true);
        }
    }

    private void tscboBranchFilter_TextChanged(object sender, EventArgs e)
    {
        if (e is AvaloniaPropertyChangedEventArgs args && args.Property != ComboBox.TextProperty)
        {
            return;
        }

        _filterBeingChanged = true;
    }

    private void tscboBranchFilter_TextUpdate(object sender, EventArgs e)
    {
        _filterBeingChanged = true;
        if (!_isApplyingFilter && !_updatingSuggestions)
        {
            UpdateBranchFilterItems();
        }
    }

    private void tsmiDisablePathFilters_Click(object sender, EventArgs e)
        => RevisionGridFilter.SetAndApplyPathFilter(string.Empty);

    private void tsmiDisableAllFilters_Click(object sender, EventArgs e)
        => RevisionGridFilter.ResetAllFiltersAndRefresh();

    private void tsmiAdvancedFilter_Click(object sender, EventArgs e)
        => RevisionGridFilter.ShowRevisionFilterDialog();

    private void tsmiShowReflogBranches_Click(object sender, EventArgs e)
        => ApplyPresetBranchesFilter(RevisionGridFilter.ShowReflog);

    private void tsmiShowBranchesAll_Click(object sender, EventArgs e)
        => ApplyPresetBranchesFilter(RevisionGridFilter.ShowAllBranches);

    private void tsmiShowBranchesCurrent_Click(object sender, EventArgs e)
        => ApplyPresetBranchesFilter(RevisionGridFilter.ShowCurrentBranchOnly);

    private void tsmiShowBranchesFiltered_Click(object sender, EventArgs e)
        => ApplyPresetBranchesFilter(RevisionGridFilter.ShowFilteredBranches);

    private void tsmiShowOnlyFirstParent_Click(object sender, EventArgs e)
        => RevisionGridFilter.ToggleShowOnlyFirstParent();

    private void tsmiShowReflog_Click(object sender, EventArgs e)
        => RevisionGridFilter.ToggleShowReflogReferences();

    private void tssbtnShowBranches_Click(object sender, EventArgs e)
        => tssbtnShowBranches.Flyout?.ShowAt(tssbtnShowBranches);

    // parity-scaffolding: exposes the original filter commands and retained native owner to the parity tests.
    internal TestAccessor GetTestAccessor()
        => new(this);

    public override void AddTranslationItems(ITranslation translation)
    {
        foreach ((string name, string property, string source) in TranslationItems)
        {
            translation.AddTranslationItem(TranslationCategory, name, property, source);
        }
    }

    public override void TranslateItems(ITranslation translation)
    {
        foreach ((string name, string property, string source) in TranslationItems)
        {
            string translated = translation.TranslateItem(TranslationCategory, name, property, () => source) ?? source;
            ApplyTranslation(name, property, translated);
        }
    }

    private void ApplyTranslation(string name, string property, string translated)
    {
        Control control = this.FindControl<Control>(name)!;
        if (property == "ToolTipText")
        {
            ToolTip.SetTip(control, translated);
        }
        else if (control is MenuItem menuItem)
        {
            menuItem.Header = AvaloniaTranslationUtils.ToAvaloniaMnemonics(translated);
        }
        else if (control is TextBlock textBlock)
        {
            textBlock.Text = AvaloniaTranslationUtils.ToAvaloniaMnemonics(translated);
        }
        else if (control is ContentControl contentControl)
        {
            contentControl.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(translated);
        }
    }

    internal void RefreshBrowseDialogShortcutKeys(IReadOnlyList<HotkeyCommand> hotkeys)
    {
        _tslblRevisionFilterToolTip ??= ToolTip.GetTip(tslblRevisionFilter)?.ToString() ?? string.Empty;
        ToolTip.SetTip(
            tslblRevisionFilter,
            _tslblRevisionFilterToolTip.UpdateSuffix(hotkeys.GetShortcutToolTip(FormBrowse.Command.FocusFilter)));
    }

    internal void RefreshRevisionGridShortcutKeys(IReadOnlyList<HotkeyCommand> hotkeys)
    {
        ToolTip.SetTip(
            tsbShowReflog,
            TranslatedStrings.ShowReflogTooltip.UpdateSuffix(
                hotkeys.GetShortcutToolTip(RevisionGridControl.Command.ShowReflogReferences)));
        ToolTip.SetTip(
            tsmiShowOnlyFirstParent,
            TranslatedStrings.ShowOnlyFirstParent.UpdateSuffix(
                hotkeys.GetShortcutToolTip(RevisionGridControl.Command.ShowCurrentBranchOnly)));

        SetInputGesture(tsmiShowBranchesAll, hotkeys, RevisionGridControl.Command.ShowAllBranches);
        SetInputGesture(tsmiShowBranchesFiltered, hotkeys, RevisionGridControl.Command.ShowFilteredBranches);
        SetInputGesture(tsmiShowBranchesCurrent, hotkeys, RevisionGridControl.Command.ShowCurrentBranchOnly);
        SetInputGesture(tsmiResetPathFilters, hotkeys, RevisionGridControl.Command.ResetRevisionPathFilter);
        SetInputGesture(tsmiResetAllFilters, hotkeys, RevisionGridControl.Command.ResetRevisionFilter);
        SetInputGesture(tsmiAdvancedFilter, hotkeys, RevisionGridControl.Command.RevisionFilter);
    }

    internal readonly struct TestAccessor
    {
        private readonly FilterToolBar _control;

        public TestAccessor(FilterToolBar control)
        {
            _control = control;
        }

        public MenuItem tsmiBranchLocal => _control.tsmiBranchLocal;
        public MenuItem tsmiBranchRemote => _control.tsmiBranchRemote;
        public MenuItem tsmiBranchTag => _control.tsmiBranchTag;
        public MenuItem tsmiCommitFilter => _control.tsmiCommitFilter;
        public MenuItem tsmiCommitterFilter => _control.tsmiCommitterFilter;
        public MenuItem tsmiAuthorFilter => _control.tsmiAuthorFilter;
        public MenuItem tsmiDiffContainsFilter => _control.tsmiDiffContainsFilter;
        public ToggleButton tsmiShowOnlyFirstParent => _control.tsmiShowOnlyFirstParent;
        public ToggleButton tsbShowReflog => _control.tsbShowReflog;
        public ToolbarComboBox tstxtRevisionFilter => _control.tstxtRevisionFilter;
        public Label tslblRevisionFilter => _control.tslblRevisionFilter;
        public IconSplitButton tsbtnAdvancedFilter => _control.tsbtnAdvancedFilter;
        public IconSplitButton tssbtnShowBranches => _control.tssbtnShowBranches;
        public MenuItem tsmiShowBranchesAll => _control.tsmiShowBranchesAll;
        public MenuItem tsmiShowBranchesCurrent => _control.tsmiShowBranchesCurrent;
        public MenuItem tsmiShowBranchesFiltered => _control.tsmiShowBranchesFiltered;
        public ToolbarComboBox tscboBranchFilter => _control.tscboBranchFilter;
        public void RefreshRevisionFunction(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs) => _control.RefreshRevisionFunction(getRefs);
        public IconDropDownButton tsddbtnBranchFilter => _control.tsddbtnBranchFilter;
        public IconDropDownButton tsddbtnRevisionFilter => _control.tsddbtnRevisionFilter;
        public bool _isApplyingFilter => _control._isApplyingFilter;
        public bool _filterBeingChanged => _control._filterBeingChanged;

        public IRevisionGridFilter RevisionGridFilter => _control.RevisionGridFilter;

        public void ApplyCustomBranchFilter(bool checkBranch) => _control.ApplyCustomBranchFilter(checkBranch);

        public void ApplyRevisionFilter() => _control.ApplyRevisionFilter();

        public IGitModule GetModule() => _control.GetModule();
    }
}
