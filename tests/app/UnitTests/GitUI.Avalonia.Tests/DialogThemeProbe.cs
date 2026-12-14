using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using GitCommands;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Theming;

namespace GitExtensionsTests;

// parity-scaffolding: Observe the live brush again after replacing the runtime palette.
internal sealed class DialogThemeProbe : IDisposable
{
    private readonly ThemeVariant? _originalVariant = Application.Current!.RequestedThemeVariant;
    private readonly AppSettingsTestScope _settings = new();

    public void Dispose()
    {
        _settings.Dispose();
        AvaloniaThemeSettings.ApplyAppSettings();
        Application.Current!.RequestedThemeVariant = _originalVariant;
    }

    internal void Check(Func<IBrush?> read, string key)
    {
        Application application = Application.Current!;
        foreach (ThemeId theme in new[] { ThemeId.DefaultLight, ThemeId.DefaultDark })
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            application.TryGetResource(key, application.ActualThemeVariant, out object? expected).Should().BeTrue();
            ISolidColorBrush brush = read().Should().BeAssignableTo<ISolidColorBrush>().Which;
            brush.Should().BeSameAs(expected);
            if (key == "GitExtensionsTransparentBrush")
            {
                brush.Color.A.Should().Be(0);
            }
            else if (key == "GitExtensionsRebaseConflictBackgroundBrush")
            {
                brush.Color.Should().Be(theme == ThemeId.DefaultLight ? Colors.Yellow : Color.FromRgb(136, 136, 0));
            }
            else if (key == "GitExtensionsInfoErrorForegroundBrush")
            {
                System.Drawing.Color info = AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.Info);
                brush.Color.Should().Be(AvaloniaThemeResources.ToMediaColor(System.Drawing.Color.Red.AdaptForeColor(info)));
            }
        }
    }
}
