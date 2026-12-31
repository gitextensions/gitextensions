using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using GitExtensions.Extensibility.Translations.Xliff;
using NativeToolTip = Avalonia.Controls.ToolTip;

namespace GitUI.Compat.Components;

/// <summary>Preserves the WinForms component-shaped tooltip boundary over Avalonia's attached property.</summary>
/// <remarks>Consumed by directly ported forms whose original Designer owns a <c>ToolTip</c> component.</remarks>
[LocalizableProperties(nameof(ToolTipTitle))]
public sealed class ToolTip
{
    private readonly int _initialDelay;
    private readonly int _autoPopDelay;
    private readonly int _reshowDelay;
    private readonly HashSet<Control>? _targets;
    private Control? _activeTarget;
    private Dictionary<Control, NativeToolTip>? _titledTips;
    private string? _toolTipTitle;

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

    public string? ToolTipTitle
    {
        get => _toolTipTitle;
        set
        {
            _toolTipTitle = value;
            if (_titledTips is not null)
            {
                IDataTemplate? template = string.IsNullOrEmpty(value) ? null : CreateTitledContentTemplate(value);
                foreach (NativeToolTip tip in _titledTips.Values)
                {
                    tip.ContentTemplate = template;
                }
            }
        }
    }

    public void SetToolTip(Control control, object? value)
    {
        if (ToolTipTitle is { Length: > 0 } title && value is string text)
        {
            NativeToolTip tip = new()
            {
                Content = text,
                ContentTemplate = CreateTitledContentTemplate(title),
            };
            (_titledTips ??= [])[control] = tip;
            value = tip;
        }
        else
        {
            _titledTips?.Remove(control);
        }

        NativeToolTip.SetTip(control, value);
        ConfigureTiming(control);
    }

    private static FuncDataTemplate<string> CreateTitledContentTemplate(string title)
        => new((text, _) => new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.Bold },
                new TextBlock { Text = text },
            },
        });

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
