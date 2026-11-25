using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitCommands;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Isolates HOME inspection while exercising the actual dialog.
internal static class FormFixHomeTestSupport
{
    public static Accessor GetTestAccessor(this FormFixHome form) => new(form);

    public static IEnvironmentAbstraction EnvironmentAbstraction
    {
        get => EnvironmentField(null!);
        set => EnvironmentField(null!) = value;
    }

    internal readonly struct Accessor(FormFixHome form)
    {
        public RadioButton DefaultHome => form.FindControl<RadioButton>("defaultHome")!;

        public RadioButton UserProfileHome => form.FindControl<RadioButton>("userprofileHome")!;

        public RadioButton OtherHome => form.FindControl<RadioButton>("otherHome")!;

        public TextBox OtherHomeDirectory => form.FindControl<TextBox>("otherHomeDir")!;

        public void LoadSettings() => LoadSettingsCore(form);

        public bool ApplySettings() => ApplySettingsCore(form);
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_environment")]
    private static extern ref IEnvironmentAbstraction EnvironmentField(FormFixHome form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadSettings")]
    private static extern void LoadSettingsCore(FormFixHome form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplySettings")]
    private static extern bool ApplySettingsCore(FormFixHome form);
}
