using GitExtensions.Platform.Distribution;
using GitExtensions.Platform.Host;
using PlatformLayer = GitExtensions.Platform.Platform;

namespace GitExtensionsTests;

[TestFixture]
public sealed class PlatformTests
{
    [Test]
    public void Profile_should_be_detected_for_the_running_system()
    {
        DistributionProfile profile = PlatformLayer.Profile;

        profile.Os.Should().Be(OperatingSystem.IsWindows() ? OperatingSystemFamily.Windows
            : OperatingSystem.IsMacOS() ? OperatingSystemFamily.MacOS
            : OperatingSystemFamily.Linux);
        profile.GetInconsistency().Should().BeNull();
        PlatformLayer.Host.Bridge.Should().Be(profile.HostBridge);
        PlatformLayer.Profile.Should().BeSameAs(profile);
    }

    [TestCase(DistributionKind.Flatpak, typeof(FlatpakHostEnvironment))]
    [TestCase(DistributionKind.StrictSnap, typeof(DirectHostEnvironment))]
    [TestCase(DistributionKind.MacAppBundle, typeof(DirectHostEnvironment))]
    [TestCase(DistributionKind.WindowsPortable, typeof(DirectHostEnvironment))]
    public void Replace_should_pick_the_host_environment_from_the_profile(DistributionKind kind, Type hostType)
    {
        DistributionProfile original = PlatformLayer.Profile;
        IHostEnvironment originalHost = PlatformLayer.Host;
        DistributionProfile replacement = DistributionDefaults.For(kind);

        using (PlatformLayer.GetTestAccessor().Replace(replacement))
        {
            PlatformLayer.Profile.Should().BeSameAs(replacement);
            PlatformLayer.Host.Should().BeOfType(hostType);
        }

        PlatformLayer.Profile.Should().BeSameAs(original);
        PlatformLayer.Host.Should().BeSameAs(originalHost);
    }

    [Test]
    public void Replace_should_accept_a_host_of_the_test_and_restore_nested_replacements_in_order()
    {
        DistributionProfile original = PlatformLayer.Profile;
        DistributionProfile flatpak = DistributionDefaults.For(DistributionKind.Flatpak);
        DistributionProfile snap = DistributionDefaults.For(DistributionKind.StrictSnap);
        DirectHostEnvironment host = new(OperatingSystemFamily.Linux);

        IDisposable outer = PlatformLayer.GetTestAccessor().Replace(flatpak, host);
        PlatformLayer.Host.Should().BeSameAs(host);
        using (PlatformLayer.GetTestAccessor().Replace(snap))
        {
            PlatformLayer.Profile.Should().BeSameAs(snap);
        }

        PlatformLayer.Profile.Should().BeSameAs(flatpak);
        outer.Dispose();
        outer.Dispose();
        PlatformLayer.Profile.Should().BeSameAs(original);
    }
}
