using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using GitCommands.Git.Gpg;
using GitUI;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

[TestFixture]
public sealed class RevisionGpgInfoControlTests
{
    [AvaloniaTest]
    public void Commit_must_not_be_reported_as_unsigned_before_it_was_verified()
    {
        RevisionGpgInfoControl control = new();

        control.GetTestAccessor().CommitGpgInfoText.Should().Be(TranslatedStrings.LoadingData);
        control.GetTestAccessor().CommitSignPictureVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void DisplayVerificationPending_must_drop_the_result_of_the_previous_revision()
    {
        RevisionGpgInfoControl control = new();
        control.DisplayGpgInfo(new GpgInfo(CommitStatus.GoodSignature, "Good signature", TagStatus.OneGood, "Good tag signature"));
        control.FindControl<Image>("commitSignPicture")!.IsVisible.Should().BeTrue();
        control.FindControl<Image>("tagSignPicture")!.IsVisible.Should().BeTrue();

        control.DisplayVerificationPending();

        control.FindControl<TextBox>("txtCommitGpgInfo")!.Text.Should().Be(TranslatedStrings.LoadingData);
        control.FindControl<Image>("commitSignPicture")!.IsVisible.Should().BeFalse();
        control.FindControl<Image>("tagSignPicture")!.IsVisible.Should().BeFalse();
        control.FindControl<TextBox>("txtTagGpgInfo")!.IsVisible.Should().BeFalse();
        control.FindControl<Grid>("tableLayoutPanel1")!.RowDefinitions[1].Height.Value.Should().Be(0);
    }

    [AvaloniaTest]
    public void DisplayGpgInfo_must_report_an_unsigned_commit_once_it_was_verified()
    {
        RevisionGpgInfoControl control = new();

        control.DisplayGpgInfo(null);

        control.GetTestAccessor().CommitGpgInfoText.Should().Be("Commit is not signed");
        control.GetTestAccessor().CommitSignPictureVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(CommitStatus.NoSignature, TagStatus.NoTag, false, false, false)]
    [TestCase(CommitStatus.GoodSignature, TagStatus.OneGood, true, true, true)]
    [TestCase(CommitStatus.SignatureError, TagStatus.OneBad, true, true, true)]
    [TestCase(CommitStatus.MissingPublicKey, TagStatus.Many, true, true, true)]
    [TestCase(CommitStatus.GoodSignature, TagStatus.NoPubKey, true, true, true)]
    [TestCase(CommitStatus.NoSignature, TagStatus.TagNotSigned, false, false, true)]
    [TestCase((CommitStatus)99, (TagStatus)99, false, false, false)]
    public void DisplayGpgInfo_should_match_source_signature_and_tag_row_visibility(
        CommitStatus commitStatus, TagStatus tagStatus, bool commitIcon, bool tagIcon, bool tagRow)
    {
        RevisionGpgInfoControl control = new();

        control.DisplayGpgInfo(new GpgInfo(commitStatus, "Git commit status", tagStatus, "Git tag status"));

        control.FindControl<Image>("commitSignPicture")!.IsVisible.Should().Be(commitIcon);
        control.FindControl<Image>("tagSignPicture")!.IsVisible.Should().Be(tagIcon);
        control.FindControl<TextBox>("txtCommitGpgInfo")!.Text.Should().Be(
            commitStatus == CommitStatus.NoSignature ? "Commit is not signed" : "Git commit status");
        TextBox tagText = control.FindControl<TextBox>("txtTagGpgInfo")!;
        tagText.IsVisible.Should().Be(tagRow);
        tagText.Text.Should().Be(tagStatus == TagStatus.TagNotSigned ? "Tag is not signed" : "Git tag status");
        control.FindControl<Grid>("tableLayoutPanel1")!.RowDefinitions[1].Height.Value.Should().Be(tagRow ? 1 : 0);
    }
}
