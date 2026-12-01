using Avalonia;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Translations.Xliff;
using Microsoft;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.UserControls;

// PathShowingControl retains the original any-Control boundary for TextBox and ComboBox
// consumers.
[LocalizableProperties]
public partial class FolderBrowserButton : GitExtensionsControl
{
    private string _text = string.Empty;

    // The native folder dialog can process another click or input edit before returning.
    private long _pickerRequestVersion;

    public FolderBrowserButton()
    {
        InitializeComponent();
        buttonBrowse.Click += buttonBrowse_Click;
        InitializeComplete();
    }

    /// <summary>
    /// The Text property of this control will be filled with the selected path
    /// and the Text property is used as path to initialize the folder browser's default selection.
    /// </summary>
    public Control? PathShowingControl { get; set; }

    // Avalonia buttons do not bubble Click through a UserControl; forward it so original
    // host forms can retain their Designer-wired handler instead of opening two pickers.
    public event EventHandler? Click;

    /// <summary>
    /// Specifies the text label of the button.
    /// </summary>
    public string Text
    {
        get => _text;
        set
        {
            _text = value;
            buttonBrowse.Content = GitUI.Compat.AvaloniaTranslationUtils.ToAvaloniaMnemonics(value);
        }
    }

    /// <summary>
    /// Opens a a folder picker dialog with the path in "getter" preselected and
    /// if OK is returned uses "setter" to set the path.
    /// </summary>
    public void ShowFolderBrowserDialogWithPreselectedPath(Func<string> getter, Action<string> setter)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not WinFormsShims.IWin32Window owner || !topLevel.IsVisible)
        {
            return;
        }

        long requestVersion = ++_pickerRequestVersion;
        string initialPath = getter();
        string? directoryInfoPath = null;
        try
        {
            directoryInfoPath = new DirectoryInfo(initialPath).FullName;
        }
        catch
        {
            // since the DirectoryInfo stuff is for convenience we swallow exceptions
        }

        // if we do not use the DirectoryInfo then a path with slashes instead of backslashes won't work
        directoryInfoPath ??= initialPath;

        // TODO: do we need ParentForm or is "this" ok?
        // The owning TopLevel is Avalonia's ParentForm equivalent.
        string? userSelectedPath = OsShellUtil.PickFolder(owner, directoryInfoPath);

        if (userSelectedPath is not null
            && requestVersion == _pickerRequestVersion
            && topLevel.IsVisible
            && ReferenceEquals(TopLevel.GetTopLevel(this), topLevel)
            && string.Equals(getter(), initialPath, StringComparison.Ordinal))
        {
            setter(userSelectedPath);
        }
    }

    private void buttonBrowse_Click(object sender, EventArgs e)
    {
        if (Click is not null)
        {
            Click(this, e);
            return;
        }

        Control? pathControl = PathShowingControl;
        Validates.NotNull(pathControl);

        pathControl.PropertyChanged += PathChanged;
        try
        {
            ShowFolderBrowserDialogWithPreselectedPath(
                () => pathControl switch
                {
                    ComboBox comboBox => comboBox.SelectedItem as string ?? comboBox.Text ?? string.Empty,
                    TextBox textBox => textBox.Text ?? string.Empty,
                    _ => throw new InvalidOperationException($"{pathControl.GetType().Name} does not expose editable text."),
                },
                path =>
                {
                    if (!ReferenceEquals(pathControl, PathShowingControl))
                    {
                        return;
                    }

                    switch (pathControl)
                    {
                        case ComboBox comboBox:
                            comboBox.Text = path;
                            break;
                        case TextBox textBox:
                            textBox.Text = path;
                            break;
                    }
                });
        }
        finally
        {
            pathControl.PropertyChanged -= PathChanged;
        }

        void PathChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TextBox.TextProperty || args.Property == ComboBox.TextProperty || args.Property == ComboBox.SelectedItemProperty)
            {
                _pickerRequestVersion++;
            }
        }
    }
}
