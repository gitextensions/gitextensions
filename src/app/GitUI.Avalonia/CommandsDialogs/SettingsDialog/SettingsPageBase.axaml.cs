using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitUI.Compat;
using GitUI.SettingControlBindings;
using JetBrains.Annotations;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;

namespace GitUI.CommandsDialogs.SettingsDialog;

/// <summary>
/// set Text property in derived classes to set the title.
/// </summary>
public abstract partial class SettingsPageBase : TranslatedControl, ISettingsPage
{
#pragma warning disable SX1309 // Preserve the original Designer component name.
    private readonly ToolTip toolTip1 = new();
#pragma warning restore SX1309

    private readonly List<ISettingControlBinding> _controlBindings = [];
    private IReadOnlyList<string>? _childrenText;
    private ISettingsPageHost? _pageHost;
    private readonly List<PluginSettingBinding> _avaloniaBindings = [];

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<SettingsPageBase, string?>(nameof(Text));

    protected SettingsPageBase(IServiceProvider serviceProvider)
    {
        // Keep the source settings GroupBox presentation across the built-in and plugin pages.
        Classes.Add("gitextensions-settings-page");
        ServiceProvider = serviceProvider;
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected ISettingsPageHost PageHost
    {
        get
        {
            if (_pageHost is null)
            {
                throw new InvalidOperationException("PageHost instance was not passed to page: " + GetType().FullName);
            }

            return _pageHost;
        }
    }

    protected CheckSettingsLogic CheckSettingsLogic => PageHost.CheckSettingsLogic;

    protected CommonLogic CommonLogic => CheckSettingsLogic.CommonLogic;

    public virtual Control GuiControl => this;

    public virtual bool IsInstantSavePage => false;

    public virtual bool ReadOnly => false;

    protected IGitModule? Module => CommonLogic.Module;

    public virtual SettingsPageReference PageReference => new SettingsPageReferenceByType(GetType());

    /// <summary>
    ///  Gets the instance of <see cref="IServiceProvider"/> as assigned in the constructor.
    /// </summary>
    protected internal IServiceProvider ServiceProvider { get; }

    protected ToolTip ToolTip => toolTip1;

    protected virtual void Init(ISettingsPageHost pageHost)
    {
        _pageHost = pageHost;
    }

    public static T Create<[MeansImplicitUse] T>(ISettingsPageHost pageHost, IServiceProvider serviceProvider) where T : SettingsPageBase
    {
        T result = (T?)Activator.CreateInstance(typeof(T), serviceProvider)
            ?? throw new InvalidOperationException($"Could not create settings page {typeof(T).FullName}.");

        // Avalonia applies DPI and visual styles automatically. Word navigation uses a shared class handler.
        result.EnableRemoveWordHotkey();
        result.Init(pageHost);
        return result;
    }

    public virtual string GetTitle()
    {
        return Text ?? string.Empty;
    }

    /// <summary>
    /// Called when SettingsPage is shown (again);
    /// e. g. after user clicked a tree item.
    /// </summary>
    public virtual void OnPageShown()
    {
        // to be overridden
    }

    /// <summary>
    /// True during execution of LoadSettings(). Usually derived classes
    /// apply settings to GUI controls. Some of controls trigger events -
    /// IsLoadingSettings can be used for example to not execute the event action.
    /// </summary>
    protected bool IsLoadingSettings { get; private set; }

    /// <summary>
    /// Indicates that settings have been loaded to the page.
    /// </summary>
    protected bool IsSettingsLoaded { get; private set; }

    public void LoadSettings()
    {
        IsLoadingSettings = true;
        SettingsToPage();
        IsLoadingSettings = false;
        IsSettingsLoaded = true;
    }

    public void SaveSettings()
    {
        if (!ReadOnly)
        {
            PageToSettings();
        }
    }

    protected virtual void SettingsToPage()
    {
        foreach (ISettingControlBinding cb in _controlBindings)
        {
            cb.LoadSetting(GetCurrentSettings());
        }

        SettingsSource settings = GetCurrentSettings();
        foreach (PluginSettingBinding binding in _avaloniaBindings)
        {
            binding.LoadSetting(settings);
        }
    }

    protected virtual void PageToSettings()
    {
        foreach (ISettingControlBinding cb in _controlBindings)
        {
            cb.SaveSetting(GetCurrentSettings());
        }

        SettingsSource settings = GetCurrentSettings();
        foreach (PluginSettingBinding binding in _avaloniaBindings)
        {
            binding.SaveSetting(settings);
        }
    }

    protected abstract SettingsSource GetCurrentSettings();

    public void AddControlBinding(ISettingControlBinding binding)
    {
        _controlBindings.Add(binding);
    }

    protected void AddSettingBinding(ISetting<string> setting, ComboBox comboBox)
    {
        StringComboBoxAdapter adapter = new(setting, comboBox);
        _avaloniaBindings.Add(SettingControlBindingsProvider.CreateControlBinding(adapter, comboBox));
    }

    /// <summary>
    /// override to provide search keywords.
    /// </summary>
    public virtual IEnumerable<string> GetSearchKeywords()
    {
        return _childrenText ??= GetChildrenText(this);
    }

    /// <summary>
    /// Gets the <see cref="Control"/> text values of <paramref name="control"/>
    /// and all its descendants.
    /// </summary>
    private static IReadOnlyList<string> GetChildrenText(Control control)
    {
        List<string> texts = [];

        Queue<Control> queue = new();
        queue.Enqueue(control);

        while (queue.Count != 0)
        {
            Control next = queue.Dequeue();

            if (!next.IsVisible || !next.IsEffectivelyEnabled || next is NumericUpDown)
            {
                // skip: invisible; some input controls
                continue;
            }

            string? text = next switch
            {
                SettingsPageBase page => page.Text,
                TextBlock textBlock => textBlock.Text,
                TextBox textBox => textBox.Text,
                ComboBox comboBox => comboBox.Text ?? comboBox.SelectedItem?.ToString(),
                ContentControl { Content: string content } => content,
                HeaderedContentControl { Header: string header } => header,
                _ => null,
            };

            if (!string.IsNullOrWhiteSpace(text))
            {
                // enabled AND not whitespace -> add
                // also searches text boxes and comboboxes
                // TODO(optional): search through the drop down list of comboboxes
                // TODO(optional): convert numeric dropdown values to text
                texts.Add(text.Trim());
            }

            foreach (Control child in next.GetLogicalChildren().OfType<Control>())
            {
                queue.Enqueue(child);
            }
        }

        return texts;
    }
}

public class StringComboBoxAdapter : ChoiceSetting
{
    public StringComboBoxAdapter(ISetting<string> setting, ComboBox comboBox)
        : base(setting.FullPath, [.. comboBox.Items.Cast<string>()], setting.Default)
    {
        // Avalonia constraint: the native control is supplied directly to the native binding factory.
    }
}
