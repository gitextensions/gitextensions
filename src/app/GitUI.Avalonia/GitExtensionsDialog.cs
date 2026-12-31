using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI.Properties;
using ResourceManager;

namespace GitUI;

/// <summary>Base class for a Git Extensions <see cref="Avalonia.Controls.Window"/>.</summary>
/// <remarks>Includes support for font, hotkey, icon, translation, and position restore.</remarks>
public class GitExtensionsDialog : GitModuleForm
{
    // Avalonia windows do not inherit visual trees, so each dialog's .axaml declares the
    // MainPanel/ControlsPanel chrome supplied by the WinForms base Designer.

    private Button? _NO_TRANSLATE_HelpButton;

    /// <summary>For the visual designer and construction tests only, like WinForms.</summary>
    protected GitExtensionsDialog()
    {
    }

    /// <summary>Creates a new <see cref="GitExtensionsForm"/> indicating position restore.</summary>
    /// <param name="enablePositionRestore">Indicates whether the <see cref="Avalonia.Controls.Window"/>'s position
    /// will be restored upon being re-opened.</param>
    protected GitExtensionsDialog(IGitUICommands? commands, bool enablePositionRestore)
        : base(commands, enablePositionRestore)
    {
    }

    /// <summary>
    /// Gets or sets the anchor pointing to a section in the manual pertaining to this dialog.
    /// </summary>
    /// <remarks>
    /// The URL structure:
    /// https://git-extensions-documentation.readthedocs.io/{ManualSectionSubfolder}.html#{ManualSectionAnchorName}.
    /// </remarks>
    public string? ManualSectionAnchorName { get; set; }

    /// <summary>
    /// Gets or sets the name of a document pertaining to this dialog.
    /// </summary>
    /// <remarks>
    /// The URL structure:
    /// https://git-extensions-documentation.readthedocs.io/{ManualSectionSubfolder}.html#{ManualSectionAnchorName}.
    /// </remarks>
    public string? ManualSectionSubfolder { get; set; }

    /// <summary>
    ///  <para>Gets the minimum height preferred by the form.</para>
    ///  <para>
    ///   <b>NOTE:</b> The derived AXAML supplies the autosized MainPanel and ControlsPanel.
    ///   Avalonia measures both within the available width, in client-area units.
    ///  </para>
    /// </summary>
    public double PreferredMinimumHeight
    {
        get
        {
            Avalonia.Size available = new(double.IsNaN(Width) ? double.PositiveInfinity : Width, double.PositiveInfinity);
            Control? mainPanel = this.FindControl<Control>("MainPanel");
            Control? controlsPanel = this.FindControl<Control>("ControlsPanel");
            mainPanel?.Measure(available);
            controlsPanel?.Measure(available);
            return (mainPanel?.DesiredSize.Height ?? 0) + (controlsPanel?.DesiredSize.Height ?? 0);
        }
    }

    protected override void OnHelpButtonClicked(CancelEventArgs e)
    {
        // If we show the Help button but we have failed to specify where the docs are -> hide the button, and exit
        if (string.IsNullOrWhiteSpace(ManualSectionAnchorName) || string.IsNullOrWhiteSpace(ManualSectionSubfolder))
        {
            HelpButton = false;
            if (_NO_TRANSLATE_HelpButton is not null)
            {
                _NO_TRANSLATE_HelpButton.IsVisible = false;
            }

            e.Cancel = true;
            return;
        }

        base.OnHelpButtonClicked(e);

        string url = UserManual.UserManual.UrlFor(ManualSectionSubfolder, ManualSectionAnchorName);
        OsShellUtil.OpenUrlInDefaultBrowser(url);

        // We've handled the event
        e.Cancel = true;
    }

    // Avalonia's derived view supplies the two WinForms Designer panels before the first load.
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (this.FindControl<Control>("ControlsPanel") is not { } controlsPanel)
        {
            return;
        }

        // Lighten up the control panel
        // The right-aligned Avalonia button stack covers only its buttons. Paint the dock behind its margins as well.
        if (controlsPanel is Panel { Parent: DockPanel dock } && controlsPanel.Classes.Contains("gitextensions-dialog-controls"))
        {
            SetPanelBackground(dock, "GitExtensionsDialogControlsBackgroundBrush");
        }

        SetPanelBackground(controlsPanel, "GitExtensionsDialogControlsBackgroundBrush");
        SetPanelBackground(this.FindControl<Control>("MainPanel"), "GitExtensionsPanelBackgroundBrush");

        // Draw a separator line at the top of the footer panel, similar to what Task Dialog does
        const string dividerBrush = "GitExtensionsDialogFooterDividerBrush";
        if (controlsPanel.Parent is Border { BorderThickness: { Left: 0, Top: > 0, Right: 0, Bottom: 0 } } frame)
        {
            // A native footer frame already draws the divider outside the inset button stack.
            frame[!Border.BorderBrushProperty] = new DynamicResourceExtension(dividerBrush);
            return;
        }

        Border divider = new()
        {
            Height = 1,
            UseLayoutRounding = true,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        divider[!Border.BackgroundProperty] = new DynamicResourceExtension(dividerBrush);
        if (controlsPanel.Parent is DockPanel footerDock &&
            (controlsPanel.Margin != default || controlsPanel.HorizontalAlignment != HorizontalAlignment.Stretch))
        {
            // The native dock paints the full footer. Its button panel can be inset or right-aligned.
            PositionDivider();
            controlsPanel.PropertyChanged += (_, change) =>
            {
                if (change.Property == BoundsProperty || change.Property == MarginProperty)
                {
                    PositionDivider();
                }
            };
            AdornerLayer.SetAdorner(footerDock, divider);

            void PositionDivider()
                => divider.Margin = new Thickness(0, controlsPanel.Bounds.Top - controlsPanel.Margin.Top, 0, 0);
        }
        else
        {
            AdornerLayer.SetAdorner(controlsPanel, divider);
        }
    }

    private static void SetPanelBackground(Control? control, string resourceKey)
    {
        // WinForms FlowLayoutPanel maps to a native decorator enclosing its painted layout panel.
        switch (control)
        {
            case Panel panel:
                panel[!Panel.BackgroundProperty] = new DynamicResourceExtension(resourceKey);
                break;
            case Border border:
                border[!Border.BackgroundProperty] = new DynamicResourceExtension(resourceKey);
                break;
            case Decorator { Child: Panel content }:
                content[!Panel.BackgroundProperty] = new DynamicResourceExtension(resourceKey);
                break;
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!HelpButton || _NO_TRANSLATE_HelpButton is not null || this.FindControl<Control>("ControlsPanel") is not { } footer)
        {
            return;
        }

        Panel? host = footer switch
        {
            Panel panel => panel,
            Decorator { Child: Panel panel } => panel,
            _ => null,
        };
        if (host is null)
        {
            return;
        }

        // Avalonia has no caption Help button, so expose the same action in the footer and through F1.
        string caption = "Help";
        foreach (ITranslation translation in Translator.GetTranslation(AppSettings.CurrentTranslation).Values)
        {
            caption = translation.TranslateItem("GotoUserManualControl", "linkLabelHelp", "Text", () => caption) ?? caption;
        }

        _NO_TRANSLATE_HelpButton = new Button
        {
            Name = "HelpButton",
            Classes = { "gitextensions-toolbar-button", "gitextensions-icon-only" },
            Width = 25,
            Height = 25,
            MinWidth = 0,
            MinHeight = 0,
            Margin = new Thickness(8),
            Padding = default,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Content = new Image { Source = Images.GotoManual, Width = 16, Height = 16 },
        };
        AutomationProperties.SetName(_NO_TRANSLATE_HelpButton, caption);
        ToolTip.SetTip(_NO_TRANSLATE_HelpButton, caption + " (F1)");
        _NO_TRANSLATE_HelpButton.Click += (_, _) => OnHelpButtonClicked(new CancelEventArgs());
        if (host is Grid grid)
        {
            Grid.SetColumnSpan(_NO_TRANSLATE_HelpButton, Math.Max(1, grid.ColumnDefinitions.Count));
        }

        host.Children.Add(_NO_TRANSLATE_HelpButton);
    }
}
