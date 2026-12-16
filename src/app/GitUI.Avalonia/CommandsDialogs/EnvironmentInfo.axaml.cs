using Avalonia;
using Avalonia.Controls;
using GitUI.Compat;
using ToolTip = GitUI.Compat.Components.ToolTip;

namespace GitUI.CommandsDialogs;

// The label content is the dynamic environment report; the control contributes no XLF keys.
[Untranslated]
public partial class EnvironmentInfo : UserControl
{
    public EnvironmentInfo()
    {
        if (Design.IsDesignMode)
        {
            UserEnvironmentInformation.Initialise(
            "9999999999999999999999999999999999abcdef", true);
        }

        InitializeComponent();
        copyButton.Click += copyButton_Click;

        environmentIssueInfo.Text = UserEnvironmentInformation.GetInformation().Replace("- ", "");

        // Avalonia knows the screen scale of a standalone About dialog only after it is attached.
        WinFormsTextMeasurer.ObserveRenderScaling(this, RefreshReport);
        Loaded += (_, _) => RefreshReport();
        return;

        void RefreshReport()
            => environmentIssueInfo.Text = UserEnvironmentInformation.GetInformation().Replace("- ", "");
    }

    public ToolTip? ToolTip { get; set; }

    public void SetCopyButtonTooltip(string tooltip)
        => ToolTip?.SetToolTip(copyButton, tooltip);

    private void copyButton_Click(object? sender, EventArgs e)
    {
        UserEnvironmentInformation.CopyInformation();
    }
}
