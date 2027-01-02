using GitUI.CommandsDialogs;

namespace GitUITests.CommandsDialogs;

public sealed class FormCheckoutBranchTests
{
    [Test]
    public void Empty_name_should_be_translated_to_empty_string()
    {
        Translate(previousBranchName: "", branchNamesInNewMode: ["main"]).Should().Be("");
    }

    [Test]
    public void Whitespace_name_should_be_treated_as_empty()
    {
        Translate(previousBranchName: "   ", branchNamesInNewMode: ["main"]).Should().Be("");
    }

    [Test]
    public void Name_existing_in_the_new_list_should_be_kept_as_is()
    {
        Translate(previousBranchName: "main", branchNamesInNewMode: ["main", "dev"]).Should().Be("main");
    }

    [Test]
    public void Local_branch_existing_in_the_new_list_should_strip_the_remote_prefix()
    {
        Translate(previousBranchName: "origin/feature", branchNamesInNewMode: ["main", "feature"], remoteNames: ["origin"]).Should().Be("feature");
    }

    [Test]
    public void Nested_local_branch_existing_in_the_new_list_should_strip_the_remote_prefix()
    {
        Translate(previousBranchName: "origin/feature/login", branchNamesInNewMode: ["main", "feature/login"], remoteNames: ["origin"]).Should().Be("feature/login");
    }

    [Test]
    public void Name_with_a_slash_should_not_be_stripped_when_the_first_segment_is_not_a_remote()
    {
        Translate(previousBranchName: "feature/login", branchNamesInNewMode: ["main", "login"], remoteNames: ["upstream"]).Should().Be("feature/login");
    }

    [Test]
    public void Name_with_a_slash_should_not_be_stripped_when_the_remote_names_are_unknown()
    {
        Translate(previousBranchName: "feature/login", branchNamesInNewMode: ["main", "login"]).Should().Be("feature/login");
    }

    [Test]
    public void Remote_branch_existing_in_the_new_list_should_add_the_remote_prefix()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["origin/feature", "upstream/dev"], remoteNames: ["origin"]).Should().Be("origin/feature");
    }

    [Test]
    public void Nested_remote_branch_existing_in_the_new_list_should_add_the_remote_prefix()
    {
        Translate(previousBranchName: "feature/login", branchNamesInNewMode: ["origin/feature/login"], remoteNames: ["origin"]).Should().Be("origin/feature/login");
    }

    [Test]
    public void Several_matching_remote_branches_should_use_the_first_match()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["upstream/feature", "origin/feature"], remoteNames: ["upstream", "origin"]).Should().Be("upstream/feature");
    }

    [Test]
    public void A_tracked_remote_should_be_preferred_over_the_other_remotes()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["upstream/feature", "origin/feature"], preferredRemote: "origin").Should().Be("origin/feature");
    }

    [Test]
    public void An_unavailable_tracked_remote_should_fall_back_to_the_first_match()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["upstream/feature"], preferredRemote: "origin", remoteNames: ["upstream"]).Should().Be("upstream/feature");
    }

    [Test]
    public void A_dot_tracked_remote_should_not_be_used_as_a_remote_prefix()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["origin/feature"], preferredRemote: ".", remoteNames: ["origin"]).Should().Be("origin/feature");
    }

    [Test]
    public void A_dot_tracked_remote_should_fall_back_to_the_first_match()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["origin/feature", "upstream/feature"], preferredRemote: ".", remoteNames: ["origin", "upstream"]).Should().Be("origin/feature");
    }

    [Test]
    public void Unknown_name_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "demo/2026-11-11", branchNamesInNewMode: ["main", "dev"]).Should().Be("demo/2026-11-11");
    }

    [Test]
    public void Unknown_remote_name_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "origin/demo/2026-11-11", branchNamesInNewMode: ["main", "dev"]).Should().Be("origin/demo/2026-11-11");
    }

    [Test]
    public void Name_matching_only_a_partial_suffix_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["origin/feature2"]).Should().Be("feature");
    }

    [Test]
    public void Name_with_an_empty_new_list_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: []).Should().Be("feature");
    }

    [Test]
    public void Name_differing_only_in_case_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "Feature", branchNamesInNewMode: ["origin/feature"]).Should().Be("Feature");
    }

    [Test]
    public void Name_differing_only_in_case_should_match_the_existing_local_branch()
    {
        Translate(previousBranchName: "Feature", branchNamesInNewMode: ["main", "feature"]).Should().Be("feature");
    }

    [Test]
    public void A_case_differing_remote_branch_should_be_matched_in_the_fallback()
    {
        Translate(previousBranchName: "Feature", branchNamesInNewMode: ["main", "origin/feature"], remoteNames: ["origin"]).Should().Be("origin/feature");
    }

    [Test]
    public void A_case_differing_tracked_remote_should_be_preferred()
    {
        Translate(previousBranchName: "Feature", branchNamesInNewMode: ["upstream/feature", "origin/feature"], preferredRemote: "origin", remoteNames: ["upstream", "origin"]).Should().Be("origin/feature");
    }

    [Test]
    public void A_case_differing_local_branch_should_be_matched_when_stripping_the_remote_prefix()
    {
        Translate(previousBranchName: "origin/Feature", branchNamesInNewMode: ["main", "feature"], remoteNames: ["origin"]).Should().Be("feature");
    }

    [Test]
    public void Name_with_an_unrelated_shorter_local_branch_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "origin/feature/login", branchNamesInNewMode: ["login"], remoteNames: ["origin"]).Should().Be("origin/feature/login");
    }

    [Test]
    public void Name_with_an_unrelated_deeper_remote_branch_should_be_kept_as_free_text()
    {
        Translate(previousBranchName: "login", branchNamesInNewMode: ["origin/feature/login"]).Should().Be("login");
    }

    [Test]
    public void Stripping_the_remote_prefix_should_prefer_the_full_remainder()
    {
        Translate(previousBranchName: "origin/a/b", branchNamesInNewMode: ["b", "a/b"], remoteNames: ["origin"]).Should().Be("a/b");
    }

    [Test]
    public void Adding_the_remote_prefix_should_work_for_deeply_nested_names()
    {
        Translate(previousBranchName: "feature/login/x", branchNamesInNewMode: ["origin/feature/login/x"], remoteNames: ["origin"]).Should().Be("origin/feature/login/x");
    }

    [Test]
    public void A_slash_containing_remote_name_should_be_stripped_from_the_local_name()
    {
        Translate(previousBranchName: "team/origin/feature", branchNamesInNewMode: ["main", "feature"], remoteNames: ["team/origin"]).Should().Be("feature");
    }

    [Test]
    public void A_slash_containing_remote_prefix_should_be_added_to_the_local_name()
    {
        Translate(previousBranchName: "feature", branchNamesInNewMode: ["main", "team/origin/feature"], remoteNames: ["team/origin"]).Should().Be("team/origin/feature");
    }

    [Test]
    public void The_fallback_should_not_match_local_namespaced_branches()
    {
        Translate(previousBranchName: "zzz", branchNamesInNewMode: ["main", "bugfix/zzz"], remoteNames: ["origin"]).Should().Be("zzz");
    }

    private static string Translate(string previousBranchName, string[] branchNamesInNewMode, string[]? remoteNames = null, string preferredRemote = "")
        => FormCheckoutBranch.TestAccessor.TranslateBranchName(previousBranchName, branchNamesInNewMode, preferredRemote, remoteNames);
}
