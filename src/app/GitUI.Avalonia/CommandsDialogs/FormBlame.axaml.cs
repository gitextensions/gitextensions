using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitUIPluginInterfaces;

namespace GitUI.CommandsDialogs;

public partial class FormBlame : GitModuleForm
{
    public string? FileName { get; }

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormBlame()
    {
        InitializeComponent();
        InitializeComplete();
    }

    private FormBlame(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormBlame(IGitUICommands commands, string fileName, GitRevision? revision, int? initialLine = null)
        : this(commands)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return;
        }

        FileName = fileName;

        // Avalonia drops the WinForms children and controlToMask parameters, which have no
        // equivalent in BlameControl.LoadBlameAsync.
        _ = blameControl1.LoadBlameAsync(revision ?? Module.GetRevision(), fileName, revisionGridInfo: null, revisionGridFileUpdate: null, Module.FilesEncoding, initialLine, joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
        blameControl1.ConfigureRepositoryHostPlugin(PluginRegistry.TryGetGitHosterForModule(Module));
    }

    // WinForms wires the title to Load; Avalonia uses the runtime-load override.
    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormBlameLoad(this, e);
    }

    private void FormBlameLoad(object sender, EventArgs e)
    {
        Text = $"Blame ({FileName})";
    }
}
