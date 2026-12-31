using System.Runtime.Versioning;
using System.Text;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Platform.Storage;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Host;
using GitUI.Compat;
using Microsoft;
using Microsoft.Win32;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SettingsDialog;

/// <summary>
/// Settings stores and file selection shared by the Avalonia settings pages.
/// </summary>
public sealed class CommonLogic : Translate, IDisposable
{
    internal const string PresetGitEditorEnvVariableName = GitProcessEnvironment.PresetEditor;
    internal const string AmbientGitEditorEnvVariableName = GitProcessEnvironment.AmbientEditor;

    private static readonly TranslationString _cantReadRegistry =
        new("Git Extensions has insufficient permissions to check the registry.");

    private readonly TranslationString _selectFile =
        new("Select file");

    public readonly DistributedSettingsSet DistributedSettingsSet;
    public readonly GitConfigSettingsSet GitConfigSettingsSet;
    public readonly IGitModule Module;

    /// <summary>
    ///  The caches this instance owns exclusively, i.e. those created with
    ///  <c>useSharedCache: false</c>. Each of them watches the directory of its settings file,
    ///  which keeps a handle on the repository open until the cache is disposed.
    /// </summary>
    private readonly SettingsCache[] _ownedSettingsCaches;

    private CommonLogic()
    {
        // For translation only
        Module = null!;
        _ownedSettingsCaches = [];
    }

    public CommonLogic(IGitModule module)
    {
        Validates.NotNull(module);
        Module = module;

        DistributedSettings distributedGlobalSettings = DistributedSettings.CreateGlobal(useSharedCache: false);
        DistributedSettings distributedPulledSettings = DistributedSettings.CreateDistributed(module, useSharedCache: false);
        DistributedSettings distributedLocalSettings = DistributedSettings.CreateLocal(module, useSharedCache: false);
        DistributedSettings distributedEffectiveSettings = new(
            new DistributedSettings(distributedGlobalSettings, distributedPulledSettings.SettingsCache, SettingLevel.Distributed),
            distributedLocalSettings.SettingsCache,
            SettingLevel.Effective);
        DistributedSettingsSet = new DistributedSettingsSet(
            distributedEffectiveSettings,
            distributedLocalSettings,
            distributedPulledSettings,
            distributedGlobalSettings);

        IExecutable gitExecutable = module.GitExecutable;
        GitConfigSettings systemGitConfigSettings = new(gitExecutable, GitSettingLevel.SystemWide);
        GitConfigSettings globalGitConfigSettings = new(gitExecutable, GitSettingLevel.Global);
        GitConfigSettings localGitConfigSettings = new(gitExecutable, GitSettingLevel.Local);
        EffectiveGitConfigSettings effectiveGitConfigSettings = new(gitExecutable);
        GitConfigSettingsSet = new GitConfigSettingsSet(
            new SettingsSource<IConfigValueStore>(effectiveGitConfigSettings),
            new SettingsSource<IPersistentConfigValueStore>(localGitConfigSettings),
            new SettingsSource<IPersistentConfigValueStore>(globalGitConfigSettings),
            new SettingsSource<IConfigValueStore>(systemGitConfigSettings));

        _ownedSettingsCaches =
        [
            distributedGlobalSettings.SettingsCache,
            distributedPulledSettings.SettingsCache,
            distributedLocalSettings.SettingsCache
        ];
    }

    public void Dispose()
    {
        foreach (SettingsCache settingsCache in _ownedSettingsCaches)
        {
            settingsCache.Dispose();
        }
    }

    /// <summary>
        /// Reads the registry key.
        /// </summary>
        /// <param name="root">Registry root</param>
        /// <param name="subkey">Registry subkey</param>
        /// <param name="key">Registry key, specify <see langword="null"/> to read default key</param>
        /// <returns>registry value or empty string in case of error</returns>
    [SupportedOSPlatform("windows")]
    public static string GetRegistryValue(RegistryKey root, string subkey, string? key = null)
        => WindowsRegistry.ReadString(root, subkey, key, ReportRegistryAccessError);

    internal static void ReportRegistryAccessError()
        => MessageBoxes.Show(
            _cantReadRegistry.Text,
            TranslatedStrings.Error,
            WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Error);

    public string? GetGlobalEditor()
    {
        return GetEditorOptions().FirstOrDefault(option => !string.IsNullOrEmpty(option));

        IEnumerable<string?> GetEditorOptions()
        {
            yield return GitProcessEnvironment.GetEditor(PresetGitEditorEnvVariableName);
            yield return GitConfigSettingsSet.GlobalSettings.GetValue("core.editor");
            yield return GitProcessEnvironment.GetEditor(GitProcessEnvironment.VisualEditor);
            yield return GitProcessEnvironment.GetEditor(AmbientGitEditorEnvVariableName);
        }
    }

    // Avalonia uses the owning top-level window's asynchronous storage provider.
#pragma warning disable VSTHRD200 // Preserve the original settings picker member name.
    public async Task<string?> SelectFile(Control owner, string initialDirectory, FilePickerFileType filter, string? prev, string? title = null)
    {
        FilePickerOpenOptions options = new()
        {
            Title = title ?? _selectFile.Text,
            AllowMultiple = false,
            FileTypeFilter = [filter, FilePickerFileTypes.All],
        };

        return await NativePicker.PickPathAsync(owner, options, Directory.Exists(initialDirectory) ? initialDirectory : null) ?? prev;
    }
#pragma warning restore VSTHRD200

    public static void FillEncodings(ComboBox combo)
    {
        combo.ItemsSource = AppSettings.AvailableEncodings.Values.ToArray();

        // Avalonia needs the display member for both the popup rows and the editable text.
        combo.DisplayMemberBinding = CompiledBinding.Create<Encoding, string>(static encoding => encoding.EncodingName);
    }
}
