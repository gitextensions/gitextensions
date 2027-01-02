using GitExtensions.Extensibility.Git;
using GitUI;
using NSubstitute;

namespace GitUITests.UserControls;

[TestFixture]
public class BranchComboBoxTests
{
    private const string Numeric = "13435";
    private const string HeadRef = "refs/heads/" + Numeric;
    private const string TagRef = "refs/tags/" + Numeric;

    private static IGitRef CreateRef(string name, string completeName, bool isHead = false, bool isTag = false, bool isRemote = false)
    {
        IGitRef gitRef = Substitute.For<IGitRef>();
        gitRef.Name.Returns(name);
        gitRef.CompleteName.Returns(completeName);
        gitRef.IsHead.Returns(isHead);
        gitRef.IsTag.Returns(isTag);
        gitRef.IsRemote.Returns(isRemote);
        return gitRef;
    }

    [Test]
    public void QualifyNumericRefNames_should_return_complete_name_for_numeric_tag()
    {
        IGitRef[] refs = [CreateRef("master", "refs/heads/master", isHead: true), CreateRef(Numeric, TagRef, isTag: true)];

        BranchComboBox.QualifyNumericRefNames(Numeric, refs).Should().Be(TagRef);
        BranchComboBox.QualifyNumericRefNames(" " + Numeric + " ", refs).Should().Be(TagRef);
    }

    [Test]
    public void QualifyNumericRefNames_should_qualify_numeric_local_branch()
    {
        IGitRef[] refs = [CreateRef(Numeric, HeadRef, isHead: true)];

        BranchComboBox.QualifyNumericRefNames(Numeric, refs).Should().Be(HeadRef);
    }

    [Test]
    public void QualifyNumericRefNames_should_prefer_local_branch_over_same_named_tag()
    {
        IGitRef[] refs = [CreateRef(Numeric, TagRef, isTag: true), CreateRef(Numeric, HeadRef, isHead: true)];

        BranchComboBox.QualifyNumericRefNames(Numeric, refs).Should().Be(HeadRef);
    }

    [Test]
    public void QualifyNumericRefNames_should_qualify_each_token_of_multi_selection()
    {
        IGitRef[] refs = [CreateRef(Numeric, HeadRef, isHead: true), CreateRef("other", "refs/heads/other", isHead: true), CreateRef("20240", "refs/tags/20240", isTag: true)];

        BranchComboBox.QualifyNumericRefNames(Numeric + " other 20240", refs).Should().Be(HeadRef + " other refs/tags/20240");
    }

    [Test]
    public void QualifyNumericRefNames_should_not_qualify_short_commit_id()
    {
        IGitRef[] refs = [CreateRef("master", "refs/heads/master", isHead: true)];

        BranchComboBox.QualifyNumericRefNames("12345678", refs).Should().Be("12345678");
    }

    [TestCase("master")]
    [TestCase("v1.0")]
    [TestCase("origin/" + Numeric)]
    [TestCase("")]
    public void QualifyNumericRefNames_should_not_touch_non_numeric_text(string text)
    {
        IGitRef[] refs = [CreateRef(text, "refs/tags/" + text, isTag: true)];

        BranchComboBox.QualifyNumericRefNames(text, refs).Should().Be(text);
    }

    [Test]
    public void QualifyNumericRefNames_should_keep_unknown_numeric_text()
    {
        BranchComboBox.QualifyNumericRefNames(Numeric, []).Should().Be(Numeric);
        BranchComboBox.QualifyNumericRefNames(Numeric, null).Should().Be(Numeric);
    }
}
