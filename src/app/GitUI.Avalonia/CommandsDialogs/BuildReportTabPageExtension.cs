using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Layout;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitUIPluginInterfaces;

namespace GitUI.CommandsDialogs;

public class BuildReportTabPageExtension
{
    private readonly TabControl _tabControl;
    private readonly string _caption;
    private readonly Func<IGitModule> _getModule;
    private TabItem? _buildReportTabPage;
    private GitRevision? _selectedGitRevision;
    private string? _url;
    private readonly HyperlinkButton _openReportLink;

    public Control? Control { get; private set; } // for focusing

    public BuildReportTabPageExtension(Func<IGitModule> getModule, TabControl tabControl, string caption)
    {
        _getModule = getModule;
        _tabControl = tabControl;
        _caption = caption;
        _openReportLink = new HyperlinkButton
        {
            Content = TranslatedStrings.OpenReport,
            FontSize = Compat.AvaloniaFontSettings.ToDeviceIndependentPixels(16F), // Font takes points, Avalonia takes DIPs.
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _openReportLink.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_url))
            {
                OsShellUtil.OpenUrlInDefaultBrowser(_url);
            }
        };
    }

    public void FillBuildReport(GitRevision? revision)
    {
        SetSelectedRevision(revision);
        bool buildResultPageEnabled = revision is not null && IsBuildResultPageEnabled();
        bool buildInfoIsAvailable = !string.IsNullOrWhiteSpace(revision?.BuildStatus?.Url);
        if (buildResultPageEnabled && buildInfoIsAvailable)
        {
            if (_buildReportTabPage is null)
            {
                CreateBuildReportTabPage(_tabControl);
            }

            SetTabPageContent(revision!);

            if (!_tabControl.Items.Contains(_buildReportTabPage))
            {
                _tabControl.Items.Add(_buildReportTabPage!);
            }
        }
        else
        {
            // The native tab clears its external link state when removed from the tab control.
            _url = null;
            Control = null;
            if (_buildReportTabPage is not null && _tabControl.Items.Contains(_buildReportTabPage))
            {
                _tabControl.Items.Remove(_buildReportTabPage);
            }
        }
    }

    private void SetTabPageContent(GitRevision revision)
    {
        _url = revision.BuildStatus?.Url;
        Control = _openReportLink;
        _buildReportTabPage!.Content = _openReportLink;
    }

    private void SetSelectedRevision(GitRevision? revision)
    {
        if (ReferenceEquals(_selectedGitRevision, revision))
        {
            return;
        }

        _selectedGitRevision?.PropertyChanged -= RevisionPropertyChanged;
        _selectedGitRevision = revision;
        _selectedGitRevision?.PropertyChanged += RevisionPropertyChanged;
    }

    private void RevisionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _selectedGitRevision) && e.PropertyName == nameof(GitRevision.BuildStatus))
        {
            // Refresh the selected Git revision
            FillBuildReport(_selectedGitRevision);
        }
    }

    // The native tab gets its order from the TabControl items collection.
    private void CreateBuildReportTabPage(TabControl tabControl)
    {
        _buildReportTabPage = new TabItem
        {
            Header = _caption,
            Icon = Properties.Images.Integration,
            TabIndex = tabControl.Items.Count,
            Classes = { "gitextensions-workspace-tab" },
        };
    }

    private bool IsBuildResultPageEnabled()
    {
        return BuildServerSettings.ShowBuildResultPage.ValueOrDefault(GetModule().GetEffectiveSettings());
    }

    private IGitModule GetModule()
        => _getModule() ?? throw new ArgumentException($"Require a valid instance of {nameof(IGitModule)}");

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(BuildReportTabPageExtension extension)
    {
        public TabItem? BuildReportTabPage => extension._buildReportTabPage;
    }
}
