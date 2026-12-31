using System.Diagnostics;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.Properties;

namespace GitUI.LeftPanel;

[DebuggerDisplay("(Bisect) FullPath = {FullPath}, Hash = {ObjectId}, Visible: {Visible}")]
internal sealed class BisectNode : BaseRevisionNode
{
    public BisectNode(Tree tree, IGitRef gitRef, bool visible)
        : base(tree, gitRef.CompleteName.RemovePrefix(GitRefName.RefsBisectPrefix), visible)
    {
        ObjectId = gitRef.ObjectId;
        CompleteName = gitRef.CompleteName;
        IsGood = gitRef.IsBisectGood;
        IsBad = gitRef.IsBisectBad;
        DisplayName = GetDisplayName(FullPath, gitRef.ObjectId);
    }

    public string CompleteName { get; }
    public string DisplayName { get; }
    public bool IsGood { get; }
    public bool IsBad { get; }

    /// <summary>
    ///  Shortens the commit hash in the ref name, e.g. "good-0123456789abcdef..." to "good-01234567".
    /// </summary>
    private static string GetDisplayName(string name, ObjectId objectId)
    {
        string hash = objectId.ToString();
        return name.EndsWith($"-{hash}", StringComparison.Ordinal)
            ? $"{name[..^hash.Length]}{objectId.ToShortString()}"
            : name;
    }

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
    {
        SelectRevision();
    }

    public override void ApplyStyle()
    {
        base.ApplyStyle();

        // Avalonia uses the shared native tree image and tooltip properties for both selection states.
        TreeViewNode.SetImage(
            !Visible ? Images.EyeClosed
            : IsBad ? Images.BisectBad
            : IsGood ? Images.BisectGood
            : Images.BisectSkip);
        ToolTip.SetTip(TreeViewNode, CompleteName);
    }

    protected override string DisplayText()
    {
        return DisplayName;
    }
}
