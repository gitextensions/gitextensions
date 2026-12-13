using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using GitCommands;
using GitUI.Compat;
using Iciclecreek.Terminal;
using XTerm.Options;
using MediaColor = Avalonia.Media.Color;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ConsoleEmulation.Embedded;

internal static class EmbeddedConsoleTheme
{
    private const string DarkThemeFallback = "<Tomorrow Night>";
    private const string LightThemeFallback = "<Tomorrow>";

    // ConEmu Options.cpp DefColors, converted from Win32 COLORREF order to ANSI RGB order.
    private static readonly Dictionary<string, (string Foreground, string Background, string Indexed)> _palettes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["<Default Windows scheme>"] = ("#C0C0C0", "#000000", "000000 800000 008000 808000 000080 800080 008080 C0C0C0 808080 FF0000 00FF00 FFFF00 0000FF FF00FF 00FFFF FFFFFF"),
        ["<Base16>"] = ("#E8E8E8", "#181818", "181818 DC9656 D8D8D8 B8B8B8 383838 282828 A16946 E8E8E8 585858 AB4642 A1B56C F7CA88 7CAFC2 BA8BAF 86C1B9 F8F8F8"),
        ["<Cobalt2>"] = ("#FFFFFF", "#300A24", "000000 FF0000 1DD03B EDC809 5555FF FF55FF 6AE3FA FFFFFF 555555 F40E17 38DE21 FFE50A 1460D2 FF005D 00BBBB BBBBBB"),
        ["<ConEmu>"] = ("#EEE8D5", "#002B36", "002B36 CB4B16 008080 859900 073642 9C36B6 3182A4 EEE8D5 93A1A1 DC322F 4FB636 B58900 268BD2 D33682 2AA198 FDF6E3"),
        ["<Gamma 1>"] = ("#C0C0C0", "#000000", "000000 AA0000 00AA00 AAAA00 000096 800080 00AAAA C0C0C0 808080 FF0000 00FF00 FFFF00 0000FF FF00FF 00FFFF FFFFFF"),
        ["<Monokai>"] = ("#CACACA", "#272822", "272822 A70334 74AA04 B6B649 01549E 89569C 1A83A6 CACACA 7C7C7C F3044B 8DD006 CCCC81 0383F5 A87DB8 58C2E5 FFFFFF"),
        ["<Murena scheme>"] = ("#C0C0C0", "#000000", "000000 800000 008000 808000 004164 800080 008080 C0C0C0 808080 FF4B00 87C576 FFFF00 0000FF E68CD7 00FFFF FFFFFF"),
        ["<PowerShell>"] = ("#EEEDF0", "#012456", "000000 800000 008000 EEEDF0 000080 012456 008080 C0C0C0 808080 FF0000 00FF00 FFFF00 0000FF FF00FF 00FFFF FFFFFF"),
        ["<Solarized>"] = ("#EEE8D5", "#002B36", "002B36 CB4B16 586E75 839496 073642 6C71C4 657B83 EEE8D5 93A1A1 DC322F 859900 B58900 268BD2 D33682 2AA198 FDF6E3"),
        ["<Solarized Git>"] = ("#FDF6E3", "#002B36", "002B36 CB4B16 2AA198 839496 073642 586E75 657B83 FDF6E3 EEE8D5 DC322F 859900 B58900 268BD2 D33682 6C71C4 93A1A1"),
        ["<Solarized (Luke Maciak)>"] = ("#EEE8D5", "#073642", "073642 DC322F 859900 2AA198 268BD2 D33682 B58900 EEE8D5 002B36 F24F00 586E75 93A1A1 97A8AA 6C71C4 657B83 FDF6E3"),
        ["<Solarized (John Doe)>"] = ("#EEE8D5", "#002B36", "002B36 DC322F 586E75 CB4B16 073642 6C71C4 657B83 EEE8D5 93A1A1 839496 859900 B58900 268BD2 D33682 2AA198 FDF6E3"),
        ["<Solarized Light>"] = ("#073642", "#EEE8D5", "EEE8D5 CB4B16 586E75 839496 FDF6E3 6C71C4 657B83 073642 93A1A1 DC322F 859900 B58900 268BD2 D33682 2AA198 002B36"),
        ["<SolarMe>"] = ("#EEE8D5", "#002B36", "002B36 CB4B16 2AA198 755800 073642 882354 586E75 EEE8D5 93A1A1 DC322F 859900 B58900 6C71C4 D33682 268BD2 FDF6E3"),
        ["<Standard VGA>"] = ("#AAAAAA", "#000000", "000000 AA0000 00AA00 AA5500 0000AA AA00AA 00AAAA AAAAAA 555555 FF5555 55FF55 FFFF55 5555FF FF55FF 55FFFF FFFFFF"),
        ["<tc-maxx>"] = ("#2896B1", "#000000", "000000 6A071C 008000 808000 0B1B3B 800080 005A87 2896B1 808080 BE0717 00FF00 FFFF00 0000FF FF00FF 00D7F3 FFFFFF"),
        ["<Terminal.app>"] = ("#CBCCCD", "#000000", "000000 C23621 25BC24 ADAD27 492EE1 D338D3 33BBC8 CBCCCD 818383 FC391F 31E722 EAEC23 5833FF F935F8 14F0F0 E9EBEB"),
        [LightThemeFallback] = ("#4D4D4C", "#FFFFFF", "FFFFFF 641414 384600 755B00 213857 442C54 1F4C4F 4D4D4C 8E908C C82829 718C00 EAB700 4271AE 8959A8 3E999F 000000"),
        [DarkThemeFallback] = ("#C5C8C6", "#1D1F21", "1D1F21 663333 5A5E34 78633A 40515F 594A5D 455D5B C5C8C6 969896 CC6666 B5BD68 F0C674 81A2BE B294BB 8ABAB7 FFFFFF"),
        ["<Tomorrow Night Blue>"] = ("#FFFFFF", "#002451", "002451 804E52 687854 807756 5D6D80 755D80 1A8080 FFFFFF 7285B7 FF9DA4 D1F1A9 FFEEAD BBDAFF EBBBFF 35FFFF FFFFFF"),
        ["<Tomorrow Night Bright>"] = ("#EAEAEA", "#000000", "000000 6A2729 5C6525 736223 3D536D 614B6C 386058 EAEAEA 969896 D54E53 B9CA4A E7C547 7AA6DA C397D8 70C0B1 FFFFFF"),
        ["<Tomorrow Night Eighties>"] = ("#CCCCCC", "#2D2D2D", "2D2D2D 793638 386638 80664C 334C66 664C66 336666 CCCCCC 999999 F2777A 99CC99 FFCC99 6699CC CC99CC 66CCCC FFFFFF"),
        ["<Twilight>"] = ("#D7D7D7", "#141414", "141414 7587A6 839061 05A6B3 CF6A4C 9B859D CEA869 D7D7D7 666666 D80A52 59A44D E1EE3E 7587A6 E6008B 0AE6E6 E6E6E6"),
        ["<Ubuntu>"] = ("#EEEEEC", "#300A24", "2E3436 CC0000 4E9A06 C4A000 3465A4 75507B 06989A D3D7CF 555753 EF2929 8AE234 FCE94F 729FCF AD7FA8 34E2E2 EEEEEC"),
        ["<xterm>"] = ("#E5E5E5", "#000000", "000000 CD0000 00CD00 CDCD00 0000EE CD00CD 00CDCD E5E5E5 7F7F7F FF0000 00FF00 FFFF00 5C5CFF FF00FF 00FFFF FFFFFF"),
        ["<Zenburn>"] = ("#DCDCCC", "#3F3F3F", "3F3F3F 332323 008000 DCDC00 6464AF AA50AA 008080 DCDCCC C08080 E37170 7F9F7F F0DFAF AFAFFF C880C8 8CD0D3 FFFFFF"),
    };

    internal static IReadOnlyCollection<string> Names => _palettes.Keys;

    internal static TerminalControl CreateTerminal(ConsoleEmulatorSettings settings)
    {
        WinFormsShims.Font font = settings.Font ?? AppSettings.MonospaceFont;

        // The embedded runners own PTY startup and attach the requested session.
        TerminalControl terminal = new()
        {
            Name = "ConsoleTerminal",
            Process = string.Empty,
            FontFamily = settings.Font is null ? AvaloniaFontSettings.GetMonospaceFontFamily(font.Name) : new FontFamily(font.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size),
            FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal,
            AllowWindowOps = false,
            CursorBlink = true,
            Options = new TerminalOptions
            {
                ClipboardReadEnabled = false,
                ClipboardWriteEnabled = false,
                BellStyle = BellStyle.None,
            },
        };
        using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
        AutomationProperties.SetName(terminal, messages.Name);
        terminal[!TerminalControl.SelectionBrushProperty] = new DynamicResourceExtension("GitExtensionsHighlightBackgroundBrush");
        if (settings.Theme is { } name && _palettes.ContainsKey(name))
        {
            Apply(terminal, name);
        }
        else
        {
            Apply(terminal, ResolveTheme(terminal));
            terminal.ActualThemeVariantChanged += (_, _) => Apply(terminal, ResolveTheme(terminal));
        }

        return terminal;
    }

    private static string ResolveTheme(TerminalControl terminal)
        => terminal.ActualThemeVariant == ThemeVariant.Dark ? DarkThemeFallback : LightThemeFallback;

    private static void Apply(TerminalControl terminal, string name)
    {
        (string foreground, string background, string indexed) = _palettes[name];
        string[] colors = indexed.Split(' ');
        terminal.Foreground = new SolidColorBrush(MediaColor.Parse(foreground));
        terminal.Background = new SolidColorBrush(MediaColor.Parse(background));
        terminal.CursorColor = MediaColor.Parse(foreground);

        // Once templated, Options refers to the live emulator. Replace its palette without restarting the PTY.
        terminal.Options!.Theme = new ThemeOptions
        {
            Foreground = foreground,
            Background = background,
            Cursor = foreground,
            CursorAccent = background,
            Black = "#" + colors[0],
            Red = "#" + colors[1],
            Green = "#" + colors[2],
            Yellow = "#" + colors[3],
            Blue = "#" + colors[4],
            Magenta = "#" + colors[5],
            Cyan = "#" + colors[6],
            White = "#" + colors[7],
            BrightBlack = "#" + colors[8],
            BrightRed = "#" + colors[9],
            BrightGreen = "#" + colors[10],
            BrightYellow = "#" + colors[11],
            BrightBlue = "#" + colors[12],
            BrightMagenta = "#" + colors[13],
            BrightCyan = "#" + colors[14],
            BrightWhite = "#" + colors[15],
        };
    }
}
