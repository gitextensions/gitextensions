using Avalonia.Controls;
using GitUI.Compat;
using ResourceManager;
using Form = GitUI.Compat.WinFormsControls.Form;

namespace GitUI.CommandsDialogs.SettingsDialog;

// The original is a plain Form whose title and content are supplied by its caller.
[Untranslated]
public sealed partial class SimpleHelpDisplayDialog : Form
{
    public SimpleHelpDisplayDialog()
    {
        InitializeComponent();

        // Avalonia has no ShowIcon switch for a resizable form.
        SystemDialogChrome.Configure(this, allowClose: true, canResize: true);
        InitializeComplete();
    }

    public string? DialogTitle { get; set; }

    public string? ContentText { get; set; }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Title = DialogTitle ?? string.Empty;
        textBox1.Text = ContentText;
        textBox1.CaretIndex = 0;
    }

    internal TextBox ContentTextBox => textBox1;
}
