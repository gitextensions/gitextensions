using System.Diagnostics;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;

using ResourceManager;

namespace GitUI.LeftPanel;

[DebuggerDisplay("(Tag) FullPath = {FullPath}, Hash = {ObjectId}, Visible: {Visible}")]
internal sealed class StashNode : BaseRevisionNode
{
    public StashNode(Tree tree, in ObjectId objectId, string reflogSelector, string subject, bool visible)
        : base(tree, reflogSelector.RemovePrefix("refs/"), visible)
    {
        ObjectId = objectId;
        DisplayName = $"{reflogSelector.RemovePrefix(GitRefName.RefsStashPrefix)}: {subject}";
        ReflogSelector = reflogSelector;
    }

    public string DisplayName { get; }
    public string ReflogSelector { get; }

    internal override void OnSelected()
    {
        if (Tree.IgnoreSelectionChangedEvent)
        {
            return;
        }

        base.OnSelected();
        SelectRevision();
    }

    internal override void OnDoubleClick()
        => OpenStash(Owner);

    internal bool OpenStash(IWin32Window owner)
    {
        return UICommands.StartStashDialog(owner, manageStashes: true, ObjectId.ToString());
    }

    public void ApplyStash(IWin32Window owner)
    {
        UICommands.StashApply(owner, ObjectId.ToString());
    }

    public void PopStash(IWin32Window owner)
    {
        if (StashSelection.IsCurrent(UICommands.Module, ReflogSelector, ObjectId))
        {
            UICommands.StashPop(owner, ReflogSelector);
        }
    }

    public void DropStash(IWin32Window owner)
    {
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        TopLevel? topLevel = TopLevel.GetTopLevel(Owner);
        using (WaitCursorScope.Enter())
        {
            TaskDialogButton result;
            if (AppSettings.DontConfirmStashDrop)
            {
                result = TaskDialogButton.Yes;
            }
            else
            {
                TaskDialogPage page = new()
                {
                    Text = TranslatedStrings.AreYouSure,
                    Caption = TranslatedStrings.StashDropConfirmTitle,
                    Heading = TranslatedStrings.CannotBeUndone,
                    Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
                    Icon = TaskDialogIcon.Information,
                    Verification = new TaskDialogVerificationCheckBox
                    {
                        Text = TranslatedStrings.DontShowAgain,
                    },
                    SizeToContent = true,
                };

                result = TaskDialog.ShowDialog(owner, page);

                if (page.Verification.Checked)
                {
                    AppSettings.DontConfirmStashDrop.Value = true;
                }
            }

            if (result == TaskDialogButton.Yes
                && ReferenceEquals(UICommands, commands)
                && ReferenceEquals(commands.Module, module)
                && ReferenceEquals(TopLevel.GetTopLevel(Owner), topLevel)
                && StashSelection.IsCurrent(module, ReflogSelector, ObjectId))
            {
                commands.StashDrop(owner, ReflogSelector);
            }
        }
    }

    public override void ApplyStyle()
    {
        base.ApplyStyle();

        TreeViewNode.SetImage(
            Visible
                ? GitUI.Properties.Images.Stash
                : GitUI.Properties.Images.EyeClosed);
    }

    protected override string DisplayText()
        => DisplayName;
}
