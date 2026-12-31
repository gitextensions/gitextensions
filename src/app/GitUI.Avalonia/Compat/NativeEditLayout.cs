using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Preserves the device-pixel sizes of EDIT controls on lazily created, inherited-scale pages.
/// </summary>
internal static class NativeEditLayout
{
    // TextBoxBase.PreferredHeight adds four system border pixels and three edit pixels.
    internal static double GetPreferredHeight(TextBox edit, double scale)
        => (WinFormsGraphicsTextMeasurer.GetFontHeight(edit, scale) + 7) / scale;

    internal static void ObservePreferredSize(TextBox edit, Action update)
    {
        WinFormsTextMeasurer.ObserveRenderScaling(edit, update);
        edit.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.FontSizeProperty || e.Property == TextBox.FontFamilyProperty
                || e.Property == TextBox.FontStyleProperty || e.Property == TextBox.FontWeightProperty)
            {
                update();
            }
        };
    }

    /// <summary>Retains authored dimensions and applies TextBoxBase.PreferredHeight to single-line edits.</summary>
    internal static void PreserveDesignerSize(params TextBox[] edits)
    {
        foreach (TextBox edit in edits)
        {
            double width = edit.Width;
            double height = edit.Height;
            ObservePreferredSize(edit, UpdateSize);

            void UpdateSize()
            {
                double scale = WinFormsTextMeasurer.GetRenderScaling(edit);
                edit.Width = width / scale;
                if (edit.AcceptsReturn)
                {
                    edit.Height = height / scale;
                }
                else
                {
                    double preferredHeight = GetPreferredHeight(edit, scale);
                    edit.MinHeight = preferredHeight;
                    edit.Height = preferredHeight;
                }
            }
        }
    }
}
