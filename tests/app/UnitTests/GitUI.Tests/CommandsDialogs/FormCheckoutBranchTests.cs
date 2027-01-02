using GitUI.CommandsDialogs;

namespace GitUITests.CommandsDialogs;

public sealed class FormCheckoutBranchTests
{
    [TestCaseSource(nameof(TranslateBranchNameCases))]
    public string TranslateBranchName(string previousBranchName, string[] branchNamesInNewMode, string preferredRemote, string[]? remoteNames)
        => FormCheckoutBranch.TestAccessor.TranslateBranchName(previousBranchName, branchNamesInNewMode, preferredRemote, remoteNames);

    private static IEnumerable<TestCaseData> TranslateBranchNameCases()
    {
        yield return new TestCaseData("", new[] { "main" }, "", null)
            .SetName("Empty_name_should_be_translated_to_empty_string")
            .Returns("");

        yield return new TestCaseData("   ", new[] { "main" }, "", null)
            .SetName("Whitespace_name_should_be_treated_as_empty")
            .Returns("");

        yield return new TestCaseData("main", new[] { "main", "dev" }, "", null)
            .SetName("Name_existing_in_the_new_list_should_be_kept_as_is")
            .Returns("main");

        yield return new TestCaseData("origin/feature", new[] { "main", "feature" }, "", new[] { "origin" })
            .SetName("Local_branch_existing_in_the_new_list_should_strip_the_remote_prefix")
            .Returns("feature");

        yield return new TestCaseData("origin/feature/login", new[] { "main", "feature/login" }, "", new[] { "origin" })
            .SetName("Nested_local_branch_existing_in_the_new_list_should_strip_the_remote_prefix")
            .Returns("feature/login");

        yield return new TestCaseData("feature/login", new[] { "main", "login" }, "", new[] { "upstream" })
            .SetName("Name_with_a_slash_should_not_be_stripped_when_the_first_segment_is_not_a_remote")
            .Returns("feature/login");

        yield return new TestCaseData("feature/login", new[] { "main", "login" }, "", null)
            .SetName("Name_with_a_slash_should_not_be_stripped_when_the_remote_names_are_unknown")
            .Returns("feature/login");

        yield return new TestCaseData("feature", new[] { "origin/feature", "upstream/dev" }, "", new[] { "origin" })
            .SetName("Remote_branch_existing_in_the_new_list_should_add_the_remote_prefix")
            .Returns("origin/feature");

        yield return new TestCaseData("feature/login", new[] { "origin/feature/login" }, "", new[] { "origin" })
            .SetName("Nested_remote_branch_existing_in_the_new_list_should_add_the_remote_prefix")
            .Returns("origin/feature/login");

        yield return new TestCaseData("feature", new[] { "upstream/feature", "origin/feature" }, "", new[] { "upstream", "origin" })
            .SetName("Several_matching_remote_branches_should_use_the_first_match")
            .Returns("upstream/feature");

        yield return new TestCaseData("feature", new[] { "upstream/feature", "origin/feature" }, "origin", null)
            .SetName("A_tracked_remote_should_be_preferred_over_the_other_remotes")
            .Returns("origin/feature");

        yield return new TestCaseData("feature", new[] { "upstream/feature" }, "origin", new[] { "upstream" })
            .SetName("An_unavailable_tracked_remote_should_fall_back_to_the_first_match")
            .Returns("upstream/feature");

        yield return new TestCaseData("feature", new[] { "origin/feature" }, ".", new[] { "origin" })
            .SetName("A_dot_tracked_remote_should_not_be_used_as_a_remote_prefix")
            .Returns("origin/feature");

        yield return new TestCaseData("feature", new[] { "origin/feature", "upstream/feature" }, ".", new[] { "origin", "upstream" })
            .SetName("A_dot_tracked_remote_should_fall_back_to_the_first_match")
            .Returns("origin/feature");

        yield return new TestCaseData("demo/2026-11-11", new[] { "main", "dev" }, "", null)
            .SetName("Unknown_name_should_be_kept_as_free_text")
            .Returns("demo/2026-11-11");

        yield return new TestCaseData("origin/demo/2026-11-11", new[] { "main", "dev" }, "", null)
            .SetName("Unknown_remote_name_should_be_kept_as_free_text")
            .Returns("origin/demo/2026-11-11");

        yield return new TestCaseData("feature", new[] { "origin/feature2" }, "", null)
            .SetName("Name_matching_only_a_partial_suffix_should_be_kept_as_free_text")
            .Returns("feature");

        yield return new TestCaseData("feature", Array.Empty<string>(), "", null)
            .SetName("Name_with_an_empty_new_list_should_be_kept_as_free_text")
            .Returns("feature");

        yield return new TestCaseData("Feature", new[] { "origin/feature" }, "", null)
            .SetName("Name_differing_only_in_case_should_be_kept_as_free_text")
            .Returns("Feature");

        yield return new TestCaseData("Feature", new[] { "main", "feature" }, "", null)
            .SetName("Name_differing_only_in_case_should_match_the_existing_local_branch")
            .Returns("feature");

        yield return new TestCaseData("Feature", new[] { "main", "origin/feature" }, "", new[] { "origin" })
            .SetName("A_case_differing_remote_branch_should_be_matched_in_the_fallback")
            .Returns("origin/feature");

        yield return new TestCaseData("Feature", new[] { "upstream/feature", "origin/feature" }, "origin", new[] { "upstream", "origin" })
            .SetName("A_case_differing_tracked_remote_should_be_preferred")
            .Returns("origin/feature");

        yield return new TestCaseData("origin/Feature", new[] { "main", "feature" }, "", new[] { "origin" })
            .SetName("A_case_differing_local_branch_should_be_matched_when_stripping_the_remote_prefix")
            .Returns("feature");

        yield return new TestCaseData("origin/feature/login", new[] { "main", "login" }, "", new[] { "origin" })
            .SetName("Name_with_an_unrelated_shorter_local_branch_should_be_kept_as_free_text")
            .Returns("origin/feature/login");

        yield return new TestCaseData("login", new[] { "origin/feature/login" }, "", null)
            .SetName("Name_with_an_unrelated_deeper_remote_branch_should_be_kept_as_free_text")
            .Returns("login");

        yield return new TestCaseData("origin/a/b", new[] { "b", "a/b" }, "", new[] { "origin" })
            .SetName("Stripping_the_remote_prefix_should_prefer_the_full_remainder")
            .Returns("a/b");

        yield return new TestCaseData("feature/login/x", new[] { "origin/feature/login/x" }, "", new[] { "origin" })
            .SetName("Adding_the_remote_prefix_should_work_for_deeply_nested_names")
            .Returns("origin/feature/login/x");

        yield return new TestCaseData("team/origin/feature", new[] { "main", "feature" }, "", new[] { "team/origin" })
            .SetName("A_slash_containing_remote_name_should_be_stripped_from_the_local_name")
            .Returns("feature");

        yield return new TestCaseData("feature", new[] { "main", "team/origin/feature" }, "", new[] { "team/origin" })
            .SetName("A_slash_containing_remote_prefix_should_be_added_to_the_local_name")
            .Returns("team/origin/feature");

        yield return new TestCaseData("zzz", new[] { "main", "bugfix/zzz" }, "", new[] { "origin" })
            .SetName("The_fallback_should_not_match_local_namespaced_branches")
            .Returns("zzz");
    }
}
