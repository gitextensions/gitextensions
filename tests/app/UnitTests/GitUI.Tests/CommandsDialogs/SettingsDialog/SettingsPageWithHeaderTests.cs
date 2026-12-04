using System.ComponentModel.Design;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs.SettingsDialog;
using NSubstitute;

namespace GitUITests.CommandsDialogs.SettingsDialog;

[Apartment(ApartmentState.STA)]
public class SettingsPageWithHeaderTests
{
    [TestCase(true)]
    [TestCase(false)]
    [TestCase(null)]
    public void GuiControl_should_offer_repository_settings_only_for_a_valid_module(bool? isValidRepository)
    {
        using ServiceContainer services = new();
        if (isValidRepository is bool valid)
        {
            IGitModule module = Substitute.For<IGitModule>();
            module.IsValidGitWorkingDir().Returns(valid);
            services.AddService<ICurrentGitModuleProvider>(new PinnedGitModuleProvider(module));
        }

        using LocalPage page = new(services);
        using Control header = page.GuiControl;

        header.Controls.Find("LocalRB", searchAllChildren: true).Single().Visible.Should().Be(isValidRepository is true);
    }

    private sealed class LocalPage(IServiceProvider serviceProvider) : SettingsPageWithHeader(serviceProvider), ILocalSettingsPage
    {
        public void SetEffectiveSettings()
        {
        }

        public void SetLocalSettings()
        {
        }
    }
}
