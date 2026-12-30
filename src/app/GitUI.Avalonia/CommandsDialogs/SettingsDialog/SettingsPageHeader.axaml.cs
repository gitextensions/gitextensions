using Avalonia;
using Avalonia.Controls;
using GitUI.Compat;
using ResourceManager;
using RadioButton = GitUI.Compat.WinFormsEvents.RadioButton;

namespace GitUI.CommandsDialogs.SettingsDialog;

public interface IGlobalSettingsPage : ISettingsPage
{
    void SetGlobalSettings();
}

public interface ILocalSettingsPage : IGlobalSettingsPage
{
    void SetLocalSettings();

    void SetEffectiveSettings();
}

public interface IDistributedSettingsPage : ILocalSettingsPage
{
    void SetDistributedSettings();
}

public interface IGitConfigSettingsPage : ILocalSettingsPage
{
    void SetSystemSettings();
}

public sealed partial class SettingsPageHeader : TranslatedControl
{
    private static readonly Dictionary<Type, string> _lastSelectedLayerByPageType = [];

    private readonly SettingsPageWithHeader? _page;

    public SettingsPageHeader()
        : this(page: null, canSaveInsideRepo: false)
    {
    }

    public SettingsPageHeader(SettingsPageWithHeader? page, bool canSaveInsideRepo)
    {
        InitializeComponent();
        _page = page;
        GlobalRB.CheckedChanged += GlobalRB_CheckedChanged;
        InitializeComplete();

        if (page is not null)
        {
            settingsPagePanel.Content = page;
            ConfigureHeader(canSaveInsideRepo);
        }

        // The lazily created source header inherits autoscaling: its fixed padding, margins and line are device pixels.
        double trailingRowPixels = tableLayoutPanel2.RowDefinitions[2].Height.Value;
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            double horizontal = 3 / scale;
            double vertical = 4 / scale;
            ((Grid)Content!).Margin = new Thickness(0, vertical, 0, 0);
            tableLayoutPanel2.Margin = new Thickness(0, 0, 0, 7 / scale);
            tableLayoutPanel2.RowDefinitions[2].Height = new GridLength(trailingRowPixels / scale);
            linePanel.Height = vertical;
            linePanel.Margin = new Thickness(horizontal, vertical);
            flowLayoutPanel1.Margin = new Thickness(horizontal, vertical, horizontal, 0);
            label1.Margin = new Thickness(horizontal, 0);
            tableLayoutPanel1.Margin = new Thickness(horizontal, vertical);
            foreach (Control child in tableLayoutPanel1.Children)
            {
                child.Margin = new Thickness(horizontal, child is RadioButton ? vertical : 0);
            }
        });
    }

    public bool ReadOnly
    {
        get => !settingsPagePanel.IsEnabled;
        private set => settingsPagePanel.IsEnabled = !value;
    }

    private void ConfigureHeader(bool canSaveInsideRepo)
    {
        if (!canSaveInsideRepo || _page is not ILocalSettingsPage localSettingsPage)
        {
            GlobalRB.IsChecked = true;
            SetVisible(false, EffectiveRB, arrowLocal, LocalRB, arrowDistributed, DistributedRB, arrowGlobal, arrowSystem, SystemRB);
            tableLayoutPanel2.RowDefinitions[2].Height = new GridLength(0);
            return;
        }

        WireLocalSettingsEvents(localSettingsPage);

        if (localSettingsPage is IDistributedSettingsPage distributedSettingsPage)
        {
            WireDistributedSettingsEvent(distributedSettingsPage);
        }
        else
        {
            SetVisible(false, DistributedRB, arrowDistributed);
        }

        if (localSettingsPage is IGitConfigSettingsPage gitConfigSettingsPage)
        {
            WireSystemSettingsEvent(gitConfigSettingsPage);
        }
        else
        {
            SetVisible(false, SystemRB, arrowSystem);
        }

        EffectiveRB.IsChecked = true;
        ReadOnly = true;

        Type pageType = localSettingsPage.GetType();
        RadioButton[] layerButtons = [EffectiveRB, LocalRB, DistributedRB, GlobalRB, SystemRB];

        if (_lastSelectedLayerByPageType.TryGetValue(pageType, out string? lastLayerName))
        {
            RadioButton? lastLayer = layerButtons.FirstOrDefault(rb => rb.IsVisible && rb.Name == lastLayerName);
            if (lastLayer is not null)
            {
                lastLayer.IsChecked = true;
            }
        }

        foreach (RadioButton layerButton in layerButtons)
        {
            layerButton.CheckedChanged += (s, e) =>
            {
                if (layerButton.IsChecked == true)
                {
                    _lastSelectedLayerByPageType[pageType] = layerButton.Name!;
                }
            };
        }
    }

    private void WireLocalSettingsEvents(ILocalSettingsPage localSettingsPage)
    {
        LocalRB.CheckedChanged += (_, _) =>
        {
            if (LocalRB.IsChecked == true)
            {
                localSettingsPage.SetLocalSettings();
                ReadOnly = false;
            }
        };
        EffectiveRB.CheckedChanged += (_, _) =>
        {
            bool selected = EffectiveRB.IsChecked == true;
            double opacity = selected ? 1 : 0;
            arrowLocal.Opacity = opacity;
            arrowDistributed.Opacity = opacity;
            arrowGlobal.Opacity = opacity;
            arrowSystem.Opacity = opacity;
            if (selected)
            {
                localSettingsPage.SetEffectiveSettings();
                ReadOnly = true;
            }
        };
    }

    private void WireDistributedSettingsEvent(IDistributedSettingsPage distributedSettingsPage)
    {
        DistributedRB.CheckedChanged += (_, _) =>
        {
            if (DistributedRB.IsChecked == true)
            {
                distributedSettingsPage.SetDistributedSettings();
                ReadOnly = false;
            }
        };
    }

    private void WireSystemSettingsEvent(IGitConfigSettingsPage gitConfigSettingsPage)
    {
        SystemRB.CheckedChanged += (_, _) =>
        {
            if (SystemRB.IsChecked == true)
            {
                gitConfigSettingsPage.SetSystemSettings();
                ReadOnly = true;
            }
        };
    }

    private void GlobalRB_CheckedChanged(object? sender, EventArgs e)
    {
        if (GlobalRB.IsChecked == true)
        {
            _page?.SetGlobalSettings();
            ReadOnly = false;
        }
    }

    private static void SetVisible(bool visible, params Control[] controls)
    {
        foreach (Control control in controls)
        {
            control.IsVisible = visible;
        }
    }
}
