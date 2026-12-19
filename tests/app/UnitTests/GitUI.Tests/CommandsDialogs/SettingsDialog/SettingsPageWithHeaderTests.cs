using System.ComponentModel.Design;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using NSubstitute;

namespace GitUITests.CommandsDialogs.SettingsDialog;

[Apartment(ApartmentState.STA)]
public class SettingsPageWithHeaderTests
{
    [Test]
    public void ChecklistSettingsPage_should_require_a_module_provider()
    {
        using ServiceContainer services = new();
        Action construct = () =>
        {
            using ChecklistSettingsPage page = new(services);
        };

        construct.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ICurrentGitModuleProvider)}*");
    }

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
        // The translation harness also constructs test controls, without an owning form.
        private LocalPage()
            : this(GitUICommands.EmptyServiceProvider)
        {
        }

        public void SetEffectiveSettings()
        {
        }

        public void SetLocalSettings()
        {
        }
    }
}
