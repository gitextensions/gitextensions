using GitUI.Compat;
using GitUIPluginInterfaces.BuildServerIntegration;
using ResourceManager;
using Form = GitUI.Compat.WinFormsControls.Form;

namespace GitUI.HelperDialogs;

// The original is a plain Form and deliberately has no XLF translation surface.
[Untranslated]
public sealed partial class FormBuildServerCredentials : Form
{
    public FormBuildServerCredentials()
        : this(string.Empty)
    {
    }

    public FormBuildServerCredentials(string buildServerUniqueKey)
    {
        InitializeComponent();

        labelHeader.Text = string.Format(labelHeader.Text ?? string.Empty, buildServerUniqueKey);
        AcceptButton = buttonOK;
        CancelButton = buttonCancel;
        radioButtonGuestAccess.IsCheckedChanged += authenticationMethodChanged;
        radioButtonAuthenticatedUser.IsCheckedChanged += authenticationMethodChanged;
        radioButtonBearerToken.IsCheckedChanged += authenticationMethodChanged;
        buttonOK.Click += buttonOK_Click;
        buttonCancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        Opened += FormBuildServerCredentials_Load;
        InitializeComplete();
    }

    public IBuildServerCredentials? BuildServerCredentials { get; set; }

    private void buttonOK_Click(object? sender, EventArgs e)
    {
        BuildServerCredentials ??= new BuildServerCredentials();

        if (radioButtonGuestAccess.IsChecked == true)
        {
            BuildServerCredentials.BuildServerCredentialsType = BuildServerCredentialsType.Guest;
        }

        if (radioButtonAuthenticatedUser.IsChecked == true)
        {
            BuildServerCredentials.BuildServerCredentialsType = BuildServerCredentialsType.UsernameAndPassword;
        }

        if (radioButtonBearerToken.IsChecked == true)
        {
            BuildServerCredentials.BuildServerCredentialsType = BuildServerCredentialsType.BearerToken;
        }

        // Avalonia returns null for untouched edits while WinForms reads empty text.
        BuildServerCredentials.Username = textBoxUserName.Text ?? string.Empty;
        BuildServerCredentials.Password = textBoxPassword.Text ?? string.Empty;
        BuildServerCredentials.BearerToken = textBoxBearerToken.Text ?? string.Empty;
        DialogResult = DialogResult.OK;
    }

    private void FormBuildServerCredentials_Load(object? sender, EventArgs e)
    {
        if (BuildServerCredentials is not null)
        {
            radioButtonGuestAccess.IsChecked = BuildServerCredentials.BuildServerCredentialsType == BuildServerCredentialsType.Guest;
            radioButtonAuthenticatedUser.IsChecked = BuildServerCredentials.BuildServerCredentialsType == BuildServerCredentialsType.UsernameAndPassword;
            radioButtonBearerToken.IsChecked = BuildServerCredentials.BuildServerCredentialsType == BuildServerCredentialsType.BearerToken;
            textBoxUserName.Text = BuildServerCredentials.Username;
            textBoxPassword.Text = BuildServerCredentials.Password;
            textBoxBearerToken.Text = BuildServerCredentials.BearerToken;
        }

        UpdateUI();
    }

    private void authenticationMethodChanged(object? sender, EventArgs e)
        => UpdateUI();

    private void UpdateUI()
    {
        textBoxUserName.IsEnabled = radioButtonAuthenticatedUser.IsChecked == true;
        textBoxPassword.IsEnabled = radioButtonAuthenticatedUser.IsChecked == true;
        textBoxBearerToken.IsEnabled = radioButtonBearerToken.IsChecked == true;
    }
}
