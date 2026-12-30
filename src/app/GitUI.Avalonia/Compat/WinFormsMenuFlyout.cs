using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Preserves ToolStrip character activation in an otherwise native menu flyout.
/// </summary>
public sealed class WinFormsMenuFlyout : MenuFlyout
{
    /// <summary>Gets or sets the source menu identity for compiled AXAML.</summary>
    public string? Name { get; set; }

    internal MenuMnemonicInteractionHandler? Mnemonics { get; private set; }

    protected override Control CreatePresenter()
    {
        EnsureWritableItems(this);
        Mnemonics = new MenuMnemonicInteractionHandler(true);
        MenuFlyoutPresenter presenter = new(Mnemonics)
        {
            ItemsSource = Items,
        };
        presenter[!ItemsControl.ItemTemplateProperty] = this[!ItemTemplateProperty];
        presenter[!ItemsControl.ItemContainerThemeProperty] = this[!ItemContainerThemeProperty];
        return presenter;
    }

    internal static void EnsureWritableItems(MenuFlyout menu)
    {
        // Avalonia unwraps ItemCollection to its current backing list when the presenter attaches.
        // Initialize an empty writable list before Opening populates it.
        if (menu.Items.Count == 0 && !menu.Items.IsReadOnly)
        {
            menu.Items.Clear();
        }
    }
}
