using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using GitCommands.ExternalLinks;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitUI.CommandsDialogs.SettingsDialog.RevisionLinks;
using Microsoft;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

// The editable DataGridView is represented by a typed ListBox whose row text boxes update
// the original ExternalLinkFormat objects directly.
public sealed partial class RevisionLinksSettingsPage : DistributedSettingsPage
{
    private readonly TranslationString _addTemplate = new("Add {0} templates");
    private ExternalLinksManager? _externalLinksManager;
    private ExternalLinkDefinition? _editedDefinition;

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _templateOperations = GitUI.Compat.DesignTimeTaskManager.Create();
    private readonly MenuFlyout _templateFlyout;
    private CancellationTokenSource _lifetimeCancellationTokenSource = new();

    public RevisionLinksSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public RevisionLinksSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        _templateFlyout = (MenuFlyout?)Add.Flyout
            ?? throw new InvalidOperationException("The template flyout was not created.");
        ConfigureLists();
        WireEvents();
        LoadTemplatesInMenu();
        InitializeComplete();
    }

    protected override void SettingsToPage()
    {
        LoadDefinitions((DistributedSettings)GetCurrentSettings());
        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        ApplyTextFields();
        Validates.NotNull(_externalLinksManager);
        _externalLinksManager.Save();

        base.PageToSettings();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(RevisionLinksSettingsPage));

    private void LoadDefinitions(DistributedSettings settings)
    {
        _editedDefinition = null;
        _externalLinksManager = new ExternalLinksManager(settings);
        Add.IsEnabled = true;

        ReloadCategories();
        if (_NO_TRANSLATE_Categories.ItemCount > 0)
        {
            _NO_TRANSLATE_Categories.SelectedIndex = 0;
        }

        CategoryChanged();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_lifetimeCancellationTokenSource.IsCancellationRequested)
        {
            _lifetimeCancellationTokenSource.Dispose();
            _lifetimeCancellationTokenSource = new CancellationTokenSource();
        }

        Add.IsEnabled = true;
        base.OnAttachedToVisualTree(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _lifetimeCancellationTokenSource.Cancel();
        _templateOperations.JoinPendingOperations();
        base.OnDetachedFromVisualTree(e);
    }

    private void ConfigureLists()
    {
        _NO_TRANSLATE_Categories.ItemTemplate = new FuncDataTemplate<ExternalLinkDefinition>(
            (definition, _) => new TextBlock
            {
                Text = definition?.Name ?? string.Empty,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
            supportsRecycling: true);
        LinksGrid.ItemTemplate = new FuncDataTemplate<ExternalLinkFormat>(
            CreateLinkFormatRow,
            supportsRecycling: false);
    }

    private void WireEvents()
    {
        _NO_TRANSLATE_Categories.SelectionChanged += _NO_TRANSLATE_Categories_SelectedIndexChanged;
        Add.Click += Add_Click;
        Remove.Click += Remove_Click;
        EnabledChx.IsCheckedChanged += EnabledChx_CheckedChanged;
        MessageChx.IsCheckedChanged += MessageChx_CheckedChanged;
        LocalBranchChx.IsCheckedChanged += LocalBranchChx_CheckedChanged;
        RemoteBranchChx.IsCheckedChanged += RemoteBranchChx_CheckedChanged;
        chxURL.IsCheckedChanged += chxURL_CheckedChanged;
        chxPushURL.IsCheckedChanged += chxPushURL_CheckedChanged;
        chkOnlyFirstRemote.IsCheckedChanged += chkOnlyFirstRemote_CheckedChanged;
        _NO_TRANSLATE_Name.LostFocus += _NO_TRANSLATE_Name_Leave;
        _NO_TRANSLATE_SearchPatternEdit.LostFocus += _NO_TRANSLATE_SearchPatternEdit_Leave;
        _NO_TRANSLATE_NestedPatternEdit.LostFocus += _NO_TRANSLATE_NestedPatternEdit_Leave;
        _NO_TRANSLATE_RemotePatern.LostFocus += _NO_TRANSLATE_RemotePatern_Leave;
        _NO_TRANSLATE_UseRemotes.LostFocus += _NO_TRANSLATE_UseRemotes_Leave;
        _NO_TRANSLATE_AddLink.Click += AddLink_Click;
        _NO_TRANSLATE_RemoveLink.Click += RemoveLink_Click;
        LinksGrid.KeyDown += LinksGrid_KeyDown;
    }

    private Control CreateLinkFormatRow(ExternalLinkFormat? format, INameScope? nameScope)
    {
        Grid row = new()
        {
            ColumnDefinitions = new ColumnDefinitions("150,*"),
            ColumnSpacing = 4,
        };
        if (format is null)
        {
            return row;
        }

        TextBox caption = new()
        {
            Text = format.Caption ?? string.Empty,
            MinWidth = 100,
        };
        TextBox uri = new()
        {
            Text = format.Format ?? string.Empty,
            MinWidth = 160,
        };
        Grid.SetColumn(uri, 1);
        caption.TextChanged += (_, _) => format.Caption = caption.Text;
        uri.TextChanged += (_, _) => format.Format = uri.Text;
        caption.GotFocus += (_, _) => LinksGrid.SelectedItem = format;
        uri.GotFocus += (_, _) => LinksGrid.SelectedItem = format;
        row.Children.Add(caption);
        row.Children.Add(uri);
        return row;
    }

    private void _NO_TRANSLATE_Categories_SelectedIndexChanged(object? sender, EventArgs e)
    {
        CategoryChanged();
    }

    private void ReloadCategories(ExternalLinkDefinition? selected = null)
    {
        Validates.NotNull(_externalLinksManager);
        IReadOnlyList<ExternalLinkDefinition> effectiveDefinitions =
            _externalLinksManager.GetEffectiveSettings();
        _NO_TRANSLATE_Categories.ItemsSource = effectiveDefinitions;

        // The native list selects a concrete item, including an existing definition when an import is repeated.
        _NO_TRANSLATE_Categories.SelectedItem = selected is null || effectiveDefinitions.Contains(selected)
            ? selected
            : effectiveDefinitions.FirstOrDefault(definition => definition.Name == selected.Name);
    }

    private ExternalLinkDefinition? SelectedLinkDefinition
        => _NO_TRANSLATE_Categories.SelectedItem as ExternalLinkDefinition;

    private void CategoryChanged()
    {
        ExternalLinkDefinition? selected = SelectedLinkDefinition;
        if (!ReferenceEquals(_editedDefinition, selected))
        {
            // Avalonia selection can change while a native text editor still has focus.
            ApplyTextFields();
            _editedDefinition = selected;
        }

        _NO_TRANSLATE_DetailPanel.IsEnabled = selected is not null;
        if (selected is null)
        {
            _NO_TRANSLATE_Name.Text = string.Empty;
            EnabledChx.IsChecked = false;
            MessageChx.IsChecked = false;
            LocalBranchChx.IsChecked = false;
            RemoteBranchChx.IsChecked = false;
            _NO_TRANSLATE_SearchPatternEdit.Text = string.Empty;
            _NO_TRANSLATE_NestedPatternEdit.Text = string.Empty;
            _NO_TRANSLATE_RemotePatern.Text = string.Empty;
            _NO_TRANSLATE_UseRemotes.Text = string.Empty;
            chkOnlyFirstRemote.IsChecked = false;
            chxURL.IsChecked = false;
            chxPushURL.IsChecked = false;
            LinksGrid.ItemsSource = null;
            return;
        }

        _NO_TRANSLATE_Name.Text = selected.Name ?? string.Empty;
        EnabledChx.IsChecked = selected.Enabled;
        MessageChx.IsChecked = selected.SearchInParts.Contains(
            ExternalLinkDefinition.RevisionPart.Message);
        LocalBranchChx.IsChecked = selected.SearchInParts.Contains(
            ExternalLinkDefinition.RevisionPart.LocalBranches);
        RemoteBranchChx.IsChecked = selected.SearchInParts.Contains(
            ExternalLinkDefinition.RevisionPart.RemoteBranches);
        _NO_TRANSLATE_SearchPatternEdit.Text = selected.SearchPattern ?? string.Empty;
        _NO_TRANSLATE_NestedPatternEdit.Text = selected.NestedSearchPattern ?? string.Empty;
        _NO_TRANSLATE_RemotePatern.Text = selected.RemoteSearchPattern ?? string.Empty;
        chxURL.IsChecked = selected.RemoteSearchInParts.Contains(
            ExternalLinkDefinition.RemotePart.URL);
        chxPushURL.IsChecked = selected.RemoteSearchInParts.Contains(
            ExternalLinkDefinition.RemotePart.PushURL);
        _NO_TRANSLATE_UseRemotes.Text = selected.UseRemotesPattern ?? string.Empty;
        chkOnlyFirstRemote.IsChecked = selected.UseOnlyFirstRemote;
        RefreshLinks();
    }

    private void Add_Click(object? sender, EventArgs e)
    {
        ExternalLinkDefinition definition = new()
        {
            Name = "<new>",
            Enabled = true,
            UseRemotesPattern = "upstream|origin",
            UseOnlyFirstRemote = true,
            SearchInParts = { ExternalLinkDefinition.RevisionPart.Message },
            RemoteSearchInParts = { ExternalLinkDefinition.RemotePart.URL },
        };
        Validates.NotNull(_externalLinksManager);
        ApplyTextFields();
        _externalLinksManager.Add(definition);

        ReloadCategories(definition);
        CategoryChanged();
    }

    private void LoadTemplatesInMenu()
    {
        foreach (ICloudProviderExternalLinkDefinitionExtractor extractor
                 in new CloudProviderExternalLinkDefinitionExtractorFactory().GetAllExtractor())
        {
            MenuItem item = new()
            {
                Header = string.Format(_addTemplate.Text, extractor.ServiceName),
                Icon = new Image
                {
                    Width = 16,
                    Height = 16,
                    Source = extractor.Icon,
                },
                Tag = extractor,
            };
            item.Click += (_, _) => ExtractExternalLinkDefinitions(extractor);
            _templateFlyout.Items.Add(item);
        }
    }

    private static Remote FindRemoteByPreference(IList<Remote> remotes)
    {
        if (remotes?.Count is not > 0)
        {
            return default;
        }

        string[] remoteNames = ["upstream", "fork", "origin"];
        foreach (string remoteName in remoteNames)
        {
            Remote remoteFound = remotes.FirstOrDefault(remote => remote.Name == remoteName);
            if (remoteFound.Name is not null)
            {
                return remoteFound;
            }
        }

        return remotes[0];
    }

    private void ExtractExternalLinkDefinitions(
        ICloudProviderExternalLinkDefinitionExtractor externalLinkDefinitionExtractor)
    {
        IGitModule module = Module
            ?? throw new InvalidOperationException("A repository is required to add revision-link templates.");
        Validates.NotNull(_externalLinksManager);
        ExternalLinksManager manager = _externalLinksManager;
        CancellationToken cancellationToken = _lifetimeCancellationTokenSource.Token;
        Add.IsEnabled = false;
        _templateOperations.FileAndForget(async () =>
        {
            try
            {
                IReadOnlyList<Remote> remotes = await module.GetRemotesAsync()
                    .WaitAsync(cancellationToken);
                Remote selectedRemote = FindRemoteByPreference(
                    [.. remotes.Where(remote => externalLinkDefinitionExtractor.IsValidRemoteUrl(remote.FetchUrl))]);
                IList<ExternalLinkDefinition> definitions =
                    externalLinkDefinitionExtractor.GetDefinitions(selectedRemote.FetchUrl);
                cancellationToken.ThrowIfCancellationRequested();

                await _templateOperations.JoinableTaskFactory.SwitchToMainThreadAsync(
                    cancellationToken);

                // Native remote loading can finish after the settings scope has changed.
                if (!ReferenceEquals(manager, _externalLinksManager) || definitions.Count == 0)
                {
                    return;
                }

                ApplyTextFields();
                manager.AddRange(definitions);
                ExternalLinkDefinition? selected = definitions.FirstOrDefault();
                ReloadCategories(selected);
                CategoryChanged();
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    await _templateOperations.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (ReferenceEquals(manager, _externalLinksManager))
                    {
                        Add.IsEnabled = true;
                    }
                }
            }
        });
    }

    private void Remove_Click(object? sender, EventArgs e)
    {
        ExternalLinkDefinition? selected = SelectedLinkDefinition;
        if (selected is null)
        {
            return;
        }

        Validates.NotNull(_externalLinksManager);
        int index = _NO_TRANSLATE_Categories.SelectedIndex;
        _externalLinksManager.Remove(selected);
        ReloadCategories();

        if (_NO_TRANSLATE_Categories.ItemCount > 0)
        {
            _NO_TRANSLATE_Categories.SelectedIndex = Math.Min(
                Math.Max(index, 0),
                _NO_TRANSLATE_Categories.ItemCount - 1);
        }

        CategoryChanged();
    }

    private void AddLink_Click(object? sender, EventArgs e)
    {
        if (SelectedLinkDefinition is not { } selected)
        {
            return;
        }

        ExternalLinkFormat format = new();
        selected.LinkFormats.Add(format);
        RefreshLinks(format);
    }

    private void RemoveLink_Click(object? sender, EventArgs e)
    {
        RemoveSelectedLink();
    }

    private void LinksGrid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            RemoveSelectedLink();
            e.Handled = true;
        }
    }

    private void RemoveSelectedLink()
    {
        if (SelectedLinkDefinition is not { } selected
            || LinksGrid.SelectedItem is not ExternalLinkFormat format)
        {
            return;
        }

        int index = LinksGrid.SelectedIndex;
        selected.LinkFormats.Remove(format);
        ExternalLinkFormat? next = selected.LinkFormats.Count == 0
            ? null
            : selected.LinkFormats[Math.Min(Math.Max(index, 0), selected.LinkFormats.Count - 1)];
        RefreshLinks(next);
    }

    private void RefreshLinks(ExternalLinkFormat? selected = null)
    {
        LinksGrid.ItemsSource = null;
        LinksGrid.ItemsSource = SelectedLinkDefinition?.LinkFormats;
        LinksGrid.SelectedItem = selected;
    }

    private void ApplyTextFields()
    {
        ExternalLinkDefinition? selected = _editedDefinition;
        if (selected is null)
        {
            return;
        }

        UpdateDefinitionName(selected);
        selected.SearchPattern = _NO_TRANSLATE_SearchPatternEdit.Text?.Trim();
        selected.NestedSearchPattern = _NO_TRANSLATE_NestedPatternEdit.Text?.Trim();
        selected.RemoteSearchPattern = _NO_TRANSLATE_RemotePatern.Text?.Trim();
        selected.UseRemotesPattern = _NO_TRANSLATE_UseRemotes.Text?.Trim();
    }

    private void _NO_TRANSLATE_Name_Leave(object? sender, EventArgs e)
    {
        if (_editedDefinition is { } selected)
        {
            UpdateDefinitionName(selected);
        }
    }

    private void UpdateDefinitionName(ExternalLinkDefinition selected)
    {
        selected.Name = _NO_TRANSLATE_Name.Text;

        // Update the realized row without replacing the native selection or moving focus.
        if (_NO_TRANSLATE_Categories.ContainerFromItem(selected) is ListBoxItem { Presenter.Child: TextBlock label })
        {
            label.Text = selected.Name ?? string.Empty;
        }
    }

    private void EnabledChx_CheckedChanged(object? sender, EventArgs e)
    {
        if (SelectedLinkDefinition is { } selected)
        {
            selected.Enabled = EnabledChx.IsChecked == true;
        }
    }

    private void MessageChx_CheckedChanged(object? sender, EventArgs e)
    {
        UpdateSet(
            SelectedLinkDefinition?.SearchInParts,
            ExternalLinkDefinition.RevisionPart.Message,
            MessageChx.IsChecked == true);
    }

    private void _NO_TRANSLATE_SearchPatternEdit_Leave(object? sender, EventArgs e)
    {
        if (_editedDefinition is { } selected)
        {
            selected.SearchPattern = _NO_TRANSLATE_SearchPatternEdit.Text?.Trim();
        }
    }

    private void _NO_TRANSLATE_NestedPatternEdit_Leave(object? sender, EventArgs e)
    {
        if (_editedDefinition is { } selected)
        {
            selected.NestedSearchPattern = _NO_TRANSLATE_NestedPatternEdit.Text?.Trim();
        }
    }

    private void LocalBranchChx_CheckedChanged(object? sender, EventArgs e)
    {
        UpdateSet(
            SelectedLinkDefinition?.SearchInParts,
            ExternalLinkDefinition.RevisionPart.LocalBranches,
            LocalBranchChx.IsChecked == true);
    }

    private void RemoteBranchChx_CheckedChanged(object? sender, EventArgs e)
    {
        UpdateSet(
            SelectedLinkDefinition?.SearchInParts,
            ExternalLinkDefinition.RevisionPart.RemoteBranches,
            RemoteBranchChx.IsChecked == true);
    }

    private void _NO_TRANSLATE_RemotePatern_Leave(object? sender, EventArgs e)
    {
        if (_editedDefinition is { } selected)
        {
            selected.RemoteSearchPattern = _NO_TRANSLATE_RemotePatern.Text?.Trim();
        }
    }

    private void chxURL_CheckedChanged(object? sender, EventArgs e)
    {
        UpdateSet(
            SelectedLinkDefinition?.RemoteSearchInParts,
            ExternalLinkDefinition.RemotePart.URL,
            chxURL.IsChecked == true);
    }

    private void chxPushURL_CheckedChanged(object? sender, EventArgs e)
    {
        UpdateSet(
            SelectedLinkDefinition?.RemoteSearchInParts,
            ExternalLinkDefinition.RemotePart.PushURL,
            chxPushURL.IsChecked == true);
    }

    private void _NO_TRANSLATE_UseRemotes_Leave(object? sender, EventArgs e)
    {
        if (_editedDefinition is { } selected)
        {
            selected.UseRemotesPattern = _NO_TRANSLATE_UseRemotes.Text?.Trim();
        }
    }

    private void chkOnlyFirstRemote_CheckedChanged(object? sender, EventArgs e)
    {
        if (SelectedLinkDefinition is { } selected)
        {
            selected.UseOnlyFirstRemote = chkOnlyFirstRemote.IsChecked == true;
        }
    }

    private static void UpdateSet<T>(ISet<T>? values, T value, bool include)
    {
        if (values is null)
        {
            return;
        }

        if (include)
        {
            values.Add(value);
        }
        else
        {
            values.Remove(value);
        }
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        translation.AddTranslationItem(
            nameof(RevisionLinksSettingsPage),
            nameof(CaptionCol),
            "HeaderText",
            "Caption");
        translation.AddTranslationItem(
            nameof(RevisionLinksSettingsPage),
            nameof(URICol),
            "HeaderText",
            "URI");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, CaptionCol, nameof(CaptionCol), "Caption");
        TranslateHeader(translation, URICol, nameof(URICol), "URI");
        foreach (MenuItem item in _templateFlyout.Items.OfType<MenuItem>())
        {
            if (item.Tag is ICloudProviderExternalLinkDefinitionExtractor extractor)
            {
                item.Header = string.Format(_addTemplate.Text, extractor.ServiceName);
            }
        }
    }

    private static void TranslateHeader(
        ITranslation translation,
        Border header,
        string fieldName,
        string neutralText)
    {
        string translated = translation.TranslateItem(
            nameof(RevisionLinksSettingsPage),
            fieldName,
            "HeaderText",
            () => neutralText) ?? neutralText;
        if (header.Child is TextBlock textBlock)
        {
            textBlock.Text = translated;
        }
    }
}
