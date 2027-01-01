using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Serialization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using GitExtensions.Platform.Desktop;
using GitExtensions.Plugins.GitImpact;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.CommitDialog;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.Compat;
using GitUI.Theming;
using GitUI.UserControls.RevisionGrid;
using ResourceManager;
using SkiaSharp;
using ColorHelper = GitExtUtils.GitUI.Theming.ColorHelper;
using DrawingColor = System.Drawing.Color;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class WindowAndDialogBaseTests
{
    [TestCase(typeof(FormBrowse), "OnFormClosed", typeof(GitExtensionsFormBase))]
    [TestCase(typeof(FormCommit), "OnFormClosed", typeof(GitExtensionsFormBase))]
    [TestCase(typeof(FormImpact), "OnFormClosed", typeof(GitExtensionsFormBase))]
    [TestCase(typeof(FormBrowse), "OnFormClosing", typeof(GitExtensionsForm))]
    [TestCase(typeof(FormSubmodules), "OnFormClosing", typeof(GitExtensionsForm))]
    [TestCase(typeof(FormBrowse), "OnActivated", typeof(GitExtensionsFormBase))]
    [TestCase(typeof(FormBrowse), "OnDeactivate", typeof(GitExtensionsFormBase))]
    public void Source_form_hooks_should_override_the_original_lifecycle_names(Type formType, string hookName, Type baseType)
    {
        MethodInfo? hook = formType.GetMethod(hookName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

        hook.Should().NotBeNull();
        hook!.IsFamily.Should().BeTrue();
        hook.GetBaseDefinition().DeclaringType.Should().Be(baseType);
    }

    [AvaloniaTest]
    public async Task Dispose_should_release_an_owned_modal_even_if_closing_would_be_cancelled()
    {
        ShellTestWindow owner = new();
        ShellTestWindow dialog = new();
        try
        {
            int closingCalls = 0;
            dialog.Closing += (_, e) =>
            {
                closingCalls++;
                e.Cancel = true;
            };
            owner.Show();
            Task<int> result = dialog.ShowDialog<int>(owner);

            ((IDisposable)owner).Dispose();

            owner.PlatformImpl.Should().BeNull();
            dialog.PlatformImpl.Should().BeNull();
            dialog.Owner.Should().BeNull();
            dialog.IsDialog.Should().BeFalse();
            closingCalls.Should().Be(0);
            (await result.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(0);
        }
        finally
        {
            dialog.PlatformImpl?.Dispose();
            owner.PlatformImpl?.Dispose();
        }
    }

    [AvaloniaTest]
    public void FormBrowse_preview_activation_should_not_require_repository_commands()
    {
        using AppSettingsTestScope settings = new();
        using FormBrowse form = new();
        try
        {
            form.Show();
            form.Activate();
            Dispatcher.UIThread.RunJobs();

            form.IsActive.Should().BeTrue();
            form.TryGetUICommands(out _).Should().BeFalse();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void GitModuleForm_preview_constructor_should_require_preview_or_unit_test_mode(bool preview, bool unitTestMode)
    {
        const BindingFlags staticProperties = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        PropertyInfo designFlag = typeof(Design).GetProperty(nameof(Design.IsDesignMode), staticProperties)!;
        bool previousUnitTestFlag = GitModuleForm.IsUnitTestActive;
        bool previousDesignFlag = Design.IsDesignMode;
        try
        {
            GitModuleForm.IsUnitTestActive = unitTestMode;
            designFlag.SetValue(null, preview);
            if (preview || unitTestMode)
            {
                using FormInit form = new();
                form.FindControl<Button>("Init").Should().NotBeNull();
            }
            else
            {
                Action openPreviewConstructor = () =>
                {
                    using FormInit form = new();
                };
                openPreviewConstructor.Should().Throw<InvalidOperationException>()
                    .WithMessage("This constructor is only to be called by the Avalonia previewer, and the translation unit tests.");

                using FormUpdates updates = new(new Version(1, 0));
                updates.FindControl<Button>("btnUpdateNow").Should().NotBeNull("an explicit runtime constructor can choose to run without a module");
            }
        }
        finally
        {
            designFlag.SetValue(null, previousDesignFlag);
            GitModuleForm.IsUnitTestActive = previousUnitTestFlag;
        }
    }

    [AvaloniaTest]
    [TestCase("", "_Create branch")]
    [TestCase("German", "Branch _erstellen")]
    public void TranslateItem_should_apply_the_current_catalog_to_the_requested_native_control(string language, string expected)
    {
        const string source = "_Create branch";
        using TranslationTestScope translationScope = new(language);
        using SingleItemTranslationForm form = new();
        Button translated = new() { Content = source };
        Button untouched = new() { Content = source };
        form.Content = new StackPanel { Children = { translated, untouched } };

        form.TranslateCreatedItem("cmdOk", translated);

        translated.Content.Should().Be(expected);
        untouched.Content.Should().Be(source);
    }

    [AvaloniaTest]
    [TestCase("flow", false)]
    [TestCase("grid", false)]
    [TestCase("border", true)]
    [TestCase("template", true)]
    public void GitExtensionsDialog_should_draw_the_source_footer_chrome(string panelKind, bool dark)
    {
        using GitExtensionsDialog dialog = panelKind switch
        {
            "flow" => new FormInit(),
            "grid" => new FormCreateBranch(),
            "template" => new FormCommitTemplateSettings(),
            _ => new FormCheckoutRevision(),
        };
        Control? main = dialog.FindControl<Control>("MainPanel");
        Control footer = dialog.FindControl<Control>("ControlsPanel")!;
        Avalonia.Application application = Avalonia.Application.Current!;
        ThemeVariant variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        bool hadResources = application.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? previousResources);
        ThemeSettings previousSettings = ThemeModule.Settings;
        Theme invariant = new ThemeRepository().GetInvariantTheme();
        DrawingColor panelColor = dark ? DrawingColor.FromArgb(22, 31, 39) : DrawingColor.FromArgb(237, 244, 249);
        DrawingColor controlLight = dark ? DrawingColor.FromArgb(54, 68, 85) : DrawingColor.FromArgb(195, 208, 218);
        Theme theme = new(
            new Dictionary<AppColor, DrawingColor> { [AppColor.PanelBackground] = panelColor },
            new Dictionary<KnownColor, DrawingColor> { [KnownColor.ControlLight] = controlLight },
            new ThemeId("dialog-chrome-test"));
        try
        {
            application.Resources.ThemeDictionaries[variant] = new ResourceDictionary();
            dialog.RequestedThemeVariant = variant;
            ThemeSettings settings = new(theme, invariant, ThemeVariations.None, useSystemVisualStyle: false);
            AvaloniaThemeResources.Apply(application, settings);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            main.Should().NotBeNull("the source main panel retains its original identity");
            GetBackground(main).Should().Be(AvaloniaThemeResources.ToMediaColor(panelColor));
            GetBackground(footer).Should().Be(AvaloniaThemeResources.ToMediaColor(controlLight.MakeDarkerBy(-0.04)));
            Border? divider = AdornerLayer.GetAdorner(footer) as Border;
            divider.Should().NotBeNull("the source draws a line at the top of the footer");
            if (divider is not null)
            {
                divider.IsHitTestVisible.Should().BeFalse();
                divider.Bounds.Height.Should().Be(1);
                divider.Bounds.Width.Should().Be(footer.Bounds.Width);
                Avalonia.VisualExtensions.TranslatePoint(divider, default, dialog).Should()
                    .Be(Avalonia.VisualExtensions.TranslatePoint(footer, default, dialog));
                GetBackground(divider).Should().Be(AvaloniaThemeResources.ToMediaColor(controlLight.MakeDarkerBy(0.04)));

                if (panelKind == "grid")
                {
                    DrawingColor changedPanel = DrawingColor.FromArgb(249, 237, 220);
                    DrawingColor changedLight = DrawingColor.FromArgb(224, 196, 170);
                    Theme changedTheme = new(
                        new Dictionary<AppColor, DrawingColor> { [AppColor.PanelBackground] = changedPanel },
                        new Dictionary<KnownColor, DrawingColor> { [KnownColor.ControlLight] = changedLight },
                        new ThemeId("dialog-chrome-updated-test"));
                    AvaloniaThemeResources.Apply(application, new ThemeSettings(changedTheme, invariant, ThemeVariations.None, useSystemVisualStyle: false));
                    Dispatcher.UIThread.RunJobs();
                    GetBackground(main).Should().Be(AvaloniaThemeResources.ToMediaColor(changedPanel));
                    GetBackground(footer).Should().Be(AvaloniaThemeResources.ToMediaColor(changedLight.MakeDarkerBy(-0.04)));
                    GetBackground(divider).Should().Be(AvaloniaThemeResources.ToMediaColor(changedLight.MakeDarkerBy(0.04)));
                }
            }
        }
        finally
        {
            dialog.Close();
            if (hadResources)
            {
                application.Resources.ThemeDictionaries[variant] = previousResources!;
            }
            else
            {
                application.Resources.ThemeDictionaries.Remove(variant);
            }

            ColorHelper.ThemeSettings = previousSettings;
        }

        static Avalonia.Media.Color? GetBackground(Control? control)
        {
            IBrush? brush = control switch
            {
                Panel panel => panel.Background,
                Border border => border.Background,
                Decorator { Child: Panel content } => content.Background,
                _ => null,
            };
            return (brush as ISolidColorBrush)?.Color;
        }
    }

    [AvaloniaTest]
    [TestCase(nameof(FormCreateBranch))]
    [TestCase(nameof(FormManageWorktree))]
    [TestCase(nameof(FormCreateWorktree))]
    [TestCase(nameof(FormRevisionFilter))]
    [TestCase(nameof(FormUpdates))]
    public void GitExtensionsDialog_should_paint_one_full_width_divider_at_the_footer_boundary(string name)
    {
        using JoinableTaskContextTestScope context = new();
        using GitExtensionsDialog dialog = name switch
        {
            nameof(FormCreateBranch) => new FormCreateBranch(),
            nameof(FormManageWorktree) => new FormManageWorktree(),
            nameof(FormCreateWorktree) => new FormCreateWorktree(),
            nameof(FormRevisionFilter) => new FormRevisionFilter(),
            _ => new FormUpdates(),
        };
        if (dialog is FormUpdates)
        {
            dialog.FindControl<Button>("btnUpdateNow")!.IsVisible = true;
        }

        Control main = dialog.FindControl<Control>("MainPanel")!;
        Control footer = dialog.FindControl<Control>("ControlsPanel")!;
        dialog.Resources["GitExtensionsDialogFooterDividerBrush"] = Avalonia.Media.Brushes.Magenta;
        dialog.Show();
        CheckDivider();

        if (dialog is FormManageWorktree)
        {
            double originalTop = main.Bounds.Bottom;
            dialog.Width += 100;
            dialog.Height += 60;
            CheckDivider();
            main.Bounds.Bottom.Should().BeGreaterThan(originalTop);

            double resizedTop = main.Bounds.Bottom;
            footer.MinHeight = footer.Bounds.Height + 12;
            CheckDivider();
            main.Bounds.Bottom.Should().BeLessThan(resizedTop);
        }

        void CheckDivider()
        {
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            using WriteableBitmap frame = dialog.CaptureRenderedFrame()
                ?? throw new AssertionException("The dialog did not render.");
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(stream)
                ?? throw new AssertionException("The dialog frame could not be decoded.");

            int y = (int)Math.Round(main.Bounds.Bottom, MidpointRounding.AwayFromZero);
            pixels.GetPixel(0, y).Should().Be(SKColors.Magenta, "the main panel ends at {0} and the footer starts at {1}", main.Bounds.Bottom, footer.Bounds.Top);
            Enumerable.Range(0, pixels.Width).Select(x => pixels.GetPixel(x, y)).Should().OnlyContain(
                color => color == SKColors.Magenta, "the divider spans the entire footer above the button margins");
            pixels.Pixels.Count(color => color == SKColors.Magenta).Should().Be(
                pixels.Width, "neither an existing frame nor a resized button panel should get a second line");
        }
    }

    [AvaloniaTest]
    public void InitializeComplete_should_reject_a_second_runtime_call()
    {
        using InitializationProbeForm form = new(initialize: true);

        Action completeAgain = form.Complete;

        completeAgain.Should().Throw<InvalidOperationException>().WithMessage("InitializeComplete already called.");
    }

    [AvaloniaTest]
    public void InitializeComplete_should_reject_a_second_control_runtime_call()
    {
        InitializationProbeControl control = new(initialize: true);
        using IDisposable lifetime = control;
        Action completeAgain = control.Complete;

        completeAgain.Should().Throw<InvalidOperationException>().WithMessage("InitializeComplete already called.");
    }

    [AvaloniaTest]
    public void GitExtensionsFormBase_should_require_initialization_before_opening()
    {
        using InitializationProbeForm form = new(initialize: false);
        try
        {
            Action show = () => form.Show();

            show.Should().Throw<Exception>().WithMessage("*InitializationProbeForm must call InitializeComplete*");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void TranslatedControl_should_require_initialization_before_loading()
    {
        InitializationProbeControl control = new(initialize: false);
        using IDisposable lifetime = control;
        Window window = new() { Content = control };
        try
        {
            Action show = () =>
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
            };

            show.Should().Throw<Exception>().WithMessage("*InitializationProbeControl must call InitializeComplete*");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void TranslatedControl_should_call_runtime_load_after_loaded_on_each_attachment()
    {
        InitializationProbeControl control = new(initialize: true);
        using IDisposable lifetime = control;
        Window window = new() { Content = control };
        control.Loaded += (_, _) => control.Events.Add("Loaded");
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.Events.Should().Equal("Loaded", "Runtime load");

            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            window.Content = control;
            Dispatcher.UIThread.RunJobs();
            control.Events.Should().Equal("Loaded", "Runtime load", "Loaded", "Runtime load");
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(500, 500)]
    [TestCase(50, 50)]
    public void FitWindowOnScreen_should_keep_a_window_with_the_required_screen_presence(int width, int height)
    {
        Rectangle screen = new(0, 0, 1920, 1080);
        Rectangle window = new(0, 0, width, height);

        WindowPositionManager.FitWindowOnScreen(window, [screen]).Should().Be(window.Location);
    }

    [TestCase(-500, 100, 500, 500, 0, 0)]
    [TestCase(1728, 100, 500, 500, 0, 0)]
    [TestCase(-192, 100, 500, 500, -192, 100)]
    public void FitWindowOnScreen_should_fall_back_only_when_less_than_ten_percent_is_visible(
        int x,
        int y,
        int width,
        int height,
        int expectedX,
        int expectedY)
    {
        Rectangle[] screens =
        [
            Rectangle.Empty,
            new Rectangle(0, 0, 1920, 1080)
        ];

        WindowPositionManager.FitWindowOnScreen(new Rectangle(x, y, width, height), screens)
            .Should().Be(new Point(expectedX, expectedY));
    }

    [TestCase("wayland-0", null, true, "wayland", false)]
    [TestCase("wayland-0", "Probe failed", true, "x11", true)]
    [TestCase(null, null, true, "x11", true)]
    [TestCase("wayland-0", "Probe failed", false, null, false)]
    [NonParallelizable]
    public void Selection_should_drive_window_positioning_and_conformance(string? display, string? failure, bool x11, string? report, bool canPosition)
    {
        LinuxDesktopBackend.Backend? previous = LinuxDesktopBackend.Selected;
        try
        {
            LinuxDesktopBackend.Selected = LinuxDesktopBackend.Select(display, ":0", _ => failure, _ => x11).Backend;
            WindowPositionManager.SupportsProgrammaticPositioning.Should().Be(canPosition);
            GitExtensions.Compat.WaylandConformanceProbe.SelectBackend(true, "wayland.json", display, "x11.json", ":0", LinuxDesktopBackend.Selected)
                .Should().Be(report);
            LinuxDesktopBackend.Selected = null;
            WindowPositionManager.SupportsProgrammaticPositioning.Should().BeTrue();
        }
        finally
        {
            LinuxDesktopBackend.Selected = previous;
        }
    }

    [Test]
    public void Window_positions_should_default_to_the_local_application_data_directory()
    {
        // parity-scaffolding: Check the real default without routing any reads or writes to the user's file.
        [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "ConfigFilePath")]
        static extern ref string DefaultPath(WindowPositionList instance);

        string path = DefaultPath(null!);
        Path.GetFileName(path).Should().Be("WindowPositions.xml");
        Path.GetDirectoryName(path).Should().Be(Path.TrimEndingDirectorySeparator(GitCommands.AppSettings.LocalApplicationDataPath.Value!));
        WindowPositionList.ConfigFilePathProvider().Should().NotBe(path);
    }

    [Test]
    [NonParallelizable]
    public void Window_positions_should_recover_a_missing_or_invalid_store_and_replace_the_exact_name()
    {
        using AppSettingsTestScope settings = new();
        string directory = Path.Combine(Path.GetDirectoryName(settings.WindowPositionPath)!, "positions");
        string path = Path.Combine(directory, "WindowPositions.xml");
        WindowPositionList.ConfigFilePathProvider = () => path;

        WindowPositionList list = WindowPositionList.Load()!;
        list.WindowPositions.Should().BeEmpty();
        Rectangle bounds = new(12, 34, 210, 180);
        list.AddOrUpdate(new WindowPosition(bounds, 96, WindowState.Normal, "Browse"));
        list.AddOrUpdate(new WindowPosition(bounds, 120, WindowState.Maximized, "Browse"));
        list.AddOrUpdate(new WindowPosition(bounds, 96, WindowState.Normal, "browse"));
        list.Save();

        WindowPositionList reloaded = WindowPositionList.Load()!;
        reloaded.WindowPositions.Should().HaveCount(2);
        reloaded.Get("Browse")!.DeviceDpi.Should().Be(120);
        reloaded.Get("Browse")!.State.Should().Be(WindowState.Maximized);
        reloaded.Get("browse")!.DeviceDpi.Should().Be(96);
        reloaded.Get("browse")!.Rect.Should().Be(bounds);

        File.WriteAllText(path, "invalid");
        WindowPositionList.Load()!.WindowPositions.Should().BeEmpty();
    }

    [Test]
    public void Window_position_XML_should_round_trip_the_shared_property_names_and_state_values()
    {
        XmlSerializer serializer = new(typeof(TestWindowPositionList));
        TestWindowPositionList expected = new();
        expected.AddOrUpdate(new WindowPosition(
            new Rectangle(10, 20, 640, 480),
            144,
            WindowState.Maximized,
            "FormBrowse"));
        using MemoryStream stream = new();

        serializer.Serialize(stream, expected);
        string xml = Encoding.UTF8.GetString(stream.ToArray());
        stream.Position = 0;
        TestWindowPositionList actual = (TestWindowPositionList)serializer.Deserialize(stream)!;

        xml.Should().Contain("<DeviceDpi>144</DeviceDpi>");
        xml.Should().Contain("<State>Maximized</State>");
        actual.Get("FormBrowse")!.Rect.Should().Be(new Rectangle(10, 20, 640, 480));
        actual.Get("FormBrowse")!.DeviceDpi.Should().Be(144);
        actual.Get("FormBrowse")!.State.Should().Be(WindowState.Maximized);
    }

    [AvaloniaTest]
    public void Restored_sizable_window_should_restore_logical_size_and_visible_position()
    {
        WindowPosition position = new(new Rectangle(100, 120, 500, 400), 120, WindowState.Normal, "MockForm");
        RecordingPositionManager manager = new(position);
        MockForm form = new(enablePositionRestore: true)
        {
            Width = 300,
            Height = 200,
            CanResize = true
        };
        GitExtensionsForm.GitExtensionsFormTestAccessor accessor = form.GetGitExtensionsFormTestAccessor();
        accessor.WindowPositionManager = manager;
        accessor.GetScreensWorkingArea = () => [new Rectangle(0, 0, 1920, 1080)];
        GetProgrammaticPositioning(form) = () => true;

        form.InvokeRestorePosition();

        form.Width.Should().Be(400);
        form.Height.Should().Be(320);
        form.WindowStartupLocation.Should().Be(WindowStartupLocation.Manual);
        form.Position.Should().Be(new Avalonia.PixelPoint(80, 96));
    }

    [AvaloniaTest]
    public void Restored_fixed_window_should_keep_designer_size()
    {
        WindowPosition position = new(new Rectangle(100, 120, 500, 400), 120, WindowState.Normal, "MockForm");
        RecordingPositionManager manager = new(position);
        MockForm form = new(enablePositionRestore: true)
        {
            Width = 300,
            Height = 200,
            CanResize = false
        };
        GitExtensionsForm.GitExtensionsFormTestAccessor accessor = form.GetGitExtensionsFormTestAccessor();
        accessor.WindowPositionManager = manager;
        accessor.GetScreensWorkingArea = () => [new Rectangle(0, 0, 1920, 1080)];

        form.InvokeRestorePosition();

        form.Width.Should().Be(300);
        form.Height.Should().Be(200);
    }

    [AvaloniaTest]
    public void Wayland_restore_should_keep_size_and_state_but_delegate_position_to_the_compositor()
    {
        WindowPosition position = new(new Rectangle(-5000, -5000, 600, 450), 144, WindowState.Normal, "MockForm");
        MockForm form = new(enablePositionRestore: true)
        {
            Width = 300,
            Height = 200,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        GitExtensionsForm.GitExtensionsFormTestAccessor accessor = form.GetGitExtensionsFormTestAccessor();
        accessor.WindowPositionManager = new RecordingPositionManager(position);
        accessor.GetScreensWorkingArea = () => [new Rectangle(0, 0, 1920, 1080)];
        GetProgrammaticPositioning(form) = () => false;

        form.InvokeRestorePosition();

        form.Width.Should().Be(400);
        form.Height.Should().Be(300);
        form.WindowStartupLocation.Should().Be(WindowStartupLocation.CenterScreen);
    }

    [AvaloniaTest]
    public void Closing_positioned_window_should_save_once()
    {
        RecordingPositionManager manager = new(position: null);
        MockForm form = new(enablePositionRestore: true);
        form.GetGitExtensionsFormTestAccessor().WindowPositionManager = manager;

        form.Show();
        form.Close();
        form.Close();

        manager.SaveCount.Should().Be(1);
    }

    [AvaloniaTest]
    [TestCase(1.25, false)]
    [TestCase(1.5, false)]
    [TestCase(2, false)]
    [TestCase(1.25, true)]
    [TestCase(1.5, true)]
    [TestCase(2, true)]
    public void Restore_bounds_should_keep_their_logical_size_when_only_the_monitor_DPI_changes(double scale, bool maximized)
    {
        MockForm form = new(enablePositionRestore: true) { Width = 500, Height = 300 };
        form.GetGitExtensionsFormTestAccessor().WindowPositionManager = new RecordingPositionManager(position: null);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Rectangle normalBounds = form.RestoreBounds;
            if (maximized)
            {
                form.WindowState = WindowState.Maximized;
            }

            form.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();

            form.RestoreBounds.Width.Should().Be((int)Math.Round(normalBounds.Width * scale));
            form.RestoreBounds.Height.Should().Be((int)Math.Round(normalBounds.Height * scale));
            WindowPosition saved = new(form.RestoreBounds, WindowPositionManager.GetDeviceDpi(form), WindowState.Normal, "MockForm");
            MockForm restored = new(enablePositionRestore: true);
            restored.GetGitExtensionsFormTestAccessor().WindowPositionManager = new RecordingPositionManager(saved);
            restored.Show();
            try
            {
                restored.Width.Should().BeApproximately(normalBounds.Width, 1);
                restored.Height.Should().BeApproximately(normalBounds.Height, 1);
            }
            finally
            {
                restored.Close();
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Base_window_should_raise_WinForms_lifecycle_once_and_in_order()
    {
        LifecycleForm form = new();

        form.Show();
        form.Hide();
        form.Show();

        form.Events.Should().Equal("Load", "RuntimeLoad", "Shown");
        form.Close();
    }

    [AvaloniaTest]
    public void HasClosed_should_be_set_before_derived_cleanup_and_stay_false_when_hidden()
    {
        using LifecycleForm form = new();
        form.Show();
        form.Hide();
        form.IsClosed.Should().BeFalse();

        form.Close();

        form.IsClosed.Should().BeTrue();
        form.WasClosedDuringCleanup.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false, false, WindowState.Minimized)]
    [TestCase(true, true, WindowState.Minimized)]
    [TestCase(true, false, WindowState.Normal)]
    public void Activation_should_restore_only_an_unowned_minimized_form_when_configured(bool restore, bool owned, WindowState expected)
    {
        using AppSettingsTestScope settings = new();
        GitCommands.AppSettings.WorkaroundActivateFromMinimize.Value = restore;
        using LifecycleForm owner = new();
        using LifecycleForm form = new();
        if (owned)
        {
            owner.Show();
            form.Show(owner);
        }
        else
        {
            form.Show();
        }

        form.RaiseNativeActivation(active: false);
        form.WindowState = WindowState.Minimized;
        form.WindowState.Should().Be(WindowState.Minimized);

        form.RaiseNativeActivation(active: true);

        form.WindowState.Should().Be(expected);
    }

    [Test]
    public Task Base_window_should_take_its_taskbar_default_from_the_forms_open_at_construction()
        => DedicatedHeadlessTestSession.RunAsync(() =>
        {
            // A first window requires a fresh process, including the headless window registry.
            ApplicationForms.GetWindows().Should().BeEmpty();
            using LifecycleForm first = new();
            first.ShowInTaskbar.Should().BeTrue();
            first.Show();

            using LifecycleForm second = new();
            second.ShowInTaskbar.Should().BeFalse();
            first.Close();
            second.ShowInTaskbar.Should().BeFalse();

            using LifecycleForm next = new();
            next.ShowInTaskbar.Should().BeTrue();

            return Task.CompletedTask;
        });

    [AvaloniaTest]
    public void Base_window_should_not_close_or_invoke_a_disabled_dialog_button([Values] bool disableParent)
    {
        Button accept = new() { IsEnabled = disableParent };
        Button cancel = new() { IsEnabled = disableParent };
        using LifecycleForm form = new()
        {
            Content = new StackPanel { IsEnabled = !disableParent, Children = { accept, cancel } },
            AcceptButton = accept,
            CancelButton = cancel
        };
        int clicks = 0;
        accept.Click += (_, _) => clicks++;
        cancel.Click += (_, _) => clicks++;
        form.Show();

        form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
        form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

        clicks.Should().Be(0);
        form.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Escape_should_leave_a_modal_form_without_a_cancel_action_open()
    {
        using LifecycleForm owner = new();
        using ModalForm dialog = new();
        owner.Show();
        bool openAfterEscape = false;
        Dispatcher.UIThread.Post(() =>
        {
            dialog.PressKey(Key.Escape, PhysicalKey.Escape);
            openAfterEscape = dialog.IsVisible;
            if (openAfterEscape)
            {
                dialog.Close();
            }
        });

        dialog.ShowDialog(owner).Should().Be(DialogResult.Cancel);
        openAfterEscape.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Escape_should_leave_a_modeless_form_without_a_cancel_action_open()
    {
        using LifecycleForm form = new();
        form.Show();

        form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

        form.IsVisible.Should().BeTrue();
        form.DialogResult.Should().Be(DialogResult.None);
    }

    [AvaloniaTest]
    public void Base_window_should_route_default_and_cancel_buttons_and_preserve_logical_size_across_DPI_changes()
    {
        MockForm form = new(enablePositionRestore: false)
        {
            Width = 500,
            Height = 300,
            Text = "Window title"
        };
        Button accept = new();
        Button cancel = new();
        int acceptClicks = 0;
        int cancelClicks = 0;
        accept.Click += (_, _) => acceptClicks++;
        cancel.Click += (_, _) => cancelClicks++;
        form.AcceptButton = accept;
        form.CancelButton = cancel;
        form.Show();
        try
        {
            accept.IsDefault.Should().BeTrue();
            form.Title.Should().Be("Window title");
            form.Icon.Should().NotBeNull();

            form.SetRenderScaling(2);
            form.Width.Should().Be(500);
            form.Height.Should().Be(300);

            form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, keySymbol: null);
            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, keySymbol: null);
            acceptClicks.Should().Be(1);
            cancelClicks.Should().Be(1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Escape_in_an_open_editable_drop_down_should_cancel_the_modal_window()
    {
        using MockForm owner = new(enablePositionRestore: false);
        ComboBox branches = new() { IsEditable = true, ItemsSource = new[] { "first", "second" }, SelectedIndex = 0 };
        using ModalForm dialog = new() { Content = branches };
        owner.Show();

        bool cancelledOnEscape = false;
        Dispatcher.UIThread.Post(() =>
        {
            branches.Focus();
            branches.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();

            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            cancelledOnEscape = !dialog.IsVisible;
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        });

        dialog.ShowDialog(owner).Should().Be(DialogResult.Cancel);
        cancelledOnEscape.Should().BeTrue("the modal window owns Escape while its editable drop-down is open");
        owner.IsEnabled.Should().BeTrue();
        branches.SelectedIndex.Should().Be(0);
    }

    [AvaloniaTest]
    public void Modal_window_should_keep_owner_center_startup_and_return_dialog_result()
    {
        MockForm owner = new(enablePositionRestore: false);
        ModalForm dialog = new()
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        owner.Show();
        try
        {
            Dispatcher.UIThread.Post(() => dialog.DialogResult = DialogResult.OK);

            DialogResult result = dialog.ShowDialog(owner);

            result.Should().Be(DialogResult.OK);
            dialog.OwnerObservedOnOpen.Should().BeSameAs(owner);
            dialog.WindowStartupLocation.Should().Be(WindowStartupLocation.CenterOwner);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Closing_a_modal_window_without_a_result_should_cancel_after_a_successful_close()
    {
        MockForm owner = new(enablePositionRestore: false);
        ConfirmingForm dialog = new();
        owner.Show();
        try
        {
            bool survivedVeto = false;
            DialogResult resultAfterVeto = DialogResult.Abort;
            DialogResult resultWhenClosed = DialogResult.None;
            dialog.Closed += (_, _) => resultWhenClosed = dialog.DialogResult;
            Dispatcher.UIThread.Post(() =>
            {
                dialog.Close();
                survivedVeto = dialog.IsVisible;
                resultAfterVeto = dialog.DialogResult;
                dialog.AllowClose = true;
                dialog.Close();
            });

            DialogResult result = dialog.ShowDialog(owner);

            survivedVeto.Should().BeTrue();
            resultAfterVeto.Should().Be(DialogResult.None);
            result.Should().Be(DialogResult.Cancel);
            resultWhenClosed.Should().Be(DialogResult.Cancel);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Cancelled_close_should_leave_window_open_until_confirmation_allows_it()
    {
        ConfirmingForm form = new()
        {
            MinWidth = 320,
            MinHeight = 180
        };
        form.Show();

        form.Close();
        form.IsVisible.Should().BeTrue();
        form.MinWidth.Should().Be(320);
        form.MinHeight.Should().Be(180);

        form.AllowClose = true;
        form.Close();
        form.IsVisible.Should().BeFalse();
        form.DialogResult.Should().Be(DialogResult.None);
    }

    [AvaloniaTest]
    public void Busy_and_wait_cursor_scopes_should_restore_prior_window_state_when_nested()
    {
        MockForm first = new(enablePositionRestore: false);
        MockForm second = new(enablePositionRestore: false)
        {
            Cursor = new Cursor(StandardCursorType.Cross)
        };
        first.Show();
        second.Show();
        try
        {
            Cursor? firstCursor = first.Cursor;
            Cursor? secondCursor = second.Cursor;

            using (FormBusyScope.Enter(first))
            {
                first.IsEnabled.Should().BeFalse();
                first.Cursor.Should().NotBe(firstCursor);
                Cursor? busyCursor = first.Cursor;
                Cursor helpCursor = new(StandardCursorType.Help);

                using (FormBusyScope.Enter(first, helpCursor))
                {
                    first.Cursor.Should().BeSameAs(helpCursor);
                }

                first.Cursor.Should().BeSameAs(busyCursor);
            }

            first.IsEnabled.Should().BeTrue();
            first.Cursor.Should().BeSameAs(firstCursor);
            second.Cursor.Should().BeSameAs(secondCursor);
        }
        finally
        {
            first.Close();
            second.Close();
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_supportsProgrammaticPositioning")]
    private static extern ref Func<bool> GetProgrammaticPositioning(GitExtensionsForm form);

    private sealed class MockForm : GitExtensionsForm
    {
        public MockForm(bool enablePositionRestore)
            : base(enablePositionRestore)
        {
            InitializeComplete();
        }

        public void InvokeRestorePosition()
        {
            RestorePosition();
        }
    }

    private sealed class RecordingPositionManager(WindowPosition? position) : IWindowPositionManager
    {
        public int SaveCount { get; private set; }

        public WindowPosition? LoadPosition(Window form)
            => position;

        public void SavePosition(Window form)
            => SaveCount++;
    }

    private sealed class InitializationProbeForm : GitExtensionsFormBase
    {
        public InitializationProbeForm(bool initialize)
        {
            if (initialize)
            {
                InitializeComplete();
            }
        }

        public void Complete() => InitializeComplete();
    }

    private sealed class InitializationProbeControl : TranslatedControl
    {
        public InitializationProbeControl(bool initialize)
        {
            if (initialize)
            {
                InitializeComplete();
            }
        }

        public List<string> Events { get; } = [];

        public void Complete() => InitializeComplete();

        protected override void OnRuntimeLoad()
        {
            base.OnRuntimeLoad();
            Events.Add("Runtime load");
        }
    }

    private sealed class SingleItemTranslationForm : GitExtensionsFormBase
    {
        public SingleItemTranslationForm()
        {
            Name = nameof(FormCreateBranch);
            InitializeComplete();
        }

        public void TranslateCreatedItem(string itemName, object item) => TranslateItem(itemName, item);
    }

    private sealed class ModalForm : GitExtensionsFormBase
    {
        public ModalForm()
        {
            InitializeComplete();
        }

        public WindowBase? OwnerObservedOnOpen { get; private set; }

        protected override void OnOpened(EventArgs e)
        {
            OwnerObservedOnOpen = Owner;
            base.OnOpened(e);
        }
    }

    private sealed class LifecycleForm : GitExtensionsFormBase
    {
        public LifecycleForm()
        {
            InitializeComplete();
        }

        public List<string> Events { get; } = [];

        public bool IsClosed => HasClosed;

        public bool WasClosedDuringCleanup { get; private set; }

        protected override void OnClosed(EventArgs e)
        {
            WasClosedDuringCleanup = HasClosed;
            base.OnClosed(e);
        }

        protected override void OnLoad(EventArgs e)
            => Events.Add("Load");

        protected override void OnRuntimeLoad(EventArgs e)
            => Events.Add("RuntimeLoad");

        protected override void OnShown(EventArgs e)
            => Events.Add("Shown");
    }

    private sealed class ConfirmingForm : GitExtensionsFormBase
    {
        public ConfirmingForm()
        {
            InitializeComplete();
        }

        public bool AllowClose { get; set; }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            e.Cancel = !AllowClose;
            base.OnClosing(e);
        }
    }

    public sealed class TestWindowPositionList : WindowPositionList
    {
        public TestWindowPositionList()
        {
        }
    }
}
