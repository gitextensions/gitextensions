using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class AppearanceSettingsPageTestSupport
{
    public static Accessor GetTestAccessor(this AppearanceSettingsPage page) => new(page);

    internal readonly struct Accessor(AppearanceSettingsPage page)
    {
        public CheckBox ShowRelativeDate => page.FindControl<CheckBox>("chkShowRelativeDate")!;

        public CheckBox ShowRepositoryBranch => page.FindControl<CheckBox>("chkShowRepoCurrentBranch")!;

        public CheckBox ShowVisualStudioBranch => page.FindControl<CheckBox>("chkShowCurrentBranchInVisualStudio")!;

        public CheckBox EnableAutoScale => page.FindControl<CheckBox>("chkEnableAutoScale")!;

        public ComboBox TruncatePathMethod => page.FindControl<ComboBox>("truncatePathMethod")!;

        public ComboBox Language => page.FindControl<ComboBox>("Language")!;

        public ComboBox Dictionary => page.FindControl<ComboBox>("Dictionary")!;

        public Control AuthorImages => page.FindControl<Control>("gbAuthorImages")!;

        public CheckBox ShowAvatarInCommitGraph => page.FindControl<CheckBox>("ShowAuthorAvatarInCommitGraph")!;

        public CheckBox ShowAvatarInCommitInfo => page.FindControl<CheckBox>("ShowAuthorAvatarInCommitInfo")!;

        public NumericUpDown CacheDays => page.FindControl<NumericUpDown>("_NO_TRANSLATE_DaysToCacheImages")!;

        public ComboBox AvatarProvider => page.FindControl<ComboBox>("AvatarProvider")!;

        public ComboBox AvatarFallback => page.FindControl<ComboBox>("_NO_TRANSLATE_NoImageService")!;

        public TextBox CustomAvatarTemplate => page.FindControl<TextBox>("txtCustomAvatarTemplate")!;

        public Button ClearAvatarCache => page.FindControl<Button>("ClearImageCache")!;
    }
}
