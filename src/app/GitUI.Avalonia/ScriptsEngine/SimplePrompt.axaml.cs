using Avalonia.Input;
using GitUI.Compat;
using ResourceManager;
using Form = GitUI.Compat.WinFormsControls.Form;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ScriptsEngine;

// The original is a plain Form and deliberately has no XLF translation surface.
[Untranslated]
internal sealed partial class SimplePrompt : Form, IUserInputPrompt
{
    public string UserInput { get; private set; } = string.Empty;

    public SimplePrompt()
        : this(title: null, label: null, defaultValue: null)
    {
    }

    public SimplePrompt(string? title, string? label, string? defaultValue)
    {
        InitializeComponent();
        AcceptButton = btnOk;
        btnOk.Click += btnOk_Click;

        // Avalonia raises Escape as routed key input.
        txtUserInput.KeyDown += txtUserInput_KeyPress;
        Opened += SimplePrompt_Shown;
        InitializeComplete();

        txtUserInput.Text = defaultValue;

        if (!string.IsNullOrWhiteSpace(title))
        {
            Text = title;
        }

        if (!string.IsNullOrWhiteSpace(label))
        {
            labelInput.Text = $"{label}:";
        }
    }

    private void btnOk_Click(object? sender, EventArgs e)
    {
        UserInput = txtUserInput.Text ?? string.Empty;
        DialogResult = WinFormsShims.DialogResult.OK;
    }

    private void SimplePrompt_Shown(object? sender, EventArgs e)
    {
        txtUserInput.Focus();
    }

    private void txtUserInput_KeyPress(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (txtUserInput.SelectionStart == txtUserInput.SelectionEnd)
        {
            DialogResult = WinFormsShims.DialogResult.Cancel;
        }
        else
        {
            txtUserInput.CollapseSelectionToStart();
        }

        e.Handled = true;
    }
}
