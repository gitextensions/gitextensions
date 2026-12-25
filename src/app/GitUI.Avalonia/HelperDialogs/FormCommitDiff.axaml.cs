using GitExtensions.Extensibility.Git;

namespace GitUI.HelperDialogs;

public sealed partial class FormCommitDiff : GitModuleForm
{
    public FormCommitDiff()
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormCommitDiff(IGitUICommands commands, ObjectId objectId)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        InitializeComplete();

        CommitDiff.UICommandsSource = this;
        CommitDiff.TextChanged += (s, e) => Text = CommitDiff.Text;

        CommitDiff.SetRevision(objectId, fileToSelect: null);
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="e">The native window-closed event.</param>
    protected override void OnClosed(EventArgs e)
    {
        // Avalonia does not dispose child controls when their containing window closes.
        ((IDisposable)CommitDiff).Dispose();
        base.OnClosed(e);
    }
}
