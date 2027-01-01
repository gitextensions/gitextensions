using GitCommands.Settings;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitUI;
using NSubstitute;

namespace GitUITests.Plugin;

internal sealed class GitPluginSettingsContainerTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void GetValue_should_skip_distributed_user_settings_and_preserve_local_overrides(bool legacy)
    {
        const string description = "Plugin";
        const string command = "Command";
        const string interval = "Interval";
        const string repositoryValue = "repository";
        Guid id = Guid.NewGuid();
        IGitPlugin plugin = Substitute.For<IGitPlugin, IUserProvidedPluginSettings>();
        plugin.Id.Returns(id);
        plugin.Description.Returns(description);
        ((IUserProvidedPluginSettings)plugin).UserProvidedSettings.Returns([new StringSetting(command, string.Empty)]);
        GitPluginSettingsContainer container = new(plugin);
        using GitExtSettingsCache global = new(Path.GetRandomFileName(), autoSave: false);
        using GitExtSettingsCache repository = new(Path.GetRandomFileName(), autoSave: false);
        using GitExtSettingsCache local = new(Path.GetRandomFileName(), autoSave: false);
        DistributedSettings user = new(null, global, SettingLevel.Global);
        DistributedSettings distributed = new(user, repository, SettingLevel.Distributed);
        container.SetSettingsSource(new DistributedSettings(distributed, local, SettingLevel.Effective));

        string prefix = legacy ? description : $"{id}.";
        repository.SetValue(prefix + command, repositoryValue);
        repository.SetValue(prefix + interval, "30");
        container.GetValue(command).Should().BeNull();
        container.GetValue(interval).Should().Be("30");

        global.SetValue(prefix + command, "global");
        if (!legacy)
        {
            local.SetValue(description + command, "legacy local");
        }

        container.GetValue(command).Should().Be("global");
        container.SetValue(command, repositoryValue);
        local.TryGetValue($"{id}.{command}", out string? saved).Should().BeTrue();
        saved.Should().Be(repositoryValue);
        container.GetValue(command).Should().Be(repositoryValue);
    }
}
