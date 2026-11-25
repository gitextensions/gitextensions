using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;

namespace GitExtensionsTests;

// parity-scaffolding: Exercises the actual settings lifecycle without a product TestAccessor.
internal static class FormSettingsTestSupport
{
    public static Accessor GetTestAccessor(this FormSettings form) => new(form);

    internal readonly struct Accessor(FormSettings form)
    {
        public SettingsTreeViewUserControl SettingsTreeView => form.FindControl<SettingsTreeViewUserControl>("settingsTreeView")!;

        public Control? CurrentPage => form.FindControl<ContentControl>("panelCurrentSettingsPage")!.Content as Control;

        public Button OkButton => form.FindControl<Button>("buttonOk")!;

        public Button CancelButton => form.FindControl<Button>("buttonCancel")!;

        public Button DiscardButton => form.FindControl<Button>("buttonDiscard")!;

        public Button ApplyButton => form.FindControl<Button>("buttonApply")!;

        public Control InstantSaveNotice => form.FindControl<Control>("labelInstantSaveNotice")!;

        public void InitializePages() => InitializeSettingsPages(form);

        public void MarkSaved() => Saved(form) = true;

        public bool SaveSettings() => Save(form);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitializeSettingsPages")]
    private static extern void InitializeSettingsPages(FormSettings form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_saved")]
    private static extern ref bool Saved(FormSettings form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Save")]
    private static extern bool Save(FormSettings form);
}
