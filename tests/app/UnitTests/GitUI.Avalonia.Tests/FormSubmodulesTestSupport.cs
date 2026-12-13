using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

// parity-scaffolding: Drives the native items collection and observes real submodule controls.
internal static class FormSubmodulesTestSupport
{
    public static Accessor GetTestAccessor(this FormSubmodules form) => new(form);

    internal readonly struct Accessor(FormSubmodules form)
    {
        public ListBox Submodules => form.FindControl<ListBox>("Submodules")!;

        public TextBox Name => form.FindControl<TextBox>("SubModuleName")!;

        public TextBox RemotePath => form.FindControl<TextBox>("SubModuleRemotePath")!;

        public TextBox LocalPath => form.FindControl<TextBox>("SubModuleLocalPath")!;

        public TextBox Commit => form.FindControl<TextBox>("SubModuleCommit")!;

        public TextBox Branch => form.FindControl<TextBox>("SubModuleBranch")!;

        public TextBox Status => form.FindControl<TextBox>("SubModuleStatus")!;

        public Button Remove => form.FindControl<Button>("RemoveSubmodule")!;

        public Button Pull => form.FindControl<Button>("Pull")!;

        public void SetModules(IReadOnlyList<IGitSubmoduleInfo> modules, string? preferredLocalPath = null)
        {
            ObservableCollection<IGitSubmoduleInfo> collection = Modules(form);
            collection.Clear();
            foreach (IGitSubmoduleInfo submodule in modules)
            {
                collection.Add(submodule);
            }

            Submodules.SelectedItem = collection.FirstOrDefault(submodule => submodule.LocalPath == preferredLocalPath)
                ?? collection.FirstOrDefault();
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_modules")]
    private static extern ref readonly ObservableCollection<IGitSubmoduleInfo> Modules(FormSubmodules form);
}
