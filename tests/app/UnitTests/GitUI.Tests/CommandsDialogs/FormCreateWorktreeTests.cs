using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs.WorktreeDialog;
using NSubstitute;

namespace GitUITests.CommandsDialogs;

public sealed class FormCreateWorktreeTests
{
    private const string UseRelativePathsSetting = "worktree.useRelativePaths";
    private const string Feature = "feature";
    private const string FeatureDir = "feature-dir";
    private const string Master = "master";
    private const string RemoteOnly = "origin/remote-only";

    [Test]
    public void CreateWorktreeCommand_should_append_start_point_to_worktree_add()
    {
        GitArgumentBuilder args = FormCreateWorktree.GetTestAccessor().CreateWorktreeCommand(NewModuleWithRelativePathsSet(), FeatureDir, "-b \"feature\"");

        args.ToString().Should().Be("worktree add feature-dir -b \"feature\"");
    }

    [Test]
    public void CreateWorktreeCommand_should_add_useRelativePaths_config_item_when_setting_is_unset()
    {
        GitArgumentBuilder args = FormCreateWorktree.GetTestAccessor().CreateWorktreeCommand(Substitute.For<IGitModule>(), FeatureDir, Feature);

        args.ToString().Should().Be("-c worktree.useRelativePaths=true worktree add feature-dir feature");
    }

    [Test]
    public void GetCheckoutableBranches_should_return_local_branches_followed_by_remote_branches()
    {
        IReadOnlyList<IGitRef> result = FormCreateWorktree.GetTestAccessor().GetCheckoutableBranches(
            [CreateBranch(Master), CreateBranch(Feature)],
            [CreateRemoteBranch(RemoteOnly), CreateRemoteBranch("origin/another-remote")],
            Master);

        result.Select(b => b.Name).Should().ContainInOrder(Feature, RemoteOnly, "origin/another-remote");
    }

    [Test]
    public void GetCheckoutableBranches_should_exclude_selected_branch()
    {
        IReadOnlyList<IGitRef> result = FormCreateWorktree.GetTestAccessor().GetCheckoutableBranches(
            [CreateBranch(Master), CreateBranch(Feature)],
            [],
            Master);

        result.Select(b => b.Name).Should().ContainInOrder(Feature);
    }

    [Test]
    public void GetCheckoutableBranches_should_exclude_remote_branches_whose_local_name_conflicts_with_local_branch()
    {
        IReadOnlyList<IGitRef> result = FormCreateWorktree.GetTestAccessor().GetCheckoutableBranches(
            [CreateBranch(Master), CreateBranch(Feature)],
            [CreateRemoteBranch("origin/feature"), CreateRemoteBranch("origin/master"), CreateRemoteBranch(RemoteOnly)],
            Master);

        result.Select(b => b.Name).Should().ContainInOrder(Feature, RemoteOnly);
    }

    [Test]
    public void GetCheckoutableBranches_should_exclude_remote_HEAD_refs()
    {
        IReadOnlyList<IGitRef> result = FormCreateWorktree.GetTestAccessor().GetCheckoutableBranches(
            [CreateBranch(Master)],
            [CreateRemoteBranch("origin/HEAD"), CreateRemoteBranch(RemoteOnly)],
            Master);

        result.Select(b => b.Name).Should().Equal(RemoteOnly);
    }

    [Test]
    public void GetCheckoutOption_should_create_tracking_branch_for_remote_branch()
    {
        string? option = FormCreateWorktree.GetTestAccessor().GetCheckoutOption(CreateRemoteBranch("origin/feature"));

        option.Should().Be("--track -b \"feature\" \"origin/feature\"");
    }

    [Test]
    public void GetCheckoutOption_should_use_branch_name_for_local_branch()
    {
        FormCreateWorktree.GetTestAccessor().GetCheckoutOption(CreateBranch(Feature)).Should().Be("\"feature\"");
    }

    private static IGitModule NewModuleWithRelativePathsSet()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetEffectiveSetting(UseRelativePathsSetting, "").Returns("true");
        return module;
    }

    private static IGitRef CreateBranch(string name)
    {
        IGitRef gitRef = Substitute.For<IGitRef>();
        gitRef.Name.Returns(name);
        gitRef.LocalName.Returns(name);
        return gitRef;
    }

    private static IGitRef CreateRemoteBranch(string name)
    {
        // name is like "origin/feature"; LocalName is the tracking branch name ("feature").
        string localName = name[(name.IndexOf('/') + 1)..];
        IGitRef gitRef = Substitute.For<IGitRef>();
        gitRef.Name.Returns(name);
        gitRef.LocalName.Returns(localName);
        gitRef.IsRemote.Returns(true);
        return gitRef;
    }
}
