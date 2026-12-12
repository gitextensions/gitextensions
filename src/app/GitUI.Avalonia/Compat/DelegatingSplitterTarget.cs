using Avalonia.Controls;

namespace GitUI.Compat;

internal sealed class DelegatingSplitterTarget(
    Func<double> getDistance,
    Action<double> setDistance,
    Func<double> getSize,
    FixedPanel fixedPanel,
    int panel1MinSize,
    int panel2MinSize,
    int splitterWidth,
    Func<bool>? getPanel1Collapsed,
    Action<bool>? setPanel1Collapsed,
    Func<bool>? getPanel2Collapsed,
    Action<bool>? setPanel2Collapsed,
    Func<FixedPanel>? getFixedPanel,
    Func<double, double>? fromLegacyDistance) : IPersistedSplitter
{
    private double? _collapsedDistance;
    private bool _wasCollapsed;
    private bool IsCollapsed => Panel1Collapsed || Panel2Collapsed;

    public double SplitterSize => getSize();
    public FixedPanel FixedPanel => getFixedPanel?.Invoke() ?? fixedPanel;
    public int Panel1MinSize => panel1MinSize;
    public int Panel2MinSize => panel2MinSize;
    public int SplitterWidth => splitterWidth;
    public float FontSize => GitCommands.AppSettings.Font.Size;
    public double FromLegacyDistance(double distance) => fromLegacyDistance?.Invoke(distance) ?? distance;

    public double SplitterDistance
    {
        get
        {
            if (!IsCollapsed)
            {
                _collapsedDistance = null;
                return getDistance();
            }

            if (_collapsedDistance is null && SplitterSize > 0)
            {
                _collapsedDistance = getDistance();
            }

            return _collapsedDistance ?? getDistance();
        }
        set
        {
            _collapsedDistance = IsCollapsed ? value : null;
            setDistance(value);
        }
    }

    public bool Panel1Collapsed
    {
        get => getPanel1Collapsed?.Invoke() ?? false;
        set => SetCollapsed(panel1: true, value);
    }

    public bool Panel2Collapsed
    {
        get => getPanel2Collapsed?.Invoke() ?? false;
        set => SetCollapsed(panel1: false, value);
    }

    public void ObserveVisibility(IReadOnlyList<Control> controls)
    {
        _wasCollapsed = IsCollapsed;
        foreach (Control control in controls)
        {
            control.PropertyChanged += (_, e) =>
            {
                if (e.Property != Control.IsVisibleProperty)
                {
                    return;
                }

                bool collapsed = IsCollapsed;
                if (collapsed && !_wasCollapsed && SplitterSize > 0)
                {
                    _collapsedDistance = getDistance();
                }
                else if (!collapsed)
                {
                    _collapsedDistance = null;
                }

                _wasCollapsed = collapsed;
            };
        }
    }

    private void SetCollapsed(bool panel1, bool value)
    {
        if (_collapsedDistance is null && SplitterSize > 0 && (IsCollapsed || value))
        {
            _collapsedDistance = getDistance();
        }

        if (panel1)
        {
            setPanel1Collapsed?.Invoke(value);
        }
        else
        {
            setPanel2Collapsed?.Invoke(value);
        }

        if (!IsCollapsed)
        {
            _collapsedDistance = null;
        }

        _wasCollapsed = IsCollapsed;
    }
}
