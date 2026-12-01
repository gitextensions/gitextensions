using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GitCommands;
using GitExtUtils;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ScriptsEngine;

internal sealed partial class FormFilePrompt : GitExtensionsForm, IUserInputPrompt
{
    private long _browseRequestVersion;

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
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || !IsVisible)
        {
            return;
        }

        long request = ++_browseRequestVersion;
        string? previousInput = txtFilePath.Text;
        FilePickerOpenOptions options = new()
        {
            AllowMultiple = true,
            Title = Text,
            SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(Environment.CurrentDirectory),
        };
        if (!await PortalPickerGuard.IsAvailableAsync(DesktopPortal) || !IsVisible || request != _browseRequestVersion)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await PortalPickerGuard.OpenFilePickerAsync(topLevel.StorageProvider, options, DesktopPortal, OperatingSystem.IsLinux);
        string[] paths = [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];

        // The native chooser can reply after another request, after the prompt closes or after its input changes.
        if (paths.Length > 0 && IsVisible && request == _browseRequestVersion && txtFilePath.Text == previousInput)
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
