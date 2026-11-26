using GitExtensions.Extensibility.Git;

namespace GitUI.HelperDialogs;

public partial class FormEdit : GitModuleForm
{
    public FormEdit()
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormEdit(IGitUICommands commands, string text, string filename = "")
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        Viewer.UICommandsSource = this;
        InitializeComplete();
        Viewer.ViewText(filename, text);
        Viewer.IsReadOnly = false;
    }

    public bool IsReadOnly
    {
        get => Viewer.IsReadOnly;
        set => Viewer.IsReadOnly = value;
    }
}
