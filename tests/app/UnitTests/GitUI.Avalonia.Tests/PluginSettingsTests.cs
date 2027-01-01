using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.GitHub3;
using GitUI;
using GitUI.BuildServerIntegration;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.SettingsDialog.Plugins;
using GitUI.Compat;
using GitUI.Properties;
using GitUIPluginInterfaces.BuildServerIntegration;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[NonParallelizable]
public sealed class PluginSettingsTests
{
    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Failed_plugin_should_copy_its_diagnostic_only_when_the_error_is_accepted(bool accept)
    {
        InvalidOperationException exception = new("Unable to load \"GitExtensions.ExamplePlugin\".");
        FailedPluginWrapper plugin = new(exception);
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo clipboardField = typeof(WinFormsShims.ShimHost).GetField("_clipboard", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? originalHost = hostField.GetValue(null);
        object? originalClipboard = clipboardField.GetValue(null);
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        WinFormsShims.IClipboard clipboard = Substitute.For<WinFormsShims.IClipboard>();
        string text = string.Format(TranslatedStrings.FailedToLoadPluginPopupText, exception);
        host.Show(null, text, TranslatedStrings.FailedToLoadPlugin, WinFormsShims.MessageBoxButtons.OKCancel,
            WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1)
            .Returns(accept ? WinFormsShims.DialogResult.OK : WinFormsShims.DialogResult.Cancel);
        WinFormsShims.ShimHost.MessageBoxHost = host;
        WinFormsShims.ShimHost.Clipboard = clipboard;
        try
        {
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            GitUIEventArgs args = new(ownerForm: null, commands, new Lazy<IReadOnlyList<IGitRef>>(() => []));
            plugin.Execute(args).Should().BeFalse();

            plugin.Name.Should().Contain("GitExtensions.ExamplePlugin");
            plugin.Icon!.PlatformImage.Should().BeSameAs(Images.Bug);
            host.Received(1).Show(null, text, TranslatedStrings.FailedToLoadPlugin, WinFormsShims.MessageBoxButtons.OKCancel,
                WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1);
            if (accept)
            {
                clipboard.Received(1).SetText(exception.ToString());
            }
            else
            {
                clipboard.DidNotReceiveWithAnyArgs().SetText(default!);
            }
        }
        finally
        {
            hostField.SetValue(null, originalHost);
            clipboardField.SetValue(null, originalClipboard);
        }
    }

    [AvaloniaTest]
    public void Generic_renderer_should_load_and_save_builtin_setting_models()
    {
        TestSettingsSource settings = new() { SettingLevel = SettingLevel.Global };
        BoolSetting boolSetting = new("Enabled", defaultValue: false);
        StringSetting stringSetting = new("Command", "default");
        ChoiceSetting choiceSetting = new("Mode", ["one", "two"], "one");
        NumberSetting<int> numberSetting = new("Interval", 10);
        PasswordSetting passwordSetting = new("Token", "fallback");

        settings.SetValue("Enabled", null);
        settings.SetValue("Command", string.Empty);
        settings.SetValue("Mode", "two");
        settings.SetValue("Interval", "42");
        settings.SetValue("Token", "secret");

        PluginSettingBinding boolBinding = PluginSettingControlFactory.Create(boolSetting);
        PluginSettingBinding stringBinding = PluginSettingControlFactory.Create(stringSetting);
        PluginSettingBinding choiceBinding = PluginSettingControlFactory.Create(choiceSetting);
        PluginSettingBinding numberBinding = PluginSettingControlFactory.Create(numberSetting);
        PluginSettingBinding passwordBinding = PluginSettingControlFactory.Create(passwordSetting);
        foreach (PluginSettingBinding binding in new[]
                 {
                     boolBinding,
                     stringBinding,
                     choiceBinding,
                     numberBinding,
                     passwordBinding,
                 })
        {
            binding.Load(settings);
        }

        ((CheckBox)boolBinding.Control).IsChecked.Should().BeNull();
        ((TextBox)stringBinding.Control).Text.Should().Be("<empty string>");
        ((ComboBox)choiceBinding.Control).SelectedItem.Should().Be("two");
        ((NumericUpDown)numberBinding.Control).Value.Should().Be(42);
        ((TextBox)passwordBinding.Control).PasswordChar.Should().Be('\u25CF');

        ((CheckBox)boolBinding.Control).IsChecked = true;
        ((TextBox)stringBinding.Control).Text = " fetch --all ";
        ((ComboBox)choiceBinding.Control).SelectedItem = "one";
        ((NumericUpDown)numberBinding.Control).Value = 60;
        ((TextBox)passwordBinding.Control).Text = "updated";
        foreach (PluginSettingBinding binding in new[]
                 {
                     boolBinding,
                     stringBinding,
                     choiceBinding,
                     numberBinding,
                     passwordBinding,
                 })
        {
            binding.Save(settings);
        }

        settings.GetValue("Enabled").Should().Be("true");
        settings.GetValue("Command").Should().Be("fetch --all");
        settings.GetValue("Mode").Should().Be("one");
        settings.GetValue("Interval").Should().Be("60");
        settings.GetValue("Token").Should().Be("updated");
    }

    [AvaloniaTest]
    public void Generic_renderer_should_adapt_pseudo_and_custom_headless_controls()
    {
        PseudoSetting pseudoSetting = new("Warning text", height: 80);
        PluginSettingBinding pseudoBinding = PluginSettingControlFactory.Create(pseudoSetting);
        pseudoBinding.Load(new TestSettingsSource());

        TextBox pseudoText = pseudoBinding.Control.Should().BeOfType<TextBox>().Subject;
        pseudoText.Text.Should().Be("Warning text");
        pseudoText.IsReadOnly.Should().BeTrue();
        pseudoText.AcceptsReturn.Should().BeTrue();
        pseudoText.Height.Should().Be(80);

        TestCustomSetting customSetting = new();
        PluginSettingBinding customBinding = PluginSettingControlFactory.Create(customSetting);
        customBinding.Load(new TestSettingsSource());
        TextBox customText = customBinding.Control.Should().BeOfType<TextBox>().Subject;
        customText.Text.Should().Be("loaded");
        customText.Text = "saved";
        customBinding.Save(new TestSettingsSource());
        customSetting.Binding.SavedText.Should().Be("saved");
    }

    [AvaloniaTest]
    public void Generic_renderer_should_forward_headless_link_activation()
    {
        bool activated = false;
        WinFormsShims.LinkLabel model = new() { Text = "Open token page" };
        model.Click += (_, _) => activated = true;
        PluginSettingBinding binding = PluginSettingControlFactory.Create(new PseudoSetting(model));

        binding.Load(new TestSettingsSource());

        HyperlinkButton link = binding.Control.Should().BeOfType<HyperlinkButton>().Subject;
        link.Content.Should().Be("Open token page");
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        activated.Should().BeTrue();
    }

    [AvaloniaTest]
    public void GitHub_plugin_settings_and_icon_should_materialize_portably()
    {
        GitHub3Plugin plugin = new();
        PluginSettingBinding[] bindings = plugin.GetSettings()
            .Select(PluginSettingControlFactory.Create)
            .ToArray();

        foreach (PluginSettingBinding binding in bindings)
        {
            binding.Load(new TestSettingsSource { SettingLevel = SettingLevel.Global });
        }

        bindings.Should().HaveCount(6);
        bindings[1].Control.Should().BeOfType<HyperlinkButton>()
            .Which.Content.Should().Be("Generate a GitHub personal access token");
        bindings[2].Control.Should().BeOfType<HyperlinkButton>()
            .Which.Content.Should().Be("Manage GitHub personal access token");
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public void Generic_renderer_should_create_native_credentials_fields()
    {
        CredentialsSetting setting = new("Credentials", "Credentials", () => Path.GetTempPath());

        PluginSettingBinding binding = PluginSettingControlFactory.Create(setting);

        Grid control = binding.Control.Should().BeOfType<Grid>().Subject;
        control.GetLogicalDescendants().OfType<TextBox>().Should().HaveCount(2);
        control.GetLogicalDescendants().OfType<TextBox>().Last().PasswordChar.Should().Be('\u25CF');
        control.GetLogicalDescendants().OfType<TextBlock>().Select(label => label.Text).Should().Equal(
            "User name",
            "API token/Password");
    }

    [Test]
    public void Build_server_credentials_should_round_trip_through_the_git_credential_payload()
    {
        BuildServerCredentials expected = new()
        {
            BuildServerCredentialsType = BuildServerCredentialsType.BearerToken,
            Username = "ignored-user",
            Password = "ignored-password",
            BearerToken = "token\nwith=special-values",
        };

        BuildServerCredentials? actual = BuildServerCredentialStore.Deserialize(
            BuildServerCredentialStore.Serialize(expected));

        actual.Should().BeEquivalentTo(expected);
    }

    [AvaloniaTest]
    public void Plugin_icon_provider_should_materialize_an_embedded_portable_png()
    {
        Avalonia.Media.IImage? icon = PluginIconProvider.GetIcon(new EmbeddedIconPlugin());

        icon.Should().NotBeNull();
        icon!.Size.Width.Should().BeGreaterThan(0);
        icon.Size.Height.Should().BeGreaterThan(0);
    }

    [AvaloniaTest]
    public void FormSettings_should_register_plugin_root_and_settings_page()
    {
        IGitPlugin plugin = CreatePlugin();
        AddPlugin(plugin);
        try
        {
            FormSettings form = new();
            FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.InitializePages();

            accessor.SettingsTreeView.SettingsPages.OfType<PluginsSettingsGroup>().Should().ContainSingle();
            accessor.SettingsTreeView.SettingsPages.OfType<PluginRootIntroductionPage>().Should().ContainSingle();
            PluginSettingsPage page = accessor.SettingsTreeView.SettingsPages
                .OfType<PluginSettingsPage>()
                .Single(candidate => candidate.GetTitle() == plugin.Name);
            page.PageReference.Should().Be(new SettingsPageReferenceByType(plugin.GetType()));
            Grid table = page.FindControl<Grid>("tableLayoutPanel1")!;
            Grid settings = table.Children.OfType<Grid>().Should().ContainSingle().Subject;
            Control[] editors = [.. settings.Children.Where(control => Grid.GetColumn(control) == 1)];
            editors.Should().HaveCount(2);

            form.GotoPage(page.PageReference);
            SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
            header.GetTestAccessor().Page.Should().BeSameAs(page);

            ITranslation translation = Substitute.For<ITranslation>();
            translation.TranslateItem(
                    nameof(DistributedSettingsPage),
                    "_stringSettingPlaceholder",
                    "Text",
                    Arg.Any<Func<string>>())
                .Returns("translated {0}");
            page.TranslateItems(translation);
            TextBox stringControl = editors[1].Should().BeOfType<TextBox>().Subject;
            stringControl.PlaceholderText.Should().Be("translated <empty string>");

            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                form.CaptureRenderedFrame().Should().NotBeNull();
            }
            finally
            {
                form.GotoPage(GeneralSettingsPage.GetPageReference());
                form.Close();
            }
        }
        finally
        {
            RemovePlugin(plugin);
        }
    }

    [AvaloniaTest]
    public void PluginSettingsPage_should_apply_input_and_state_handlers_to_generated_settings()
    {
        using AppSettingsTestScope settings = new();
        PluginSettingsPage page = PluginSettingsPage.CreateSettingsPageFromPlugin(
            Substitute.For<ISettingsPageHost>(), CreatePlugin(), EmptyServiceProvider.Instance);
        using InitializedTestForm form = new() { Content = page.GuiControl, Width = 600, Height = 360 };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox editor = page.GetLogicalDescendants().OfType<TextBox>().Single();
        editor.Focus().Should().BeTrue();
        editor.Text = "src/Foo-bar";
        editor.SelectAll();
        form.KeyPress(Key.Left, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowLeft, keySymbol: null);
        editor.SelectedText.Should().Be("src/");

        ComponentStateDriver driver = new(form);
        driver.Inspect(page);
        driver.Issues.Should().BeEmpty();
        driver.Controls.Should().BeGreaterThanOrEqualTo(2);
        driver.Passed.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false, "having settings")]
    [TestCase(true, "having settings, enumerable")]
    public void PluginSettingsPage_should_identify_the_failed_settings_stage(bool deferred, string expected)
    {
        IGitPlugin plugin = CreatePlugin();
        InvalidOperationException failure = new("Invalid plugin setting");
        plugin.GetSettings().Returns(_ => deferred ? EnumerateSettings() : throw failure);
        Action create = () => PluginSettingsPage.CreateSettingsPageFromPlugin(
            Substitute.For<ISettingsPageHost>(), plugin, EmptyServiceProvider.Instance);

        ExternalOperationException error = create.Should().Throw<ExternalOperationException>().Which;
        error.InnerException.Should().BeSameAs(failure);
        error.Command.Should().Be($"Cannot load settings for plugin {plugin.Name}: {expected}");
        return;

        IEnumerable<ISetting> EnumerateSettings()
        {
            yield return new BoolSetting("Enabled", false);
            throw failure;
        }
    }

    private static IGitPlugin CreatePlugin()
    {
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        plugin.Id.Returns(new Guid("A930F097-34F3-47F8-8978-4319B49026CF"));
        plugin.Name.Returns("Portable test plugin");
        plugin.Description.Returns("Portable test plugin");
        plugin.HasSettings.Returns(true);
        plugin.Icon.Returns(new WinFormsShims.Image { PlatformImage = Images.Plugin });
        plugin.GetSettings().Returns(
        [
            new BoolSetting("Enabled", false),
            new StringSetting("Command", "git status"),
        ]);
        return plugin;
    }

    private static void AddPlugin(IGitPlugin plugin)
    {
        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Add(plugin);
        }
    }

    private static void RemovePlugin(IGitPlugin plugin)
    {
        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Remove(plugin);
        }
    }

    private sealed class TestSettingsSource : SettingsSource
    {
        private readonly Dictionary<string, string?> _values = [];

        public override string? GetValue(string name)
            => _values.GetValueOrDefault(name);

        public override void SetValue(string name, string? value)
            => _values[name] = value;
    }

    private sealed class TestCustomSetting : ISetting
    {
        internal TestCustomBinding Binding { get; } = new();

        public string Name => "Custom";

        public string Caption => "Custom caption";

        public ISettingControlBinding CreateControlBinding() => Binding;
    }

    private sealed class EmbeddedIconPlugin : GitPluginBase
    {
        internal EmbeddedIconPlugin()
            : base(hasSettings: false)
        {
            Id = new Guid("3CA36A4F-C7B5-44ED-853A-220020E6E0EA");
            Name = "Embedded icon plugin";
            Description = Name;
        }

        public override bool Execute(GitUIEventArgs args) => false;
    }

    private sealed class TestCustomBinding : ISettingControlBinding
    {
        private readonly WinFormsShims.TextBox _control = new();

        internal string? SavedText { get; private set; }

        public WinFormsShims.Control GetControl() => _control;

        public void LoadSetting(SettingsSource settings) => _control.Text = "loaded";

        public void SaveSetting(SettingsSource settings) => SavedText = _control.Text;

        public string Caption() => "Custom caption";

        public ISetting GetSetting() => throw new NotSupportedException();
    }
}
