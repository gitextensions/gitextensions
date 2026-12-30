using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;
using Microsoft.VisualStudio.Threading;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SettingsLayerRestorationTests
{
    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Settings_header_should_keep_the_source_trailing_row_only_when_layers_are_available(bool canSaveInsideRepo)
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        SettingsPageHeader header = new(new LayerPage(), canSaveInsideRepo);
        Window window = new() { Width = 1000, Height = 450, Content = header };
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Grid table = header.FindControl<Grid>("tableLayoutPanel2")!;
            (table.RowDefinitions[2].Height.Value * 1.5).Should().BeApproximately(canSaveInsideRepo ? 13 : 0, 0.01);
            Border line = header.FindControl<Border>("linePanel")!;
            ContentControl page = header.FindControl<ContentControl>("settingsPagePanel")!;
            double lineEnd = (line.TranslatePoint(default, header)!.Value.Y + line.Bounds.Height) * 1.5;
            ((page.TranslatePoint(default, header)!.Value.Y * 1.5) - lineEnd).Should().BeApproximately(canSaveInsideRepo ? 24 : 11, 0.5);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("LocalRB", false)]
    [TestCase("GlobalRB", false)]
    [TestCase("EffectiveRB", true)]
    public void Settings_header_should_restore_the_layer_for_its_page_type(string layer, bool readOnly)
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        SettingsPageHeader first = new(new LayerPage(), canSaveInsideRepo: true);
        first.FindControl<RadioButton>(layer)!.IsChecked = true;

        SettingsPageHeader reopened = new(new LayerPage(), canSaveInsideRepo: true);
        reopened.FindControl<RadioButton>(layer)!.IsChecked.Should().BeTrue();
        reopened.ReadOnly.Should().Be(readOnly);

        SettingsPageHeader otherType = new(new OtherLayerPage(), canSaveInsideRepo: true);
        otherType.GetTestAccessor().Effective.IsChecked.Should().BeTrue();

        SettingsPageHeader outsideRepository = new(new LayerPage(), canSaveInsideRepo: false);
        outsideRepository.GetTestAccessor().Global.IsChecked.Should().BeTrue();
        outsideRepository.GetTestAccessor().Effective.IsVisible.Should().BeFalse();
    }

    private class LayerPage : SettingsPageWithHeader, ILocalSettingsPage
    {
        public LayerPage()
            : base(EmptyServiceProvider.Instance)
        {
            InitializeComplete();
        }

        public void SetLocalSettings()
        {
        }

        public void SetEffectiveSettings()
        {
        }
    }

    private sealed class OtherLayerPage : LayerPage;
}
