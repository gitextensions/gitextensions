using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitUIPluginInterfaces;

namespace GitUI.CommandsDialogs;

public partial class FormBlame : GitModuleForm
{
    public string? FileName { get; }

    private readonly SplitterManager _splitterManager = new(new AppSettingsPath("FormBlame"));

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

        _ = blameControl1.LoadBlameAsync(revision ?? Module.GetRevision(), children: null, fileName, revisionGridInfo: null, revisionGridFileUpdate: null, controlToMask: null, Module.FilesEncoding, initialLine, joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
        blameControl1.ConfigureRepositoryHostPlugin(PluginRegistry.TryGetGitHosterForModule(Module));
    }

    protected override void OnLoad(EventArgs e)
    {
        // Avalonia's x:Class does not set the window name.
        blameControl1.InitSplitterManager(new NestedSplitterManager(_splitterManager, Name ?? nameof(FormBlame)));
        _splitterManager.RestoreSplitters();
        base.OnLoad(e);
    }

    protected override void OnFormClosing(WindowClosingEventArgs e)
    {
        _splitterManager.SaveSplitters();
        base.OnFormClosing(e);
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
