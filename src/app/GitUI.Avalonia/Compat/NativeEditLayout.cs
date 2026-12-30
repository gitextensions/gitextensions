using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Preserves the device-pixel sizes of EDIT controls on lazily created, inherited-scale pages.
/// </summary>
internal static class NativeEditLayout
{
    /// <summary>Retains authored dimensions and applies TextBoxBase.PreferredHeight to single-line edits.</summary>
    internal static void PreserveDesignerSize(params TextBox[] edits)
    {
        foreach (TextBox edit in edits)
        {
            double width = edit.Width;
            double height = edit.Height;
            WinFormsTextMeasurer.ObserveRenderScaling(edit, UpdateSize);
            edit.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.FontSizeProperty || e.Property == TextBox.FontFamilyProperty
                    || e.Property == TextBox.FontStyleProperty || e.Property == TextBox.FontWeightProperty)
                {
                    UpdateSize();
                }
            };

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
                    // TextBoxBase.PreferredHeight adds four system border pixels and three edit pixels.
                    double preferredHeight = (WinFormsGraphicsTextMeasurer.GetFontHeight(edit, scale) + 7) / scale;
                    edit.MinHeight = preferredHeight;
                    edit.Height = preferredHeight;
                }
            }
        }
    }
}
