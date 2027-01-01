using System.Collections;
using System.ComponentModel.Design;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Editor;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using ICSharpCode.TextEditor;
using NSubstitute;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public class FormCommitTests
{
    private const string _firstChangeMessage = "first change";

    private const string _secondChangeMessage = "second change";

    private const string _line2ChangeMessage = "line2\n";

    private const string _line18nMessage = "line18\n";

    private const string _commitTxtMessage = "commit.txt";
    private const string _resetTxtMessage = "reset.txt";

    // Created once for the fixture
    private ReferenceRepository _referenceRepository = null!;

    // Track the original setting value
    private bool _provideAutocompletion;
    private bool _showAvailableDiffTools;

    // Created once for each test
    private GitUICommands _commands = null!;

    [SetUp]
    public void SetUp()
    {
        _referenceRepository = new ReferenceRepository();

        ServiceContainer serviceContainer = GlobalServiceContainer.CreateDefaultMockServiceContainer();
        serviceContainer.RemoveService<IScriptsRunner>();

        IScriptsRunner scriptsRunner = Substitute.For<IScriptsRunner>();
        scriptsRunner.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormCommit>()).Returns(true);
        serviceContainer.AddService(scriptsRunner);

        _commands = new GitUICommands(serviceContainer, _referenceRepository.Module);
    }

    [TearDown]
    public void TearDown()
    {
        _referenceRepository.Dispose();
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        // Remember the current setting...
        _provideAutocompletion = AppSettings.ProvideAutocompletion;
        _showAvailableDiffTools = AppSettings.ShowAvailableDiffTools;

        // ...and stop loading auto completion and custom diff tools
        AppSettings.ProvideAutocompletion.Value = false;
        AppSettings.ShowAvailableDiffTools.Value = false;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        AppSettings.ProvideAutocompletion.Value = _provideAutocompletion;
        AppSettings.ShowAvailableDiffTools.Value = _showAvailableDiffTools;
    }

    [Test]
    public void Should_show_committer_info_on_open()
    {
        RunFormTest(async form =>
        {
            ToolStripStatusLabel commitAuthorStatus = form.GetTestAccessor().CommitAuthorStatusToolStripStatusLabel;

            await Task.Delay(1000);
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            commitAuthorStatus.Text.Should().Be("Committer author <author@mail.com>");
        });
    }

    [Test]
    public void Should_not_update_committer_info_on_form_activated()
    {
        RunFormTest(async form =>
        {
            ToolStripStatusLabel commitAuthorStatus = form.GetTestAccessor().CommitAuthorStatusToolStripStatusLabel;

            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            commitAuthorStatus.Text.Should().Be("Committer author <author@mail.com>");

            using (Form tempForm = new())
            {
                tempForm.Owner = form;
                tempForm.Show();
                tempForm.Focus();

                _referenceRepository.Module.GitExecutable.GetOutput(@"config user.name ""new author""");
                _referenceRepository.Module.GitExecutable.GetOutput(@"config user.email ""new_author@mail.com""");
            }

            form.Focus();
            Application.DoEvents();

            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            commitAuthorStatus.Text.Should().Be("Committer author <author@mail.com>");
        });
    }

    [Test]
    public void Should_display_branch_and_no_remote_info_in_statusbar()
    {
        string branchName = _referenceRepository.Module.GetCurrentBranchName();

        _referenceRepository.CheckoutBranch(branchName);
        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            ToolStripStatusLabel currentBranchNameLabelStatus = form.GetTestAccessor().CurrentBranchNameLabelStatus;
            ToolStripStatusLabel remoteNameLabelStatus = form.GetTestAccessor().RemoteNameLabelStatus;

            currentBranchNameLabelStatus.Text.Should().Be($"{branchName} →");
            remoteNameLabelStatus.Text.Should().Be("(remote not configured)");
        });
    }

    [Test]
    public void Should_display_detached_head_info_in_statusbar()
    {
        _referenceRepository.CheckoutRevision();
        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            ToolStripStatusLabel currentBranchNameLabelStatus = form.GetTestAccessor().CurrentBranchNameLabelStatus;
            ToolStripStatusLabel remoteNameLabelStatus = form.GetTestAccessor().RemoteNameLabelStatus;

            // For a yet unknown cause randomly, the wait in UITest.RunForm does not suffice.
            if (!string.IsNullOrEmpty(remoteNameLabelStatus.Text))
            {
                Console.WriteLine($"{nameof(Should_display_detached_head_info_in_statusbar)} waits again");
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            }

            currentBranchNameLabelStatus.Text.Should().Be("(no branch)");
            remoteNameLabelStatus.Text.Should().Be(string.Empty);
        });
    }

    [Test]
    public void Should_display_branch_and_remote_info_in_statusbar()
    {
        string branchName = _referenceRepository.Module.GetCurrentBranchName();

        _referenceRepository.CreateRemoteForBranch(branchName);
        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            ToolStripStatusLabel currentBranchNameLabelStatus = form.GetTestAccessor().CurrentBranchNameLabelStatus;
            ToolStripStatusLabel remoteNameLabelStatus = form.GetTestAccessor().RemoteNameLabelStatus;

            currentBranchNameLabelStatus.Text.Should().Be($"{branchName} →");
            remoteNameLabelStatus.Text.Should().Be($"origin/{branchName}");
        });
    }

    [Test]
    public void PreserveCommitMessageOnReopen()
    {
        string generatedCommitMessage = Guid.NewGuid().ToString();

        RunFormTest(form =>
        {
            form.GetTestAccessor().Message.Text.Should().BeEmpty();
            form.GetTestAccessor().Message.Text = generatedCommitMessage;
        });

        RunFormTest(form =>
        {
            form.GetTestAccessor().Message.Text.Should().Be(generatedCommitMessage);
        });
    }

    [TestCase(CommitKind.Fixup)]
    [TestCase(CommitKind.Squash)]
    public void DoNotPreserveCommitMessageOnReopenFromSpecialCommit(CommitKind commitKind)
    {
        string generatedCommitMessage = Guid.NewGuid().ToString();

        RunFormTest(
            form =>
            {
                string prefix = commitKind.ToString().ToLowerInvariant();
                form.GetTestAccessor().Message.Text.Should().Be($"{prefix}! A commit message");
                form.GetTestAccessor().Message.Text = generatedCommitMessage;
            },
            commitKind);

        RunFormTest(form =>
        {
            form.GetTestAccessor().Message.Text.Should().BeEmpty();
        });
    }

    [Test]
    public void PreserveCommitMessageOnReopenFromAmendCommit()
    {
        string? oldCommitMessage = _referenceRepository.Module.GetRevision().Body;
        string newCommitMessageWithAmend = $"amend! {oldCommitMessage}\n\nNew commit message";

        RunFormTest(
            form =>
            {
                form.GetTestAccessor().Message.Text.Should().Be($"amend! {oldCommitMessage}\n\n{oldCommitMessage}");
                form.GetTestAccessor().Message.Text = newCommitMessageWithAmend;
            },
            CommitKind.Amend);

        RunFormTest(form =>
        {
            form.GetTestAccessor().Message.Text.Should().Be(newCommitMessageWithAmend);
        });
    }

    [Test]
    public void SelectMessageFromHistory()
    {
        const string lastCommitMessage = "last commit message";
        AppSettings.LastCommitMessage.Value = lastCommitMessage;

        RunFormTest(form =>
        {
            ToolStripDropDownButton commitMessageToolStripMenuItem = form.GetTestAccessor().CommitMessageToolStripMenuItem;

            // Verify the message appears correctly
            commitMessageToolStripMenuItem.ShowDropDown();
            commitMessageToolStripMenuItem.DropDownItems[0].Text.Should().Be(lastCommitMessage);

            // Verify the message is selected correctly
            commitMessageToolStripMenuItem.DropDownItems[0].PerformClick();
            form.GetTestAccessor().Message.Text.Should().Be(lastCommitMessage);
        });
    }

    [Test]
    public void Should_handle_well_commit_message_in_commit_message_menu()
    {
        const string lastCommitMessage = "last commit message";
        AppSettings.LastCommitMessage.Value = lastCommitMessage;

        _referenceRepository.CreateCommit("Only first line\n\nof a multi-line commit message\nmust be displayed in the menu");
        _referenceRepository.CreateCommit("Too long commit message that should be shorten because first line of a commit message is only 50 chars long");
        RunFormTest(form =>
        {
            ToolStripDropDownButton commitMessageToolStripMenuItem = form.GetTestAccessor().CommitMessageToolStripMenuItem;

            // Verify the message appears correctly
            commitMessageToolStripMenuItem.ShowDropDown();
            commitMessageToolStripMenuItem.DropDownItems[0].Text.Should().Be(lastCommitMessage);
            commitMessageToolStripMenuItem.DropDownItems[1].Text.Should().Be("Too long commit message that should be shorten because first line of ...");
            commitMessageToolStripMenuItem.DropDownItems[2].Text.Should().Be("Only first line");
        });
    }

    [SetCulture("en-US")]
    [SetUICulture("en-US")]
    [Test]
    public void Should_stage_only_filtered_on_StageAll()
    {
        _referenceRepository.CreateRepoFile("file1A.txt", "Test");
        _referenceRepository.CreateRepoFile("file1B.txt", "Test");
        _referenceRepository.CreateRepoFile("file2.txt", "Test");

        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            form.GetTestAccessor().StageAllToolItem.ToolTipText.Should().Be("Stage all");
        });

        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            FormCommit.TestAccessor testform = form.GetTestAccessor();

            testform.UnstagedList.ClearSelected();
            testform.UnstagedList.SetFilter("file1");

            testform.StageAllToolItem.ToolTipText.Should().Be("Stage filtered");

            testform.StageAllToolItem.PerformClick();

            bool fileNotMatchedByFilterIsStillUnstaged = testform.UnstagedList.AllItems.Any(i => i.Item.Name == "file2.txt");

            testform.StagedList.AllItemsCount.Should().Be(2);
            testform.UnstagedList.AllItemsCount.Should().Be(1);
            fileNotMatchedByFilterIsStillUnstaged.Should().BeTrue();
        });
    }

    [SetCulture("en-US")]
    [SetUICulture("en-US")]
    [Test]
    public void Should_unstage_only_filtered_on_UnstageAll()
    {
        _referenceRepository.CreateRepoFile("file1A-Привет.txt", "Test");   // escaped and not escaped in the same string
        _referenceRepository.CreateRepoFile("file1B-두다.txt", "Test");      // escaped octal code points (Korean Hangul in this case)
        _referenceRepository.CreateRepoFile("file2.txt", "Test");

        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            form.GetTestAccessor().UnstageAllToolItem.ToolTipText.Should().Be("Unstage all");
        });

        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            FormCommit.TestAccessor testform = form.GetTestAccessor();

            testform.StagedList.AllItemsCount.Should().Be(0);
            testform.UnstagedList.AllItemsCount.Should().Be(3);

            testform.StagedList.SetFilter("");
            testform.StageAllToolItem.PerformClick();

            testform.StagedList.AllItemsCount.Should().Be(3);
            testform.UnstagedList.AllItemsCount.Should().Be(0);

            testform.StagedList.ClearSelected();
            testform.StagedList.SetFilter("file1");

            testform.UnstageAllToolItem.ToolTipText.Should().Be("Unstage filtered");

            testform.UnstageAllToolItem.PerformClick();

            bool fileNotMatchedByFilterIsStillStaged = testform.StagedList.AllItems.Any(i => i.Item.Name == "file2.txt");

            testform.UnstagedList.AllItemsCount.Should().Be(2);
            testform.StagedList.AllItemsCount.Should().Be(1);
            fileNotMatchedByFilterIsStillStaged.Should().BeTrue();
        });
    }

    [Test, TestCaseSource(typeof(CommitMessageTestData), nameof(CommitMessageTestData.TestCases))]
    public void AddSelectionToCommitMessage_shall_be_ignored_unless_diff_is_focused(
        string message,
        int selectionStart,
        int selectionLength,
#pragma warning disable IDE0060 // Remove unused parameter
        string expectedMessage,
#pragma warning restore IDE0060 // Remove unused parameter
#pragma warning disable IDE0060 // Remove unused parameter
        int expectedSelectionStart)
#pragma warning restore IDE0060 // Remove unused parameter
    {
        TestAddSelectionToCommitMessage(focusSelectedDiff: false, CommitMessageTestData.SelectedText,
            message, selectionStart, selectionLength,
            expectedResult: false, expectedMessage: message, expectedSelectionStart: selectionStart);
    }

    [Test, TestCaseSource(typeof(CommitMessageTestData), nameof(CommitMessageTestData.TestCases))]
    public void AddSelectionToCommitMessage_shall_be_ignored_if_no_difftext_is_selected(
        string message,
        int selectionStart,
        int selectionLength,
#pragma warning disable IDE0060 // Remove unused parameter
        string expectedMessage,
#pragma warning restore IDE0060 // Remove unused parameter
#pragma warning disable IDE0060 // Remove unused parameter
        int expectedSelectionStart)
#pragma warning restore IDE0060 // Remove unused parameter
    {
        TestAddSelectionToCommitMessage(focusSelectedDiff: true, selectedText: "",
            message, selectionStart, selectionLength,
            expectedResult: false, expectedMessage: message, expectedSelectionStart: selectionStart);
    }

    [Test, TestCaseSource(typeof(CommitMessageTestData), nameof(CommitMessageTestData.TestCases))]
    public void AddSelectionToCommitMessage_shall_modify_the_commit_message(
        string message,
        int selectionStart,
        int selectionLength,
        string expectedMessage,
        int expectedSelectionStart)
    {
        TestAddSelectionToCommitMessage(focusSelectedDiff: true, CommitMessageTestData.SelectedText,
            message, selectionStart, selectionLength,
            expectedResult: true, expectedMessage, expectedSelectionStart);
    }

    [Test]
    public void EditFileToolStripMenuItem_Click_no_selection_should_not_throw()
    {
        RunFormTest(async form =>
        {
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

            form.GetTestAccessor().UnstagedList.ClearSelected();

            ToolStripMenuItem editFileToolStripMenuItem = form.GetTestAccessor().EditFileToolStripMenuItem;

            // asserting by the virtue of not crashing
            editFileToolStripMenuItem.PerformClick();
        });
    }

    [Test]
    public void ResetAuthor_depends_on_amend()
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor testForm = form.GetTestAccessor();

            // check initial state
            testForm.Amend.Checked.Should().BeFalse();
            testForm.ResetAuthor.Checked.Should().BeFalse();
            testForm.ResetAuthor.Visible.Should().BeFalse();

            testForm.Amend.Checked = true;

            // check that reset author checkbox becomes visible when amend is checked
            testForm.Amend.Checked.Should().BeTrue();
            testForm.ResetAuthor.Visible.Should().BeTrue();

            testForm.ResetAuthor.Checked = true;

            testForm.Amend.Checked.Should().BeTrue();

            testForm.Amend.Checked = false;

            // check that reset author checkbox becomes invisible and unchecked when amend is unchecked
            testForm.Amend.Checked.Should().BeFalse();
            testForm.ResetAuthor.Checked.Should().BeFalse();
            testForm.ResetAuthor.Visible.Should().BeFalse();

            testForm.Amend.Checked = true;

            // check that when amend is checked again reset author is still unchecked
            testForm.Amend.Checked.Should().BeTrue();
            testForm.ResetAuthor.Visible.Should().BeTrue();
            testForm.ResetAuthor.Checked.Should().BeFalse();
        });
    }

    [Test]
    public void ResetSoft()
    {
        AppSettings.CommitAndPushForcedWhenAmend.Value = true;
        AppSettings.DontConfirmAmend.Value = true;
        AppSettings.CloseCommitDialogAfterCommit.Value = false;
        AppSettings.CloseCommitDialogAfterLastCommit.Value = false;
        AppSettings.CloseProcessDialog.Value = true;

        int defaultBackColor = SystemColors.ButtonFace.ToArgb();
        int forceBackColor = OtherColors.AmendButtonForcedColor.ToArgb();

        const string originalCommitMessage = "commit to be amended by reset soft";
        const string amendedCommitMessage = "replacement commit";

        ObjectId previousCommitId = _commands.Module.RevParse("HEAD");
        string originalCommitHash = _referenceRepository.CreateCommit(originalCommitMessage, "original content", "theFile");

        RunFormTest(form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            // initial state
            ta.Amend.Enabled.Should().BeTrue();
            ta.Amend.Checked.Should().BeFalse();
            ta.CommitAndPush.BackColor.ToArgb().Should().Be(defaultBackColor);
            ta.ResetSoft.Visible.Should().BeFalse();
            ta.Message.Text.Should().BeEmpty();

            // amend needs to be activated first
            ta.Amend.Checked = true;

            ta.Amend.Enabled.Should().BeTrue();
            ta.Amend.Checked.Should().BeTrue();
            ta.CommitAndPush.BackColor.ToArgb().Should().Be(forceBackColor);
            ta.ResetSoft.Visible.Should().BeTrue();
            ta.ResetSoft.Enabled.Should().BeTrue();
            ta.Message.Text.Should().Be(originalCommitMessage);

            // reset soft
            ta.Message.Text = amendedCommitMessage;
            ta.ResetSoft.PerformClick();

            // update the form
            Application.DoEvents();
            AsyncTestHelper.JoinPendingOperations();

            _commands.Module.RevParse("HEAD").Should().Be(previousCommitId);
            ta.Amend.Enabled.Should().BeFalse();
            ta.Amend.Checked.Should().BeFalse();
            ta.CommitAndPush.BackColor.ToArgb().Should().Be(forceBackColor);
            ta.CommitAndPush.Text.Should().Be(ta.CommitAndForcePushText);
            ta.ResetSoft.Visible.Should().BeFalse();
            ta.Message.Text.Should().Be(amendedCommitMessage);

            // commit
            ta.Commit.PerformClick();

            // update the form
            Application.DoEvents();
            AsyncTestHelper.JoinPendingOperations();

            ta.Amend.Enabled.Should().BeTrue();
            ta.Amend.Checked.Should().BeFalse();
            ta.CommitAndPush.BackColor.ToArgb().Should().Be(forceBackColor);
            ta.CommitAndPush.Text.Should().Be(TranslatedStrings.ButtonPush);
            ta.ResetSoft.Visible.Should().BeFalse();
            ta.Message.Text.Should().BeEmpty();
        });
    }

    [Test]
    public void Dialog_remembers_window_geometry()
    {
        RunGeometryMemoryTest(
            form => form.GetTestAccessor().Bounds,
            (bounds1, bounds2) => bounds2.Should().Be(bounds1));
    }

    [Test]
    public void MessageEdit_remembers_geometry()
    {
        RunGeometryMemoryTest(
            form => form.GetTestAccessor().Message.Bounds,
            (bounds1, bounds2) => bounds2.Should().Be(bounds1));
    }

    [Test]
    public void UnstagedList_remembers_geometry()
    {
        RunGeometryMemoryTest(
            form => form.GetTestAccessor().UnstagedList.Bounds,
            (bounds1, bounds2) =>
            {
                bounds2.Width.Should().Be(bounds1.Width);

                // The method to determine the height is prone to rounding errors.
                // This seems not to affect the user experience, because
                // - the rounding error is only +- 1 pixel
                // - if the user does not change the geometry, the height will oscillate to a constant value
                int height1 = bounds1.Height;
                int height2 = bounds2.Height;
                (height1 >= height2 - 1 && height1 <= height2 + 1).Should().BeTrue();
            });
    }

    [Test]
    public void Lists_must_not_select_an_item_when_a_click_gives_the_focus_back([Values] bool byMouse, [Values] bool staged)
    {
        bool expectedHasSelection = !byMouse;

        // Modify tracked files rather than adding new ones, so that the list is filled no matter
        // how the settings of the dialog are left behind by another test.
        _referenceRepository.CreateCommit("Add the files to modify", "Test", "file1.txt", "Test", "file2.txt");
        _referenceRepository.CreateRepoFile("file1.txt", "Changed");
        _referenceRepository.CreateRepoFile("file2.txt", "Changed");

        RunFormTest(async form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            if (staged)
            {
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
                ta.StageAllToolItem.PerformClick();
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            }

            FileStatusList list = staged ? ta.StagedList : ta.UnstagedList;

            // The initial status load may not have populated the list yet (seen on CI)
            UITest.ProcessUntil("loading the changed files", () => list.AllItemsCount > 1, maxMilliseconds: 10_000);
            list.AllItemsCount.Should().BeGreaterThan(1, "the list must be able to scroll away from its first item");

            // The state a list is left in as soon as the other one has taken the selection over.
            // Note that this keeps the focused item, which is the one that would be scrolled to.
            list.ClearSelected();
            list.HasSelection.Should().BeFalse();
            list.FocusedItem.Should().NotBeNull();

            if (staged)
            {
                ta.RaiseStagedEnter(byMouse);
            }
            else
            {
                ta.RaiseUnstagedEnter(byMouse);
            }

            list.HasSelection.Should().Be(expectedHasSelection,
                "the click which gives the focus back selects the item it hits by itself");
        });
    }

    [Test]
    public void MainSplitter_remembers_distance_of_a_window_larger_than_its_design_time_size()
    {
        // The design time width of the dialog, see FormCommit.Designer.cs. The window has to become
        // wider than this, because a distance stored for a window of the design time size is valid
        // whenever it is restored, which would make this test pass without telling anything.
        const int designTimeWidth = 918;

        int distance = 0;

        RunFormTest(form =>
        {
            SplitContainer splitter = form.GetTestAccessor().MainSplitter;

            // FormCommit uses AutoScaleMode.Dpi, so the design time width is scaled by the form's
            // actual DPI, not just its own 96-DPI pixels.
            int scaledDesignTimeWidth = (int)(designTimeWidth * form.DeviceDpi / 96f);

            form.WindowState = FormWindowState.Maximized;
            Application.DoEvents();
            splitter.Width.Should().BeGreaterThan(scaledDesignTimeWidth, "the screen must offer more than the design time size");

            // Leave the left side wide, as reported: only such a distance is out of the range which
            // is valid while the form still has its design time size.
            distance = splitter.Width - splitter.Panel2MinSize - 50;
            splitter.SplitterDistance = distance;
            splitter.SplitterDistance.Should().Be(distance, "the distance must fit the enlarged window");
        });

        RunFormTest(form =>
        {
            form.GetTestAccessor().MainSplitter.SplitterDistance.Should().Be(distance);

            // Do not leave a maximized window behind for the other tests of the geometry.
            form.WindowState = FormWindowState.Normal;
        });
    }

    [Test]
    public void SelectedDiff_remembers_geometry()
    {
        RunGeometryMemoryTest(
            form => form.GetTestAccessor().SelectedDiff.Bounds,
            (bounds1, bounds2) => bounds2.Should().Be(bounds1));
    }

    [TestCase("", 0, "feat: ", 6)]
    [TestCase("text", 3, "feat: text", 9)]
    public void ConventionalCommit_keyword_is_prefixed_when_none(string initialText, int initialPosition,
        string expectedText, int expectedPosition)
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor testForm = form.GetTestAccessor();
            testForm.SetMessageState(initialText, initialPosition);
            testForm.IncludeFeatureParentheses = false;
            (string message, int selectionStart) = testForm.PrefixOrReplaceKeyword("feat");
            message.Should().Be(expectedText);
            selectionStart.Should().Be(expectedPosition);
        });
    }

    [TestCase("", 0, "feat(): ", 5)]
    [TestCase("text", 3, "feat(): text", 5)]
    public void ConventionalCommit_keyword_is_prefixed_when_none_with_scope(string initialText, int initialPosition,
        string expectedText, int expectedPosition)
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor testForm = form.GetTestAccessor();
            testForm.SetMessageState(initialText, initialPosition);
            testForm.IncludeFeatureParentheses = true;
            (string message, int selectionStart) = testForm.PrefixOrReplaceKeyword("feat");
            message.Should().Be(expectedText);
            selectionStart.Should().Be(expectedPosition);
        });
    }

    [TestCase("fix: ", 0, "feat: ", 6)]
    [TestCase("fix: text", 3, "feat: text", 6)]
    public void ConventionalCommit_keyword_is_prefixed_when_already_typed(string initialText, int initialPosition,
        string expectedText, int expectedPosition)
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor testForm = form.GetTestAccessor();
            testForm.SetMessageState(initialText, initialPosition);
            testForm.IncludeFeatureParentheses = false;
            (string message, int selectionStart) = testForm.PrefixOrReplaceKeyword("feat");
            message.Should().Be(expectedText);
            selectionStart.Should().Be(expectedPosition);
        });
    }

    [TestCase("fix: ", 0, "feat(): ", 5)]
    [TestCase("fix: text", 3, "feat(): text", 5)]
    [TestCase("fix(scope): ", 0, "feat(scope): ", 13)]
    [TestCase("fix(scope): text", 14, "feat(scope): text", 15)]
    public void ConventionalCommit_keyword_is_prefixed_when_already_typed_with_scope(string initialText, int initialPosition,
        string expectedText, int expectedPosition)
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor testForm = form.GetTestAccessor();
            testForm.SetMessageState(initialText, initialPosition);
            testForm.IncludeFeatureParentheses = true;
            (string message, int selectionStart) = testForm.PrefixOrReplaceKeyword("feat");
            message.Should().Be(expectedText);
            selectionStart.Should().Be(expectedPosition);
        });
    }

    [Test]
    public void MainSplitter_Remembers_Distance()
    {
        bool splitterMoved = false;
        RunGeometryMemoryTest(
            form =>
            {
                if (!splitterMoved)
                {
                    form.GetTestAccessor().MainSplitter.SplitterDistance += 100;
                    splitterMoved = true;
                }

                return form.GetTestAccessor().UnstagedList.Bounds;
            },
            (bounds1, bounds2) => bounds2.Should().Be(bounds1));
    }

    private void TestAddSelectionToCommitMessage(
        bool focusSelectedDiff,
        string selectedText,
        string message,
        int selectionStart,
        int selectionLength,
        bool expectedResult,
        string expectedMessage,
        int expectedSelectionStart)
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            FileViewerInternal selectedDiff = ta.SelectedDiff.GetTestAccessor().FileViewerInternal;
            selectedDiff.SetText(selectedText, openWithDifftool: null);
            selectedDiff.GetTestAccessor().TextEditor.ActiveTextAreaControl.SelectionManager.SetSelection(
                new TextLocation(0, 0), new TextLocation(selectedText.Length, 0));
            if (focusSelectedDiff)
            {
                selectedDiff.Focus();
            }

            ta.Message.Text = message;
            ta.Message.SelectionStart = selectionStart;
            ta.Message.SelectionLength = selectionLength;
            ta.ExecuteCommand(FormCommit.Command.AddSelectionToCommitMessage).Should().Be(expectedResult);
            ta.Message.Text.Should().Be(expectedMessage);
            ta.Message.SelectionStart.Should().Be(expectedSelectionStart);
            ta.Message.SelectionLength.Should().Be(expectedResult ? 0 : selectionLength);
        });
    }

    [Test]
    public void ShouldNotUndoRenameFileWhenResettingStagedLines()
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            FileViewer.TestAccessor selectedDiff = ta.SelectedDiff.GetTestAccessor();
            FileViewerInternal? selectedDiffInternal = selectedDiff.FileViewerInternal;

            // Commit a file, rename it and introduce a slight content change
            string contents = "this\nhas\nmany\nlines\nthis\nhas\nmany\nlines\nthis\nhas\nmany\nlines?\n";
            _referenceRepository.CreateCommit("commit", contents, "original.txt");
            _referenceRepository.DeleteRepoFile("original.txt");
            contents = contents.Replace("?", "!");
            _referenceRepository.CreateRepoFile("original2.txt", contents);

            ta.RescanChanges();
            AsyncTestHelper.JoinPendingOperations();

            ta.UnstagedList.SelectedItems = ta.UnstagedList.AllItems;
            ta.UnstagedList.Focus();
            ta.ExecuteCommand(RevisionDiffControl.Command.StageSelectedFile);

            ta.StagedList.SelectedGitItem = ta.StagedList.AllItems.Single(i => i.Item.Name.Contains("original2.txt")).Item;

            selectedDiffInternal.Focus();
            AsyncTestHelper.JoinPendingOperations();

            selectedDiffInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.SelectionManager.SetSelection(
                new TextLocation(2, 11), new TextLocation(5, 12));

            int textLengthBeforeReset = selectedDiffInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.Document.TextLength;

            selectedDiff.ResetSelectedLinesConfirmationDialog.Created += (s, e) =>
            {
                // Auto-press `Yes`
                selectedDiff.ResetSelectedLinesConfirmationDialog.Buttons[0].PerformClick();
            };
            selectedDiff.ExecuteCommand(FileViewer.Command.ResetLines);

            ta.RescanChanges();
            AsyncTestHelper.JoinPendingOperations();

            int textLengthAfterReset = selectedDiffInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl.Document.TextLength;

            textLengthBeforeReset.Should().BeGreaterThan(0);
            textLengthAfterReset.Should().BeGreaterThan(0);
            textLengthAfterReset.Should().BeLessThan(textLengthBeforeReset);
            FileStatusItem? stagedAndRenamed = ta.StagedList.AllItems.FirstOrDefault(i => i.Item.Name.Contains("original2.txt"));
            stagedAndRenamed.Should().NotBeNull();
            stagedAndRenamed!.Item.IsRenamed.Should().BeTrue();
        });
    }

    [Test]
    public void StageHunk_should_stage_hunk_at_caret_when_selection_spans_hunks()
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            FileViewer.TestAccessor selectedDiff = ta.SelectedDiff.GetTestAccessor();
            FileViewerInternal selectedDiffInternal = selectedDiff.FileViewerInternal;

            // Two changes far enough apart to be in separate hunks
            string contents = string.Concat(Enumerable.Range(1, 20).Select(i => $"line{i}\n"));
            _referenceRepository.CreateCommit("commit", contents, "hunks.txt");
            _referenceRepository.CreateRepoFile("hunks.txt", contents.Replace(_line2ChangeMessage, _firstChangeMessage + "\n").Replace(_line18nMessage, _secondChangeMessage + "\n"));

            ta.RescanChanges();
            AsyncTestHelper.JoinPendingOperations();

            ta.UnstagedList.SelectedGitItem = ta.UnstagedList.AllItems.Single(i => i.Item.Name == "hunks.txt").Item;
            selectedDiffInternal.Focus();
            AsyncTestHelper.JoinPendingOperations();

            TextAreaControl textArea = selectedDiffInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl;
            int firstChangeLine = LineOf("+" + _firstChangeMessage);
            int secondChangeLine = LineOf("+" + _secondChangeMessage);
            firstChangeLine.Should().BeLessThan(secondChangeLine);

            // Select from the first hunk down into the second hunk, so the caret ends up in the second hunk
            textArea.Caret.Position = new TextLocation(1, secondChangeLine);
            textArea.SelectionManager.SetSelection(new TextLocation(1, firstChangeLine), new TextLocation(1, secondChangeLine));

            selectedDiff.ExecuteCommand(FileViewer.Command.StageHunk).Should().BeTrue();
            AsyncTestHelper.JoinPendingOperations();

            string stagedDiff = _referenceRepository.Module.GitExecutable.GetOutput("diff --cached -- hunks.txt");
            stagedDiff.Should().Contain("+" + _secondChangeMessage);
            stagedDiff.Should().NotContain("+" + _firstChangeMessage);

            int LineOf(string text)
            {
                int offset = textArea.Document.TextContent.IndexOf(text, StringComparison.Ordinal);
                offset.Should().BeGreaterThanOrEqualTo(0);
                return textArea.Document.GetLineNumberForOffset(offset);
            }
        });
    }

    [Test]
    public void UnstageHunk_should_unstage_only_the_hunk_at_caret()
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            FileViewer.TestAccessor selectedDiff = ta.SelectedDiff.GetTestAccessor();
            FileViewerInternal selectedDiffInternal = selectedDiff.FileViewerInternal;

            // Two staged changes far enough apart to be in separate hunks
            string contents = string.Concat(Enumerable.Range(1, 20).Select(i => $"line{i}\n"));
            _referenceRepository.CreateCommit("commit", contents, "unstage.txt");
            _referenceRepository.CreateRepoFile("unstage.txt", contents.Replace(_line2ChangeMessage, _firstChangeMessage + "\n").Replace(_line18nMessage, _secondChangeMessage + "\n"));
            _referenceRepository.Module.GitExecutable.GetOutput("add -- unstage.txt");

            ta.RescanChanges();
            AsyncTestHelper.JoinPendingOperations();

            ta.StagedList.SelectedGitItem = ta.StagedList.AllItems.Single(i => i.Item.Name == "unstage.txt").Item;
            selectedDiffInternal.Focus();
            AsyncTestHelper.JoinPendingOperations();

            // Caret in the first hunk, nothing selected
            TextAreaControl textArea = selectedDiffInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl;
            int offset = textArea.Document.TextContent.IndexOf("+" + _firstChangeMessage, StringComparison.Ordinal);
            offset.Should().BeGreaterThanOrEqualTo(0);
            textArea.SelectionManager.ClearSelection();
            textArea.Caret.Position = new TextLocation(1, textArea.Document.GetLineNumberForOffset(offset));

            selectedDiff.ExecuteCommand(FileViewer.Command.UnstageHunk).Should().BeTrue();
            AsyncTestHelper.JoinPendingOperations();

            string stagedDiff = _referenceRepository.Module.GitExecutable.GetOutput("diff --cached -- unstage.txt");
            stagedDiff.Should().Contain("+" + _secondChangeMessage);
            stagedDiff.Should().NotContain("+" + _firstChangeMessage);

            string unstagedDiff = _referenceRepository.Module.GitExecutable.GetOutput("diff -- unstage.txt");
            unstagedDiff.Should().Contain("+" + _firstChangeMessage);
            unstagedDiff.Should().NotContain("+" + _secondChangeMessage);
        });
    }

    [Test]
    public void StageHunk_should_apply_only_the_hunk_at_caret_from_a_commit()
    {
        RunFormTest(async form =>
        {
            // A commit with two changes far enough apart to be in separate hunks, then go back to its parent
            string contents = string.Concat(Enumerable.Range(1, 20).Select(i => $"line{i}\n"));
            _referenceRepository.CreateCommit("base", contents, _commitTxtMessage);
            string commitId = _referenceRepository.CreateCommit("changes", contents.Replace(_line2ChangeMessage, _firstChangeMessage + "\n").Replace(_line18nMessage, _secondChangeMessage + "\n"), _commitTxtMessage);
            _referenceRepository.Module.GitExecutable.GetOutput("reset --hard HEAD~1");

            FileViewer.TestAccessor diff = await ViewCommitDiffWithCaretAtAsync(form, commitId, _commitTxtMessage, "+" + _secondChangeMessage);

            diff.ExecuteCommand(FileViewer.Command.StageHunk).Should().BeTrue();
            AsyncTestHelper.JoinPendingOperations();

            string stagedDiff = _referenceRepository.Module.GitExecutable.GetOutput("diff --cached -- commit.txt");
            stagedDiff.Should().Contain("+" + _secondChangeMessage);
            stagedDiff.Should().NotContain(_firstChangeMessage);

            string fileContents = File.ReadAllText(Path.Combine(_referenceRepository.Module.WorkingDir, _commitTxtMessage)).ReplaceLineEndings("\n");
            fileContents.Should().Contain(_secondChangeMessage).And.Contain(_line2ChangeMessage).And.NotContain(_firstChangeMessage);
        });
    }

    [Test]
    public void ResetHunk_should_reset_only_the_hunk_at_caret_in_unstaged_changes()
    {
        RunFormTest(form =>
        {
            FormCommit.TestAccessor ta = form.GetTestAccessor();

            FileViewer.TestAccessor selectedDiff = ta.SelectedDiff.GetTestAccessor();
            FileViewerInternal selectedDiffInternal = selectedDiff.FileViewerInternal;

            string contents = string.Concat(Enumerable.Range(1, 20).Select(i => $"line{i}\n"));
            _referenceRepository.CreateCommit("base", contents, _resetTxtMessage);
            _referenceRepository.CreateRepoFile(_resetTxtMessage, contents.Replace(_line2ChangeMessage, _firstChangeMessage + "\n").Replace(_line18nMessage, _secondChangeMessage + "\n"));

            ta.RescanChanges();
            AsyncTestHelper.JoinPendingOperations();

            ta.UnstagedList.SelectedGitItem = ta.UnstagedList.AllItems.Single(i => i.Item.Name == _resetTxtMessage).Item;
            selectedDiffInternal.Focus();
            AsyncTestHelper.JoinPendingOperations();

            // Caret in the first hunk, nothing selected
            TextAreaControl textArea = selectedDiffInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl;
            int offset = textArea.Document.TextContent.IndexOf("+" + _firstChangeMessage, StringComparison.Ordinal);
            offset.Should().BeGreaterThanOrEqualTo(0);
            textArea.SelectionManager.ClearSelection();
            textArea.Caret.Position = new TextLocation(1, textArea.Document.GetLineNumberForOffset(offset));

            // Resetting uncommitted changes asks for confirmation: answer Yes
            selectedDiff.ResetSelectedLinesConfirmationDialog.Created += (s, e) =>
            {
                selectedDiff.ResetSelectedLinesConfirmationDialog.Buttons[0].PerformClick();
            };
            selectedDiff.ExecuteCommand(FileViewer.Command.ResetHunk).Should().BeTrue();
            AsyncTestHelper.JoinPendingOperations();

            string fileContents = File.ReadAllText(Path.Combine(_referenceRepository.Module.WorkingDir, _resetTxtMessage)).ReplaceLineEndings("\n");
            fileContents.Should().Contain(_line2ChangeMessage).And.Contain(_secondChangeMessage).And.NotContain(_firstChangeMessage);
            _referenceRepository.Module.GitExecutable.GetOutput("diff --cached -- reset.txt").Should().BeEmpty();
        });
    }

    [Test]
    public void Line_and_hunk_commands_should_do_nothing_in_a_combined_diff()
    {
        RunFormTest(async form =>
        {
            // The file exists, so only the combined diff view mode can disable line patching
            string commitId = _referenceRepository.CreateCommit("base", "a\nb\nc\n", "merged.txt");
            GitRevision revision = _referenceRepository.Module.GetRevision(ObjectId.Parse(commitId));
            FileStatusItem item = new(new GitRevision(ObjectId.CombinedDiffId), revision, new GitItemStatus("merged.txt"));
            const string combinedDiff = "diff --cc merged.txt\nindex 1111111,2222222..3333333\n--- a/merged.txt\n+++ b/merged.txt\n@@@ -1,3 -1,3 +1,3 @@@\n  a\n- b\n +B\n++c\n";

            FileViewer fileViewer = form.GetTestAccessor().SelectedDiff;
            await fileViewer.ViewCombinedDiffAsync(item, combinedDiff, line: null, openWithDifftool: null);
            AsyncTestHelper.JoinPendingOperations();

            fileViewer.SupportLinePatching.Should().BeFalse();
            FileViewer.TestAccessor accessor = fileViewer.GetTestAccessor();
            accessor.ExecuteCommand(FileViewer.Command.StageHunk).Should().BeFalse();
            accessor.ExecuteCommand(FileViewer.Command.ResetHunk).Should().BeFalse();
            accessor.ExecuteCommand(FileViewer.Command.StageLines).Should().BeFalse();
            accessor.ExecuteCommand(FileViewer.Command.ResetLines).Should().BeFalse();
        });
    }

    [Test]
    public void ResetHunk_should_revert_only_the_hunk_at_caret_from_a_commit()
    {
        RunFormTest(async form =>
        {
            string contents = string.Concat(Enumerable.Range(1, 20).Select(i => $"line{i}\n"));
            _referenceRepository.CreateCommit("base", contents, _commitTxtMessage);
            string commitId = _referenceRepository.CreateCommit("changes", contents.Replace(_line2ChangeMessage, _firstChangeMessage + "\n").Replace(_line18nMessage, _secondChangeMessage + "\n"), _commitTxtMessage);

            FileViewer.TestAccessor diff = await ViewCommitDiffWithCaretAtAsync(form, commitId, _commitTxtMessage, "+" + _secondChangeMessage);

            diff.ExecuteCommand(FileViewer.Command.ResetHunk).Should().BeTrue();
            AsyncTestHelper.JoinPendingOperations();

            string stagedDiff = _referenceRepository.Module.GitExecutable.GetOutput("diff --cached -- commit.txt");
            stagedDiff.Should().Contain("-" + _secondChangeMessage).And.Contain("+line18");
            stagedDiff.Should().NotContain(_firstChangeMessage);

            string fileContents = File.ReadAllText(Path.Combine(_referenceRepository.Module.WorkingDir, _commitTxtMessage)).ReplaceLineEndings("\n");
            fileContents.Should().Contain(_firstChangeMessage).And.Contain(_line18nMessage).And.NotContain(_secondChangeMessage);
        });
    }

    /// <summary>
    /// Shows the diff of <paramref name="fileName"/> in <paramref name="commitId"/> in the commit form's diff viewer,
    /// with the caret (and no selection) on the line starting with <paramref name="caretLine"/>.
    /// </summary>
    private async Task<FileViewer.TestAccessor> ViewCommitDiffWithCaretAtAsync(FormCommit form, string commitId, string fileName, string caretLine)
    {
        FileViewer fileViewer = form.GetTestAccessor().SelectedDiff;
        GitModule module = _referenceRepository.Module;
        GitRevision revision = module.GetRevision(ObjectId.Parse(commitId));
        GitRevision parent = module.GetRevision(revision.FirstParentId);
        GitItemStatus item = module.GetDiffFilesWithSubmodulesStatus(parent.ObjectId, revision.ObjectId, parent.ObjectId, excludeSkipWorktreeFiles: false, UntrackedFilesMode.No, CancellationToken.None)
            .Single(i => i.Name == fileName);

        await fileViewer.ViewChangesAsync(new FileStatusItem(parent, revision, item), CancellationToken.None);
        AsyncTestHelper.JoinPendingOperations();

        FileViewer.TestAccessor accessor = fileViewer.GetTestAccessor();
        TextAreaControl textArea = accessor.FileViewerInternal.GetTestAccessor().TextEditor.ActiveTextAreaControl;
        int offset = textArea.Document.TextContent.IndexOf(caretLine, StringComparison.Ordinal);
        offset.Should().BeGreaterThanOrEqualTo(0);
        textArea.SelectionManager.ClearSelection();
        textArea.Caret.Position = new TextLocation(1, textArea.Document.GetLineNumberForOffset(offset));
        return accessor;
    }

    private void RunGeometryMemoryTest(Func<FormCommit, Rectangle> boundsAccessor, Action<Rectangle, Rectangle> testDriver)
    {
        Rectangle bounds1 = Rectangle.Empty;
        Rectangle bounds2 = Rectangle.Empty;
        RunFormTest(form => bounds1 = boundsAccessor(form));
        RunFormTest(form => bounds2 = boundsAccessor(form));
        testDriver(bounds1, bounds2);
    }

    private void RunFormTest(Action<FormCommit> testDriver, CommitKind commitKind = CommitKind.Normal)
    {
        RunFormTest(
            form =>
            {
                testDriver(form);
                return Task.CompletedTask;
            },
            commitKind);
    }

    private void RunFormTest(Func<FormCommit, Task> testDriverAsync, CommitKind commitKind = CommitKind.Normal)
    {
        UITest.RunForm(
            showForm: () =>
            {
                (commitKind switch
                {
                    CommitKind.Normal => _commands.StartCommitDialog(owner: null),
                    CommitKind.Squash => _commands.StartSquashCommitDialog(owner: null, _referenceRepository.Module.GetRevision()),
                    CommitKind.Fixup => _commands.StartFixupCommitDialog(owner: null, _referenceRepository.Module.GetRevision()),
                    CommitKind.Amend => _commands.StartAmendCommitDialog(owner: null, _referenceRepository.Module.GetRevision()),
                    _ => throw new ArgumentException($"Unsupported commit kind: {commitKind}", nameof(commitKind))
                }).Should().BeTrue();

                // Await updated FileViewer
                AsyncTestHelper.JoinPendingOperations();
            },
            testDriverAsync);
    }
}

public class CommitMessageTestData
{
    internal const string SelectedText = "selection";
    private const string SelectedTextWithNewLine = SelectedText + "\n";

    public static IEnumerable TestCases
    {
        get
        {
            yield return new TestCaseData("", 0, 0, SelectedTextWithNewLine, 0 + SelectedTextWithNewLine.Length);
            yield return new TestCaseData("msg", 0, 0, SelectedTextWithNewLine + "msg", 0 + SelectedTextWithNewLine.Length);
            yield return new TestCaseData("msg", 1, 0, "m" + SelectedTextWithNewLine + "sg", 1 + SelectedTextWithNewLine.Length);
            yield return new TestCaseData("msg", 2, 0, "ms" + SelectedTextWithNewLine + "g", 2 + SelectedTextWithNewLine.Length);
            yield return new TestCaseData("msg", 3, 0, "msg" + SelectedTextWithNewLine, 3 + SelectedTextWithNewLine.Length);
            yield return new TestCaseData("msg", 0, 1, "" + SelectedText + "sg", 0 + SelectedText.Length);
            yield return new TestCaseData("msg", 1, 1, "m" + SelectedText + "g", 1 + SelectedText.Length);
            yield return new TestCaseData("msg", 2, 1, "ms" + SelectedText, 2 + SelectedText.Length);
        }
    }
}
