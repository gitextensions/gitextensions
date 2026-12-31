using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GitUI.Properties;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ScriptsEngine;

// The serialized contract is unchanged; only icon materialization changes from GDI bitmaps
// to Avalonia images.

// WARNING: This class is serialized to XML!
public partial class ScriptInfo
{
    // Match a single '&' (lookahead to not be followed by a second '&')
    [GeneratedRegex("&(?!&)", RegexOptions.ExplicitCapture)]
    private static partial Regex MnemonicAmpersandRegex { get; }

    private IImage? _icon;

    public bool Enabled { get; set; } = true;

    public string? Name { get; set; }

    public string? Command { get; set; }

    public string? Arguments { get; set; }

    public bool AddToRevisionGridContextMenu { get; set; }

    public ScriptEvent OnEvent { get; set; }

    public bool AskConfirmation { get; set; }

    public bool RunInBackground { get; set; }

    public bool IsPowerShell { get; set; }

    public int HotkeyCommandIdentifier { get; set; }

    /// <summary>
        /// Gets or sets the icon name.
        /// </summary>
    public string? Icon
    {
        get;
        set
        {
            field = value;
            _icon = null;
        }
    }

    /// <summary>
        /// Gets or sets the path to the file containing the icon.
        /// </summary>
    public string? IconFilePath
    {
        get;
        set
        {
            field = value;
            _icon = null;
        }
    }

    /// <summary>
        ///  Returns the name with mnemonic ampersands removed.
        /// </summary>
    public string GetDisplayName() => MnemonicAmpersandRegex.Replace(Name!, "");

    /// <summary>
        /// Gets the associated bitmap.
        /// </summary>
        /// <returns>Bitmap image.</returns>
    public IImage? GetIcon()
    {
        if (_icon is not null)
        {
            return _icon;
        }

        if (File.Exists(IconFilePath))
        {
            try
            {
                return _icon = new Bitmap(IconFilePath);
            }
            catch
            {
                // The native image decoder leaves non-image paths to the desktop icon service.
            }

            try
            {
                if (WinFormsShims.Icon.ExtractAssociatedIcon(IconFilePath)?.PlatformIcon is IImage associatedIcon)
                {
                    return _icon = associatedIcon;
                }
            }
            catch
            {
            }
        }

        if (string.IsNullOrWhiteSpace(Icon))
        {
            return null;
        }

        // Get all resources
        PropertyInfo? property = typeof(Images).GetProperty(Icon, BindingFlags.Public | BindingFlags.Static);
        if (property?.PropertyType == typeof(Bitmap))
        {
            return _icon = (Bitmap?)property.GetValue(obj: null);
        }

        // Discard the invalid name in order to not search for it again, which takes long
        Trace.WriteLine(@$"The icon ""{Icon}"" for user script ""{GetDisplayName()}"" does not exist.");
        Icon = null;
        return null;
    }
}
