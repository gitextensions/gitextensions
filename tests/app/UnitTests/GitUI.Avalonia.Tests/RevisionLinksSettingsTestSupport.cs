using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GitCommands.ExternalLinks;
using GitCommands.Settings;
using GitUI;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exercises the native editor and its real distributed settings.
internal static class RevisionLinksSettingsTestSupport
{
    public static Accessor GetTestAccessor(this RevisionLinksSettingsPage page) => new(page);

    internal readonly struct Accessor(RevisionLinksSettingsPage page)
    {
        public ListBox Categories => page.FindControl<ListBox>("_NO_TRANSLATE_Categories")!;

        public ListBox Links => page.FindControl<ListBox>("LinksGrid")!;

        public TextBox Name => page.FindControl<TextBox>("_NO_TRANSLATE_Name")!;

        public TextBox SearchPattern => page.FindControl<TextBox>("_NO_TRANSLATE_SearchPatternEdit")!;

        public TextBox NestedPattern => page.FindControl<TextBox>("_NO_TRANSLATE_NestedPatternEdit")!;

        public TextBox RemotePattern => page.FindControl<TextBox>("_NO_TRANSLATE_RemotePatern")!;

        public TextBox UseRemotes => page.FindControl<TextBox>("_NO_TRANSLATE_UseRemotes")!;

        public CheckBox Enabled => page.FindControl<CheckBox>("EnabledChx")!;

        public CheckBox Message => page.FindControl<CheckBox>("MessageChx")!;

        public CheckBox LocalBranch => page.FindControl<CheckBox>("LocalBranchChx")!;

        public CheckBox RemoteBranch => page.FindControl<CheckBox>("RemoteBranchChx")!;

        public CheckBox Url => page.FindControl<CheckBox>("chxURL")!;

        public CheckBox PushUrl => page.FindControl<CheckBox>("chxPushURL")!;

        public CheckBox OnlyFirstRemote => page.FindControl<CheckBox>("chkOnlyFirstRemote")!;

        public IReadOnlyList<MenuItem> TemplateItems
            => [.. ((MenuFlyout)page.FindControl<SplitButton>("Add")!.Flyout!).Items.OfType<MenuItem>()];

        public ExternalLinkDefinition? SelectedDefinition => Categories.SelectedItem as ExternalLinkDefinition;

        public ExternalLinkFormat? SelectedFormat => Links.SelectedItem as ExternalLinkFormat;

        public void AddCategory()
            => page.FindControl<SplitButton>("Add")!.RaiseEvent(new RoutedEventArgs(SplitButton.ClickEvent));

        public void RemoveCategory()
            => page.FindControl<Button>("Remove")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void AddLink()
            => page.FindControl<Button>("_NO_TRANSLATE_AddLink")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void RemoveLink()
            => page.FindControl<Button>("_NO_TRANSLATE_RemoveLink")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void ApplyTextFields() => ApplyTextFieldsCore(page);

        public void LoadFromSettings(DistributedSettings settings) => LoadDefinitions(page, settings);

        public Task JoinTemplateOperationsAsync(CancellationToken cancellationToken = default)
            => TemplateOperations(page).JoinPendingOperationsAsync(cancellationToken);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyTextFields")]
    private static extern void ApplyTextFieldsCore(RevisionLinksSettingsPage page);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadDefinitions")]
    private static extern void LoadDefinitions(RevisionLinksSettingsPage page, DistributedSettings settings);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_templateOperations")]
    private static extern ref readonly TaskManager TemplateOperations(RevisionLinksSettingsPage page);
}
