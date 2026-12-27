using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace GitUI.Compat;

/// <summary>
///  Lets a repository node approve its expansion before the chevron reflects the new state.
/// </summary>
internal sealed class NativeTreeExpander : ToggleButton
{
    public static readonly StyledProperty<bool> UseClassicGlyphProperty =
        AvaloniaProperty.Register<NativeTreeExpander, bool>(nameof(UseClassicGlyph));

    /// <summary>
    ///  Initializes a new instance of the <see cref="NativeTreeExpander"/> class.
    /// </summary>
    public NativeTreeExpander()
    {
    }

    /// <summary>
    ///  Gets or sets whether the source tree uses standard plus/minus buttons instead of Explorer chevrons.
    /// </summary>
    public bool UseClassicGlyph
    {
        get => GetValue(UseClassicGlyphProperty);
        set => SetValue(UseClassicGlyphProperty, value);
    }

    protected override void Toggle()
    {
        if (TemplatedParent is NativeTreeViewItem item)
        {
            item.SetCurrentValue(TreeViewItem.IsExpandedProperty, !item.IsExpanded);
        }
        else
        {
            base.Toggle();
        }
    }
}
