using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Theming;
using GitUIPluginInterfaces;
using Color = System.Drawing.Color;
using MediaColor = Avalonia.Media.Color;

namespace GitUI.UserControls.RevisionGrid.Columns;

internal sealed class BuildStatusColumnProvider : ColumnProvider
{
    private const int IconColumnWidth = 16;
    private const int TextColumnWidth = 150;
    private readonly Action<GitRevision> _openBuildReport;
    private readonly Func<IGitModule?> _module;

    // Increase contrast to selected rows (adapted to theme at use)
    private readonly Color _lightBlue = Color.FromArgb(130, 180, 240);

    public BuildStatusColumnProvider(Action<GitRevision> openBuildReport, Func<IGitModule?> module)
        : base("Build Status", new GridLength(150), minimumWidth: 16, resizable: true)
    {
        _openBuildReport = openBuildReport;
        _module = module;
    }

    public override void ApplySettings()
    {
        bool showIcon = AppSettings.ShowBuildStatusIconColumn;
        bool showText = AppSettings.ShowBuildStatusTextColumn;

        // Avalonia applies column settings as soon as Browse attaches commands, including its repository-less Dashboard.
        IGitModule? module = _module();
        bool columnVisible = module?.IsValidGitWorkingDir() == true
                             && module.GetEffectiveSettings() is { } effectiveSettings
                             && BuildServerSettings.IntegrationEnabled.ValueOrDefault(effectiveSettings)
                             && (showIcon || showText);

        Column.IsVisible = columnVisible;
        if (!columnVisible)
        {
            return;
        }

        Column.Resizable = showText;
        if (showIcon && !showText)
        {
            Column.Width = new GridLength(IconColumnWidth);
        }
        else if (showText && Math.Abs(Column.Width.Value - IconColumnWidth) < 0.001d)
        {
            Column.Width = new GridLength(TextColumnWidth);
        }
    }

    public override Control CreateCell()
    {
        BuildStatusTextBlock textBlock = new(this)
        {
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        textBlock.Classes.Add("revision-build-status-cell");
        textBlock.Tapped += (_, _) =>
        {
            if (textBlock.DataContext is GitRevision { BuildStatus.Url: not null } revision)
            {
                _openBuildReport(revision);
            }
        };
        return textBlock;
    }

    public override void OnCellPainting(Control control, GitRevision revision)
    {
        BuildStatusTextBlock textBlock = (BuildStatusTextBlock)control;
        BuildInfo? buildStatus = revision.BuildStatus;
        string description = textBlock.Text ?? string.Empty;
        textBlock.Text = buildStatus is null
            ? string.Empty
            : (AppSettings.ShowBuildStatusIconColumn ? buildStatus.StatusSymbol : string.Empty)
                + (AppSettings.ShowBuildStatusTextColumn ? description : string.Empty);

        // Clearing the local Avalonia brush preserves the source's inherited row foreground.
        textBlock.ClearValue(TextBlock.ForegroundProperty);
        if (buildStatus is null)
        {
            return;
        }

        IBrush? foreColor = textBlock.Foreground;
        IBrush? brush = GetColor(foreColor);
        if (!ReferenceEquals(brush, foreColor))
        {
            textBlock.Foreground = brush;
        }

        return;

        IBrush? GetColor(IBrush? foreColor)
        {
            bool isSelected = textBlock.FindAncestorOfType<ListBoxItem>()?.IsSelected == true;

            Color customColor;
            switch (buildStatus.Status)
            {
                case BuildStatus.Unknown:
                    return foreColor;

                case BuildStatus.Success:
                    customColor = isSelected ? Color.LightGreen : Color.DarkGreen;
                    break;
                case BuildStatus.Failure:
                    customColor = isSelected ? Color.Red : Color.DarkRed;
                    break;
                case BuildStatus.InProgress:
                    customColor = isSelected ? _lightBlue : Color.Blue;
                    break;
                case BuildStatus.Unstable:
                    customColor = Color.OrangeRed;
                    break;
                case BuildStatus.Stopped:
                default:
                    customColor = isSelected ? Color.LightGray : Color.Gray;
                    break;
            }

            Color resolved = customColor.AdaptForeColor(GetResolvedBackColor());
            MediaColor color = AvaloniaThemeResources.ToMediaColor(resolved);
            return new SolidColorBrush(color);
        }

        Color GetResolvedBackColor()
            => AvaloniaThemeResources.ResolveAppColor(ThemeModule.Settings, AppColor.PanelBackground);
    }

    public override void OnCellFormatting(Control control, GitRevision revision)
    {
        BuildStatusTextBlock textBlock = (BuildStatusTextBlock)control;
        BuildInfo? buildStatus = revision.BuildStatus;
        textBlock.Text = !string.IsNullOrEmpty(buildStatus?.Description)
            ? buildStatus.Description
            : string.Empty;
        textBlock.Cursor = string.IsNullOrWhiteSpace(buildStatus?.Url) ? Cursor.Default : new Cursor(StandardCursorType.Hand);
    }

    public override bool TryGetToolTip(double? x, GitRevision revision, [NotNullWhen(returnValue: true)] out string? toolTip)
    {
        toolTip = revision.BuildStatus?.Tooltip ?? revision.BuildStatus?.Description;
        return toolTip is not null;
    }

    // Avalonia retains text cells, so row/theme changes replay the provider's formatting and painting.
    internal sealed class BuildStatusTextBlock : WinFormsSingleLineTextBlock
    {
        private readonly BuildStatusColumnProvider _provider;
        private ListBoxItem? _row;

        public BuildStatusTextBlock(BuildStatusColumnProvider provider)
        {
            _provider = provider;
            ActualThemeVariantChanged += (_, _) => UpdateForeground();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _row = this.FindAncestorOfType<ListBoxItem>();
            if (_row is not null)
            {
                _row.PropertyChanged += RowPropertyChanged;
            }

            UpdateForeground();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_row is not null)
            {
                _row.PropertyChanged -= RowPropertyChanged;
                _row = null;
            }

            base.OnDetachedFromVisualTree(e);
        }

        private void RowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == ListBoxItem.IsSelectedProperty)
            {
                UpdateForeground();
            }
        }

        private void UpdateForeground()
        {
            if (DataContext is GitRevision revision)
            {
                _provider.UpdateCell(this, revision);
            }
            else
            {
                ClearValue(ForegroundProperty);
            }
        }
    }
}
