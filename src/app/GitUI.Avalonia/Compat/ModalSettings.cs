using GitCommands;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

internal static class ModalSettings
{
    public static void RefreshAfterSave(SettingsCache original, WinFormsShims.DialogResult result)
    {
        if (result == WinFormsShims.DialogResult.OK)
        {
            // Command refresh can precede the file watcher notification for the committed snapshot.
            original.Load();
        }
    }
}
