using System.ComponentModel.Design;
using CommonTestUtils;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Plugins.GitStatistics;
using GitExtensions.UITests;
using GitUI;
using NSubstitute;

namespace UITests.Plugins;

[Apartment(ApartmentState.STA)]
public sealed class GitStatisticsNavigationTests
{
    [Test]
    public void Execute_should_show_commits_and_tracked_code_from_the_invoking_repository()
    {
        using ReferenceRepository first = new(createCommit: false);
        using ReferenceRepository second = new(createCommit: false);
        first.CreateCommit("first", "class First {}", "First.cs");
        second.CreateCommit("second", "class Second {}\nclass Third {}", "Second.cs");
        second.CreateCommit("another commit", "some text", "README.txt");
        using ServiceContainer services = GlobalServiceContainer.CreateDefaultMockServiceContainer();
        GitUICommands firstCommands = new(services, first.Module);
        IGitUICommands secondCommands = firstCommands.WithGitModule(second.Module);
        IGitPluginSettingsContainer settings = Substitute.For<IGitPluginSettingsContainer>();
        settings.GetSettingsSource().Returns(first.Module.LocalSettings);
        using GitStatisticsPlugin plugin = new() { SettingsContainer = settings };

        CheckStatistics(firstCommands, "1 Commits", "1 Lines of code");
        CheckStatistics(secondCommands, "2 Commits", "2 Lines of code");
        return;

        void CheckStatistics(IGitUICommands commands, string expectedCommits, string expectedLines)
        {
            UITest.RunForm<FormGitStatistics>(() => plugin.Execute(new(ownerForm: null, commands)), form =>
            {
                Control commits = form.Controls.Find("TotalCommits", searchAllChildren: true).Single();
                Control lines = form.Controls.Find("TotalLinesOfCode", searchAllChildren: true).Single();
                UITest.ProcessUntil("statistics for the invoking repository",
                    () => commits.Text == expectedCommits && lines.Text == expectedLines,
                    maxMilliseconds: 10_000);
                commits.Text.Should().Be(expectedCommits);
                lines.Text.Should().Be(expectedLines);
                return Task.CompletedTask;
            });
        }
    }
}
