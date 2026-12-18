using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GitUI.ConsoleEmulation.Mintty;

/// <summary>
///  Intercepts keys that would otherwise be consumed by the embedded mintty window
///  (which lives in another process and never lets WinForms see its keystrokes)
///  and forwards them to the host form, so that focus traversal (<c>Tab</c> optionally),
///  mnemonics (<c>Alt</c> + char) and function-key shortcuts keep working.
///  Text input, <c>Enter</c> and terminal control keys (e.g. <c>Ctrl</c> + C) are left to mintty.
/// </summary>
internal sealed class MinttyKeyboardHook : IDisposable
{
    internal const uint InterceptedKeyMessage = System.NativeMethods.WM_APP + 1;

    private readonly HashSet<VIRTUAL_KEY> _consumedKeyDowns = [];
    private readonly Func<HWND> _getFormWindow;
    private readonly Func<HWND> _getMinttyWindow;
    private HHOOK _hook;
    private readonly HOOKPROC _hookProc;
    private readonly bool _interceptTabPress;
    private readonly HashSet<VIRTUAL_KEY> _pressedModifiers = [];

    public MinttyKeyboardHook(Func<HWND> getFormWindow, Func<HWND> getMinttyWindow, bool interceptTabPress)
    {
        _getFormWindow = getFormWindow;
        _getMinttyWindow = getMinttyWindow;
        _interceptTabPress = interceptTabPress;

        // Keep the delegate in a field so it is not garbage collected while the hook is installed.
        _hookProc = HookProc;
    }

    public void Dispose() => Uninstall();

    public void Install()
    {
        if (!_hook.IsNull)
        {
            return;
        }

        // A low-level hook is required because mintty's thread belongs to another process;
        // its callback is dispatched on the installing (UI) thread.
        HINSTANCE module = new(Marshal.GetHINSTANCE(typeof(MinttyKeyboardHook).Module));
        _hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _hookProc, module, 0);

        // Modifiers pressed before installation would otherwise stay unknown until released and pressed again.
        _pressedModifiers.Clear();
        foreach (VIRTUAL_KEY modifier in (ReadOnlySpan<VIRTUAL_KEY>)[VIRTUAL_KEY.VK_LCONTROL, VIRTUAL_KEY.VK_RCONTROL, VIRTUAL_KEY.VK_LSHIFT, VIRTUAL_KEY.VK_RSHIFT])
        {
            if (PInvoke.GetAsyncKeyState((int)modifier) < 0)
            {
                _pressedModifiers.Add(modifier);
            }
        }
    }

    public void Uninstall()
    {
        if (_hook.IsNull)
        {
            return;
        }

        PInvoke.UnhookWindowsHookEx(_hook);
        _hook = HHOOK.Null;
        _consumedKeyDowns.Clear();
        _pressedModifiers.Clear();
    }

    private bool IsCtrlDown => _pressedModifiers.Contains(VIRTUAL_KEY.VK_LCONTROL) || _pressedModifiers.Contains(VIRTUAL_KEY.VK_RCONTROL);

    private bool IsShiftDown => _pressedModifiers.Contains(VIRTUAL_KEY.VK_LSHIFT) || _pressedModifiers.Contains(VIRTUAL_KEY.VK_RSHIFT);

    private LRESULT HookProc(int code, WPARAM messageId, LPARAM hookData)
    {
        if (code >= 0 && TryHandle(messageId, hookData))
        {
            return (LRESULT)1;
        }

        return PInvoke.CallNextHookEx(_hook, code, messageId, hookData);
    }

    private static unsafe bool IsFocusedWindow(HWND window)
    {
        GUITHREADINFO info = new() { cbSize = (uint)sizeof(GUITHREADINFO) };

        // Thread id 0 queries the foreground thread.
        return PInvoke.GetGUIThreadInfo(0, ref info) && info.hwndFocus == window;
    }

    private Keys GetModifiers(bool altDown)
        => (IsCtrlDown ? Keys.Control : Keys.None) | (IsShiftDown ? Keys.Shift : Keys.None) | (altDown ? Keys.Alt : Keys.None);

    private bool ShouldIntercept(VIRTUAL_KEY key, bool altDown)
    {
        if (key is VIRTUAL_KEY.VK_TAB)
        {
            // Unmodified Tab must reach the shell for tab completion unless explicitly configured otherwise.
            // Alt+Tab is handled by the OS.
            // Ctrl+Tab and Ctrl+Shift+Tab always switch host tabs (does only work if the regarding hotkeys are assigned).
            return !altDown && (_interceptTabPress || IsCtrlDown);
        }

        if (key is >= VIRTUAL_KEY.VK_F1 and <= VIRTUAL_KEY.VK_F24)
        {
            return true;
        }

        // Ctrl + digit is used for focus control. Ctrl+Alt is AltGr, i.e. text input.
        if (key is >= VIRTUAL_KEY.VK_0 and <= VIRTUAL_KEY.VK_9 && !altDown && IsCtrlDown)
        {
            return true;
        }

        // Alt + character (mnemonic). Ctrl+Alt is AltGr, i.e. text input.
        return key is (>= VIRTUAL_KEY.VK_A and <= VIRTUAL_KEY.VK_Z) or (>= VIRTUAL_KEY.VK_0 and <= VIRTUAL_KEY.VK_9) && altDown && !IsCtrlDown;
    }

    private unsafe bool TryHandle(WPARAM messageId, LPARAM hookData)
    {
        if (messageId.Value is not ((nuint)System.NativeMethods.WM_KEYDOWN or (nuint)System.NativeMethods.WM_SYSKEYDOWN or (nuint)System.NativeMethods.WM_KEYUP or (nuint)System.NativeMethods.WM_SYSKEYUP))
        {
            return false;
        }

        KBDLLHOOKSTRUCT* data = (KBDLLHOOKSTRUCT*)hookData.Value;
        VIRTUAL_KEY key = (VIRTUAL_KEY)data->vkCode;
        bool altDown = (data->flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_ALTDOWN) != 0;
        bool isKeyUp = (data->flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_UP) != 0;

        // The low-level hook observes all keyboard input, unlike GetKeyState which is per thread.
        VIRTUAL_KEY modifier = key switch
        {
            VIRTUAL_KEY.VK_CONTROL => VIRTUAL_KEY.VK_LCONTROL,
            VIRTUAL_KEY.VK_SHIFT => VIRTUAL_KEY.VK_LSHIFT,
            _ => key,
        };
        if (modifier is VIRTUAL_KEY.VK_LCONTROL or VIRTUAL_KEY.VK_RCONTROL or VIRTUAL_KEY.VK_LSHIFT or VIRTUAL_KEY.VK_RSHIFT)
        {
            if (isKeyUp)
            {
                _pressedModifiers.Remove(modifier);
            }
            else
            {
                _pressedModifiers.Add(modifier);
            }
        }

        // Swallow the matching key-up independent of current focus and modifiers
        // so no window ever sees an unpaired event.
        if (isKeyUp)
        {
            return _consumedKeyDowns.Remove(key);
        }

        if (!ShouldIntercept(key, altDown))
        {
            return false;
        }

        HWND minttyWindow = _getMinttyWindow();
        if (minttyWindow.IsNull
            || !IsFocusedWindow(minttyWindow))
        {
            return false;
        }

        HWND formWindow = _getFormWindow();
        if (formWindow.IsNull)
        {
            return false;
        }

        _consumedKeyDowns.Add(key);

        // Posting (not sending) avoids re-entering the hook. The modifiers are carried explicitly,
        // as WinForms reads them from the keyboard state of its own thread, which mintty does not update.
        Keys keyData = (Keys)(int)key | GetModifiers(altDown);
        nuint message = (nuint)(altDown ? System.NativeMethods.WM_SYSKEYDOWN : System.NativeMethods.WM_KEYDOWN);
        PInvoke.PostMessage(formWindow, InterceptedKeyMessage, (nuint)(uint)keyData, (nint)message);

        return true;
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(MinttyKeyboardHook hook)
    {
        internal bool ShouldIntercept(VIRTUAL_KEY key, bool altDown) => hook.ShouldIntercept(key, altDown);
    }
}
