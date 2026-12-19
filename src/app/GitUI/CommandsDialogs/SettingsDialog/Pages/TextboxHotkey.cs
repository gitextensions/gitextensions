using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI.Hotkey;
using ResourceManager.Hotkey;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public class TextboxHotkey : TextBox
{
    private Keys _keyData;
    private IHotkeySettingsManager? _hotkeySettingsManager;

    /// <summary>
    ///  Binds the textbox to the same manager as the enclosing hotkey editor.
    /// </summary>
    public void Bind(IHotkeySettingsManager manager) => _hotkeySettingsManager = manager;

    /// <summary>Gets or sets the KeyData.</summary>
    public Keys KeyData
    {
        get => _keyData;
        set
        {
            if (_keyData == value)
            {
                return;
            }

            _keyData = value;

            if (_keyData != Keys.None)
            {
                // TODO: do not change text color on already assigned keys, which occur only once
                IHotkeySettingsManager manager = _hotkeySettingsManager ?? throw new InvalidOperationException("The hotkey textbox is not bound.");
                ForeColor = manager.IsUniqueKey(_keyData) ? Color.Red.AdaptForeColor(BackColor) : SystemColors.WindowText;
            }

            Text = _keyData.ToText();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // We don't want only a modifier key pressed
        // TODO Further restrict the allowed keys
        if (!keyData.GetKeyCode().IsModifierKey())
        {
            KeyData = keyData;
        }

        // Swallow all keys
        return true;
    }
}
