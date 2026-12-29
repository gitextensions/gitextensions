using CommonTestUtils;
using GitUI;
using GitUI.CommandsDialogs;
using LibGit2Sharp;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public class FormCreateTagTests
{
    [TestCase("alpha,upstream", null, "alpha")]
    [TestCase("alpha,origin", null, "origin")]
    [TestCase("alpha,origin", "alpha", "alpha")]
    [TestCase("alpha,upstream", "missing", "alpha")]
    [TestCase("alpha,origin", "missing", "origin")]
    [TestCase("", null, "")]
    public void FormCreateTag_Load_should_select_an_existing_remote(string remoteNames, string? trackedRemote, string expectedRemote)
    {
        using ReferenceRepository referenceRepository = new();
        using (Repository repository = new(referenceRepository.Module.WorkingDir))
        {
            foreach (string remoteName in remoteNames.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                repository.Network.Remotes.Add(remoteName, "https://example.com/repository.git");
            }

            if (trackedRemote is not null)
            {
                repository.Config.Set($"branch.{repository.Head.FriendlyName}.remote", trackedRemote);
            }
        }

        referenceRepository.Module.InvalidateGitSettings();
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), referenceRepository.Module);

        UITest.RunForm<FormCreateTag>(
            () => commands.StartCreateTagDialog().Should().BeFalse(),
            form =>
            {
                CheckBox pushTag = (CheckBox)form.Controls.Find("pushTag", searchAllChildren: true).Single();
                pushTag.Text.Should().Be($"&Push tag to '{expectedRemote}'");
                pushTag.Enabled.Should().Be(!string.IsNullOrEmpty(expectedRemote));
                return Task.CompletedTask;
            });
    }
}
