using GitCommands.Remotes;
using GitExtUtils;

namespace GitUI.UserControls;

public partial class RemotesComboboxControl : GitModuleControl
{
    private readonly IConfigFileRemoteSettingsManager _remotesManager;

    public RemotesComboboxControl()
    {
        _remotesManager = ServiceProvider.GetRequiredService<IConfigFileRemoteSettingsManager>();
        InitializeComponent();
        InitializeComplete();
        AllowMultiselect = false;
    }

    public string SelectedRemote
    {
        get => comboBoxRemotes.Text;
        set => comboBoxRemotes.Text = value;
    }

    private bool _allowMultiselect;
    public bool AllowMultiselect
    {
        get { return _allowMultiselect; }
        set
        {
            _allowMultiselect = value;
            buttonSelectMultipleRemotes.Visible = _allowMultiselect;
            if (_allowMultiselect)
            {
                throw new NotImplementedException();
            }
        }
    }

    private void RemotesComboboxControl_Load(object sender, EventArgs e)
    {
        if (Site?.DesignMode is true)
        {
            return;
        }

        comboBoxRemotes.DataSource = _remotesManager.LoadRemotes(false).Select(x => x.Name).ToList();
    }
}
