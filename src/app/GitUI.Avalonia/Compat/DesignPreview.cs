using Avalonia;
using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Supplies preview content without populating the view during application startup.
/// </summary>
public sealed class DesignPreview : AvaloniaObject
{
    public static readonly AttachedProperty<string?> SampleTextProperty =
        AvaloniaProperty.RegisterAttached<DesignPreview, Control, string?>("SampleText");

    public static readonly AttachedProperty<bool> ShowProperty =
        AvaloniaProperty.RegisterAttached<DesignPreview, Control, bool>("Show");

    static DesignPreview()
    {
        SampleTextProperty.Changed.AddClassHandler<Control>((control, _) => Populate(() => ApplySampleText(control)));
        ShowProperty.Changed.AddClassHandler<Control>((control, _) => Populate(() => control.IsVisible = GetShow(control)));
    }

    public static string? GetSampleText(Control control) => control.GetValue(SampleTextProperty);

    public static void SetSampleText(Control control, string? value) => control.SetValue(SampleTextProperty, value);

    public static bool GetShow(Control control) => control.GetValue(ShowProperty);

    public static void SetShow(Control control, bool value) => control.SetValue(ShowProperty, value);

    /// <summary>
    ///  Populates samples that need a control's own content API.
    /// </summary>
    public static void Populate(Action applyContent)
    {
        if (Design.IsDesignMode)
        {
            applyContent();
        }
    }

    private static void ApplySampleText(Control control)
    {
        string? text = GetSampleText(control);
        switch (control)
        {
            case TextBox editor:
                editor.Text = text;
                break;
            case XhtmlTextBlock document:
                document.SetXHTMLText(text);
                break;
            case TextBlock label:
                label.Text = text;
                break;
            case ContentControl label:
                label.Content = text;
                break;
        }
    }
}
