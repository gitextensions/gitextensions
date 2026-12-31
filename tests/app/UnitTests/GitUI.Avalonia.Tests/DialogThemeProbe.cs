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

    internal void Check(Func<IBrush?> read, string lightKey, string? darkKey = null)
    {
        Application application = Application.Current!;
        foreach (ThemeId theme in new[] { ThemeId.DefaultLight, ThemeId.DefaultDark })
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            string key = theme == ThemeId.DefaultLight ? lightKey : darkKey ?? lightKey;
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
            else if (key is "GitExtensionsMergeConflictsBackgroundBrush" or "GitExtensionsMergeConflictsForegroundBrush")
            {
                System.Drawing.Color conflict = System.Drawing.Color.FromArgb(230, 99, 99).AdaptBackColor();
                System.Drawing.Color text = AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.ControlText);
                brush.Color.Should().Be(AvaloniaThemeResources.ToMediaColor(key == "GitExtensionsMergeConflictsBackgroundBrush"
                    ? conflict
                    : text.AdaptForeColor(conflict)));
            }
            else if (key is "GitExtensionsInfoErrorForegroundBrush" or "GitExtensionsControlErrorForegroundBrush")
            {
                System.Drawing.KnownColor role = key == "GitExtensionsInfoErrorForegroundBrush"
                    ? System.Drawing.KnownColor.Info
                    : System.Drawing.KnownColor.Control;
                System.Drawing.Color background = AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, role);
                brush.Color.Should().Be(AvaloniaThemeResources.ToMediaColor(System.Drawing.Color.Red.AdaptForeColor(background)));
            }
        }
    }
}
