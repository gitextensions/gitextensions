using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using GitUI.Compat;
using ResourceManager;

namespace GitUI.UserControls;

public partial class PasswordInput : TranslatedControl
{
    private readonly char _passwordMask;
    private Button? _originalAcceptButton;

    public PasswordInput()
    {
        InitializeComponent();
        _passwordMask = Password.PasswordChar;
        ShowPassword.Icon = Properties.Images.EyeClosed.AdaptLightness();

        SendInput.Click += SendInput_Click;
        ShowPassword.Click += ShowPassword_Click;
        DragDrop.SetAllowDrop(Password, true);
        DragDrop.AddDropHandler(Password, Text_DragDrop);
        DragDrop.AddDragEnterHandler(Password, Text_DragEnter);
        DragDrop.AddDragOverHandler(Password, Text_DragEnter);
        Password.GotFocus += Text_Enter;
        Password.LostFocus += Text_Leave;

        InitializeComplete();
    }

    public event EventHandler<TextEventArgs>? PasswordEntered;

    private void SendInput_Click(object sender, EventArgs e)
    {
        PasswordEntered?.Invoke(this, new TextEventArgs(Password.Text ?? ""));
        Password.Text = "";
    }

    private void ShowPassword_Click(object sender, EventArgs e)
    {
        // Avalonia resets RevealPassword when focus changes. The source keeps the selected mask until the next toggle.
        bool maskPassword = Password.PasswordChar == default;
        Password.PasswordChar = maskPassword ? _passwordMask : default;
        ShowPassword.Icon = (maskPassword ? Properties.Images.EyeClosed : Properties.Images.EyeOpened).AdaptLightness();
        Password.Focus();
    }

    private void Text_DragDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetText() is string text)
        {
            Password.SelectedText = text;
            e.Handled = true;
        }
    }

    private void Text_DragEnter(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetText() is null)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Copy;
        Password.Focus();

        // Avalonia text hit testing can return the position after the last character without the WinForms GetCharIndexFromPosition workaround.
        if (Password.FindDescendantOfType<TextPresenter>() is TextPresenter presenter)
        {
            int pos = presenter.TextLayout.HitTestPoint(e.GetPosition(presenter)).TextPosition;
            Password.SelectionStart = Password.SelectionEnd = Password.CaretIndex = pos;
        }
    }

    private void Text_Enter(object sender, EventArgs e)
    {
        if (this.FindAncestorOfType<GitExtensionsFormBase>() is GitExtensionsFormBase parentForm)
        {
            _originalAcceptButton = parentForm.AcceptButton;
            parentForm.AcceptButton = SendInput;
        }
    }

    private void Text_Leave(object sender, EventArgs e)
    {
        if (this.FindAncestorOfType<GitExtensionsFormBase>() is GitExtensionsFormBase parentForm && parentForm.AcceptButton == SendInput)
        {
            parentForm.AcceptButton = _originalAcceptButton;
        }
    }
}
