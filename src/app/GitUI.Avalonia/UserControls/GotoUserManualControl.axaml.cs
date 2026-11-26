using GitCommands;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;

namespace GitUI.UserControls;

public sealed partial class GotoUserManualControl : GitExtensionsControl
{
#pragma warning disable SX1309 // Keep the original Designer component name.
    private readonly ToolTip toolTip1 = new();
#pragma warning restore SX1309

    private readonly TranslationString _gotoUserManualControlTooltip =
        new("Read more about this feature at {0}");

    public GotoUserManualControl()
    {
        InitializeComponent();
        Loaded += GotoUserManualControl_Load;
        linkLabelHelp.Click += linkLabelHelp_LinkClicked;
        InitializeComplete();
    }

    private bool _isLoaded;

    private void GotoUserManualControl_Load(object? sender, EventArgs e)
    {
        _isLoaded = true;
        UpdateTooltip();
    }

    private string _manualSectionAnchorName = string.Empty;

    public string ManualSectionAnchorName
    {
        get => _manualSectionAnchorName;
        set
        {
            _manualSectionAnchorName = value;
            if (_isLoaded)
            {
                UpdateTooltip();
            }
        }
    }

    private string _manualSectionSubfolder = string.Empty;

    public string ManualSectionSubfolder
    {
        get => _manualSectionSubfolder;
        set
        {
            _manualSectionSubfolder = value;
            if (_isLoaded)
            {
                UpdateTooltip();
            }
        }
    }

    private void UpdateTooltip()
    {
        if (string.IsNullOrEmpty(ManualSectionAnchorName) || string.IsNullOrEmpty(ManualSectionSubfolder))
        {
            return;
        }

        string url;
        try
        {
            url = GetUrl();
        }
        catch (InvalidOperationException)
        {
            // The designer and construction tests do not run the application startup that
            // initializes the documentation base URL.
            return;
        }

        string caption = string.Format(_gotoUserManualControlTooltip.Text, url);
        toolTip1.SetToolTip(pictureBoxHelpIcon, caption);
        toolTip1.SetToolTip(linkLabelHelp, caption);
    }

    private void OpenManual()
    {
        OsShellUtil.OpenUrlInDefaultBrowser(GetUrl());
    }

    private string GetUrl()
    {
        return UserManual.UserManual.UrlFor(ManualSectionSubfolder, ManualSectionAnchorName);
    }

    private void linkLabelHelp_LinkClicked(object? sender, EventArgs e)
    {
        OpenManual();
    }
}
