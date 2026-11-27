using Avalonia.Controls;
using Avalonia.Threading;
using NativeToolTip = Avalonia.Controls.ToolTip;

namespace GitUI.Compat.Components;

/// <summary>Preserves the WinForms component-shaped tooltip boundary over Avalonia's attached property.</summary>
/// <remarks>Consumed by directly ported forms whose original Designer owns a <c>ToolTip</c> component.</remarks>
public sealed class ToolTip
{
    private readonly int _initialDelay;
    private readonly int _autoPopDelay;
    private readonly int _reshowDelay;
    private readonly HashSet<Control>? _targets;
    private Control? _activeTarget;

    public ToolTip()
    {
    }

    internal ToolTip(int automaticDelay)
        : this(automaticDelay, autoPopDelay: 10 * automaticDelay, reshowDelay: automaticDelay / 5)
    {
    }

    internal ToolTip(int initialDelay, int autoPopDelay, int reshowDelay)
    {
        _initialDelay = initialDelay;
        _autoPopDelay = autoPopDelay;
        _reshowDelay = reshowDelay;
        _targets = [];
    }

    public void SetToolTip(Control control, object? value)
    {
        NativeToolTip.SetTip(control, value);
        ConfigureTiming(control);
    }

    internal void ConfigureTiming(Control control)
    {
        if (_targets?.Add(control) != true)
        {
            return;
        }

        NativeToolTip.SetBetweenShowDelay(control, -1);
        UpdateShowDelays();

        DispatcherTimer autoPopTimer = new() { Interval = TimeSpan.FromMilliseconds(_autoPopDelay) };
        autoPopTimer.Tick += (_, _) =>
        {
            autoPopTimer.Stop();
            NativeToolTip.SetIsOpen(control, false);
        };
        control.PropertyChanged += (_, e) =>
        {
            if (e.Property != NativeToolTip.IsOpenProperty)
            {
                return;
            }

            if (NativeToolTip.GetIsOpen(control))
            {
                autoPopTimer.Start();
                _activeTarget = control;
                UpdateShowDelays();
            }
            else
            {
                autoPopTimer.Stop();
                if (_activeTarget == control)
                {
                    _activeTarget = null;

                    // Avalonia closes the old tip before reading the next delay in the same pointer move.
                    Dispatcher.UIThread.Post(UpdateShowDelays, DispatcherPriority.Background);
                }
            }
        };
        control.DetachedFromVisualTree += (_, _) => autoPopTimer.Stop();
    }

    private void UpdateShowDelays()
    {
        foreach (Control target in _targets!)
        {
            NativeToolTip.SetShowDelay(target, _activeTarget is null || _activeTarget == target ? _initialDelay : _reshowDelay);
        }
    }
}
