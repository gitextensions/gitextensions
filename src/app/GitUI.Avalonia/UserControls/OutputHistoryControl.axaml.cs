using Avalonia.Media;
using GitCommands;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.UserControls;

internal sealed partial class OutputHistoryControl : GitExtensionsControl
{
    public OutputHistoryControl()
    {
        InitializeComponent();
        Name = nameof(OutputHistoryControl);

        // AvaloniaEdit exposes the fixed-width font through separate native properties.
        WinFormsShims.Font font = AppSettings.FixedWidthFont;
        TextBox.FontFamily = AvaloniaFontSettings.GetMonospaceFontFamily(font.Name);
        TextBox.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size);
        TextBox.FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal;
        TextBox.FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal;
        TextBox.Options.EnableHyperlinks = true;
        TextBox.Options.EnableEmailHyperlinks = true;
        TextBox.Options.RequireControlModifierForHyperlinkClick = false;
        InitializeComplete();
    }
}
