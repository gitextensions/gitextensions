using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Preserves ToolStrip character activation in an otherwise native menu flyout.
/// </summary>
public sealed class WinFormsMenuFlyout : MenuFlyout
{
    /// <summary>Gets or sets the source menu identity for compiled AXAML.</summary>
    public string? Name { get; set; }

    protected override Control CreatePresenter()
    {
        MenuFlyoutPresenter presenter = new(new MenuMnemonicInteractionHandler(true))
        {
            ItemsSource = Items,
        };
        presenter[!ItemsControl.ItemTemplateProperty] = this[!ItemTemplateProperty];
        presenter[!ItemsControl.ItemContainerThemeProperty] = this[!ItemContainerThemeProperty];
        return presenter;
    }
}
