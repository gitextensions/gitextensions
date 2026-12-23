using System.Text;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitUI.SettingControlBindings;
using Microsoft;

namespace GitUI.CommandsDialogs.SettingsDialog.Plugins;

public partial class PluginSettingsPage : AutoLayoutSettingsPage
{
    private IGitPlugin? _gitPlugin;
    private GitPluginSettingsContainer? _settingsContainer;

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

            foreach (ISetting setting in settingsArray)
            {
                // Guard against third-party plugins whose GetSettings() returns a collection
                // containing null entries (e.g. GitExtensions.PluginManager). Without this
                // check, the NullReferenceException is re-thrown as an ExternalOperationException
                // and prevents the Settings dialog from opening at all.
                if (setting is null)
                {
                    continue;
                }

                AddSettingControl(SettingControlBindingsProvider.CreateControlBinding(setting));
                state.Append('.');
            }
        }
        catch (Exception ex)
        {
            throw new ExternalOperationException(command: $"Cannot load settings for plugin {_gitPlugin?.Name ?? "unknown"}: {state}", innerException: ex);
        }
    }

    private void Init(IGitPlugin gitPlugin)
    {
        Validates.NotNull(gitPlugin.Description);

        _gitPlugin = gitPlugin;

        // Description for old plugin setting processing as key
        _settingsContainer = new GitPluginSettingsContainer(gitPlugin.Id, gitPlugin.Description);
        CreateSettingsControls();
        InitializeComplete();
    }

    public static PluginSettingsPage CreateSettingsPageFromPlugin(ISettingsPageHost pageHost, IGitPlugin gitPlugin, IServiceProvider serviceProvider)
    {
        PluginSettingsPage result = Create<PluginSettingsPage>(pageHost, serviceProvider);
        result.Init(gitPlugin);

        // Create<T>() enabled word boundaries before Init() generated the plugin's setting inputs,
        // so those inputs were not yet present to be hooked. Re-run it now that they exist; it is
        // idempotent for the controls already hooked.
        result.EnableProperWordBoundaries();
        return result;
    }

    protected override SettingsSource GetCurrentSettings()
    {
        Validates.NotNull(_settingsContainer);

        _settingsContainer.SetSettingsSource(base.GetCurrentSettings());
        return _settingsContainer;
    }

    public override string GetTitle()
    {
        return _gitPlugin?.Name ?? string.Empty;
    }

    private IEnumerable<ISetting> GetSettings()
    {
        if (_gitPlugin is null)
        {
            throw new ApplicationException();
        }

        // Guard against third-party plugins whose GetSettings() returns null despite HasSettings being true.
        return _gitPlugin.HasSettings ? (_gitPlugin.GetSettings() ?? []) : [];
    }

    public override SettingsPageReference PageReference
    {
        get
        {
            Validates.NotNull(_gitPlugin);

            return new SettingsPageReferenceByType(_gitPlugin.GetType());
        }
    }

    protected override ISettingsLayout CreateSettingsLayout()
    {
        Validates.NotNull(_gitPlugin);

        labelNoSettings.Visible = !_gitPlugin.HasSettings;

        ISettingsLayout layout = base.CreateSettingsLayout();

        tableLayoutPanel1.Controls.Add(layout.GetControl(), 0, 1);

        return layout;
    }
}
