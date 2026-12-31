using System.ComponentModel;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Translations;

namespace GitUI.Compat;

internal sealed class NativeTextBoxContextFlyout : MenuFlyout
{
    private readonly MenuItem _undo;
    private readonly MenuItem _cut;
    private readonly MenuItem _copy;
    private readonly MenuItem _paste;
    private readonly MenuItem _delete;
    private readonly MenuItem _selectAll;

    public NativeTextBoxContextFlyout()
    {
        _undo = AddItem("Undo", textBox => textBox.Undo());
        Items.Add(new Separator());
        _cut = AddItem("Cut", textBox => textBox.Cut());
        _copy = AddItem("Copy", textBox => textBox.Copy());
        _paste = AddItem("Paste", textBox => textBox.Paste());
        _delete = AddItem("Delete", textBox => textBox.SelectedText = "");
        Items.Add(new Separator());
        _selectAll = AddItem("Select all", textBox => textBox.SelectAll());
    }

    protected override void OnOpening(CancelEventArgs args)
    {
        if (Target is TextBox textBox)
        {
            int selectionLength = Math.Abs(textBox.SelectionEnd - textBox.SelectionStart);
            bool canChange = !textBox.IsReadOnly;
            _undo.IsEnabled = canChange && textBox.CanUndo;
            _cut.IsEnabled = textBox.CanCut;
            _copy.IsEnabled = textBox.CanCopy;
            _paste.IsEnabled = textBox.CanPaste;
            _delete.IsEnabled = canChange && selectionLength > 0;
            _selectAll.IsEnabled = textBox.Text?.Length > selectionLength;

            _cut.Header = Translate("_cutMenuItemText", "Cut");
            _copy.Header = Translate("_copyMenuItemText", "Copy");
            _paste.Header = Translate("_pasteMenuItemText", "Paste");
            _delete.Header = Translate("_deleteMenuItemText", "Delete");
            _selectAll.Header = Translate("_selectAllMenuItemText", "Select all");
        }

        base.OnOpening(args);
    }

    private MenuItem AddItem(string caption, Action<TextBox> action)
    {
        MenuItem item = new() { Header = caption };
        item.Click += (_, _) =>
        {
            if (Target is TextBox textBox)
            {
                action(textBox);
            }
        };
        Items.Add(item);
        return item;
    }

    private static string Translate(string translationItem, string caption)
    {
        foreach (ITranslation translation in Translator.GetTranslation(AppSettings.CurrentTranslation).Values)
        {
            caption = translation.TranslateItem("EditNetSpell", translationItem, "Text", () => caption) ?? caption;
        }

        return caption;
    }
}
