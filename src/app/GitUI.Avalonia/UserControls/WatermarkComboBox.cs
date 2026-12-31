using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using GitExtensions.Extensibility.Translations.Xliff;

namespace GitUI.UserControls;

/// <summary>
///  A ComboBox control with built-in watermark text functionality.
/// </summary>
[ToolboxItem(true)]
[Description("A ComboBox control with built-in watermark text functionality.")]
[LocalizableProperties(nameof(Watermark))]
public sealed class WatermarkComboBox : ComboBox
{
    private bool _isInitialized;
    private TextBox? _editableTextBox;

    public WatermarkComboBox()
    {
        IsEditable = true;
        Watermark = string.Empty;
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);

    /// <summary>
    ///  Gets or sets the watermark text to display when the ComboBox is empty.
    /// </summary>
    [Category("Appearance")]
    [Description("The watermark text to display when the ComboBox is empty.")]
    [DefaultValue("")]
    public string Watermark
    {
        get;
        set
        {
            string val = value ?? string.Empty;
            if (field == val)
            {
                return;
            }

            field = val;
            PlaceholderText = val;
            UpdateWatermark();
        }
    }

    /// <summary>
    ///  Gets a value indicating whether the watermark is currently visible.
    /// </summary>
    [Browsable(false)]
    public bool IsWatermarkVisible { get; private set; }

    /// <summary>
    ///  Gets or sets the text associated with this control, handling watermark display automatically.
    /// </summary>
    [AllowNull]
    public new string Text
    {
        get => base.Text ?? string.Empty;
        set
        {
            string val = value ?? string.Empty;
            if (IsWatermarkVisible && val == Watermark)
            {
                return;
            }

            base.Text = val;
        }
    }

    // The native editable text box owns the placeholder styling and follows the combo's font.
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        InitializeWatermark(e.NameScope.Find<TextBox>("PART_EditableTextBox"));
        UpdateWatermark();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsKeyboardFocusWithinProperty || change.Property == TextProperty)
        {
            UpdateWatermark();
        }

        if (change.Property == ForegroundProperty || change.Property == IsEffectivelyEnabledProperty)
        {
            UpdateEditorForeground();
        }
    }

    private void InitializeWatermark(TextBox? editor)
    {
        _isInitialized = true;
        _editableTextBox = editor;
        _editableTextBox?.Classes.Add("gitextensions-combo-watermark");
        UpdateEditorForeground();
    }

    // Avalonia's focused and hovered TextBox styles take precedence over the combo's template foreground.
    private void UpdateEditorForeground()
    {
        if (_editableTextBox is not { } editor)
        {
            return;
        }

        if (IsEffectivelyEnabled)
        {
            editor.Foreground = Foreground;
        }
        else
        {
            editor.ClearValue(ForegroundProperty);
        }
    }

    private void UpdateWatermark()
    {
        if (!_isInitialized)
        {
            return;
        }

        if (!IsKeyboardFocusWithin && ShouldWatermarkBeVisible(Text) && !string.IsNullOrEmpty(Watermark))
        {
            ShowWatermark();
        }
        else
        {
            HideWatermark();
        }
    }

    private void ShowWatermark()
    {
        IsWatermarkVisible = true;
        _editableTextBox?.SetCurrentValue(TextBox.PlaceholderTextProperty, Watermark);
    }

    private void HideWatermark()
    {
        IsWatermarkVisible = false;

        // Changing the inner placeholder retains the combo's public caption and the template binding.
        _editableTextBox?.SetCurrentValue(TextBox.PlaceholderTextProperty, string.Empty);
    }

    private static bool ShouldWatermarkBeVisible(string text)
    {
        return string.IsNullOrEmpty(text);
    }

    // Avalonia renders PlaceholderText without replacing Text, so BaseText and Text remain identical.
    internal string BaseText => base.Text ?? string.Empty;

    // parity-scaffolding: Exposes the original observable watermark boundary to focused tests.
    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly WatermarkComboBox _comboBox;

        internal TestAccessor(WatermarkComboBox comboBox)
        {
            _comboBox = comboBox;
        }

        internal string BaseText => _comboBox.BaseText;
    }
}
