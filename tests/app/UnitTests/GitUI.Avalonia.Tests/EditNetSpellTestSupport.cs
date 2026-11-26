using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GitUI.AutoCompletion;
using GitUI.SpellChecker;
using Microsoft.VisualStudio.Threading;
using ContextMenuStrip = GitUI.Compat.WinFormsControls.ContextMenuStrip;

namespace GitExtensionsTests;

// parity-scaffolding: Drives and observes the native editor without adding test members to the portable control.
internal static class EditNetSpellTestSupport
{
    public static Accessor GetSpellTestAccessor(this EditNetSpell control) => new(control);

    internal readonly struct Accessor(EditNetSpell control)
    {
        private SpellCheckAdorner Adorner => control.FindControl<SpellCheckAdorner>("SpellCheckAdorner")!;

        public TextBox TextBox => control.FindControl<TextBox>("TextBox")!;

        public IReadOnlyList<TextPos> MisspelledWords => Adorner.MisspelledWords;

        public IReadOnlyList<TextPos> IllFormedLines => Adorner.IllFormedLines;

        public IReadOnlyList<SpellCheckAdorner.TextColorRange> ForegroundRanges => Adorner.ForegroundRanges;

        public ContextMenuStrip ContextMenu => (ContextMenuStrip)control.Resources["SpellCheckContextMenuResource"]!;

        public ListBox AutoComplete => control.FindControl<ListBox>("AutoComplete")!;

        public bool IsAutoCompleteVisible => AutoComplete.IsVisible;

        public int AutoCompleteProviderCount => GetAutoCompleteProviders(control).Count;

        public string DictionaryPath => GetDictionaryDirectory(control);

        public int RenderedMisspellingCount => Adorner.RenderedMisspellingCount;

        public int RenderedForegroundRangeCount => Adorner.RenderedForegroundRangeCount;

        public Color IllFormedMarkColor => Adorner.IllFormedMarkColor;

        public Color SpellingWaveColor => Adorner.SpellingWaveColor;

        public void OpenContextMenu() => OpenSpellCheckContextMenu(control, ContextMenu, new CancelEventArgs());

        public async Task ShowAutoCompleteAsync(bool calledByUser)
        {
            InitializeAutoCompleteWordsTask(control);
            await GetAutoCompleteListTask(control)!.GetValueAsync();
            UpdateOrShowAutoComplete(control, calledByUser);
        }

        public void ShowAutoCompleteForCapture(IReadOnlyList<AutoCompleteWord> words)
            => ShowAutoCompleteList(control, words);

        public void CloseAutoComplete() => EditNetSpellTestSupport.CloseAutoComplete(control);

        public void ToggleAutoCompletion() => EditNetSpellTestSupport.ToggleAutoCompletion(control);

        public bool KeyDown(Key key, KeyModifiers keyModifiers)
        {
            KeyEventArgs e = new()
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = key,
                KeyModifiers = keyModifiers,
            };
            TextBoxKeyDown(control, TextBox, e);
            return e.Handled;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_autoCompleteProviders")]
    private static extern ref readonly List<IAutoCompleteProvider> GetAutoCompleteProviders(EditNetSpell control);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "get_DictionaryDirectory")]
    private static extern string GetDictionaryDirectory(EditNetSpell control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SpellCheckContextMenuOpening")]
    private static extern void OpenSpellCheckContextMenu(EditNetSpell control, object sender, CancelEventArgs e);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitializeAutoCompleteWordsTask")]
    private static extern void InitializeAutoCompleteWordsTask(EditNetSpell control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_autoCompleteListTask")]
    private static extern ref AsyncLazy<IEnumerable<AutoCompleteWord>?>? GetAutoCompleteListTask(EditNetSpell control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateOrShowAutoComplete")]
    private static extern void UpdateOrShowAutoComplete(EditNetSpell control, bool calledByUser);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ShowAutoCompleteList")]
    private static extern void ShowAutoCompleteList(EditNetSpell control, IReadOnlyList<AutoCompleteWord> words);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CloseAutoComplete")]
    private static extern void CloseAutoComplete(EditNetSpell control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ToggleAutoCompletion")]
    private static extern void ToggleAutoCompletion(EditNetSpell control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TextBox_KeyDown")]
    private static extern void TextBoxKeyDown(EditNetSpell control, object sender, KeyEventArgs e);
}
