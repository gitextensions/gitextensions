using System.Text;
using Avalonia.Controls;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;
using Microsoft;

namespace GitUI.CommandsDialogs.SettingsDialog.Plugins;

public partial class PluginSettingsPage : AutoLayoutSettingsPage
{
    private IGitPlugin? _gitPlugin;
    private GitPluginSettingsContainer? _settingsContainer;

    public PluginSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public PluginSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
    }

    private void CreateSettingsControls()
    {
        // Gather debug info for exceptions
        StringBuilder state = new();
        try
        {
            state.Append(_gitPlugin is null ? "null" : $"{(_gitPlugin.HasSettings ? "" : "not ")}having settings");

            IEnumerable<ISetting> settings = GetSettings();

            state.Append(", enumerable");

            ISetting[] settingsArray = [.. settings];

            state.Append($" with {settingsArray.Length} setting(s)");

            TableSettingsLayout layout = (TableSettingsLayout)GetSettingsLayout();
            foreach (ISetting setting in settingsArray)
            {
                layout.AddSettingControl(PluginSettingControlFactory.Create(setting));
                state.Append('.');
            }

            labelNoSettings.IsVisible = settingsArray.Length == 0;
            layout.GetControl().IsVisible = settingsArray.Length != 0;
        }
        catch (Exception exception)
        {
            throw new ExternalOperationException(
                command: $"Cannot load settings for plugin {_gitPlugin?.Name ?? "unknown"}: {state}",
                innerException: exception);
        }
    }

    private void Init(IGitPlugin gitPlugin)
    {
        Validates.NotNull(gitPlugin.Description);
        _gitPlugin = gitPlugin;

        // Description for old plugin setting processing as key
        _settingsContainer = new GitPluginSettingsContainer(gitPlugin.Id, gitPlugin.Description!);
        CreateSettingsControls();
        InitializeComplete();
    }

    public static PluginSettingsPage CreateSettingsPageFromPlugin(
        ISettingsPageHost pageHost,
        IGitPlugin gitPlugin,
        IServiceProvider serviceProvider)
    {
        PluginSettingsPage result = Create<PluginSettingsPage>(pageHost, serviceProvider);
        result.Init(gitPlugin);

        // Create<T>() enabled word boundaries before Init() generated the plugin's setting inputs,
        // so those inputs were not yet present to be hooked. Avalonia class handlers reach them
        // as well as the controls already hooked.
        return result;
    }

    protected override SettingsSource GetCurrentSettings()
    {
        if (_settingsContainer is null)
        {
            return base.GetCurrentSettings();
        }

        _settingsContainer.SetSettingsSource(base.GetCurrentSettings());
        return _settingsContainer;
    }

    public override string GetTitle()
        => _gitPlugin?.Name ?? string.Empty;

    private IEnumerable<ISetting> GetSettings()
    {
        if (_gitPlugin is null)
        {
            throw new InvalidOperationException("Plugin settings page has not been initialized.");
        }

        return _gitPlugin.HasSettings ? _gitPlugin.GetSettings() : [];
    }

    public override SettingsPageReference PageReference
        => new SettingsPageReferenceByType(
            _gitPlugin?.GetType() ?? throw new InvalidOperationException("Plugin settings page has not been initialized."));

    protected override ISettingsLayout CreateSettingsLayout()
    {
        ISettingsLayout layout = base.CreateSettingsLayout();
        Control control = layout.GetControl();
        Grid.SetRow(control, 1);
        tableLayoutPanel1.Children.Add(control);
        return layout;
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        string numberPlaceholder = translation.TranslateItem(
            nameof(DistributedSettingsPage),
            "_numberSettingPlaceholder",
            "Text",
            () => PluginSettingControlFactory.NumberPlaceholder) ?? PluginSettingControlFactory.NumberPlaceholder;
        string stringPlaceholder = translation.TranslateItem(
            nameof(DistributedSettingsPage),
            "_stringSettingPlaceholder",
            "Text",
            () => PluginSettingControlFactory.StringPlaceholder) ?? PluginSettingControlFactory.StringPlaceholder;
        foreach (PluginSettingBinding binding in SettingBindings)
        {
            binding.SetPlaceholder(numberPlaceholder, stringPlaceholder);
        }
    }
}
