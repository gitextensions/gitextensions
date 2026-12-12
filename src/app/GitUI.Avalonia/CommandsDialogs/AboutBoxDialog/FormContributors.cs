using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using GitUI.Compat;
using ResourceManager;

namespace GitUI.CommandsDialogs.AboutBoxDialog;

// The original has no XLF catalog entry; its contributor strings come from the packaged resources
// and are shown as-is, so this class contributes no translation keys.
[Untranslated]
public sealed partial class FormContributors : GitExtensionsForm
{
    private readonly TranslationString _developers = new("Developers");
    private readonly TranslationString _translators = new("Translators");
    private readonly TranslationString _designers = new("Designers");
    private readonly TranslationString _team = new("Team");
    private readonly TranslationString _contributors = new("Contributors");
    private readonly TranslationString _caption = new("The application would not be possible without...");

    [GeneratedRegex(@"\r\n?|\n", RegexOptions.ExplicitCapture)]
    private static partial Regex NewlineRegex { get; }

    // A code-built Window subclass must adopt the framework Window theme.
    protected override Type StyleKeyOverride => typeof(Window);

    public FormContributors()
    {
        InitialiseComponent();
        InitializeComplete();

        void InitialiseComponent()
        {
            TabControl tabControl = GetNewTabControl();

            string[] tabCaptions = [_developers.Text, _translators.Text, _designers.Text];
            TextBox[] textBoxes = new TextBox[tabCaptions.Length];
            TabItem[] tabPages = new TabItem[tabCaptions.Length];
            for (int i = 0; i < tabCaptions.Length; i++)
            {
                textBoxes[i] = GetNewTextBox();
                tabPages[i] = GetNewTabPage(textBoxes[i], tabCaptions[i]);
            }

            textBoxes[0].Text = string.Format("{0}:\r\n{1}\r\n\r\n{2}:\r\n{3}",
                _team.Text, NewlineRegex.Replace(Properties.Resources.Team, " "),
                _contributors.Text, NewlineRegex.Replace(Properties.Resources.Coders, " "));
            textBoxes[1].Text = NewlineRegex.Replace(Properties.Resources.Translators, " ");
            textBoxes[2].Text = NewlineRegex.Replace(Properties.Resources.Designers, " ");

            Content = tabControl;

            Width = 624;
            Height = 442;
            CanResize = false;
            CanMaximize = false;
            CanMinimize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Text = _caption.Text;

            return;

            TextBox GetNewTextBox()
            {
                TextBox textBox = new()
                {
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(0),
                    Padding = new Thickness(0),
                    AcceptsReturn = true,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    VerticalContentAlignment = VerticalAlignment.Top,
                    IsReadOnly = true,
                    IsTabStop = false,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                };
                ScrollViewer.SetHorizontalScrollBarVisibility(textBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(textBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);
                return textBox;
            }

            TabItem GetNewTabPage(TextBox textBox, string caption)
            {
                TabItem tabPage = new()
                {
                    Margin = new Thickness(0),
                    Padding = new Thickness(0),
                    Header = caption,
                    Content = textBox,
                };
                tabPage.Classes.Add("gitextensions-dialog-tab");
                tabControl.Items.Add(tabPage);
                return tabPage;
            }

            TabControl GetNewTabControl()
            {
                FullBleedTabControl tabControl = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    SelectedIndex = 0,
                };
                tabControl.Classes.Add("gitextensions-native-tabs");
                tabControl.Classes.Add("gitextensions-contributors-tabs");
                return tabControl;
            }
        }
    }
}
