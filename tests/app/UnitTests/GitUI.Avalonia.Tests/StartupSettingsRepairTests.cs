using System.Diagnostics;
using GitExtensions.Compat;
using GitExtensions.Shims.WinForms;
using GitUI.CommandsDialogs;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class StartupSettingsRepairTests
{
    [Test]
    public void Detect_should_leave_valid_and_missing_settings_to_normal_startup()
    {
        using TemporaryProfile profile = new();
        StartupSettingsRepair.Detect(profile.SettingsFile, isPortable: false).Should().BeNull();
        File.WriteAllText(profile.SettingsFile, "<?xml version=\"1.0\"?><dictionary />");
        StartupSettingsRepair.Detect(profile.SettingsFile, isPortable: false).Should().BeNull();
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Installed_repair_should_confirm_directory_deletion_and_offer_restart(bool delete, bool restart)
    {
        using TemporaryProfile profile = new();
        File.WriteAllText(profile.SettingsFile, "<dictionary>");
        string nestedFile = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.SettingsDirectory, "nested")).FullName, "settings");
        File.WriteAllText(nestedFile, "settings");
        string sibling = Path.Combine(profile.Root, "other settings");
        File.WriteAllText(sibling, "unrelated");
        StartupSettingsRepair repair = StartupSettingsRepair.Detect(profile.SettingsFile, isPortable: false).Should().BeOfType<StartupSettingsRepair>().Subject;
        IMessageBoxHost messages = Substitute.For<IMessageBoxHost>();
        messages.Show(null, Arg.Is<string>(text => text.Contains(profile.SettingsDirectory)), Arg.Any<string>(),
            MessageBoxButtons.YesNo, MessageBoxIcon.Error, MessageBoxDefaultButton.Button2)
            .Returns(delete ? DialogResult.Yes : DialogResult.No);
        messages.Show(null, Arg.Any<string>(), Arg.Any<string>(), MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1).Returns(restart ? DialogResult.OK : DialogResult.Cancel);
        int launches = 0;

        repair.Show(messages, () => launches++);

        Directory.Exists(profile.SettingsDirectory).Should().Be(!delete);
        File.Exists(nestedFile).Should().Be(!delete);
        File.ReadAllText(sibling).Should().Be("unrelated");
        launches.Should().Be(restart ? 1 : 0);
        messages.Received(delete ? 2 : 1).Show(null, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<MessageBoxButtons>(), Arg.Any<MessageBoxIcon>(), Arg.Any<MessageBoxDefaultButton>());
    }

    [Test]
    public void Installed_repair_should_keep_settings_repaired_during_confirmation()
    {
        using TemporaryProfile profile = new();
        File.WriteAllText(profile.SettingsFile, "<dictionary>");
        StartupSettingsRepair repair = StartupSettingsRepair.Detect(profile.SettingsFile, isPortable: false).Should().BeOfType<StartupSettingsRepair>().Subject;
        IMessageBoxHost messages = Substitute.For<IMessageBoxHost>();
        messages.Show(null, Arg.Any<string>(), Arg.Any<string>(), MessageBoxButtons.YesNo, MessageBoxIcon.Error,
            MessageBoxDefaultButton.Button2).Returns(_ =>
        {
            File.WriteAllText(profile.SettingsFile, "<dictionary />");
            return DialogResult.Yes;
        });

        repair.Show(messages, () => Assert.Fail("A changed settings file must not trigger a restart."));

        File.ReadAllText(profile.SettingsFile).Should().Be("<dictionary />");
        messages.Received(1).Show(null, Arg.Is<string>(text => text.Contains("settings file changed")), Arg.Any<string>(),
            MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1);
    }

    [Test]
    public void Portable_repair_should_show_the_file_and_leave_the_installation_intact()
    {
        using TemporaryProfile profile = new();
        File.WriteAllText(profile.SettingsFile, "<dictionary>");
        StartupSettingsRepair repair = StartupSettingsRepair.Detect(profile.SettingsFile, isPortable: true).Should().BeOfType<StartupSettingsRepair>().Subject;
        IMessageBoxHost messages = Substitute.For<IMessageBoxHost>();

        repair.Show(messages, () => Assert.Fail("Portable repair must not trigger a restart."));

        File.ReadAllText(profile.SettingsFile).Should().Be("<dictionary>");
        messages.Received(1).Show(null, Arg.Is<string>(text =>
                text.Contains(profile.SettingsFile) && text.Contains("deleting the configuration file")),
            Arg.Any<string>(), MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1);
        messages.ReceivedCalls().Should().ContainSingle();
    }

    [TestCase("GitExtensions.Avalonia", false)]
    [TestCase("dotnet", true)]
    [TestCase("dotnet.exe", true)]
    public void Restart_should_keep_the_managed_entry_point_and_literal_arguments(string executableName, bool managed)
    {
        string executable = Path.Join(Path.GetTempPath(), executableName);
        string entry = Path.Join(Path.GetTempPath(), "Git Extensions", "GitExtensions.Avalonia.dll");
        string[] args = ["browse", "/repository path/with \"quotes\"/", ""];
        string[] commandLine = [entry, .. args];

        ProcessStartInfo restart = StartupSettingsRepair.CreateRestartStartInfo(executable, commandLine);

        restart.FileName.Should().Be(executable);
        restart.ArgumentList.Should().Equal(managed ? commandLine : args);
        restart.UseShellExecute.Should().BeFalse();
    }

    [Test]
    public void Startup_and_Browse_should_exclude_the_deferred_telemetry_implementation()
    {
        const string telemetryNamespace = "GitUI.Infrastructure.Telemetry.";

        typeof(GitExtensions.Program).Assembly.GetType(telemetryNamespace + "DiagnosticsClient").Should().BeNull();
        typeof(FormBrowse).Assembly.GetType(telemetryNamespace + "DiagnosticsClient").Should().BeNull();
        typeof(FormBrowse).Assembly.GetType(telemetryNamespace + "FormBrowseDiagnosticsReporter").Should().BeNull();
    }

    private sealed class TemporaryProfile : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("GitExtensions.SettingsRepair-").FullName;
        public string SettingsDirectory => Path.Combine(Root, "GitExtensions");
        public string SettingsFile => Path.Combine(SettingsDirectory, "GitExtensions.settings");

        public TemporaryProfile()
        {
            Directory.CreateDirectory(SettingsDirectory);
        }

        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
