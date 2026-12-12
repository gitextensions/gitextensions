using Avalonia.Controls;
using GitUI.UserControls;
using GitUI.UserControls.Settings;
using PictureBox = GitUI.Compat.WinFormsControls.PictureBox;

namespace GitExtensionsTests;

internal static class SmallControlTestSupport
{
    internal static BranchSelectorAccessor GetTestAccessor(this BranchSelector control) => new(control);

    internal static SettingsCheckBoxAccessor GetTestAccessor(this SettingsCheckBox control) => new(control);

    internal readonly struct BranchSelectorAccessor(BranchSelector control)
    {
        internal ComboBox Branches => control.FindControl<ComboBox>("Branches")!;
        internal RadioButton LocalBranch => control.FindControl<RadioButton>("LocalBranch")!;
        internal RadioButton Remotebranch => control.FindControl<RadioButton>("Remotebranch")!;
        internal TextBlock Changes => control.FindControl<TextBlock>("lbChanges")!;
    }

    internal readonly struct SettingsCheckBoxAccessor(SettingsCheckBox control)
    {
        internal CheckBox CheckBox => control.FindControl<CheckBox>("checkBox")!;
        internal PictureBox PictureBox => control.FindControl<PictureBox>("pictureBox")!;
    }
}
