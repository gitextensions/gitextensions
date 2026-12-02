using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Remotes;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Infrastructure;
using GitUI.Theming;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft;
using ResourceManager;
using ColumnHeader = GitUI.Compat.WinFormsControls.ColumnHeader;
using MediaColor = Avalonia.Media.Color;
using TableLayoutPanel = GitUI.Compat.WinFormsControls.TableLayoutPanel;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormRemotes : GitModuleForm
{
    private sealed class SortableGitRefList : List<IGitRef>
    {
        private static readonly Dictionary<string, Comparison<IGitRef>> _comparisons;

        static SortableGitRefList()
        {
            _comparisons = new(StringComparer.Ordinal)
            {
                [nameof(IGitRef.LocalName)] = (x, y) => string.Compare(x.LocalName, y.LocalName, StringComparison.Ordinal),
                [nameof(IGitRef.TrackingRemote)] = (x, y) => string.Compare(x.TrackingRemote, y.TrackingRemote, StringComparison.Ordinal),
                [nameof(IGitRef.MergeWith)] = (x, y) => string.Compare(x.MergeWith, y.MergeWith, StringComparison.Ordinal),
            };
        }

        public void SortBy(string property, bool ascending)
        {
            Comparison<IGitRef> compare = _comparisons[property];
            Sort(ascending ? compare : (x, y) => compare(y, x));
        }
    }

    private readonly FormRemotesController _formRemotesController = new();
    private IConfigFileRemoteSettingsManager? _remotesManager;
    private string? _remoteBranchSortProperty;
    private bool _remoteBranchSortAscending;
    private IGitBranchNameNormaliser _branchNameNormaliser = null!;
    private ConfigFileRemote? _selectedRemote;
    private IGitRef? _selectedPullBehaviorHead;
    private string _displayedTrackingRemote = string.Empty;
    private string _displayedMergeWith = string.Empty;
    private IList<Repository>? _repositoryHistory;
    private MediaColor? _remoteColor;
    private bool _updatingPullBehaviorControls;

    // A native chooser can outlive its remote draft or an intervening edit to the same field.
    private long _remoteDraftVersion;
    private long _sshKeyRequestVersion;
    private long _remoteColorRequestVersion;
    private bool _deleteRequestInProgress;

    private string[] _genericRemotesNames = ["origin", "upstream", "fork", "remote", "internal", .. AppSettings.CustomGenericRemoteNames];

    #region Translation
    private readonly TranslationString _remoteBranchDataError =
        new("Invalid ´{1}´ found for branch ´{0}´." + Environment.NewLine + "Value has been reset to empty value.");

    private readonly TranslationString _gitMessage =
      new("Message");

    private readonly TranslationString _questionDeleteRemote =
        new("Are you sure you want to delete this remote?");

    private readonly TranslationString _questionDeleteRemoteCaption =
        new("Delete");

    private readonly TranslationString _sshKeyOpenFilter =
        new("Private key (*.ppk)");

    private readonly TranslationString _sshKeyOpenCaption =
        new("Select ssh key file");

    private readonly TranslationString _labelUrlAsFetch =
        new("Fetch &Url");

    private readonly TranslationString _labelUrlAsFetchPush =
        new("&Url");

    private readonly TranslationString _gbMgtPanelHeaderNew =
        new("Create New Remote");

    private readonly TranslationString _gbMgtPanelHeaderEdit =
        new("Edit Remote Details");

    private readonly TranslationString _btnDeleteTooltip =
        new("Delete the selected remote");

    private readonly TranslationString _btnNewTooltip =
        new("Add a new remote");

    private readonly TranslationString _btnToggleStateTooltip_Activate =
        new("Activate the selected remote");

    private readonly TranslationString _btnToggleStateTooltip_Deactivate =
        new(@"Deactivate the selected remote.
Inactive remote is completely invisible to git.");

    private readonly TranslationString _lvgEnabledHeader =
        new("Active");

    private readonly TranslationString _lvgDisabledHeader =
        new("Inactive");

    private readonly TranslationString _enabledRemoteAlreadyExists =
        new("An active remote named \"{0}\" already exists.");

    private readonly TranslationString _disabledRemoteAlreadyExists =
        new("An inactive remote named \"{0}\" already exists.");
    #endregion

    public FormRemotes()
    {
        InitializeComponent();
        ApplySourceAutoSize();
        WireControls();
        InitializeComplete();
        btnRemoteColor.Tag = btnRemoteColor.Content;
    }

    public FormRemotes(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        ApplySourceAutoSize();
        WireControls();
        InitializeComplete();

        // Persist the text of the buttons to be able to restore it whenever the color is reset
        btnRemoteColor.Tag = btnRemoteColor.Content;

        _branchNameNormaliser = commands.GetRequiredService<IGitBranchNameNormaliser>();
        GitBranchNameOptions options = new(replacementToken: AppSettings.AutoNormaliseSymbol, allowTrailingSlash: true);

        // remove text from 'new' and 'delete' buttons because now they are represented by icons
        txtRemotePrefix.LostFocus += (_, _) => txtRemotePrefix.Text = _branchNameNormaliser.Normalise(txtRemotePrefix.Text ?? string.Empty, options);

        ToolTip.SetTip(New, _btnNewTooltip.Text);
        ToolTip.SetTip(Delete, _btnDeleteTooltip.Text);
    }

    private void ApplySourceAutoSize()
    {
        // Set the minimum height of the color button after initialization
        WinFormsAutoSizeContentControl.Attach(btnRemoteColor, 14, 25);
        WinFormsAutoSizeContentControl.Attach(btnRemoteColorReset, 14, 25);
    }

    private void WireControls()
    {
        Remotes.ItemTemplate = new FuncDataTemplate<RemoteListItem>(
            (entry, _) =>
            {
                if (entry?.Remote is null)
                {
                    return new TextBlock
                    {
                        Text = entry?.Header ?? string.Empty,
                        FontWeight = FontWeight.SemiBold,
                        Margin = new Avalonia.Thickness(4, 4, 4, 2),
                    };
                }

                TextBlock item = new()
                {
                    Text = entry.Remote.Name ?? string.Empty,
                    Margin = new Avalonia.Thickness(12, 1, 4, 1),
                };
                if (entry.Remote.Disabled)
                {
                    item.Foreground = Brushes.Gray;
                }

                return item;
            },
            supportsRecycling: false);
        RemoteBranches.ItemTemplate = new FuncDataTemplate<IGitRef>(
            (head, _) => CreateRemoteBranchRow(head),
            supportsRecycling: false);
        Remotes.AddColumns(columnHeader1);
        RemoteBranches.AddColumns(BranchName, RemoteCombo, MergeWith);
        BranchName.PointerReleased += RemoteBranches_ColumnHeaderPointerReleased;
        RemoteCombo.PointerReleased += RemoteBranches_ColumnHeaderPointerReleased;
        MergeWith.PointerReleased += RemoteBranches_ColumnHeaderPointerReleased;

        Remotes.SelectionChanged += Remotes_SelectedIndexChanged;
        Remotes.ContainerPrepared += Remotes_ContainerPrepared;

        // Debounce resize events to avoid excessive column recalculations during continuous resize operations
        const int resizeDebounceIntervalMs = 150;
        DispatcherTimer resizeDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(resizeDebounceIntervalMs) };
        resizeDebounceTimer.Tick += (sender, _) =>
        {
            if (sender is DispatcherTimer timer)
            {
                timer.Stop();
                AutoResizeRemotesColumn();
            }
        };
        Remotes.SizeChanged += (_, _) =>
        {
            resizeDebounceTimer.Stop();
            resizeDebounceTimer.Start();
        };
        Remotes.PointerReleased += Remotes_MouseUp;
        New.Click += NewClick;
        Delete.Click += DeleteClick;
        btnToggleState.Click += btnToggleState_Click;
        Save.Click += SaveClick;
        RemoteName.TextChanged += RemoteName_TextChanged;
        RemoteName.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                _remoteDraftVersion++;
            }
        };
        RemoteName.GotFocus += RemoteName_Enter;
        Url.GotFocus += Url_Enter;
        comboBoxPushUrl.GotFocus += ComboBoxPushUrl_Enter;
        checkBoxSepPushUrl.IsCheckedChanged += checkBoxSepPushUrl_CheckedChanged;
        folderBrowserButtonUrl.PathShowingControl = Url;
        folderBrowserButtonPushUrl.PathShowingControl = comboBoxPushUrl;
        btnRemoteColor.Click += btnRemoteColor_Click;
        btnRemoteColorReset.Click += btnRemoteColorReset_Click;
        SshBrowse.Click += SshBrowseClick;
        PuttySshKey.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                _sshKeyRequestVersion++;
            }
        };
        LoadSSHKey.Click += LoadSshKeyClick;
        TestConnection.Click += TestConnectionClick;

        RemoteBranches.SelectionChanged += RemoteBranchesSelectionChanged;
        RemoteRepositoryCombo.LostFocus += RemoteRepositoryComboValidated;
        DefaultMergeWithCombo.LostFocus += DefaultMergeWithComboValidated;
        DefaultMergeWithCombo.DropDownOpened += DefaultMergeWithComboDropDown;
        SaveDefaultPushPull.Click += SaveDefaultPushPullClick;
    }

    private static Control CreateRemoteBranchRow(IGitRef? head)
    {
        Grid row = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
        };
        TextBlock branchName = new() { Text = head?.LocalName ?? string.Empty, Margin = new Avalonia.Thickness(2) };
        TextBlock trackingRemote = new() { Text = head?.TrackingRemote ?? string.Empty, Margin = new Avalonia.Thickness(2) };
        TextBlock mergeWith = new() { Text = head?.MergeWith ?? string.Empty, Margin = new Avalonia.Thickness(2) };
        Grid.SetColumn(trackingRemote, 1);
        Grid.SetColumn(mergeWith, 2);
        row.Children.Add(branchName);
        row.Children.Add(trackingRemote);
        row.Children.Add(mergeWith);
        return row;
    }

    private void AutoResizeRemotesColumn()
    {
        if (Remotes.ItemCount == 0)
        {
            return;
        }

        // First, auto-size the column to fit its content
        double contentWidth = WinFormsListViewColumnSizer.Measure(
            Remotes,
            UserGitRemotes?.Select(remote => remote.Name) ?? []);

        // If the content is narrower than the visible area, expand the column to fill the available space.
        // If the content is wider, the column keeps its larger width, allowing a horizontal scrollbar to appear.
        double availableWidth = Math.Max(0, Remotes.Bounds.Width - 4);
        columnHeader1.SourceWidth = Math.Max(contentWidth, availableWidth);
        Remotes.InvalidateMeasure();
    }

    /// <summary>
    /// If this is not null before showing the dialog the given
    /// remote name will be preselected in the listbox.
    /// </summary>
    /// <remarks>exclusive of <see cref="PreselectLocalOnLoad"/>.</remarks>
    public string? PreselectRemoteOnLoad { get; set; }

    /// <summary>
    /// If this is not null before showing the dialog tab "Default push behavior" is opened
    /// and the given local name will be preselected in the listbox.
    /// </summary>
    /// <remarks>exclusive of <see cref="PreselectRemoteOnLoad"/>.</remarks>
    public string? PreselectLocalOnLoad { get; set; }

    /// <summary>
    /// Gets the list of remotes configured in .git/config file.
    /// </summary>
    private List<ConfigFileRemote>? UserGitRemotes { get; set; }

    private void Url_Enter(object sender, EventArgs e)
        => FillWithSomeGeneratedRemoteUrls(Url, r => r.Url!);

    private void ComboBoxPushUrl_Enter(object sender, EventArgs e)
        => FillWithSomeGeneratedRemoteUrls(comboBoxPushUrl, r => r.PushUrl!);

    private void BindRemotes(string? preselectRemote)
    {
        Validates.NotNull(UserGitRemotes);

        // we need to unwire and rewire the events to avoid excessive flickering
        List<RemoteListItem> items = [];
        ConfigFileRemote[] enabled = [.. UserGitRemotes.Where(remote => !remote.Disabled)];
        ConfigFileRemote[] disabled = [.. UserGitRemotes.Where(remote => remote.Disabled)];
        if (enabled.Length > 0)
        {
            items.Add(new RemoteListItem(_lvgEnabledHeader.Text, Remote: null));
            items.AddRange(enabled.Select(remote => new RemoteListItem(Header: null, Remote: remote)));
        }

        if (disabled.Length > 0)
        {
            items.Add(new RemoteListItem(_lvgDisabledHeader.Text, Remote: null));
            items.AddRange(disabled.Select(remote => new RemoteListItem(Header: null, Remote: remote)));
        }

        Remotes.SelectionChanged -= Remotes_SelectedIndexChanged;
        try
        {
            Remotes.ItemsSource = items;
        }
        finally
        {
            Remotes.SelectionChanged += Remotes_SelectedIndexChanged;
        }

        if (UserGitRemotes.Count != 0)
        {
            RemoteListItem? preselected = !string.IsNullOrEmpty(preselectRemote)
                ? items.FirstOrDefault(item => item.Remote?.Name == preselectRemote)
                : null;

            // default fallback - if the preselection didn't work select the first available one
            Remotes.SelectedItem = preselected ?? items.First(item => item.Remote is not null);
            Remotes.ScrollIntoView(Remotes.SelectedItem);
            Remotes.Focus();
            AutoResizeRemotesColumn();
        }
        else
        {
            Remotes_SelectedIndexChanged(Remotes, EventArgs.Empty);
            Delete.IsEnabled = false;
            btnToggleState.IsEnabled = false;
            RemoteName.Focus();
        }
    }

    private void Remotes_ContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        bool isHeader = e.Index >= 0
            && e.Index < Remotes.ItemCount
            && Remotes.Items[e.Index] is RemoteListItem { Remote: null };
        e.Container.IsEnabled = !isHeader;
        e.Container.Focusable = !isHeader;
        e.Container.IsHitTestVisible = !isHeader;
    }

    private void BindBtnToggleState(bool disabled)
    {
        btnToggleState.Icon = (disabled
            ? Properties.Images.EyeOpened
            : Properties.Images.EyeClosed).AdaptLightness();
        ToolTip.SetTip(btnToggleState, disabled
            ? (_btnToggleStateTooltip_Activate.Text ?? "").Trim()
            : (_btnToggleStateTooltip_Deactivate.Text ?? "").Trim());
    }

    private IGitRef? GetHeadForSelectedRemoteBranch()
        => RemoteBranches.SelectedItem as IGitRef;

    private void Initialize(string? preselectRemote = null, string? preselectLocal = null)
    {
        Validates.NotNull(_remotesManager);

        // refresh registered git remotes
        UserGitRemotes = [.. _remotesManager.LoadRemotes(true)];

        InitialiseTabRemotes(preselectRemote);

        if (preselectLocal is not null && UserGitRemotes.Count != 0)
        {
            ActivateTabDefaultPullBehaviors();
        }

        InitialiseTabDefaultPullBehaviors(preselectLocal);
    }

    private void ActivateTabDefaultPullBehaviors()
    {
        tabControl1.SelectedItem = tabPage2;
    }

    private void InitialiseTabRemotes(string? preselectRemote = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Remotes.LoadRecentHistoryAsync);

        // because the binding the same BindingList to multiple controls,
        // and changes in one of the bound control automatically get reflected
        // in the other control, which causes rather frustrating UX.
        // to address that, re-create binding lists for each individual control

        // to stop the flicker binding the lists and
        // when the selected remote is getting reset and then selected again
        // Avalonia batches the resulting layout while this dispatcher callback binds the controls.
        _repositoryHistory = repositoryHistory;
        Url.ItemsSource = repositoryHistory.Select(repository => repository.Path).ToList();
        Url.SelectedItem = null;

        comboBoxPushUrl.ItemsSource = repositoryHistory.Select(repository => repository.Path).ToList();
        comboBoxPushUrl.SelectedItem = null;

        BindRemotes(preselectRemote);
    }

    private void InitialiseTabDefaultPullBehaviors(string? preselectLocal = null)
    {
        SortableGitRefList heads = [.. Module.GetRefs(RefsFilter.Heads).OrderBy(r => r.LocalName)];
        _remoteBranchSortProperty = null;

        RemoteRepositoryCombo.ItemsSource = new[] { string.Empty }.Concat(UserGitRemotes!.Select(remote => remote.Name ?? string.Empty)).ToList();

        RemoteBranches.SelectionChanged -= RemoteBranchesSelectionChanged;
        _selectedPullBehaviorHead = null;
        RemoteBranches.ItemsSource = heads;
        RemoteBranches.SelectedItem = null;
        RemoteBranches.SelectionChanged += RemoteBranchesSelectionChanged;

        IGitRef? preselectLocalRef = heads.FirstOrDefault(r => r.LocalName == preselectLocal);
        if (preselectLocalRef is not null)
        {
            RemoteBranches.SelectedItem = preselectLocalRef;
        }
        else if (heads.Count > 0)
        {
            RemoteBranches.SelectedItem = heads[0];
        }
    }

    private void RemoteBranches_ColumnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || RemoteBranches.ItemsSource is null)
        {
            return;
        }

        string property = ReferenceEquals(sender, BranchName)
            ? nameof(IGitRef.LocalName)
            : ReferenceEquals(sender, RemoteCombo) ? nameof(IGitRef.TrackingRemote) : nameof(IGitRef.MergeWith);
        _remoteBranchSortAscending = _remoteBranchSortProperty != property || !_remoteBranchSortAscending;
        _remoteBranchSortProperty = property;

        IGitRef? selectedHead = GetHeadForSelectedRemoteBranch();
        SortableGitRefList heads = [.. RemoteBranches.Items.OfType<IGitRef>()];
        heads.SortBy(property, _remoteBranchSortAscending);
        RemoteBranches.SelectionChanged -= RemoteBranchesSelectionChanged;
        try
        {
            RemoteBranches.ItemsSource = heads;
            RemoteBranches.SelectedItem = selectedHead;
        }
        finally
        {
            RemoteBranches.SelectionChanged += RemoteBranchesSelectionChanged;
        }

        e.Handled = true;
    }

    private void SetRemoteColor(MediaColor? color)
    {
        _remoteColor = color;
        btnRemoteColor.Content = color is { } value
            ? new Border
            {
                Width = 32,
                Height = 14,
                Background = new SolidColorBrush(value),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Avalonia.Thickness(1),
            }
            : btnRemoteColor.Tag;
        btnRemoteColorReset.IsVisible = color is not null;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        application_Idle(this, e);
    }

    private void application_Idle(object? sender, EventArgs e)
    {
        // we need this event only once, so use the runtime-load hook

        // make sure only single load option is given
        if (PreselectRemoteOnLoad is not null && PreselectLocalOnLoad is not null)
        {
            throw new ArgumentException($"Only one option allowed:" +
                $" Either {nameof(PreselectRemoteOnLoad)} or {nameof(PreselectLocalOnLoad)}");
        }

        pnlMgtPuttySsh.IsVisible = OperatingSystem.IsWindows() && GitSshHelpers.IsPlink;

        // if Putty SSH isn't enabled, reduce the minimum height of the form
        MinHeight = pnlMgtPuttySsh.IsVisible ? 361 : 270;
        Height = MinHeight + 36;

        if (!AppSettings.AlwaysShowAdvOpt)
        {
            lblRemoteColor.IsVisible = false;
            flpnlRemoteColors.IsVisible = false;
            lblRemotePrefix.IsVisible = false;
            txtRemotePrefix.IsVisible = false;
        }

        // adjust width of the labels if required
        // this may be necessary if the translated labels require more space than English versions
        // the longest label is likely to be label3 (Private key file), so use it as a guide
        tableLayoutPanel1.AdjustWidthToSize(0, label3);
        double labelWidth = Math.Max(tblpnlMgtDetails.ColumnDefinitions[0].Width.Value,
            tableLayoutPanel1.ColumnDefinitions[0].Width.Value);
        GridLength sharedLabelWidth = new(labelWidth);
        tblpnlMgtDetails.ColumnDefinitions[0].Width = sharedLabelWidth;
        tableLayoutPanel1.ColumnDefinitions[0].Width = sharedLabelWidth;
        label1.MinWidth = label1.MaxWidth = labelWidth;        // Name
        label2.MinWidth = label2.MaxWidth = labelWidth;        // Url
        labelPushUrl.MinWidth = labelPushUrl.MaxWidth = labelWidth;  // Push URL

        _remotesManager = new ConfigFileRemoteSettingsManager(() => Module);

        // load the data for the very first time
        Initialize(PreselectRemoteOnLoad, PreselectLocalOnLoad);
    }

    private static MediaColor GetDefaultRemoteColor()
    {
        System.Drawing.Color color = AppColor.RemoteBranch.GetThemeColor();
        return MediaColor.FromArgb(color.A, color.R, color.G, color.B);
    }

    private void btnRemoteColor_Click(object? sender, RoutedEventArgs e)
    {
        this.InvokeAndForget(async () =>
        {
            // Avalonia provides the color editor as a control. Own it in a modal so only OK changes the remote draft.
            if (!IsVisible)
            {
                return;
            }

            long draftVersion = _remoteDraftVersion;
            long requestVersion = ++_remoteColorRequestVersion;
            ColorView picker = new() { Color = _remoteColor ?? GetDefaultRemoteColor(), IsAlphaEnabled = false };
            Button btnOK = new() { Content = TranslatedStrings.OK, IsDefault = true, MinWidth = 75 };
            Button btnCancel = new() { Content = TranslatedStrings.Cancel, IsCancel = true, MinWidth = 75 };
            btnOK.Classes.Add("gitextensions-dialog-action");
            btnCancel.Classes.Add("gitextensions-dialog-action");

            Window colorDialog = new()
            {
                Title = lblRemoteColor.Content?.ToString() ?? string.Empty,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                CanResize = false,
                MinWidth = 360,
                Content = new StackPanel
                {
                    Margin = new Avalonia.Thickness(12),
                    Spacing = 8,
                    Children =
                    {
                        picker,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 6,
                            Children = { btnOK, btnCancel },
                        },
                    },
                },
            };
            btnOK.Click += (_, _) => colorDialog.Close(picker.Color);
            btnCancel.Click += (_, _) => colorDialog.Close();

            if (await ModalDialog.ShowAsync<MediaColor?>(colorDialog, this) is { } accepted
                && IsVisible
                && draftVersion == _remoteDraftVersion
                && requestVersion == _remoteColorRequestVersion)
            {
                SetRemoteColor(accepted);
            }
        });
    }

    private void btnRemoteColorReset_Click(object? sender, EventArgs e)
    {
        _remoteColorRequestVersion++;
        SetRemoteColor(color: null);
    }

    private void btnToggleState_Click(object sender, EventArgs e)
    {
        if (_selectedRemote is null)
        {
            btnToggleState.IsVisible = false;
            return;
        }

        Validates.NotNull(_remotesManager);

        _selectedRemote.Disabled = !_selectedRemote.Disabled;

        Validates.NotNull(_selectedRemote.Name);

        _remotesManager.ToggleRemoteState(_selectedRemote.Name, _selectedRemote.Disabled);

        Initialize(_selectedRemote.Name);
    }

    private bool ValidateRemoteDoesNotExist(string remote)
    {
        Validates.NotNull(_remotesManager);

        if (_remotesManager.EnabledRemoteExists(remote))
        {
            MessageBoxes.Show(this, string.Format(_enabledRemoteAlreadyExists.Text, remote), _gitMessage.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Exclamation);

            return false;
        }

        if (_remotesManager.DisabledRemoteExists(remote))
        {
            MessageBoxes.Show(this, string.Format(_disabledRemoteAlreadyExists.Text, remote), _gitMessage.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Exclamation);

            return false;
        }

        return true;
    }

    private void SaveClick(object sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(RemoteName.Text))
        {
            return;
        }

        string remote = RemoteName.Text.Trim();
        string remoteUrl = (Url.Text ?? string.Empty).Trim();
        string remotePushUrl = (comboBoxPushUrl.Text ?? string.Empty).Trim();
        bool creatingNew = _selectedRemote is null;
        string? selectedRemoteName = _selectedRemote?.Name;
        bool renaming = selectedRemoteName is not null && selectedRemoteName != remote;
        string remotePrefix = txtRemotePrefix.Text ?? string.Empty;
        string preselectRemote = selectedRemoteName ?? remote;

        string? color = _remoteColor is MediaColor remoteColor
            ? $"#{remoteColor.R:X2}{remoteColor.G:X2}{remoteColor.B:X2}"
            : null;

        try
        {
            // disable the control while saving
            tabControl1.IsEnabled = false;

            if (ShouldUseFetchUrlForPush(remoteUrl, remotePushUrl))
            {
                checkBoxSepPushUrl.IsChecked = false;
            }

            if ((creatingNew || renaming) && !ValidateRemoteDoesNotExist(remote))
            {
                return;
            }

            Validates.NotNull(_remotesManager);

            // update all other remote properties
            ConfigFileRemoteSaveResult result;
            try
            {
                result = _remotesManager.SaveRemote(_selectedRemote,
                    remote,
                    remoteUrl,
                    checkBoxSepPushUrl.IsChecked == true ? remotePushUrl : null,
                    PuttySshKey.Text ?? string.Empty,
                    color,
                    remotePrefix);
            }
            catch (ExternalOperationException exception) when (renaming)
            {
                // Git command failures throw from the shared save path. Show the error in the original dialog and retain its selected remote.
                result = new ConfigFileRemoteSaveResult(exception.Message, false);
            }

            if (!string.IsNullOrEmpty(result.UserMessage))
            {
                MessageBoxes.Show(this, result.UserMessage, _gitMessage.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Exclamation);
                return;
            }
            else
            {
                preselectRemote = remote;

                // This will cause the module's remotes colors to reload
                Module.ResetRemoteColors();

                ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    IList<Repository> repositoryHistory = await RepositoryHistoryManager.Remotes.LoadRecentHistoryAsync();

                    // The JTF-integrated switch: the Avalonia dispatcher is not pumped
                    // while JoinableTaskFactory.Run blocks this (the main) thread.
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    _formRemotesController.RemoteUpdate(repositoryHistory, _selectedRemote?.Url, remoteUrl);
                    if (checkBoxSepPushUrl.IsChecked == true)
                    {
                        _formRemotesController.RemoteUpdate(repositoryHistory, _selectedRemote?.PushUrl, remotePushUrl);
                    }

                    await RepositoryHistoryManager.Remotes.SaveRecentHistoryAsync(repositoryHistory);
                });
            }

            UICommands.StartPullDialogAndPullImmediately(
                remote: remote,
                pullAction: GitPullAction.Fetch);
            UICommands.RepoChangedNotifier.Notify();
        }
        finally
        {
            // re-enable the control and re-initialize
            tabControl1.IsEnabled = true;
            Initialize(preselectRemote);
        }
    }

    // Repository paths can differ by case, including when the client runs on Windows.
    private bool ShouldUseFetchUrlForPush(string remoteUrl, string remotePushUrl)
        => (string.IsNullOrEmpty(remotePushUrl) && checkBoxSepPushUrl.IsChecked == true)
            || (!string.IsNullOrEmpty(remotePushUrl)
                && remotePushUrl.Equals(remoteUrl, StringComparison.Ordinal));

    private void NewClick(object sender, EventArgs e)
    {
        Remotes.SelectedItem = null;
        RemoteName.Focus();
    }

    private void DeleteClick(object sender, EventArgs e)
    {
        // The native modal confirmation can process queued selection changes.
        if (!IsVisible || _deleteRequestInProgress || _selectedRemote is not { } selectedRemote)
        {
            return;
        }

        IGitModule module = Module;
        _deleteRequestInProgress = true;
        try
        {
            if (MessageBoxes.Show(this,
                                _questionDeleteRemote.Text,
                                _questionDeleteRemoteCaption.Text,
                                WinFormsShims.MessageBoxButtons.YesNo,
                                WinFormsShims.MessageBoxIcon.Warning,
                                WinFormsShims.MessageBoxDefaultButton.Button2) == WinFormsShims.DialogResult.Yes
                && IsVisible
                && ReferenceEquals(Module, module))
            {
                Validates.NotNull(_remotesManager);

                // Git may remove tracking refs before it discovers an existing config lock.
                string configLock = Path.Combine(module.GitCommonDirectory, "config.lock");
                if (Path.Exists(configLock))
                {
                    MessageBoxes.ShowError(this, $"Git configuration is locked: {configLock}", TranslatedStrings.Error);
                    return;
                }

                string output;
                try
                {
                    output = _remotesManager.RemoveRemote(selectedRemote);
                }
                catch (ExternalOperationException exception)
                {
                    // Report a rejected Git operation within its owning dialog.
                    MessageBoxes.ShowError(this, exception.Message, TranslatedStrings.Error);
                    return;
                }

                if (!string.IsNullOrEmpty(output))
                {
                    MessageBoxes.Show(this, output, _gitMessage.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Information);
                }

                // Deleting a remote from the history list may be undesirable as
                // it would hinder user's ability to *quickly* clone the remote repository
                // The flipside is that the history list may grow long without a UI to manage it

                if (IsVisible && ReferenceEquals(Module, module))
                {
                    Initialize();
                }
            }
        }
        finally
        {
            _deleteRequestInProgress = false;
        }
    }

    private void SshBrowseClick(object sender, EventArgs e)
    {
        this.InvokeAndForget(SshBrowseAsync);
    }

    private async Task SshBrowseAsync()
    {
        if (!IsVisible)
        {
            return;
        }

        long draftVersion = _remoteDraftVersion;
        long requestVersion = ++_sshKeyRequestVersion;
        IGitModule module = Module;
        IXdgDesktopPortal portal = UICommands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal) || !OwnsKeyRequest())
        {
            return;
        }

        FilePickerOpenOptions options = new()
        {
            AllowMultiple = false,
            Title = _sshKeyOpenCaption.Text,
            FileTypeFilter =
            [
                new FilePickerFileType(_sshKeyOpenFilter.Text) { Patterns = ["*.ppk"] },
                FilePickerFileTypes.All,
            ],
        };
        options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(".");
        if (!OwnsKeyRequest())
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await PortalPickerGuard.OpenFilePickerAsync(StorageProvider, options, portal, OperatingSystem.IsLinux);
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (OwnsKeyRequest() && !string.IsNullOrEmpty(path))
        {
            PuttySshKey.Text = path;
        }

        bool OwnsKeyRequest() => IsVisible && draftVersion == _remoteDraftVersion && requestVersion == _sshKeyRequestVersion
            && ReferenceEquals(Module, module);
    }

    private void LoadSshKeyClick(object sender, EventArgs e)
    {
        PuttyHelpers.StartPageantIfConfigured(() => PuttySshKey.Text);
    }

    private void TestConnectionClick(object sender, EventArgs e)
    {
        string url = Url.Text ?? string.Empty;
        ThreadHelper.FileAndForget(() => new Plink().ConnectAsync(url));
    }

    private void RemoteBranchesSelectionChanged(object? sender, EventArgs e)
    {
        if (!CommitPullBehaviorEdits())
        {
            RemoteBranches.SelectionChanged -= RemoteBranchesSelectionChanged;
            try
            {
                RemoteBranches.SelectedItem = _selectedPullBehaviorHead;
            }
            finally
            {
                RemoteBranches.SelectionChanged += RemoteBranchesSelectionChanged;
            }

            return;
        }

        IGitRef? head = GetHeadForSelectedRemoteBranch();
        if (head is null)
        {
            _selectedPullBehaviorHead = null;
            return;
        }

        _selectedPullBehaviorHead = head;
        _updatingPullBehaviorControls = true;
        try
        {
            LocalBranchNameEdit.Text = head.Name;

            // Git config can contain remotes that differ only in case.
            RemoteRepositoryCombo.SelectedItem = UserGitRemotes!.FirstOrDefault(x => string.Equals(x.Name, head.TrackingRemote, StringComparison.Ordinal))?.Name;
            if (RemoteRepositoryCombo.SelectedItem is null)
            {
                RemoteRepositoryCombo.SelectedIndex = 0;
            }

            DefaultMergeWithCombo.Text = head.MergeWith;
            _displayedTrackingRemote = RemoteRepositoryCombo.SelectedItem as string ?? string.Empty;
            _displayedMergeWith = DefaultMergeWithCombo.Text ?? string.Empty;
        }
        finally
        {
            _updatingPullBehaviorControls = false;
        }
    }

    private void DefaultMergeWithComboDropDown(object sender, EventArgs e)
    {
        IGitRef? head = GetHeadForSelectedRemoteBranch();
        if (head is null)
        {
            return;
        }

        List<string> items = [""];

        string currentSelectedRemote = (RemoteRepositoryCombo.SelectedItem as string ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(currentSelectedRemote))
        {
            string remoteUrl = Module.GetSetting(string.Format(SettingKeyString.RemoteUrl, currentSelectedRemote));
            if (!string.IsNullOrEmpty(remoteUrl))
            {
                // A remote name can contain slashes, so use its full configured ref prefix.
                string remoteRefPrefix = $"{GitRefName.RefsRemotesPrefix}{currentSelectedRemote}/";
                foreach (IGitRef remoteHead in Module.GetRefs(RefsFilter.Remotes))
                {
                    if (remoteHead.CompleteName.StartsWith(remoteRefPrefix, StringComparison.Ordinal))
                    {
                        items.Add(remoteHead.CompleteName[remoteRefPrefix.Length..]);
                    }
                }
            }
        }

        DefaultMergeWithCombo.ItemsSource = items;
    }

    private void RemoteRepositoryComboValidated(object sender, EventArgs e)
        => CommitPullBehaviorEdits();

    private void DefaultMergeWithComboValidated(object sender, EventArgs e)
        => CommitPullBehaviorEdits();

    private bool CommitPullBehaviorEdits()
    {
        if (_updatingPullBehaviorControls || _selectedPullBehaviorHead is not { } head)
        {
            return true;
        }

        // Avalonia flushes the editors on row changes. Preserve configuration when the displayed fallback was untouched.
        string trackingRemote = RemoteRepositoryCombo.SelectedItem as string ?? string.Empty;
        string mergeWith = DefaultMergeWithCombo.Text ?? string.Empty;
        bool trackingChanged = !string.Equals(trackingRemote, _displayedTrackingRemote, StringComparison.Ordinal);
        bool mergeChanged = !string.Equals(mergeWith, _displayedMergeWith, StringComparison.Ordinal);
        if (!trackingChanged && !mergeChanged)
        {
            return true;
        }

        _updatingPullBehaviorControls = true;
        try
        {
            if (trackingChanged)
            {
                head.TrackingRemote = trackingRemote;
                _displayedTrackingRemote = trackingRemote;
            }

            if (mergeChanged)
            {
                head.MergeWith = mergeWith;
            }

            // The Git ref supplies the merge default when a tracking remote is first added.
            DefaultMergeWithCombo.Text = _displayedMergeWith = head.MergeWith;
            return true;
        }
        catch (ExternalOperationException ex)
        {
            // Native pull editors keep the failed Git value available for retry on the same row.
            MessageBoxes.ShowError(this, ex.Message.Trim(), TranslatedStrings.Error);
            return false;
        }
        finally
        {
            // Avalonia's read-only row template stores the resolved text rather than binding to the Git ref.
            if (RemoteBranches.ContainerFromItem(head) is ListBoxItem { Presenter.Child: Grid row })
            {
                ((TextBlock)row.Children[1]).Text = head.TrackingRemote;
                ((TextBlock)row.Children[2]).Text = head.MergeWith;
            }

            _updatingPullBehaviorControls = false;
        }
    }

    private void SaveDefaultPushPullClick(object sender, EventArgs e)
    {
        if (CommitPullBehaviorEdits())
        {
            Initialize();
        }
    }

    private void RemoteName_TextChanged(object sender, EventArgs e)
    {
        Save.IsEnabled = (RemoteName.Text ?? string.Empty).Trim().Length > 0;
    }

    private void Remotes_SelectedIndexChanged(object? sender, EventArgs e)
    {
        ConfigFileRemote? selectedRemote = (Remotes.SelectedItem as RemoteListItem)?.Remote;
        if (selectedRemote is not null && _selectedRemote == selectedRemote)
        {
            return;
        }

        _remoteDraftVersion++;
        Delete.IsEnabled = btnToggleState.IsEnabled = false;
        RemoteName.Text = string.Empty;
        Url.Text = string.Empty;
        comboBoxPushUrl.Text = string.Empty;
        checkBoxSepPushUrl.IsChecked = false;
        PuttySshKey.Text = string.Empty;
        gbMgtPanel.Header = _gbMgtPanelHeaderNew.Text;
        txtRemotePrefix.Text = string.Empty;
        SetRemoteColor(color: null);

        if (selectedRemote is null)
        {
            _selectedRemote = null;
            flpnlRemoteManagement.IsEnabled = true;
            return;
        }

        // reset all controls and disable all buttons until we have a selection
        _selectedRemote = selectedRemote;

        Delete.IsEnabled = btnToggleState.IsEnabled = true;
        RemoteName.Text = _selectedRemote.Name;
        Url.Text = _selectedRemote.Url;
        comboBoxPushUrl.Text = _selectedRemote.PushUrl;
        checkBoxSepPushUrl.IsChecked = !string.IsNullOrEmpty(_selectedRemote.PushUrl);
        PuttySshKey.Text = _selectedRemote.PuttySshKey;
        gbMgtPanel.Header = _gbMgtPanelHeaderEdit.Text;
        BindBtnToggleState(_selectedRemote.Disabled);
        btnToggleState.IsVisible = true;
        flpnlRemoteManagement.IsEnabled = !_selectedRemote.Disabled;
        txtRemotePrefix.Text = _selectedRemote.Prefix;

        SetRemoteColor(MediaColor.TryParse(_selectedRemote.Color, out MediaColor color)
            ? color
            : null);
    }

    private void checkBoxSepPushUrl_CheckedChanged(object sender, EventArgs e)
    {
        ShowSeparatePushUrl(checkBoxSepPushUrl.IsChecked == true);
    }

    private void Remotes_MouseUp(object sender, PointerReleasedEventArgs e)
    {
        flpnlRemoteManagement.IsEnabled = !_selectedRemote?.Disabled ?? true;
    }

    private void ShowSeparatePushUrl(bool visible)
    {
        labelPushUrl.IsVisible = visible;
        comboBoxPushUrl.IsVisible = visible;
        folderBrowserButtonPushUrl.IsVisible = visible;

        // WinForms' nested AutoSize containers grow by the newly visible 31-pixel row.
        // These are the source's native-96-DPI sizes; Avalonia applies monitor scaling.
        double pushUrlRowHeight = visible ? 31 : 0;
        gbMgtPanel.Height = 172 + pushUrlRowHeight;
        flpnlRemoteManagement.Height = 150 + pushUrlRowHeight;
        pnlMgtDetails.Height = 107 + pushUrlRowHeight;
        tblpnlMgtDetails.Height = 85 + pushUrlRowHeight;

        label2.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(visible
            ? _labelUrlAsFetch.Text
            : _labelUrlAsFetchPush.Text);
    }

    private void FillWithSomeGeneratedRemoteUrls(CaseSensitiveComboBox combobox, Func<ConfigFileRemote, string> urlGetter)
    {
        string remoteName = RemoteName.Text ?? string.Empty;
        bool fillEmptyUrl = true;

        if (string.IsNullOrWhiteSpace(remoteName) || _genericRemotesNames.Contains(remoteName))
        {
            remoteName = "TO_REPLACE";
            fillEmptyUrl = false;
        }

        if (UserGitRemotes?.Count != 0)
        {
            HashSet<string> candidates = new(UserGitRemotes!.Count);

            // TODO: Same thing for AzureDevOpsRemoteParser (that doesn't have the same url format!) ???
            GitHostingRemoteParser gitHostingRemoteParser = new();
            foreach (ConfigFileRemote remote in UserGitRemotes)
            {
                string url = urlGetter(remote);

                if (string.IsNullOrEmpty(url))
                {
                    continue;
                }

                // Simple replace tentative
                if (url.Contains(remote.Name!))
                {
                    candidates.Add(urlGetter(remote).Replace($"{remote.Name}/", $"{remoteName}/"));
                }

                // Extract from "known" git hosting pattern
                if (gitHostingRemoteParser.TryExtractGitHostingDataFromRemoteUrl(remote.Url!, out _, out string? owner, out _))
                {
                    candidates.Add(url.Replace($"{owner}/", $"{remoteName}/"));
                }
            }

            if (candidates.Count > 0)
            {
                string previousValues = combobox.Text ?? string.Empty;
                List<string> proposedRepositories = [.. _repositoryHistory!.Select(r => r.Path)];
                bool added = false;
                foreach (string url in candidates)
                {
                    if (!proposedRepositories.Any(r => r == url))
                    {
                        added = true;
                        proposedRepositories.Insert(0, url);
                    }
                }

                if (added)
                {
                    // if there is a previous value, keep it
                    if (!string.IsNullOrEmpty(previousValues))
                    {
                        proposedRepositories.Insert(0, previousValues);
                    }

                    combobox.ItemsSource = proposedRepositories;

                    // Don't auto select a value when generic remote name entered or more than 1 result added.
                    // (The WinForms DataSource binding auto-selects the first item otherwise.)
                    bool leaveSelectionEmpty = string.IsNullOrEmpty(previousValues) && (!fillEmptyUrl || candidates.Count > 1);
                    combobox.SelectedIndex = leaveSelectionEmpty ? -1 : 0;
                    combobox.Text = leaveSelectionEmpty ? string.Empty : proposedRepositories[0];
                }
            }
        }
    }

    private void RemoteName_Enter(object sender, EventArgs e)
    {
        if (!string.IsNullOrEmpty(RemoteName.Text) || string.IsNullOrEmpty(Url.Text))
        {
            return;
        }

        GitHostingRemoteParser gitHostingRemoteParser = new();
        if (gitHostingRemoteParser.TryExtractGitHostingDataFromRemoteUrl(Url.Text, out _, out string? owner, out _))
        {
            RemoteName.Text = owner;
            RemoteName.SelectAll();
        }
    }

    public override void AddTranslationItems(GitExtensions.Extensibility.Translations.ITranslation translation)
    {
        // The native button must expose its label while registering its original Text key.
        object? colorContent = btnRemoteColor.Content;
        btnRemoteColor.Content = btnRemoteColor.Tag ?? colorContent;
        try
        {
            base.AddTranslationItems(translation);
        }
        finally
        {
            btnRemoteColor.Content = colorContent;
        }

        // The WinForms columns of the default-pull grid store their captions as HeaderText.
        translation.AddTranslationItem(nameof(FormRemotes), nameof(BranchName), "HeaderText", "Local branch name");
        translation.AddTranslationItem(nameof(FormRemotes), nameof(RemoteCombo), "HeaderText", "Remote repository");
        translation.AddTranslationItem(nameof(FormRemotes), nameof(MergeWith), "HeaderText", "Default merge with");
    }

    public override void TranslateItems(GitExtensions.Extensibility.Translations.ITranslation translation)
    {
        btnRemoteColor.Content = btnRemoteColor.Tag ?? btnRemoteColor.Content;
        base.TranslateItems(translation);
        btnRemoteColor.Tag = btnRemoteColor.Content;
        SetRemoteColor(_remoteColor);

        TranslateHeader(translation, nameof(BranchName), BranchName, "Local branch name");
        TranslateHeader(translation, nameof(RemoteCombo), RemoteCombo, "Remote repository");
        TranslateHeader(translation, nameof(MergeWith), MergeWith, "Default merge with");
    }

    private static void TranslateHeader(GitExtensions.Extensibility.Translations.ITranslation translation, string fieldName, ColumnHeader header, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormRemotes), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Content is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormRemotes _form;

        public TestAccessor(FormRemotes form)
        {
            _form = form;
        }

        public Button Delete => _form.Delete;
        public TableLayoutPanel PullBehaviourDetails => _form.panelDetails;
        public Button SaveDefaultPushPull => _form.SaveDefaultPushPull;
        public TextBox RemoteName => _form.RemoteName;
        public TextBox RemotePrefix => _form.txtRemotePrefix;
        public Button Save => _form.Save;
        public TabControl TabControl => _form.tabControl1;
        public Button ToggleState => _form.btnToggleState;
    }
}
