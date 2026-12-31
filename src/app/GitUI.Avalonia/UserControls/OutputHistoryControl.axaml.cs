using Avalonia.Media;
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

        // Match the inset to the native RichEdit frame in device pixels.
        NativeRichEditFrame.ApplyInset(TextBox);

        // AvaloniaEdit exposes the fixed-width font through separate native properties.
        WinFormsShims.Font font = AvaloniaFontSettings.FixedWidthFont;
        TextBox.FontFamily = AvaloniaFontSettings.ResolveMonospace(font.Name);
        TextBox.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size);
        TextBox.FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal;
        TextBox.FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal;
        TextBox.Options.EnableHyperlinks = true;
        TextBox.Options.EnableEmailHyperlinks = true;
        TextBox.Options.RequireControlModifierForHyperlinkClick = false;
        InitializeComplete();
    }
}
