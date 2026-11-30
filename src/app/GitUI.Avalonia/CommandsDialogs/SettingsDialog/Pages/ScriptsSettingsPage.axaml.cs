using System.ComponentModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Settings;
using GitUI.Compat;
using GitUI.Properties;
using GitUI.ScriptsEngine;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class ScriptsSettingsPage : SettingsPageWithHeader
{
    private readonly TranslationString _scriptSettingsPageHelpDisplayArgumentsHelp = new("Arguments help");
    private readonly TranslationString _scriptSettingsPageHelpDisplayContent = new(@"Use {option} for normal replacement.
Use {{option}} for quoted replacement.

User inputs:
{UserInput}
{UserInput:a popup label}
{UserInput:a popup label=a default value}
{UserInput:a popup label=a default value using {sLocalBranch}}
{UserFiles}

Working directory:
{WorkingDir}

Repository:
{RepoName}

Selected commits:
{sHashes}

Selected revision:
{sTag}
{sBranch}
{sLocalBranch}
{sRemoteBranch}
{sRemoteBranchName}   (without the remote's name)
{sRemote}
{sRemoteUrl}
{sRemotePathFromUrl}
{sHash}
{sMessage}
{sSubject}
{sAuthor}
{sCommitter}
{sAuthorDate}
{sCommitDate}

Currently checked out revision:
{HEAD}   (checked out branch name or checked out commit hash)
{cTag}
{cBranch}
{cLocalBranch}
{cRemoteBranch}
{cRemoteBranchName}   (without the remote's name)
{cHash}
{cMessage}
{cSubject}
{cAuthor}
{cCommitter}
{cAuthorDate}
{cCommitDate}
{cDefaultRemote}
{cDefaultRemoteUrl}
{cDefaultRemotePathFromUrl}

Diff selection:
{SelectedRelativePaths}   (relative paths as they were in the selected commit)
{LineNumber}
{ColumnNumber}");

    private static readonly IReadOnlyDictionary<string, string> EmbeddedIcons = Images.ResourcePaths;

    private readonly BindingList<ScriptInfoProxy> _scripts = [];

    // settings maybe loaded before page is shown or after
    // we load images before we bind the list
    private readonly IReadOnlyList<(string? Key, IImage? Image)> _iconChoices;
    private readonly IScriptsManager _scriptsManager;
    private SimpleHelpDisplayDialog? _argumentsCheatSheet;
    private bool _updatingEditor;

    public ScriptsSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public ScriptsSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        _scriptsManager = serviceProvider.GetService(typeof(IScriptsManager)) as IScriptsManager
            ?? new ScriptsManager();
        _iconChoices = CreateIconChoices();

        InitializeComponent();

        // stop the localisation of the propertygrid
        TranslationCompat.SetTranslateText(propertyGrid1, false);
        ConfigureSelectors();
        WireEvents();
        lvScripts.SizeChanged += lvScripts_Resize;

        // The header sits outside the native list's scrolling content.
        if (chdrCommand.Parent is Grid header)
        {
            TranslateTransform offset = new();
            header.RenderTransform = offset;
            lvScripts.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => offset.X = -(lvScripts.Scroll?.Offset.X ?? 0));
        }

        InitializeComplete();
    }

    private ScriptInfoProxy? SelectedScript { get; set; }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(ScriptsSettingsPage));

    // The native page closes its helper when it leaves the visual tree.
    protected void OnParentChanged(EventArgs e)
        => _argumentsCheatSheet?.Close();

    public override void OnPageShown()
    {
        base.OnPageShown();
        BindScripts(_scripts, selectedScript: null);
    }

    protected override void SettingsToPage()
    {
        _scripts.Clear();
        foreach (ScriptInfo script in _scriptsManager.GetScripts())
        {
            _scripts.Add((ScriptInfoProxy)script);
        }

        BindScripts(_scripts, selectedScript: null);
        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        ApplyEditorToSelectedScript();

        // TODO: this is an abomination, the whole script persistence must be scorched and rewritten
        System.ComponentModel.BindingList<ScriptInfo> scripts = _scriptsManager.GetScripts();
        scripts.Clear();
        foreach (ScriptInfoProxy proxy in _scripts)
        {
            scripts.Add(proxy);
        }

        AppSettings.OwnScripts = _scriptsManager.SerializeIntoXml();
        base.PageToSettings();
    }

    private void ConfigureSelectors()
    {
        cbxOnEvent.ItemsSource = Enum.GetValues<ScriptEvent>();
        cbxIcon.ItemsSource = _iconChoices;
        cbxIcon.ItemTemplate = new FuncDataTemplate<(string? Key, IImage? Image)>(
            (choice, _) => new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new Image
                    {
                        Width = 16,
                        Height = 16,
                        Source = choice.Image,
                        IsVisible = choice.Image is not null,
                    },
                    new TextBlock
                    {
                        Text = choice.Key ?? "(none)",
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
            supportsRecycling: true);
    }

    private void WireEvents()
    {
        lvScripts.SelectionChanged += lvScripts_SelectedIndexChanged;
        btnAdd.Click += btnAdd_Click;
        btnDelete.Click += btnDelete_Click;
        btnMoveUp.Click += btnMoveUp_Click;
        btnMoveDown.Click += btnMoveDown_Click;
        btnArgumentsHelp.Click += btnArgumentsHelp_Click;
        btnBrowseCommand.Click += (_, _) => this.InvokeAndForget(() => BrowseFileAsync(txtCommand, "Select script command", [FilePickerFileTypes.All]));
        btnBrowseIcon.Click += (_, _) => this.InvokeAndForget(() => BrowseFileAsync(
            txtIconFilePath,
            "Select script icon or associated file",
            [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.ico"] }, FilePickerFileTypes.All]));

        txtName.TextChanged += EditorValueChanged;
        chkEnabled.IsCheckedChanged += EditorValueChanged;
        txtCommand.TextChanged += EditorValueChanged;
        txtArguments.TextChanged += EditorValueChanged;
        cbxOnEvent.SelectionChanged += EditorValueChanged;
        cbxIcon.SelectionChanged += EditorValueChanged;
        txtIconFilePath.TextChanged += EditorValueChanged;
        chkAskConfirmation.IsCheckedChanged += EditorValueChanged;
        chkRunInBackground.IsCheckedChanged += EditorValueChanged;
        chkIsPowerShell.IsCheckedChanged += EditorValueChanged;
        chkAddToRevisionGridContextMenu.IsCheckedChanged += EditorValueChanged;
        DetachedFromVisualTree += (_, e) => OnParentChanged(e);
    }

    private void BindScripts(IList<ScriptInfoProxy> scripts, ScriptInfoProxy? selectedScript)
    {
        lvScripts.SelectionChanged -= lvScripts_SelectedIndexChanged;
        try
        {
            lvScripts.Items.Clear();

            // script.Icon must match in case because assembly resources are case-sensitive
            foreach (ScriptInfoProxy script in scripts)
            {
                if (script.Icon is not null && !EmbeddedIcons.ContainsKey(script.Icon))
                {
                    script.Icon = null;
                }

                ListBoxItem item = new()
                {
                    Content = CreateScriptRow(script),
                    Tag = script,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                Avalonia.Controls.ToolTip.SetTip(item, string.Concat(script.Command, " ", script.Arguments));
                lvScripts.Items.Add(item);
            }

            ListBoxItem? selectedItem = lvScripts.Items
                .OfType<ListBoxItem>()
                .FirstOrDefault(item => ReferenceEquals(item.Tag, selectedScript))
                ?? lvScripts.Items.OfType<ListBoxItem>().FirstOrDefault();
            lvScripts.SelectedItem = selectedItem;
            SetSelectedScript(selectedItem?.Tag as ScriptInfoProxy);

            // Last column size fit the content
            if (scripts.Count > 0)
            {
                double width = WinFormsListViewColumnSizer.Measure(
                    lvScripts, scripts.Select(script => string.Concat(script.Command, " ", script.Arguments)));
                SetCommandColumnWidth(width);
            }
        }
        finally
        {
            lvScripts.SelectionChanged += lvScripts_SelectedIndexChanged;
        }
    }

    private Grid CreateScriptRow(ScriptInfoProxy script)
    {
        Grid row = new()
        {
            Height = 24,
            ColumnDefinitions = new ColumnDefinitions("28,24,200,130,*"),
        };
        CheckBox enabled = new()
        {
            IsChecked = script.Enabled,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Image icon = new()
        {
            Width = 16,
            Height = 16,
            Source = GetScriptIcon(script),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock name = CreateCell(script.Name);
        TextBlock scriptEvent = CreateCell(script.OnEvent.ToString());
        TextBlock command = CreateCell(string.Concat(script.Command, " ", script.Arguments));
        if (!script.Enabled)
        {
            name.Classes.Add("script-disabled");
            scriptEvent.Classes.Add("script-disabled");
            command.Classes.Add("script-disabled");
        }

        Grid.SetColumn(icon, 1);
        Grid.SetColumn(name, 2);
        Grid.SetColumn(scriptEvent, 3);
        Grid.SetColumn(command, 4);
        row.Children.Add(enabled);
        row.Children.Add(icon);
        row.Children.Add(name);
        row.Children.Add(scriptEvent);
        row.Children.Add(command);
        return row;

        static TextBlock CreateCell(string? text)
            => new()
            {
                Margin = new Avalonia.Thickness(5, 0),
                Text = text ?? string.Empty,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
    }

    private static IImage? GetScriptIcon(ScriptInfoProxy script)
    {
        ScriptInfo scriptInfo = script;
        return scriptInfo.GetIcon();
    }

    private static IImage? GetEmbeddedIcon(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        PropertyInfo? property = typeof(Images).GetProperty(key, BindingFlags.Public | BindingFlags.Static);
        return property?.GetValue(obj: null) as IImage;
    }

    private static IReadOnlyList<(string? Key, IImage? Image)> CreateIconChoices()
    {
        List<(string? Key, IImage? Image)> choices = [(null, null)];
        choices.AddRange(EmbeddedIcons.Keys
            .Order(StringComparer.Ordinal)
            .Select(key => ((string?)key, GetEmbeddedIcon(key))));
        return choices;
    }

    private void SetSelectedScript(ScriptInfoProxy? script)
    {
        SelectedScript = script;
        bool hasSelection = script is not null;
        propertyGrid1.IsEnabled = hasSelection;
        btnDelete.IsEnabled = hasSelection;

        int index = script is null ? -1 : _scripts.IndexOf(script);
        btnMoveUp.IsEnabled = index > 0;
        btnMoveDown.IsEnabled = index >= 0 && index < _scripts.Count - 1;

        // Reassigning the same object would make the editor commit any pending edit (e.g. an open Icon drop-down list).
        // This handler runs synchronously within control updates in SetSelectedScript, so the commit would re-enter
        // BindScripts, which clears the items while the outer call is still selecting one of them.
        _updatingEditor = true;
        try
        {
            txtName.Text = script?.Name;
            chkEnabled.IsChecked = script?.Enabled ?? false;
            txtCommand.Text = script?.Command;
            txtArguments.Text = script?.Arguments;
            cbxOnEvent.SelectedItem = script?.OnEvent ?? ScriptEvent.None;

            cbxIcon.SelectedItem = _iconChoices.FirstOrDefault(choice => string.Equals(choice.Key, script?.Icon, StringComparison.Ordinal));
            txtIconFilePath.Text = script?.IconFilePath;
            chkAskConfirmation.IsChecked = script?.AskConfirmation ?? false;
            chkRunInBackground.IsChecked = script?.RunInBackground ?? false;
            chkIsPowerShell.IsChecked = script?.IsPowerShell ?? false;
            chkAddToRevisionGridContextMenu.IsChecked = script?.AddToRevisionGridContextMenu ?? false;
        }
        finally
        {
            _updatingEditor = false;
        }
    }

    private void ApplyEditorToSelectedScript()
    {
        if (_updatingEditor || SelectedScript is not ScriptInfoProxy script)
        {
            return;
        }

        script.Name = txtName.Text;
        script.Enabled = chkEnabled.IsChecked == true;
        script.Command = txtCommand.Text;
        script.Arguments = txtArguments.Text;
        script.OnEvent = cbxOnEvent.SelectedItem is ScriptEvent scriptEvent ? scriptEvent : ScriptEvent.None;
        script.Icon = cbxIcon.SelectedItem is ValueTuple<string?, IImage?> icon ? icon.Item1 : null;
        script.IconFilePath = txtIconFilePath.Text;
        script.AskConfirmation = chkAskConfirmation.IsChecked == true;
        script.RunInBackground = chkRunInBackground.IsChecked == true;
        script.IsPowerShell = chkIsPowerShell.IsChecked == true;
        script.AddToRevisionGridContextMenu = chkAddToRevisionGridContextMenu.IsChecked == true;
    }

    private void EditorValueChanged(object? sender, EventArgs e)
    {
        if (_updatingEditor || SelectedScript is not ScriptInfoProxy script)
        {
            return;
        }

        // Avalonia can raise TextChanged after the selected row's editor fields have been populated.
        var previous = (script.Name, script.Enabled, script.OnEvent, script.Command, script.Arguments, script.Icon, script.IconFilePath);
        ApplyEditorToSelectedScript();

        // The original property grid rebuilds the list only for the fields the list displays.
        if (previous != (script.Name, script.Enabled, script.OnEvent, script.Command, script.Arguments, script.Icon, script.IconFilePath))
        {
            BindScripts(_scripts, script);
        }
    }

    private void btnAdd_Click(object? sender, RoutedEventArgs e)
    {
        ScriptInfoProxy script = _scripts.AddNew();
        script.HotkeyCommandIdentifier = Math.Max(
            ScriptsManager.MinimumUserScriptID,
            _scripts.Select(existing => existing.HotkeyCommandIdentifier).DefaultIfEmpty(0).Max()) + 1;
        script.Name = "<New Script>";
        script.Enabled = true;
        BindScripts(_scripts, script);
        txtName.Focus();
        txtName.SelectAll();
    }

    private void btnArgumentsHelp_Click(object? sender, RoutedEventArgs e)
    {
        if (_argumentsCheatSheet?.IsVisible == true)
        {
            _argumentsCheatSheet.Activate();
            return;
        }

        _argumentsCheatSheet = new SimpleHelpDisplayDialog
        {
            DialogTitle = _scriptSettingsPageHelpDisplayArgumentsHelp.Text,
            ContentText = _scriptSettingsPageHelpDisplayContent.Text.Replace("\n", Environment.NewLine),
        };
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            _argumentsCheatSheet.Show(owner);
        }
        else
        {
            _argumentsCheatSheet.Show();
        }
    }

    private void btnDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedScript is not ScriptInfoProxy script)
        {
            return;
        }

        _scripts.Remove(script);
        BindScripts(_scripts, selectedScript: null);
    }

    private void btnMoveDown_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedScript is not ScriptInfoProxy script)
        {
            return;
        }

        int index = _scripts.IndexOf(script);
        _scripts.Remove(script);
        _scripts.Insert(Math.Min(index + 1, _scripts.Count), script);
        BindScripts(_scripts, script);
    }

    private void btnMoveUp_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedScript is not ScriptInfoProxy script)
        {
            return;
        }

        int index = _scripts.IndexOf(script);
        _scripts.Remove(script);
        _scripts.Insert(Math.Max(index - 1, 0), script);
        BindScripts(_scripts, script);
    }

    private void lvScripts_SelectedIndexChanged(object? sender, SelectionChangedEventArgs e)
    {
        ApplyEditorToSelectedScript();
        SetSelectedScript((lvScripts.SelectedItem as ListBoxItem)?.Tag as ScriptInfoProxy);
    }

    private void lvScripts_Resize(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && chdrCommand.Parent is Grid header)
        {
            double precedingWidth = header.ColumnDefinitions.Take(4).Sum(column => column.Width.Value);
            SetCommandColumnWidth(Math.Max(0, e.NewSize.Width - precedingWidth));
        }
    }

    private void SetCommandColumnWidth(double width)
    {
        if (chdrCommand.Parent is Grid header)
        {
            header.ColumnDefinitions[^1].Width = new GridLength(width);
        }

        foreach (ListBoxItem item in lvScripts.Items.OfType<ListBoxItem>())
        {
            if (item.Content is Grid row)
            {
                row.ColumnDefinitions[^1].Width = new GridLength(width);
            }
        }
    }

    private async Task BrowseFileAsync(TextBox target, string title, IReadOnlyList<FilePickerFileType> fileTypes)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        ScriptInfoProxy? script = SelectedScript;
        string? previousPath = target.Text;
        if (topLevel is null || script is null)
        {
            return;
        }

        FilePickerOpenOptions options = new()
        {
            AllowMultiple = false,
            Title = title,
            FileTypeFilter = fileTypes,
        };
        string? currentDirectory = Path.GetDirectoryName(previousPath);
        if (!string.IsNullOrEmpty(currentDirectory))
        {
            options.SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(currentDirectory);
        }

        IXdgDesktopPortal portal = ServiceProvider.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal))
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await PortalPickerGuard.OpenFilePickerAsync(topLevel.StorageProvider, options, portal, OperatingSystem.IsLinux);
        string? path = files.FirstOrDefault()?.TryGetLocalPath();

        // Avalonia's asynchronous picker can return after the script, path editor, or owner has changed.
        if (!string.IsNullOrWhiteSpace(path)
            && ReferenceEquals(script, SelectedScript) && target.Text == previousPath
            && ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)))
        {
            target.Text = path;
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(ScriptsSettingsPage page)
    {
        public ListBox lvScripts => page.lvScripts;

        public ScrollViewer propertyGrid1 => page.propertyGrid1;
    }
}
