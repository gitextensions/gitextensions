using Avalonia.Platform.Storage;
using GitCommands;
using GitExtUtils;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ScriptsEngine;

internal sealed partial class FormFilePrompt : GitExtensionsForm, IUserInputPrompt
{
    public string UserInput { get; private set; } = string.Empty;

    // parity-scaffolding: supply the asynchronous Linux picker to the native prompt fixture.
    internal IXdgDesktopPortal DesktopPortal { get; init; } = new XdgDesktopPortal();

    public FormFilePrompt()
    {
        InitializeComponent();
        AcceptButton = btnOk;
        btnBrowse.Click += btnBrowse_Click;
        btnOk.Click += btnOk_Click;
        InitializeComplete();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        // scale up for hi DPI
        MinHeight = MaxHeight = 78;

        txtFilePath.Focus();
    }

    private void btnBrowse_Click(object? sender, EventArgs e)
        => this.InvokeAndForget(BrowseAsync);

    private async Task BrowseAsync()
    {
        FilePickerOpenOptions options = new() { AllowMultiple = true, Title = Text };
        IReadOnlyList<string> paths = await PortalPickerGuard.PickPathsAsync(this, options, Environment.CurrentDirectory, DesktopPortal);
        if (paths.Count > 0)
        {
            txtFilePath.Text = string.Join(' ', paths.Select(path => path.Quote()));
        }
    }

    private void btnOk_Click(object? sender, EventArgs e)
    {
        if (!string.IsNullOrEmpty(txtFilePath.Text))
        {
            UserInput = txtFilePath.Text;
            DialogResult = WinFormsShims.DialogResult.OK;
        }
        else
        {
            DialogResult = WinFormsShims.DialogResult.Cancel;
        }
    }
}
