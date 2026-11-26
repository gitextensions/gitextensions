using Avalonia.Controls;
using GitCommands.Remotes;

namespace GitUI.UserControls;

public sealed partial class RemotesComboboxControl : GitModuleControl
{
    public RemotesComboboxControl()
    {
        InitializeComponent();

        // The visual attachment makes the parent commands source available to the load handler.
        AttachedToVisualTree += RemotesComboboxControl_Load;
        InitializeComplete();
        AllowMultiselect = false;
    }

    private bool _remotesLoaded;

    public string SelectedRemote
    {
        get => comboBoxRemotes.Text ?? string.Empty;
        set
        {
            comboBoxRemotes.SelectedItem = comboBoxRemotes.Items
                .OfType<string>()
                .FirstOrDefault(remote => StringComparer.OrdinalIgnoreCase.Equals(remote, value));
            comboBoxRemotes.Text = value;
        }
    }

    private bool _allowMultiselect;

    public bool AllowMultiselect
    {
        get => _allowMultiselect;
        set
        {
            _allowMultiselect = value;
            buttonSelectMultipleRemotes.IsVisible = value;
            if (value)
            {
                throw new NotImplementedException();
            }
        }
    }

    private void RemotesComboboxControl_Load(object? sender, EventArgs e)
    {
        if (_remotesLoaded || Design.IsDesignMode)
        {
            return;
        }

        ConfigFileRemoteSettingsManager remotesManager = new(() => Module);
        comboBoxRemotes.ItemsSource = remotesManager.LoadRemotes(false).Select(remote => remote.Name).ToList();
        _remotesLoaded = true;
    }
}
