using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Translations;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;

namespace GitUI.UserControls.Settings;

// The containing settings page or dialog owns its established translation key; this reusable
// control only presents the link and optional information icon.
public sealed partial class SettingsLinkLabel : TranslatedControl
{
    private string? _toolTipText;
    private ToolTipIcon _toolTipIcon;
    private ToolTip? _tooltip;

    // Avalonia renders the source link range with a native focusable button between two labels.
    private (int Start, int Length) _linkArea = (0, -1);
    private string? _text;

    public SettingsLinkLabel()
    {
        InitializeComponent();
        linkLabel.Click += linkLabel_LinkClicked;
        pictureBox.Click += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(ManualSectionAnchorName))
            {
                if (string.IsNullOrWhiteSpace(ManualSectionSubfolder))
                {
                    ManualSectionSubfolder = "settings";
                }

                string url = UserManual.UserManual.UrlFor(ManualSectionSubfolder, ManualSectionAnchorName);
                OsShellUtil.OpenUrlInDefaultBrowser(url);
            }

            InfoClicked?.Invoke(this, e);
        };
        InitializeComplete();
    }

    public (int Start, int Length) LinkArea
    {
        get => _linkArea;
        set
        {
            _linkArea = value;
            UpdateLinkArea();
        }
    }

    /// <summary>
        /// Gets or sets the anchor pointing to a section in the manual pertaining to this control.
        /// </summary>
        /// <remarks>
        /// The URL structure:
        /// https://git-extensions-documentation.readthedocs.io/{ManualSectionSubfolder}.html#{ManualSectionAnchorName}.
        /// </remarks>
    public string? ManualSectionAnchorName { get; set; }

    /// <summary>
        /// Gets or sets the name of a document pertaining to this control.
        /// Default is "settings
        /// </summary>
        /// <remarks>
        /// The URL structure:
        /// https://git-extensions-documentation.readthedocs.io/{ManualSectionSubfolder}.html#{ManualSectionAnchorName}.
        /// </remarks>
    public string? ManualSectionSubfolder { get; set; }

    public string? Text
    {
        get => _text;
        set
        {
            _text = value;
            UpdateLinkArea();
        }
    }

    public string? ToolTipText
    {
        get => _toolTipText;
        set
        {
            _toolTipText = value;
            _tooltip ??= new ToolTip();
            _tooltip.SetToolTip(this, _toolTipText);
            _tooltip.SetToolTip(linkLabel, _toolTipText);
            _tooltip.SetToolTip(linkLabelPrefix, _toolTipText);
            _tooltip.SetToolTip(linkLabelSuffix, _toolTipText);
            _tooltip.SetToolTip(pictureBox, _toolTipText);
            pictureBox.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    public ToolTipIcon ToolTipIcon
    {
        get => _toolTipIcon;
        set
        {
            _toolTipIcon = value;
            ((Image)pictureBox.Content!).Source = value switch
            {
                ToolTipIcon.Warning => Properties.Images.Warning,
                ToolTipIcon.Information => Properties.Images.Information,
                _ => throw new NotImplementedException(),
            };
        }
    }

    public event EventHandler? InfoClicked;

    public event EventHandler? LinkClicked;

    // This component has no standalone strings. Its parent retains the original field name
    // and translates Text/ToolTipText in that parent's category.
    public override void AddTranslationItems(ITranslation translation)
    {
        // The owning settings page supplies this control's translated text and tooltip.
    }

    public override void TranslateItems(ITranslation translation)
    {
        // The owning settings page applies this control's translated text and tooltip.
    }

    private void UpdateLinkArea()
    {
        string text = _text ?? string.Empty;
        int start = Math.Clamp(_linkArea.Start, 0, text.Length);
        int length = _linkArea.Length < 0
            ? text.Length - start
            : Math.Min(_linkArea.Length, text.Length - start);
        linkLabelPrefix.Text = text[..start];
        linkLabel.Content = text.Substring(start, length);
        linkLabelSuffix.Text = text[(start + length)..];
        linkLabelPrefix.IsVisible = start != 0;
        linkLabel.IsVisible = length != 0;
        linkLabelSuffix.IsVisible = start + length != text.Length;
    }

    private void linkLabel_LinkClicked(object? sender, EventArgs e)
    {
        LinkClicked?.Invoke(this, e);
    }
}
