using GitCommands;
using GitExtensions.Extensibility.Translations;
using ResourceManager;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class EmbeddedConsoleMessages : ITranslate
{
    private readonly TranslationString _name = new("Embedded terminal");
    private readonly TranslationString _unavailable = new("A pseudoterminal is not available. Using the plain-text console.");

    private readonly TranslationString _useHostShell = new("Use the host shell for Console and user scripts");
    private readonly TranslationString _hostUnavailable = new("The host shell is unavailable. Using the Flatpak shell.");

    internal string Name => _name.Text;
    internal string UseHostShell => _useHostShell.Text;
    internal string HostUnavailable => _hostUnavailable.Text;
    internal string Unavailable => _unavailable.Text;

    internal static EmbeddedConsoleMessages GetTranslated()
    {
        EmbeddedConsoleMessages messages = new();
        Translator.Translate(messages, AppSettings.CurrentTranslation);
        return messages;
    }

    public void AddTranslationItems(ITranslation translation)
        => TranslationUtils.AddTranslationItemsFromFields(nameof(EmbeddedConsoleMessages), this, translation);

    public void TranslateItems(ITranslation translation)
        => TranslationUtils.TranslateItemsFromFields(nameof(EmbeddedConsoleMessages), this, translation);

    public void Dispose()
        => GC.SuppressFinalize(this);
}
