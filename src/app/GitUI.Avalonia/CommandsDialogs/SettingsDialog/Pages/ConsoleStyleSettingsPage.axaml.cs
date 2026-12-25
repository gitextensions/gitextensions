using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Platform.Terminal;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.Embedded;
using GitUI.ConsoleEmulation.PlainText;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class ConsoleStyleSettingsPage : SettingsPageWithHeader
{
#pragma warning disable SX1309 // Preserve the original designer field name for port parity.
    private readonly ToolTip consoleFontToolTip = new();
    private readonly FontDialog consoleFontDialog = new();
    private readonly TranslationString _defaultThemeDisplayName = new("Default");
    private readonly TranslationString _consoleDefaultFontText = new("Console Default");

    private WinFormsShims.Font? _consoleFont;
    private readonly CheckBox? _hostShell;
#pragma warning restore SX1309

    public ConsoleStyleSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public ConsoleStyleSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();

        cboConsoleEmulator.ItemTemplate = NativeTextItemTemplate.Create<IConsoleEmulator>(static emulator => emulator.DisplayName);
        IConsoleEmulatorsRegistry registry = serviceProvider.GetService(typeof(IConsoleEmulatorsRegistry))
            as IConsoleEmulatorsRegistry
            ?? PlainTextConsoleEmulatorsRegistry.Instance;
        foreach (IConsoleEmulator emulator in registry.AvailableConsoleEmulators)
        {
            cboConsoleEmulator.Items.Add(emulator);
        }

        if (FlatpakShellSettings.Available)
        {
            // The host shell is a Flatpak-only option. Insert it after the original Console settings.
            using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
            _hostShell = new CheckBox { Name = "_NO_TRANSLATE_chkHostShell", Content = messages.UseHostShell, Margin = new Thickness(3, 0) };
            Grid grid = (Grid)cboConsoleEmulator.Parent!;
            Grid.SetRow(_hostShell, grid.RowDefinitions.Count);
            Grid.SetColumnSpan(_hostShell, grid.ColumnDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            grid.Children.Add(_hostShell);
            InputAccessibility.Apply(_hostShell);
        }

        WireEvents();
        consoleFontToolTip.SetToolTip(consoleFontResetButton, "Reset to default");
        InitializeComplete();
    }

    protected override void SettingsToPage()
    {
        cboConsoleEmulator.SelectedItem = cboConsoleEmulator.Items
            .OfType<IConsoleEmulator>()
            .FirstOrDefault(emulator => string.Equals(
                emulator.Name,
                AppSettings.ConsoleEmulatorName,
                StringComparison.OrdinalIgnoreCase));
        if (cboConsoleEmulator.SelectedIndex < 0 && cboConsoleEmulator.ItemCount > 0)
        {
            cboConsoleEmulator.SelectedIndex = 0;
        }

        RefreshThemeDropdown();
        SetCurrentConsoleFont(AppSettings.ConEmuConsoleFont);
        if (_hostShell is not null)
        {
            _hostShell.IsChecked = FlatpakShellSettings.UseHostShell.Value;
        }

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.ConsoleEmulatorName.Value = (cboConsoleEmulator.SelectedItem as IConsoleEmulator)?.Name ?? "";
        AppSettings.ConEmuStyle.Value = _NO_TRANSLATE_cboStyle.SelectedItem as string
            ?? _defaultThemeDisplayName.Text;
        AppSettings.ConEmuConsoleFont = _consoleFont;
        if (_hostShell is not null)
        {
            FlatpakShellSettings.UseHostShell.Value = _hostShell.IsChecked == true;
        }

        base.PageToSettings();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(ConsoleStyleSettingsPage));

    private void WireEvents()
    {
        cboConsoleEmulator.SelectionChanged += (_, _) => RefreshThemeDropdown();
        consoleFontResetButton.Click += consoleFontResetButton_Click;
        consoleFontChangeButton.Click += consoleFontChangeButton_Click;
    }

    private void RefreshThemeDropdown()
    {
        _NO_TRANSLATE_cboStyle.Items.Clear();
        _hostShell?.SetCurrentValue(IsEnabledProperty, cboConsoleEmulator.SelectedItem is EmbeddedConsoleEmulator);
        if (cboConsoleEmulator.SelectedItem is not IConsoleEmulator emulator)
        {
            _NO_TRANSLATE_cboStyle.IsEnabled = false;
            return;
        }

        _NO_TRANSLATE_cboStyle.Items.Add(_defaultThemeDisplayName.Text);
        foreach (string theme in emulator.AvailableThemes)
        {
            _NO_TRANSLATE_cboStyle.Items.Add(theme);
        }

        _NO_TRANSLATE_cboStyle.IsEnabled = emulator.AvailableThemes.Count > 0;

        string? saved = AppSettings.ConEmuStyle;
        int matchIndex = string.IsNullOrEmpty(saved) ? 0 : FindThemeIndex(saved);
        _NO_TRANSLATE_cboStyle.SelectedIndex = matchIndex >= 0 ? matchIndex : 0;
        return;

        int FindThemeIndex(string theme)
        {
            int index = 1; // skip "Default"
            foreach (string available in emulator.AvailableThemes)
            {
                if (string.Equals(available, theme, StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }

                index++;
            }

            return -1;
        }
    }

    private void consoleFontResetButton_Click(object? sender, EventArgs e)
        => SetCurrentConsoleFont(null);

    private void consoleFontChangeButton_Click(object? sender, EventArgs e)
    {
        consoleFontDialog.Font = _consoleFont ?? new WinFormsShims.Font(AvaloniaFontSettings.MonoFamily.Name, 12);
        consoleFontDialog.Text = GetTitle();
        WinFormsShims.DialogResult result = consoleFontDialog.ShowDialog(
            ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window);

        if (result is WinFormsShims.DialogResult.OK or WinFormsShims.DialogResult.Yes)
        {
            SetCurrentConsoleFont(consoleFontDialog.Font);
        }
    }

    private void SetCurrentConsoleFont(WinFormsShims.Font? font)
    {
        _consoleFont = font;
        consoleFontResetButton.IsVisible = font is not null;
        if (font is null)
        {
            consoleFontChangeButton.Content = _consoleDefaultFontText.Text;
            consoleFontChangeButton.ClearValue(TemplatedControl.FontFamilyProperty);
            consoleFontChangeButton.ClearValue(TemplatedControl.FontSizeProperty);
            consoleFontChangeButton.ClearValue(TemplatedControl.FontStyleProperty);
            consoleFontChangeButton.ClearValue(TemplatedControl.FontWeightProperty);
            return;
        }

        consoleFontChangeButton.Content = $"{font.FontFamily.Name}, {(int)(font.Size + 0.5F)}";
        consoleFontChangeButton.FontFamily = AvaloniaFontSettings.Resolve(font.Name);
        consoleFontChangeButton.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size);
        consoleFontChangeButton.FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal;
        consoleFontChangeButton.FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal;
    }
}
