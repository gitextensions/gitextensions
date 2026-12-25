using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using GitCommands;
using GitCommands.Utils;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Desktop;
using GitUI.Avatars;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class AppearanceSettingsPage : SettingsPageWithHeader
{
    private const string _spellingWikiURL = "https://github.com/gitextensions/gitextensions/wiki/Spelling";
    private const string _translationsWikiURL = "https://github.com/gitextensions/gitextensions/wiki/Translations";

    private static readonly string[] TruncatePathMethodItems = ["None", "Compact", "Trim start", "Filename only"];

    private readonly TranslationString _noDictFile = new("None");
    private readonly TranslationString _noDictFilesFound = new("No dictionary files found in: {0}");
    private readonly TranslationString _noImageServiceTooltip = new(
        "A default image, if the provider has no image for the email address.\r\n\r\nClick this info icon for more details.");
    private readonly TranslationString _avatarProviderTooltip = new(
        "The avatar provider defines the source for user-defined avatar images.\r\nThe \"Default\" provider uses GitHub and Gravatar,\r\nthe \"Custom\" provider allows you to set custom provider URLs and\r\n\"None\" disables user-defined avatars.\r\n\r\nClick this info icon for more details.");

    public AppearanceSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public AppearanceSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        SetTruncatePathMethodItems(TruncatePathMethodItems);
        FillComboBoxWithEnumValues<GitCommands.AvatarProvider>(AvatarProvider);
        FillComboBoxWithEnumValues<AvatarFallbackType>(_NO_TRANSLATE_NoImageService);
        ConfigurePlatformControls();
        WireEvents();
        Loaded += (_, _) => OnRuntimeLoad();
        InitializeComplete();
    }

    private static void FillComboBoxWithEnumValues<T>(ComboBox comboBox) where T : struct, Enum
    {
        ComboBoxItem<T>[] items = EnumHelper.GetValues<T>()
            .Select(value => new ComboBoxItem<T>(value.GetDescription(), value))
            .ToArray();
        comboBox.ItemsSource = items;
        comboBox.ItemTemplate = new FuncDataTemplate<ComboBoxItem<T>>(
            (item, _) => new TextBlock { Text = item?.Text },
            supportsRecycling: true);
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();

        ToolTip.SetToolTip(_NO_TRANSLATE_NoImageService, _noImageServiceTooltip.Text);
        ToolTip.SetToolTip(pictureAvatarHelp, _noImageServiceTooltip.Text);
        ToolTip.SetToolTip(avatarProviderHelp, _avatarProviderTooltip.Text);

        // The native help buttons use device-independent sizes and scale with the window.

        // align 1st columns across all tables
        tlpnlGeneral.AdjustWidthToSize(0, truncateLongFilenames, lblCacheDays, lblNoImageService, lblLanguage, lblSpellingDictionary);
        tlpnlAuthor.AdjustWidthToSize(0, truncateLongFilenames, lblCacheDays, lblNoImageService, lblLanguage, lblSpellingDictionary);
        tlpnlLanguage.AdjustWidthToSize(0, truncateLongFilenames, lblCacheDays, lblNoImageService, lblLanguage, lblSpellingDictionary);

        // align 2nd columns across all tables
        truncatePathMethod.AdjustWidthToFitContent();
        Language.AdjustWidthToFitContent();
        tlpnlGeneral.AdjustWidthToSize(1, truncatePathMethod, _NO_TRANSLATE_NoImageService, Language);
        tlpnlAuthor.AdjustWidthToSize(1, truncatePathMethod, _NO_TRANSLATE_NoImageService, Language);
        tlpnlLanguage.AdjustWidthToSize(1, truncatePathMethod, _NO_TRANSLATE_NoImageService, Language);
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(AppearanceSettingsPage));

    protected override void SettingsToPage()
    {
        chkShowRelativeDate.IsChecked = AppSettings.RelativeDate;
        chkShowRepoCurrentBranch.IsChecked = AppSettings.ShowRepoCurrentBranch;
        chkShowCurrentBranchInVisualStudio.IsChecked = AppSettings.ShowCurrentBranchInVisualStudio;
        chkEnableAutoScale.IsChecked = AppSettings.EnableAutoScale;
        truncatePathMethod.SelectedIndex = AppSettings.TruncatePathMethod.Value switch
        {
            TruncatePathMethod.Compact => 1,
            TruncatePathMethod.TrimStart => 2,
            TruncatePathMethod.FileNameOnly => 3,
            _ => 0,
        };

        _NO_TRANSLATE_DaysToCacheImages.Value = AppSettings.AvatarImageCacheDays;
        ShowAuthorAvatarInCommitInfo.IsChecked = AppSettings.ShowAuthorAvatarInCommitInfo;
        ShowAuthorAvatarInCommitGraph.IsChecked = AppSettings.ShowAuthorAvatarColumn;
        SelectEnumValue(AvatarProvider, AppSettings.AvatarProvider.Value);
        SelectEnumValue(_NO_TRANSLATE_NoImageService, AppSettings.AvatarFallbackType.Value);
        txtCustomAvatarTemplate.Text = AppSettings.CustomAvatarTemplate;
        ManageAvatarOptionsDisplay();

        PopulateLanguages();
        PopulateSelectedDictionary();
        base.SettingsToPage();
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        for (int index = 0; index < TruncatePathMethodItems.Length; index++)
        {
            translation.AddTranslationItem(
                nameof(AppearanceSettingsPage),
                nameof(truncatePathMethod),
                $"Item{index}",
                TruncatePathMethodItems[index]);
        }
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        string[] translatedItems = new string[TruncatePathMethodItems.Length];
        for (int index = 0; index < TruncatePathMethodItems.Length; index++)
        {
            string source = TruncatePathMethodItems[index];
            translatedItems[index] = translation.TranslateItem(
                nameof(AppearanceSettingsPage),
                nameof(truncatePathMethod),
                $"Item{index}",
                () => source) ?? source;
        }

        SetTruncatePathMethodItems(translatedItems);
    }

    private void WireEvents()
    {
        Dictionary.DropDownOpened += Dictionary_DropDown;
        helpTranslate.Click += helpTranslate_LinkClicked;
        downloadDictionary.Click += downloadDictionary_LinkClicked;
        ClearImageCache.Click += ClearImageCache_Click;
        pictureAvatarHelp.Click += pictureAvatarHelp_Click;
        avatarProviderHelp.Click += customAvatarHelp_Click;
        AvatarProvider.SelectionChanged += AvatarProvider_SelectedIndexChanged;
    }

    private void ConfigurePlatformControls()
    {
        chkShowCurrentBranchInVisualStudio.IsVisible = VisualStudioDiscovery.Supported;
    }

    private void PopulateLanguages()
    {
        Language.Items.Clear();
        Language.Items.Add("English");
        foreach (string translation in Translator.GetAllTranslations())
        {
            Language.Items.Add(translation);
        }

        Language.SelectedItem = Language.Items
            .OfType<string>()
            .FirstOrDefault(item => string.Equals(item, AppSettings.Translation, StringComparison.Ordinal))
            ?? "English";
    }

    private void PopulateSelectedDictionary()
    {
        Dictionary.Items.Clear();
        Dictionary.Items.Add(_noDictFile.Text);
        if (AppSettings.Dictionary.Equals("none", StringComparison.InvariantCultureIgnoreCase))
        {
            Dictionary.SelectedIndex = 0;
            return;
        }

        string dictionaryFile = string.Concat(Path.Join(AppSettings.GetDictionaryDir(), AppSettings.Dictionary), ".dic");
        if (!File.Exists(dictionaryFile))
        {
            Dictionary.SelectedIndex = 0;
            return;
        }

        Dictionary.Items.Add(AppSettings.Dictionary);
        Dictionary.SelectedItem = AppSettings.Dictionary;
    }

    protected override void PageToSettings()
    {
        AppSettings.RelativeDate.Value = chkShowRelativeDate.IsChecked == true;
        AppSettings.ShowRepoCurrentBranch.Value = chkShowRepoCurrentBranch.IsChecked == true;

        // Unsupported desktops must preserve the Windows preference.
        if (VisualStudioDiscovery.Supported)
        {
            AppSettings.ShowCurrentBranchInVisualStudio = chkShowCurrentBranchInVisualStudio.IsChecked == true;
        }

        AppSettings.EnableAutoScale.Value = chkEnableAutoScale.IsChecked == true;
        AppSettings.TruncatePathMethod.Value = truncatePathMethod.SelectedIndex switch
        {
            1 => TruncatePathMethod.Compact,
            2 => TruncatePathMethod.TrimStart,
            3 => TruncatePathMethod.FileNameOnly,
            _ => TruncatePathMethod.None,
        };

        GitCommands.AvatarProvider avatarProvider = GetSelectedEnumValue(AvatarProvider, AppSettings.AvatarProvider.Value);
        AvatarFallbackType fallbackType = GetSelectedEnumValue(_NO_TRANSLATE_NoImageService, AppSettings.AvatarFallbackType.Value);
        string customTemplate = txtCustomAvatarTemplate.Text ?? string.Empty;
        bool shouldClearCache = AppSettings.AvatarProvider != avatarProvider
            || AppSettings.AvatarFallbackType != fallbackType
            || AppSettings.CustomAvatarTemplate != customTemplate;

        AppSettings.ShowAuthorAvatarColumn.Value = ShowAuthorAvatarInCommitGraph.IsChecked == true;
        AppSettings.ShowAuthorAvatarInCommitInfo.Value = ShowAuthorAvatarInCommitInfo.IsChecked == true;
        AppSettings.AvatarImageCacheDays.Value = (int)(_NO_TRANSLATE_DaysToCacheImages.Value ?? AppSettings.AvatarImageCacheDays);
        AppSettings.CustomAvatarTemplate.Value = customTemplate;
        AppSettings.AvatarProvider.Value = avatarProvider;
        AppSettings.AvatarFallbackType.Value = fallbackType;

        if (shouldClearCache)
        {
            // Clear the cache directly instead of through a throwaway control, which would never be
            // disposed and would keep listening to the cache
            AvatarService.UpdateAvatarProvider();
            ClearImageCache_Click(this, EventArgs.Empty);
        }

        AppSettings.Translation.Value = Language.SelectedItem as string ?? Language.Text ?? "English";
        ResourceManager.TranslatedStrings.Reinitialize();
        GitUI.TranslatedStrings.Reinitialize();
        AppSettings.Dictionary = Dictionary.SelectedIndex == 0
            ? "none"
            : Dictionary.SelectedItem as string ?? Dictionary.Text ?? "none";

        base.PageToSettings();
    }

    private void SetTruncatePathMethodItems(IReadOnlyList<string> items)
    {
        int selectedIndex = truncatePathMethod.SelectedIndex;
        truncatePathMethod.ItemsSource = items.ToArray();
        truncatePathMethod.SelectedIndex = selectedIndex;
    }

    private static T GetSelectedEnumValue<T>(ComboBox comboBox, T fallback) where T : struct, Enum
        => comboBox.SelectedItem is ComboBoxItem<T> item ? item.Value : fallback;

    private void Dictionary_DropDown(object? sender, EventArgs e)
    {
        try
        {
            string currentDictionary = Dictionary.SelectedItem as string ?? Dictionary.Text ?? _noDictFile.Text;
            Dictionary.Items.Clear();
            Dictionary.Items.Add(_noDictFile.Text);
            foreach (string fileName in Directory.GetFiles(AppSettings.GetDictionaryDir(), "*.dic", SearchOption.TopDirectoryOnly))
            {
                Dictionary.Items.Add(Path.GetFileNameWithoutExtension(fileName));
            }

            Dictionary.SelectedItem = Dictionary.Items
                .OfType<string>()
                .FirstOrDefault(item => string.Equals(item, currentDictionary, StringComparison.Ordinal))
                ?? _noDictFile.Text;
        }
        catch
        {
            MessageBoxes.Show(
                ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window,
                string.Format(_noDictFilesFound.Text, AppSettings.GetDictionaryDir()),
                GitUI.TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
        }
    }

    private static void SelectEnumValue<T>(ComboBox comboBox, T value) where T : struct, Enum
    {
        comboBox.SelectedItem = comboBox.ItemsSource?
            .OfType<ComboBoxItem<T>>()
            .FirstOrDefault(item => EqualityComparer<T>.Default.Equals(item.Value, value));
    }

    private void ClearImageCache_Click(object? sender, EventArgs e)
    {
        IAvatarCacheCleaner cacheCleaner = ServiceProvider.GetService(typeof(IAvatarCacheCleaner)) as IAvatarCacheCleaner
            ?? AvatarService.CacheCleaner;
        ThreadHelper.FileAndForget(cacheCleaner.ClearCacheAsync);
    }

    private void helpTranslate_LinkClicked(object? sender, RoutedEventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(_translationsWikiURL);
    }

    private void downloadDictionary_LinkClicked(object? sender, RoutedEventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(_spellingWikiURL);
    }

    private void pictureAvatarHelp_Click(object? sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser(UserManual.UserManual.UrlFor("settings", "author-images-avatar-fallback"));

    private void customAvatarHelp_Click(object? sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser(UserManual.UserManual.UrlFor("settings", "author-images-avatar-provider"));

    private void AvatarProvider_SelectedIndexChanged(object? sender, EventArgs e)
    {
        ManageAvatarOptionsDisplay();
    }

    private void ManageAvatarOptionsDisplay()
    {
        bool showCustomTemplate = GetSelectedEnumValue(AvatarProvider, GitCommands.AvatarProvider.Default)
            == GitCommands.AvatarProvider.Custom;
        lblCustomAvatarTemplate.IsVisible = showCustomTemplate;
        txtCustomAvatarTemplate.IsVisible = showCustomTemplate;
    }

    private sealed class ComboBoxItem<T>
    {
        public string Text { get; }
        public T Value { get; }

        public ComboBoxItem(string text, T value)
        {
            Text = text;
            Value = value;
        }
    }
}
