using Avalonia.Media.Immutable;
using MediaColor = Avalonia.Media.Color;

namespace GitUI.Theming;

internal sealed class SystemBrushesCache : IDisposable
{
    // Avalonia uses managed immutable brushes instead of native GDI handles.
    private readonly Dictionary<MediaColor, ImmutableSolidColorBrush> _cache = [];

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _cache.Clear();
    }

    public ImmutableSolidColorBrush GetBrush(MediaColor color)
    {
        if (!_cache.TryGetValue(color, out ImmutableSolidColorBrush? brush))
        {
            brush = new ImmutableSolidColorBrush(color);
            _cache.Add(color, brush);
        }

        return brush;
    }
}
