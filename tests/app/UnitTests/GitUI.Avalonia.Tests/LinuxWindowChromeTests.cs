using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Styling;
using GitExtensions.Platform.Desktop;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using Tmds.DBus.Protocol;
using Size = Avalonia.Size;

namespace GitExtensionsTests;

[TestFixture]
public sealed class LinuxWindowChromeTests
{
    [TestCase("appmenu:close", "", "CloseButton")]
    [TestCase(":minimize,maximize,close", "", "MinimizeButton,MaximizeButton,CloseButton")]
    [TestCase("close,minimize:", "CloseButton,MinimizeButton", "")]
    [TestCase("", "", "MinimizeButton,MaximizeButton,CloseButton")]
    [TestCase(":fullscreen,close", "", "FullScreenButton,CloseButton")]
    public void ParseButtonLayout_should_keep_only_the_buttons_named_on_each_side(
        string layout,
        string expectedLeading,
        string expectedTrailing)
    {
        (WindowDecorationsElementRole[] leading, WindowDecorationsElementRole[] trailing) = LinuxCaptionPanel.ParseButtonLayout(layout);

        string.Join(',', leading).Should().Be(expectedLeading);
        string.Join(',', trailing).Should().Be(expectedTrailing);
    }

    [Test]
    public void Chrome_should_read_the_desktop_layout_and_color_scheme()
    {
        Dictionary<string, Dictionary<string, VariantValue>> desktop = new()
        {
            ["org.gnome.desktop.wm.preferences"] = new() { ["button-layout"] = "close:minimize,maximize" },
            ["org.freedesktop.appearance"] = new() { ["color-scheme"] = 1u },
        };

        LinuxWindowAppearance appearance = LinuxWindowAppearance.Parse(desktop);
        appearance.ButtonLayout.Should().Be("close:minimize,maximize");
        LinuxWindowChrome.GetThemeVariant(appearance.ColorScheme).Should().Be(ThemeVariant.Dark);
        LinuxWindowAppearance defaults = LinuxWindowAppearance.Parse([]);
        defaults.ButtonLayout.Should().BeNull();
        LinuxWindowChrome.GetThemeVariant(defaults.ColorScheme).Should().Be(ThemeVariant.Default);
    }

    [AvaloniaTest]
    public void About_should_use_the_original_caption_flags()
    {
        UserEnvironmentInformation.Initialise(new string('0', 40), isDirty: false);
        using FormAbout about = new();

        about.CanMinimize.Should().BeFalse();
        about.CanMaximize.Should().BeFalse();
        about.CanResize.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Chrome_should_intersect_the_desktop_layout_with_window_capabilities()
    {
        LinuxCaptionPanel layout = new() { ButtonLayout = "close,maximize:minimize,fullscreen" };
        Button close = AddButton(WindowDecorationsElementRole.CloseButton);
        Button minimize = AddButton(WindowDecorationsElementRole.MinimizeButton);
        Button maximize = AddButton(WindowDecorationsElementRole.MaximizeButton);
        Button fullscreen = AddButton(WindowDecorationsElementRole.FullScreenButton);
        Window window = new() { Content = layout, CanMinimize = false, CanMaximize = false };
        try
        {
            window.Show();
            close.Classes.Should().NotContain("linux-caption-suppressed");
            minimize.Classes.Should().Contain("linux-caption-suppressed");
            maximize.Classes.Should().Contain("linux-caption-suppressed");
            fullscreen.Classes.Should().NotContain("linux-caption-suppressed");

            window.CanMinimize = true;
            window.CanMaximize = true;
            minimize.Classes.Should().NotContain("linux-caption-suppressed");
            maximize.Classes.Should().NotContain("linux-caption-suppressed");

            window.CanResize = false;
            minimize.Classes.Should().NotContain("linux-caption-suppressed");
            maximize.Classes.Should().Contain("linux-caption-suppressed");
            fullscreen.Classes.Should().Contain("linux-caption-suppressed");

            layout.ButtonLayout = ":close";
            close.Classes.Should().NotContain("linux-caption-suppressed");
            minimize.Classes.Should().Contain("linux-caption-suppressed");
        }
        finally
        {
            window.Close();
        }

        Button AddButton(WindowDecorationsElementRole role)
        {
            Button button = new();
            WindowDecorationProperties.SetElementRole(button, role);
            layout.Children.Add(button);
            return button;
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void System_dialog_chrome_should_respect_the_close_policy(bool allowClose, bool hideCloseWhenUnavailable)
    {
        LinuxCaptionPanel layout = new();
        Button close = new();
        WindowDecorationProperties.SetElementRole(close, WindowDecorationsElementRole.CloseButton);
        layout.Children.Add(close);
        Window window = new() { Content = layout };
        SystemDialogChrome.Configure(window, allowClose, hideCloseWhenUnavailable);
        try
        {
            window.Show();
            close.Classes.Contains("linux-caption-suppressed").Should().Be(!allowClose && hideCloseWhenUnavailable);
            close.IsEnabled.Should().Be(allowClose || hideCloseWhenUnavailable);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Chrome_should_read_the_last_button_role_after_template_construction()
    {
        LinuxCaptionPanel layout = new();
        Button close = new();
        layout.Children.Add(close);
        WindowDecorationProperties.SetElementRole(close, WindowDecorationsElementRole.CloseButton);

        Window window = new() { Content = layout };
        try
        {
            window.Show();
            close.Classes.Should().NotContain("linux-caption-suppressed");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Chrome_should_place_caption_buttons_without_displacing_the_centered_title()
    {
        LinuxCaptionPanel layout = new() { ButtonLayout = "close,close:maximize,close" };
        Panel title = new();
        Button close = AddButton(WindowDecorationsElementRole.CloseButton);
        Button maximize = AddButton(WindowDecorationsElementRole.MaximizeButton);
        Button minimize = AddButton(WindowDecorationsElementRole.MinimizeButton);
        layout.Children.Insert(0, title);
        minimize.IsVisible = false;
        Size viewport = new(500, 44);
        layout.Measure(viewport);
        layout.Arrange(new Rect(viewport));

        close.Bounds.X.Should().BeLessThan(title.Bounds.X);
        maximize.Bounds.X.Should().BeGreaterThan(title.Bounds.Right);
        title.Bounds.Center.X.Should().Be(250);
        minimize.Classes.Should().Contain("linux-caption-suppressed");
        close.Classes.Should().NotContain("linux-caption-suppressed");

        Button AddButton(WindowDecorationsElementRole role)
        {
            Button button = new() { Width = 28, Height = 28 };
            WindowDecorationProperties.SetElementRole(button, role);
            layout.Children.Add(button);
            return button;
        }
    }
}
