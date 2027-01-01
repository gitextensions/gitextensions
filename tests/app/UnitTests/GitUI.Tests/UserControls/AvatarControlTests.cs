using GitCommands;
using GitUI;

namespace GitUITests.UserControls;

[Apartment(ApartmentState.STA)]
public sealed class AvatarControlTests
{
    private AvatarControl _control = null!;
    private AvatarFallbackType _originalAvatarFallbackType;
    private AvatarProvider _originalAvatarProvider;

    [SetUp]
    public void SetUp()
    {
        _originalAvatarFallbackType = AppSettings.AvatarFallbackType;
        _originalAvatarProvider = AppSettings.AvatarProvider;
        _control = new AvatarControl();
    }

    [TearDown]
    public void TearDown()
    {
        _control.Dispose();
        AppSettings.AvatarFallbackType.Value = _originalAvatarFallbackType;
        AppSettings.AvatarProvider.Value = _originalAvatarProvider;
    }

    [Test]
    public void avatarProviderToolStripMenuItem_DropDownOpening_should_select_current_provider()
    {
        AppSettings.AvatarProvider.Value = AvatarProvider.Custom;

        AvatarControl.TestAccessor accessor = _control.GetTestAccessor();
        accessor.OpenAvatarProviderMenu();

        accessor.AvatarProviderMenuItems.Cast<ToolStripMenuItem>()
            .Single(item => item.Checked).Tag.Should().Be(AvatarProvider.Custom);
    }

    [Test]
    public void OnDefaultImageDropDownOpening_should_select_current_fallback_style()
    {
        AppSettings.AvatarFallbackType.Value = AvatarFallbackType.Wavatar;

        AvatarControl.TestAccessor accessor = _control.GetTestAccessor();
        accessor.OpenAvatarFallbackMenu();

        accessor.AvatarFallbackMenuItems.Cast<ToolStripMenuItem>()
            .Single(item => item.Checked).Tag.Should().Be(AvatarFallbackType.Wavatar);
    }
}
