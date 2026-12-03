using System.Reflection;
using GitUI.ConsoleEmulation.Mintty;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace GitUITests.ConsoleEmulation.Mintty;

[TestFixture]
public sealed class MinttyKeyboardHookTests
{
    private static readonly MethodInfo _shouldInterceptMethod = typeof(MinttyKeyboardHook)
        .GetMethod("ShouldIntercept", BindingFlags.NonPublic | BindingFlags.Instance)!;

    [Test]
    public void ShouldIntercept_with_interceptTabPress_disabled_does_not_intercept_plain_tab()
    {
        MinttyKeyboardHook hook = CreateHook(interceptTabPress: false);

        InvokeShouldIntercept(hook, VIRTUAL_KEY.VK_TAB, altDown: false).Should().BeFalse();
    }

    [Test]
    public void ShouldIntercept_with_interceptTabPress_disabled_intercepts_ctrl_tab()
    {
        MinttyKeyboardHook hook = CreateHook(interceptTabPress: false);
        SetPressedModifiers(hook, VIRTUAL_KEY.VK_LCONTROL);

        InvokeShouldIntercept(hook, VIRTUAL_KEY.VK_TAB, altDown: false).Should().BeTrue();
    }

    [Test]
    public void ShouldIntercept_with_interceptTabPress_disabled_intercepts_ctrl_shift_tab()
    {
        MinttyKeyboardHook hook = CreateHook(interceptTabPress: false);
        SetPressedModifiers(hook, VIRTUAL_KEY.VK_LCONTROL, VIRTUAL_KEY.VK_LSHIFT);

        InvokeShouldIntercept(hook, VIRTUAL_KEY.VK_TAB, altDown: false).Should().BeTrue();
    }

    [Test]
    public void ShouldIntercept_does_not_intercept_alt_tab()
    {
        MinttyKeyboardHook hook = CreateHook(interceptTabPress: true);

        InvokeShouldIntercept(hook, VIRTUAL_KEY.VK_TAB, altDown: true).Should().BeFalse();
    }

    private static MinttyKeyboardHook CreateHook(bool interceptTabPress)
    {
        return new MinttyKeyboardHook(
            () => HWND.Null,
            () => HWND.Null,
            interceptTabPress);
    }

    private static bool InvokeShouldIntercept(MinttyKeyboardHook hook, VIRTUAL_KEY key, bool altDown)
    {
        return (bool)_shouldInterceptMethod.Invoke(hook, [key, altDown])!;
    }

    private static void SetPressedModifiers(MinttyKeyboardHook hook, params VIRTUAL_KEY[] keys)
    {
        FieldInfo field = typeof(MinttyKeyboardHook)
            .GetField("_pressedModifiers", BindingFlags.NonPublic | BindingFlags.Instance)!;
        HashSet<VIRTUAL_KEY> modifiers = (HashSet<VIRTUAL_KEY>)field.GetValue(hook)!;

        modifiers.Clear();
        foreach (VIRTUAL_KEY key in keys)
        {
            modifiers.Add(key);
        }
    }
}
