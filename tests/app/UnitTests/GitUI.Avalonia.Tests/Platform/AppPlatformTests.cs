using GitExtensions.Platform;
using GitExtensions.Platform.Host;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class AppPlatformTests
{
    [Test]
    public void PlatformFacts_should_describe_the_running_process()
    {
        bool isFlatpak = OperatingSystem.IsLinux() && File.Exists("/.flatpak-info");

        AppPlatform.IsWindows.Should().Be(OperatingSystem.IsWindows());
        AppPlatform.IsMacOS.Should().Be(OperatingSystem.IsMacOS());
        AppPlatform.IsLinux.Should().Be(OperatingSystem.IsLinux());
        AppPlatform.IsFlatpak.Should().Be(isFlatpak);
        AppPlatform.Host.Should().BeOfType(isFlatpak ? typeof(FlatpakHostEnvironment) : typeof(DirectHostEnvironment));
    }

    [TestCase(true, typeof(FlatpakHostEnvironment))]
    [TestCase(false, typeof(DirectHostEnvironment))]
    public void Replace_should_pick_the_host_environment_from_the_Flatpak_flag(bool isFlatpak, Type hostType)
    {
        bool originalIsFlatpak = AppPlatform.IsFlatpak;
        IHostEnvironment originalHost = AppPlatform.Host;

        using (AppPlatform.GetTestAccessor().Replace(isFlatpak))
        {
            AppPlatform.IsFlatpak.Should().Be(isFlatpak);
            AppPlatform.Host.Should().BeOfType(hostType);
            AppPlatform.IsLinux.Should().Be(OperatingSystem.IsLinux());
        }

        AppPlatform.IsFlatpak.Should().Be(originalIsFlatpak);
        AppPlatform.Host.Should().BeSameAs(originalHost);
    }

    [Test]
    public void Replace_should_restore_nested_replacements()
    {
        IHostEnvironment original = AppPlatform.Host;
        DirectHostEnvironment host = new();

        using (AppPlatform.GetTestAccessor().Replace(isFlatpak: true, host))
        {
            using (AppPlatform.GetTestAccessor().Replace(isFlatpak: false))
            {
                AppPlatform.IsFlatpak.Should().BeFalse();
            }

            AppPlatform.IsFlatpak.Should().BeTrue();
            AppPlatform.Host.Should().BeSameAs(host);
        }

        AppPlatform.Host.Should().BeSameAs(original);
    }
}
