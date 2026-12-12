using Avalonia.Controls;
using GitCommands.Remotes;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Extensions;
using GitExtensions.Extensibility.Settings;
using GitUIPluginInterfaces;
using GitUIPluginInterfaces.BuildServerIntegration;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class BuildServerIntegrationSettingsPage : DistributedSettingsPage
{
    private readonly TranslationString _noneItem = new("None");
    private IConfigFileRemoteSettingsManager? _remotesManager;
    private JoinableTask<string[]>? _populateBuildServerTypeTask;
    private SettingsSource? _loadedSettings;
    private int _settingsLoadVersion;

    public BuildServerIntegrationSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public BuildServerIntegrationSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        BuildServerType.SelectionChanged += BuildServerType_SelectedIndexChanged;
        InitializeComplete();
    }

    protected override void Init(ISettingsPageHost pageHost)
    {
        base.Init(pageHost);

        _remotesManager = new ConfigFileRemoteSettingsManager(
            () => Module ?? throw new InvalidOperationException("A repository is required for build-server settings."));
        _populateBuildServerTypeTask = ThreadHelper.JoinableTaskFactory.RunAsync(
            async () =>
            {
                await TaskScheduler.Default.SwitchTo(alwaysYield: true);

                IEnumerable<Lazy<IBuildServerAdapter, IBuildServerTypeMetadata>> exports =
                    ManagedExtensibility.GetExports<IBuildServerAdapter, IBuildServerTypeMetadata>();
                string[] buildServerTypes =
                [
                    .. exports.Select(export =>
                    {
                        string? canBeLoaded = export.Metadata.CanBeLoaded;
                        return export.Metadata.BuildServerType.Combine(" - ", canBeLoaded)!;
                    }),
                ];

                return buildServerTypes;
            });
    }

    public override bool IsInstantSavePage => false;

    protected override void SettingsToPage()
    {
        // Native scope changes can save or load another scope while adapter discovery is pending.
        SettingsSource currentSettings = GetCurrentSettings();
        int settingsLoadVersion = ++_settingsLoadVersion;
        _loadedSettings = null;
        checkBoxEnableBuildServerIntegration.IsEnabled = false;
        checkBoxShowBuildResultPage.IsEnabled = false;
        BuildServerType.IsEnabled = false;
        ThreadHelper.FileAndForget(
            async () =>
            {
                Validates.NotNull(_populateBuildServerTypeTask);

                string[] buildServerTypes = await _populateBuildServerTypeTask.JoinAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                if (settingsLoadVersion != _settingsLoadVersion)
                {
                    return;
                }

                BuildServerType.ItemsSource ??= new[] { _noneItem.Text }.Concat(buildServerTypes).ToArray();
                checkBoxEnableBuildServerIntegration.IsChecked = BuildServerSettings.IntegrationEnabled[currentSettings];
                checkBoxShowBuildResultPage.IsChecked = BuildServerSettings.ShowBuildResultPage[currentSettings];

                BuildServerType.SelectedItem = BuildServerSettings.ServerName[currentSettings] ?? _noneItem.Text;
                ActivateBuildServerSettingsControl();

                base.SettingsToPage();
                _loadedSettings = currentSettings;
                checkBoxEnableBuildServerIntegration.IsEnabled = true;
                checkBoxShowBuildResultPage.IsEnabled = true;
                BuildServerType.IsEnabled = true;
            });
    }

    protected override void PageToSettings()
    {
        SettingsSource currentSettings = GetCurrentSettings();
        if (!ReferenceEquals(_loadedSettings, currentSettings))
        {
            return;
        }

        if (BuildServerType.SelectedIndex >= 0)
        {
            BuildServerSettings.ServerName[currentSettings] = GetSelectedBuildServerType();
        }

        BuildServerSettings.IntegrationEnabled[currentSettings] = checkBoxEnableBuildServerIntegration.IsChecked;
        BuildServerSettings.ShowBuildResultPage[currentSettings] = checkBoxShowBuildResultPage.IsChecked;

        if (buildServerSettingsPanel.Content is IBuildServerSettingsUserControl control)
        {
            control.SaveSettings(BuildServerSettings.GetSettingsSource(currentSettings));
        }

        base.PageToSettings();
    }

    private void ActivateBuildServerSettingsControl()
    {
        if (buildServerSettingsPanel.Content is IDisposable disposable)
        {
            disposable.Dispose();
        }

        IBuildServerSettingsUserControl? control = CreateBuildServerSettingsUserControl();
        buildServerSettingsPanel.Content = null;

        if (control is null)
        {
            return;
        }

        if (control is not Control avaloniaControl)
        {
            throw new InvalidOperationException(
                $"Build-server settings control {control.GetType().FullName} is not an Avalonia control.");
        }

        control.LoadSettings(BuildServerSettings.GetSettingsSource(GetCurrentSettings()));
        buildServerSettingsPanel.Content = avaloniaControl;
    }

    private IBuildServerSettingsUserControl? CreateBuildServerSettingsUserControl()
    {
        if (BuildServerType.SelectedIndex <= 0 || Module is null || string.IsNullOrEmpty(Module.WorkingDir))
        {
            return null;
        }

        string defaultProjectName = Module.WorkingDir.Split(Delimiters.PathSeparators, StringSplitOptions.RemoveEmptyEntries)[^1];

        IEnumerable<Lazy<IBuildServerSettingsUserControl, IBuildServerTypeMetadata>> exports =
            ManagedExtensibility.GetExports<IBuildServerSettingsUserControl, IBuildServerTypeMetadata>();
        Lazy<IBuildServerSettingsUserControl, IBuildServerTypeMetadata>? selectedExport = exports
            .SingleOrDefault(export => export.Metadata.BuildServerType == GetSelectedBuildServerType());
        if (selectedExport is null)
        {
            return null;
        }

        IBuildServerSettingsUserControl buildServerSettingsUserControl = selectedExport.Value;
        Validates.NotNull(_remotesManager);
        IEnumerable<string> remoteUrls = _remotesManager.LoadRemotes(false)
            .Select(remote => string.IsNullOrEmpty(remote.PushUrl) ? remote.Url! : remote.PushUrl!);

        buildServerSettingsUserControl.Initialize(defaultProjectName, remoteUrls);
        return buildServerSettingsUserControl;
    }

    private string? GetSelectedBuildServerType()
    {
        if (BuildServerType.SelectedIndex == 0)
        {
            return null;
        }

        return BuildServerType.SelectedItem as string;
    }

    private void BuildServerType_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_loadedSettings is not null)
        {
            ActivateBuildServerSettingsControl();
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly BuildServerIntegrationSettingsPage _form;

        public TestAccessor(BuildServerIntegrationSettingsPage form)
        {
            _form = form;
        }

        public ContentControl buildServerSettingsPanel => _form.buildServerSettingsPanel;
        public ComboBox BuildServerType => _form.BuildServerType;
        public CheckBox checkBoxEnableBuildServerIntegration => _form.checkBoxEnableBuildServerIntegration;
        public CheckBox checkBoxShowBuildResultPage => _form.checkBoxShowBuildResultPage;
    }
}
