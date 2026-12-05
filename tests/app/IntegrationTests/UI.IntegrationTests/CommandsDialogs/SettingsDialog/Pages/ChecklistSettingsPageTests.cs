using System.ComponentModel.Design;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitExtensions.UITests;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace UITests.CommandsDialogs.SettingsDialog.Pages;

[Apartment(ApartmentState.STA)]
public class ChecklistSettingsPageTests
{
    [Test]
    public void CheckGitCmdValid_should_display_the_native_git_version_at_startup_without_a_repository()
    {
        using ServiceContainer services = GlobalServiceContainer.CreateDefaultMockServiceContainer();
        GitUICommands commands = new(services, new GitModule(services.GetRequiredService<IGitExecutorProvider>(), ""));
        using CommonLogic commonLogic = new(commands.Module);
        SettingsPageHostMock host = new(new CheckSettingsLogic(commonLogic));
        using ChecklistSettingsPage page = SettingsPageBase.Create<ChecklistSettingsPage>(host, commands);
        ChecklistSettingsPage.TestAccessor accessor = page.GetTestAccessor();

        accessor.CheckGitCmdValid();

        accessor.GitVersionText.Should().Contain($"{GitVersion.Current}").And.NotContain(" / WSL ");
    }
}
