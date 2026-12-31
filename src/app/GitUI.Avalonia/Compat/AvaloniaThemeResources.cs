using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using GitExtensions.Platform;
using GitExtUtils.GitUI.Theming;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.Theming;
using DrawingColor = System.Drawing.Color;
using MediaColor = Avalonia.Media.Color;

namespace GitUI.Compat;

/// <summary>
///  Projects the framework-neutral Git Extensions theme into Avalonia resources.
/// </summary>
internal static class AvaloniaThemeResources
{
    internal const string AppColorPrefix = "GitExtensionsAppColor";
    internal const string KnownColorPrefix = "GitExtensionsKnownColor";

    internal static readonly DrawingColor BuildInProgressSelected = DrawingColor.FromArgb(130, 180, 240);

    // Keep this list explicit: adding an AppColor must fail the theming-capability tests until
    // the Avalonia resource boundary deliberately accepts it.
    internal static IReadOnlyList<AppColor> MappedAppColors { get; } =
    [
        AppColor.PanelBackground,
        AppColor.EditorBackground,
        AppColor.LineNumberBackground,
        AppColor.AuthoredHighlight,
        AppColor.Selection,
        AppColor.HighlightAllOccurences,
        AppColor.InactiveSelectionHighlight,
        AppColor.GraphBranch1,
        AppColor.GraphBranch2,
        AppColor.GraphBranch3,
        AppColor.GraphBranch4,
        AppColor.GraphBranch5,
        AppColor.GraphBranch6,
        AppColor.GraphBranch7,
        AppColor.GraphBranch8,
        AppColor.GraphNonRelativeBranch,
        AppColor.Branch,
        AppColor.RemoteBranch,
        AppColor.Tag,
        AppColor.OtherTag,
        AppColor.DiffSection,
        AppColor.AnsiTerminalBlackForeNormal,
        AppColor.AnsiTerminalBlackBackNormal,
        AppColor.AnsiTerminalBlackForeBold,
        AppColor.AnsiTerminalBlackBackBold,
        AppColor.AnsiTerminalRedForeNormal,
        AppColor.AnsiTerminalRedBackNormal,
        AppColor.AnsiTerminalRedForeBold,
        AppColor.AnsiTerminalRedBackBold,
        AppColor.AnsiTerminalGreenForeNormal,
        AppColor.AnsiTerminalGreenBackNormal,
        AppColor.AnsiTerminalGreenForeBold,
        AppColor.AnsiTerminalGreenBackBold,
        AppColor.AnsiTerminalYellowForeNormal,
        AppColor.AnsiTerminalYellowBackNormal,
        AppColor.AnsiTerminalYellowForeBold,
        AppColor.AnsiTerminalYellowBackBold,
        AppColor.AnsiTerminalBlueForeNormal,
        AppColor.AnsiTerminalBlueBackNormal,
        AppColor.AnsiTerminalBlueForeBold,
        AppColor.AnsiTerminalBlueBackBold,
        AppColor.AnsiTerminalMagentaForeNormal,
        AppColor.AnsiTerminalMagentaBackNormal,
        AppColor.AnsiTerminalMagentaForeBold,
        AppColor.AnsiTerminalMagentaBackBold,
        AppColor.AnsiTerminalCyanForeNormal,
        AppColor.AnsiTerminalCyanBackNormal,
        AppColor.AnsiTerminalCyanForeBold,
        AppColor.AnsiTerminalCyanBackBold,
        AppColor.AnsiTerminalWhiteForeNormal,
        AppColor.AnsiTerminalWhiteBackNormal,
        AppColor.AnsiTerminalWhiteForeBold,
        AppColor.AnsiTerminalWhiteBackBold,
    ];

    // This is the complete SystemColors inventory consumed by the WinForms GitUI source.
    // The source audit fails when that inventory changes without a matching semantic resource.
    internal static IReadOnlyList<KnownColor> MappedSystemColors { get; } =
    [
        KnownColor.ActiveCaption,
        KnownColor.AppWorkspace,
        KnownColor.ButtonFace,
        KnownColor.Control,
        KnownColor.ControlDark,
        KnownColor.ControlDarkDark,
        KnownColor.ControlLight,
        KnownColor.ControlLightLight,
        KnownColor.ControlText,
        KnownColor.GradientActiveCaption,
        KnownColor.GrayText,
        KnownColor.Highlight,
        KnownColor.HighlightText,
        KnownColor.HotTrack,
        KnownColor.InactiveCaption,
        KnownColor.Info,
        KnownColor.InfoText,
        KnownColor.Window,
        KnownColor.WindowFrame,
        KnownColor.WindowText,
    ];

    public static void Apply(Application application, ThemeSettings settings)
        => ApplyPalette(application, settings, AppPlatform.WindowsHighlight);

    internal static void ApplyPalette(Application application, ThemeSettings settings, DrawingColor? lightToolStripHighlight)
    {
        // WinForms applies its color mode before ColorHelper resolves the system color pairs.
        ThemeSettings adaptationSettings = CreatePortableAdaptationSettings(settings);
        ColorHelper.ThemeSettings = adaptationSettings;
        bool isDark = settings.Theme.SystemColorMode == GitExtensions.Shims.WinForms.SystemColorMode.Dark;
        ResourceDictionary resources = GetThemeResources(application, isDark ? ThemeVariant.Dark : ThemeVariant.Light);

        foreach (AppColor name in MappedAppColors)
        {
            DrawingColor color = ResolveAppColor(settings, name);
            PublishColor(resources, AppColorPrefix + name, color);
        }

        foreach (KnownColor name in MappedSystemColors)
        {
            PublishColor(resources, KnownColorPrefix + name, ResolveSystemColor(settings, name));
        }

        DrawingColor panel = ResolveAppColor(settings, AppColor.PanelBackground);
        DrawingColor editor = ResolveAppColor(settings, AppColor.EditorBackground);
        DrawingColor window = ResolveSystemColor(settings, KnownColor.Window);
        DrawingColor commitMessageBackground = window.MakeDarkerBy(0.04);
        DrawingColor selection = ResolveAppColor(settings, AppColor.Selection);
        DrawingColor windowText = ResolveSystemColor(settings, KnownColor.WindowText);
        DrawingColor grayText = ResolveSystemColor(settings, KnownColor.GrayText);
        DrawingColor control = ResolveSystemColor(settings, KnownColor.Control);
        DrawingColor controlText = ResolveSystemColor(settings, KnownColor.ControlText);
        DrawingColor sourceControlText = isDark ? DrawingColor.FromArgb(240, 240, 240) : controlText;
        DrawingColor controlDark = ResolveSystemColor(settings, KnownColor.ControlDark);
        DrawingColor controlLight = ResolveSystemColor(settings, KnownColor.ControlLight);
        DrawingColor dialogControlsBackground = controlLight.MakeDarkerBy(-0.04);
        DrawingColor dialogFooterDivider = controlLight.MakeDarkerBy(0.04);
        DrawingColor readOnlyTextInputBackground = isDark ? controlLight : control;
        DrawingColor dataGridViewGridLine = isDark
            ? DrawingColor.FromArgb(40, 40, 40)
            : DrawingColor.FromArgb(100, 100, 100);
        DrawingColor menu = ResolveSystemColor(settings, KnownColor.Menu);
        DrawingColor menuText = ResolveSystemColor(settings, KnownColor.MenuText);
        DrawingColor commitEditorBackground = isDark ? controlLight : window;
        DrawingColor textInputBackground = isDark ? controlLight : window;
        DrawingColor nativeGroupBoxBorder = DrawingColor.FromArgb(220, 220, 220);
        DrawingColor nativeButtonBackground = isDark
            ? DrawingColor.FromArgb(51, 51, 51)
            : DrawingColor.FromArgb(253, 253, 253);
        DrawingColor nativeButtonBorder = isDark
            ? DrawingColor.FromArgb(155, 155, 155)
            : DrawingColor.FromArgb(208, 208, 208);
        DrawingColor systemButtonPressedBackground = DrawingColor.FromArgb(204, 228, 247);
        DrawingColor nativeButtonPressedBackground = isDark
            ? DrawingColor.FromArgb(102, 102, 102)
            : systemButtonPressedBackground;
        DrawingColor nativeButtonPressedBorder = isDark
            ? DrawingColor.FromArgb(160, 160, 160)
            : DrawingColor.FromArgb(0, 84, 153);
        DrawingColor nativeButtonDisabledBackground = isDark
            ? DrawingColor.FromArgb(51, 51, 51)
            : DrawingColor.FromArgb(249, 249, 249);
        DrawingColor nativeButtonDisabledBorder = isDark
            ? DrawingColor.FromArgb(55, 55, 55)
            : DrawingColor.FromArgb(233, 233, 233);
        DrawingColor nativeButtonDisabledForeground = isDark
            ? DrawingColor.FromArgb(204, 204, 204)
            : DrawingColor.FromArgb(160, 160, 160);

        // Win32's dark system tabs keep the same face on selection and hover. ThemeFix paints its own tabs otherwise.
        bool darkSystemTabs = isDark && settings.UseSystemVisualStyle;
        DrawingColor nativeTabBorder = darkSystemTabs
            ? DrawingColor.Black
            : isDark ? DrawingColor.FromArgb(59, 59, 59) : DrawingColor.FromArgb(229, 229, 229);
        DrawingColor nativeTabSelectedBackground = settings.UseSystemVisualStyle
            ? darkSystemTabs ? DrawingColor.FromArgb(51, 51, 51) : DrawingColor.FromArgb(249, 249, 249)
            : window;
        DrawingColor nativeTabUnselectedBackground = settings.UseSystemVisualStyle
            ? darkSystemTabs ? nativeTabSelectedBackground : DrawingColor.FromArgb(243, 243, 243)
            : control;
        DrawingColor nativeTabPageBackground = isDark ? control : DrawingColor.FromArgb(249, 249, 249);
        DrawingColor highlight = ResolveSystemColor(settings, KnownColor.Highlight);
        DrawingColor highlightText = ResolveSystemColor(settings, KnownColor.HighlightText);
        DrawingColor dataGridViewSelectionBackground = highlight;
        DrawingColor inactiveSelection = ResolveSystemColor(settings, KnownColor.InactiveCaption);
        DrawingColor inactiveSelectionText = ResolveSystemColor(settings, KnownColor.InactiveCaptionText);
        DrawingColor info = ResolveSystemColor(settings, KnownColor.Info);
        DrawingColor infoText = ResolveSystemColor(settings, KnownColor.InfoText);
        DrawingColor sectionBorder = isDark
            ? DrawingColor.FromArgb(47, 47, 47)
            : DrawingColor.FromArgb(224, 224, 224);
        DrawingColor separatorShadow = ResolveNativeSystemColor(isDark, KnownColor.ButtonShadow);
        DrawingColor separatorWindow = ResolveNativeSystemColor(isDark, KnownColor.Window);
        DrawingColor separatorDark = DrawingColor.FromArgb(
            ((separatorShadow.R * 70) + (separatorWindow.R * 30) + 50) / 100,
            ((separatorShadow.G * 70) + (separatorWindow.G * 30) + 50) / 100,
            ((separatorShadow.B * 70) + (separatorWindow.B * 30) + 50) / 100);

        // OtherColors uses AdaptBackColor for these invariant values. The resolved results
        // are published explicitly because Avalonia resources are produced per theme rather
        // than through WinForms' ambient static-color initialization.
        DrawingColor otherBackground = isDark
            ? DrawingColor.FromArgb(53, 53, 53)
            : DrawingColor.FromArgb(251, 251, 251);
        DrawingColor mergeConflicts = DrawingColor.FromArgb(230, 99, 99).AdaptBackColor(adaptationSettings);

        // Native TreeView resolves its dotted hierarchy renderer to the same #6D6D6D
        // pixels in the paired light, dark, and custom WinForms captures.
        DrawingColor treeConnector = DrawingColor.FromArgb(109, 109, 109);
        DrawingColor refLabelBackground = isDark ? ColorHelper.Lerp(panel, DrawingColor.Black, 0.36f) : panel;
        DrawingColor removedBackground = ResolveAppColor(settings, AppColor.AnsiTerminalRedBackNormal);
        DrawingColor addedBackground = ResolveAppColor(settings, AppColor.AnsiTerminalGreenBackNormal);
        DrawingColor removedForeground = ResolveAppColor(settings, AppColor.AnsiTerminalRedForeNormal);
        DrawingColor addedForeground = ResolveAppColor(settings, AppColor.AnsiTerminalGreenForeNormal);
        DrawingColor movedRemovedForeground = ResolveAppColor(settings, AppColor.AnsiTerminalMagentaForeNormal);
        DrawingColor movedAddedForeground = ResolveAppColor(settings, AppColor.AnsiTerminalBlueForeNormal);
        DrawingColor dimmedRemovedBackground = removedBackground.DimColor().DimColor();
        DrawingColor dimmedAddedBackground = addedBackground.DimColor().DimColor();
        DrawingColor resetSoft = DrawingColor.FromArgb(128, 255, 128);
        DrawingColor resetMixed = DrawingColor.FromArgb(255, 255, 128);
        DrawingColor resetHard = DrawingColor.FromArgb(255, 128, 128);
        DrawingColor warningPanel = DrawingColor.FromArgb(230, 99, 99).AdaptBackColor(adaptationSettings);
        DrawingColor interactiveAction = DrawingColor.LightSkyBlue.AdaptBackColor(adaptationSettings);
        DrawingColor interactiveConflict = DrawingColor.Orange.AdaptBackColor(adaptationSettings);
        DrawingColor commitSummaryTags = DrawingColor.LightSteelBlue.AdaptBackColor(adaptationSettings);
        DrawingColor commitSummaryBranches = DrawingColor.LightSalmon.AdaptBackColor(adaptationSettings);
        if (isDark)
        {
            resetSoft = resetSoft.DimColor();
            resetMixed = resetMixed.DimColor();
            resetHard = resetHard.DimColor();
        }

        DrawingColor alternatingRow = panel.MakeDarkerBy(isDark ? -0.018 : 0.025);

        // subject/body colors are hardcoded to be correct relative each other,
        // subject color should be emphasied compared to body, selected vs unselected etc.

        // relativeNonSelectedSubject: SystemColors.ControlText
        DrawingColor revisionNonRelativeSubject = isDark
            ? DrawingColor.FromArgb(192, 192, 192) // de-emphasised light grey on dark background
            : grayText;
        DrawingColor revisionNonRelativeSelectedSubject = isDark
            ? DrawingColor.FromArgb(235, 235, 215) // near-white with warm tint on blue selection
            : DrawingColor.FromArgb(188, 188, 188);

        // relativeNonSelectedBody: SystemColors.GrayText
        DrawingColor revisionSelectedBody = isDark
            ? DrawingColor.FromArgb(170, 170, 150) // warm mid-grey on blue selection
            : DrawingColor.FromArgb(188, 188, 188); // same as _nonRelativeSelectedSubjectColor
        DrawingColor revisionNonRelativeBody = isDark
            ? DrawingColor.FromArgb(130, 130, 130) // darker grey than subject, further de-emphasised
            : DrawingColor.FromArgb(152, 152, 152);
        DrawingColor revisionNonRelativeSelectedBody = isDark
            ? DrawingColor.FromArgb(170, 170, 150) // same as relativeSelectedBody — consistent on selection
            : DrawingColor.FromArgb(161, 161, 161);
        DrawingColor blameHighlight = isDark
            ? editor.MakeDarkerBy(-0.06)
            : ResolveSystemColor(settings, KnownColor.ControlLight);
        DrawingColor[] blameAges =
        [
            DrawingColor.FromArgb(247, 252, 245).AdaptBackColor(),
            DrawingColor.FromArgb(199, 233, 192).AdaptBackColor(),
            DrawingColor.FromArgb(161, 217, 155).AdaptBackColor(),
            DrawingColor.FromArgb(116, 196, 118).AdaptBackColor(),
            DrawingColor.FromArgb(65, 171, 93).AdaptBackColor(),
            DrawingColor.FromArgb(35, 139, 69).AdaptBackColor(),
            DrawingColor.FromArgb(0, 68, 27).AdaptBackColor(),
        ];

        SetBrush(resources, "ThemeBackgroundBrush", panel);
        SetBrush(resources, "ThemeForegroundBrush", windowText);
        SetBrush(resources, "ThemeBorderLowBrush", sectionBorder);
        SetBrush(resources, "GitExtensionsPanelBackgroundBrush", panel);
        SetBrush(resources, "GitExtensionsWindowTextBrush", windowText);
        SetBrush(resources, "GitExtensionsPlaceholderForegroundBrush", DrawingColor.FromArgb(153, windowText));
        SetBrush(resources, "GitExtensionsSeparatorBackgroundBrush", DrawingColor.FromArgb(102, windowText));
        SetBrush(resources, "GitExtensionsTransparentBrush", DrawingColor.Transparent);
        SetBrush(resources, "GitExtensionsHotkeyAssignedForegroundBrush", DrawingColor.Red.AdaptForeColor(window));
        SetBrush(resources, "GitExtensionsWindowErrorForegroundBrush", DrawingColor.Red.AdaptForeColor(window));
        SetBrush(resources, "GitExtensionsNativeLinkForegroundBrush", DrawingColor.Blue.AdaptForeColor(control));
        SetBrush(resources, "GitExtensionsNativeLinkActiveBrush", DrawingColor.Red.AdaptForeColor(control));
        SetBrush(resources, "GitExtensionsControlErrorForegroundBrush", DrawingColor.Red.AdaptForeColor(control));

        // Dark native progress uses window text for a value and highlight for the moving marquee.
        DrawingColor progressGreen = DrawingColor.FromArgb(15, 123, 15);
        SetBrush(resources, "GitExtensionsNativeProgressForegroundBrush", isDark ? windowText : progressGreen);
        SetBrush(resources, "GitExtensionsNativeProgressMarqueeBrush", isDark ? highlight : progressGreen);
        SetBrush(resources, "GitExtensionsNativeProgressTrackBrush", isDark ? panel : DrawingColor.FromArgb(230, 230, 230));
        SetBrush(resources, "GitExtensionsNativeProcessOutputBackgroundBrush", isDark ? editor : ResolveNativeSystemColor(false, KnownColor.Info));
        SetBrush(resources, "GitExtensionsWindowBackgroundBrush", window);

        foreach (DrawingColor status in new[]
        {
            DrawingColor.LightGreen, DrawingColor.DarkGreen, DrawingColor.Red, DrawingColor.DarkRed,
            BuildInProgressSelected, DrawingColor.Blue, DrawingColor.OrangeRed, DrawingColor.LightGray, DrawingColor.Gray,
        })
        {
            SetBrush(resources, BuildStatusKey(status), status.AdaptForeColor(panel));
        }

        // DashboardTheme mixes WinForms system roles and fixed palette entries. Publish both in the active dictionary.
        DashboardTheme dashboard = isDark ? DashboardTheme.Dark : DashboardTheme.Light;
        string[] roles = ["LogoBackground", "StartBackground", "ContributeBackground", "LinkForeground",
            "LinkHoverForeground", "Heading", "Branch", "HeaderBackground", "SearchBackground"];
        foreach (string role in roles)
        {
            SetBrush(resources, "GitExtensionsDashboard" + role + "Brush", ResolveDashboardColor(settings, dashboard, role));
        }

        resources["GitExtensionsDashboardBackdropBrush"] = DashboardBackdrop(dashboard);

        SetBrush(resources, "GitExtensionsCommitEditorBackgroundBrush", commitEditorBackground);
        SetBrush(resources, "GitExtensionsCommitEditorErrorForegroundBrush", DrawingColor.Red.AdaptForeColor(commitEditorBackground));
        SetBrush(resources, "GitExtensionsTextInputBackgroundBrush", textInputBackground);
        SetBrush(resources, "GitExtensionsDialogControlsBackgroundBrush", dialogControlsBackground);
        SetBrush(resources, "GitExtensionsDialogFooterDividerBrush", dialogFooterDivider);
        SetBrush(resources, "GitExtensionsReadOnlyTextInputBackgroundBrush", readOnlyTextInputBackground);

        // These source consumers use raw SystemColors/SystemBrushes, unlike the
        // configurable KnownColor resources. A custom CSS override must not cross
        // that boundary or turn tree search/disabled gutter paint into editor selection.
        SetBrush(resources, "GitExtensionsNativeTreeSearchBackgroundBrush", ResolveNativeSystemColor(isDark, KnownColor.Info));
        SetBrush(resources, "GitExtensionsNativeTreeSearchForegroundBrush", ResolveNativeSystemColor(isDark, KnownColor.InfoText));
        SetBrush(resources, "GitExtensionsNativeTreeDefaultBackgroundBrush", ResolveNativeSystemColor(isDark, KnownColor.Window));
        SetBrush(resources, "GitExtensionsNativeDisabledGutterBackgroundBrush", ResolveNativeSystemColor(isDark, KnownColor.InactiveBorder));
        SetBrush(resources, "GitExtensionsNativeDisabledEditBackgroundBrush", ResolveNativeSystemColor(isDark, isDark ? KnownColor.ControlLight : KnownColor.Control));
        SetBrush(resources, "GitExtensionsNativeDisabledNumberEditBackgroundBrush", ResolveNativeSystemColor(isDark, isDark ? KnownColor.Window : KnownColor.Control));
        SetBrush(resources, "GitExtensionsNativeDisabledRichEditBackgroundBrush", isDark ? ResolveNativeSystemColor(true, KnownColor.ControlDark) : control);

        // RichEdit's non-client edge retains the system bevel even when the app themes its client area.
        SetBrush(application.Resources, "GitExtensionsNativeRichEditOuterShadowBrush", ResolveNativeSystemColor(false, KnownColor.ControlDark));
        SetBrush(application.Resources, "GitExtensionsNativeRichEditInnerShadowBrush", ResolveNativeSystemColor(false, KnownColor.ControlDarkDark));
        SetBrush(application.Resources, "GitExtensionsNativeRichEditOuterLightBrush", ResolveNativeSystemColor(false, KnownColor.ControlLightLight));
        SetBrush(application.Resources, "GitExtensionsNativeRichEditInnerLightBrush", ResolveNativeSystemColor(false, KnownColor.ControlLight));

        // The disabled native date picker keeps the system window and gray text even in a dark dialog.
        SetBrush(resources, "GitExtensionsNativeDisabledDateBackgroundBrush", ResolveNativeSystemColor(false, KnownColor.Window));
        SetBrush(resources, "GitExtensionsNativeDisabledEditForegroundBrush", ResolveNativeSystemColor(false, KnownColor.GrayText));
        SetBrush(resources, "GitExtensionsNativeGrayTextBrush", ResolveNativeSystemColor(isDark, KnownColor.GrayText));
        SetBrush(resources, "GitExtensionsNativeDiscussionSurfaceBrush", ResolveNativeSystemColor(isDark, KnownColor.Control));
        SetBrush(resources, "GitExtensionsNativeDiscussionTextBrush", ResolveNativeSystemColor(isDark, KnownColor.ControlText));
        SetBrush(resources, "GitExtensionsNativeDiscussionHeadingBrush", ResolveNativeSystemColor(isDark, KnownColor.ControlLight));
        SetBrush(resources, "GitExtensionsNativeDiscussionAuthorBrush", ResolveNativeSystemColor(isDark, KnownColor.Highlight));
        SetBrush(resources, "GitExtensionsCleanupPreviewBackgroundBrush", isDark ? controlLight : control);
        SetBrush(resources, "GitExtensionsDataGridViewGridLineBrush", dataGridViewGridLine);
        SetBrush(resources, "GitExtensionsDataGridViewFrameBrush", ResolveNativeSystemColor(isDark, KnownColor.ControlText));

        // ThemeFix.SetupDataGridView disables visual styles. The unstyled header uses
        // the native Control face, while styled headers retain the system header surface.
        MediaColor headerBackground = settings.UseSystemVisualStyle
            && application.TryGetResource("GitExtensionsNativeListHeaderBackgroundBrush", isDark ? ThemeVariant.Dark : ThemeVariant.Light, out object? header)
            && header is ISolidColorBrush styledHeader
                ? styledHeader.Color
                : ToMediaColor(ResolveNativeSystemColor(isDark, settings.UseSystemVisualStyle ? KnownColor.Window : KnownColor.Control));
        SetBrush(resources, "GitExtensionsDataGridViewHeaderBackgroundBrush", headerBackground);

        // DataGridView check cells are painted by the native checkbox renderer in both application themes.
        SetBrush(resources, "GitExtensionsGridCheckBackgroundBrush", ResolveNativeSystemColor(false, KnownColor.Window));
        SetBrush(resources, "GitExtensionsGridCheckSelectedBrush", ResolveNativeSystemColor(false, KnownColor.Highlight));
        SetBrush(resources, "GitExtensionsGridCheckGlyphBrush", ResolveNativeSystemColor(false, KnownColor.HighlightText));
        SetBrush(resources, "GitExtensionsNativeGroupBoxBorderBrush", nativeGroupBoxBorder);
        SetBrush(resources, "GitExtensionsNativeButtonBackgroundBrush", nativeButtonBackground);
        SetBrush(resources, "GitExtensionsNativeButtonBorderBrush", nativeButtonBorder);
        SetBrush(resources, "GitExtensionsNativeButtonFocusBorderBrush", isDark ? nativeButtonBorder : ResolveNativeSystemColor(false, KnownColor.Highlight));

        SetBrush(resources, "GitExtensionsNativeButtonFocusCueBrush", DrawingColor.Black);
        SetBrush(resources, "GitExtensionsNativeButtonPointerOverBorderBrush", isDark ? nativeButtonBorder : ResolveNativeSystemColor(false, KnownColor.Highlight));

        // WinForms dark buttons keep a separate accept-button outline even while disabled.
        SetBrush(resources, "GitExtensionsNativeDefaultButtonBorderBrush", isDark ? nativeButtonBorder : ResolveNativeSystemColor(false, KnownColor.Highlight));
        SetBrush(resources, "GitExtensionsNativeButtonInnerBorderBrush", isDark ? nativeButtonPressedBorder : DrawingColor.Transparent);
        SetBrush(resources, "GitExtensionsNativeDisabledDefaultButtonBorderBrush", nativeButtonDisabledBorder);
        SetBrush(resources, "GitExtensionsNativeButtonPressedBackgroundBrush", nativeButtonPressedBackground);
        SetBrush(resources, "GitExtensionsNativeButtonPressedBorderBrush", nativeButtonPressedBorder);
        SetBrush(resources, "GitExtensionsNativeButtonDisabledBackgroundBrush", nativeButtonDisabledBackground);

        // ThemeFix changes Standard buttons to Flat in dark mode, exposing Designer BackColor.
        resources["GitExtensionsControlDarkActionBrush"] = resources[isDark ? "GitExtensionsKnownColorControlDarkBrush" : "GitExtensionsNativeButtonBackgroundBrush"];
        resources["GitExtensionsControlDarkDisabledActionBrush"] = resources[isDark ? "GitExtensionsKnownColorControlDarkBrush" : "GitExtensionsNativeButtonDisabledBackgroundBrush"];
        SetBrush(resources, "GitExtensionsNativeButtonDisabledBorderBrush", nativeButtonDisabledBorder);
        SetBrush(resources, "GitExtensionsNativeButtonDisabledForegroundBrush", isDark ? nativeButtonDisabledForeground : ResolveNativeSystemColor(false, KnownColor.GrayText));
        SetBrush(resources, "GitExtensionsNativeSecondaryButtonDisabledForegroundBrush", nativeButtonDisabledForeground);
        resources["GitExtensionsNativeFlatButtonDarkMode"] = isDark;
        SetBrush(resources, "GitExtensionsNativeFlatButtonBackgroundBrush", isDark ? nativeButtonBackground : control);
        SetBrush(resources, "GitExtensionsNativeFlatButtonHoverBackgroundBrush", isDark ? DrawingColor.FromArgb(69, 69, 69) : LowFlatButtonColor(control));
        SetBrush(resources, "GitExtensionsNativeFlatButtonPressedBackgroundBrush", isDark ? nativeButtonPressedBackground : LowFlatButtonColor(ResolveSystemColor(settings, KnownColor.ControlLightLight)));
        SetBrush(resources, "GitExtensionsNativeFlatButtonDisabledBackgroundBrush", isDark ? nativeButtonDisabledBackground : control);
        SetBrush(resources, "GitExtensionsNativeFlatButtonBorderBrush", isDark ? nativeButtonBorder : DrawingColor.Transparent);
        SetBrush(resources, "GitExtensionsNativeFlatButtonHoverBorderBrush", isDark ? nativeButtonBorder : DrawingColor.Transparent);
        SetBrush(resources, "GitExtensionsNativeFlatButtonPressedBorderBrush", isDark ? nativeButtonPressedBorder : DrawingColor.Transparent);
        SetBrush(resources, "GitExtensionsNativeFlatButtonDisabledBorderBrush", isDark ? nativeButtonDisabledBorder : DrawingColor.Transparent);
        SetBrush(resources, "GitExtensionsNativeFlatButtonFocusBrush", isDark ? DrawingColor.Black : ResolveSystemColor(settings, KnownColor.ControlDark));
        SetBrush(resources, "GitExtensionsNativeTabBorderBrush", nativeTabBorder);

        // The Win32 tab overflow arrows are themed by the system up/down control.
        // Browse's dark stylesheet changes the tab strip without recoloring that control.
        // Shell path completion uses the system list palette independently of the app theme.
        SetBrush(application.Resources, "GitExtensionsDirectorySuggestionsBackgroundBrush", ResolveNativeSystemColor(false, KnownColor.Window));
        SetBrush(application.Resources, "GitExtensionsDirectorySuggestionsForegroundBrush", ResolveNativeSystemColor(false, KnownColor.WindowText));
        SetBrush(application.Resources, "GitExtensionsDirectorySuggestionsBorderBrush", ResolveNativeSystemColor(false, KnownColor.ControlDark));

        SetBrush(application.Resources, "GitExtensionsNativeTabArrowBackgroundBrush", ResolveNativeSystemColor(false, KnownColor.Window));
        SetBrush(application.Resources, "GitExtensionsNativeTabArrowBorderBrush", ResolveNativeSystemColor(false, KnownColor.ControlDark));
        SetBrush(application.Resources, "GitExtensionsNativeTabArrowBrush", ResolveNativeSystemColor(false, KnownColor.ControlText));
        SetBrush(application.Resources, "GitExtensionsNativeTabArrowDisabledBrush", ResolveNativeSystemColor(false, KnownColor.GrayText));
        SetBrush(application.Resources, "GitExtensionsNativeTabArrowActiveBrush", ResolveNativeSystemColor(false, KnownColor.ControlLight));
        SetBrush(resources, "GitExtensionsNativeTabSelectedBackgroundBrush", nativeTabSelectedBackground);
        SetBrush(resources, "GitExtensionsNativeTabUnselectedBackgroundBrush", nativeTabUnselectedBackground);
        SetBrush(resources, "GitExtensionsBrowseTabSelectedBackgroundBrush", nativeTabSelectedBackground);
        SetBrush(resources, "GitExtensionsBrowseTabUnselectedBackgroundBrush", nativeTabUnselectedBackground);

        SetBrush(resources, "GitExtensionsNativeTabHoverBackgroundBrush", settings.UseSystemVisualStyle
            ? darkSystemTabs ? nativeTabSelectedBackground : DrawingColor.FromArgb(237, 237, 237)
            : ColorHelper.Lerp(control, ResolveSystemColor(settings, KnownColor.HotTrack), 64f / 255f));
        SetBrush(resources, "GitExtensionsNativeTabPageBackgroundBrush", nativeTabPageBackground);
        SetBrush(resources, "GitExtensionsNativeTabPageEdgeBrush", settings.UseSystemVisualStyle && !isDark ? nativeTabUnselectedBackground : nativeTabBorder);
        SetBrush(resources, "GitExtensionsCommitMessageBackgroundBrush", commitMessageBackground);
        SetBrush(resources, "GitExtensionsControlBackgroundBrush", control);
        SetBrush(resources, "GitExtensionsControlForegroundBrush", controlText);
        SetBrush(resources, "GitExtensionsSourceControlTextBrush", sourceControlText);
        SetBrush(resources, "GitExtensionsControlBorderBrush", controlDark);
        SetBrush(resources, "GitExtensionsControlPointerOverBackgroundBrush", controlLight);
        SetBrush(resources, "GitExtensionsControlPressedBackgroundBrush", controlDark);
        SetBrush(resources, "GitExtensionsMenuBackgroundBrush", menu);
        SetBrush(resources, "GitExtensionsMenuForegroundBrush", menuText);
        SetBrush(resources, "GitExtensionsDisabledForegroundBrush", grayText);

        // CheckBoxRenderer and RadioButtonRenderer use the visual style's own palette, independent of the panel behind them.
        SetBrush(resources, "GitExtensionsNativeToggleBackgroundBrush", isDark ? DrawingColor.FromArgb(36, 36, 36) : DrawingColor.FromArgb(243, 243, 243));
        SetBrush(resources, "GitExtensionsNativeToggleBorderBrush", isDark ? DrawingColor.FromArgb(170, 170, 170) : DrawingColor.FromArgb(98, 98, 98));
        SetBrush(resources, "GitExtensionsNativeToggleHoverBrush", isDark ? DrawingColor.FromArgb(49, 49, 49) : DrawingColor.FromArgb(234, 234, 234));
        SetBrush(resources, "GitExtensionsNativeTogglePressedBrush", isDark ? DrawingColor.FromArgb(55, 55, 55) : DrawingColor.FromArgb(226, 226, 226));
        SetBrush(resources, "GitExtensionsNativeTogglePressedBorderBrush", isDark ? DrawingColor.FromArgb(74, 74, 74) : DrawingColor.FromArgb(195, 195, 195));
        SetBrush(resources, "GitExtensionsNativeToggleSelectedBrush", isDark ? DrawingColor.FromArgb(96, 205, 255) : DrawingColor.FromArgb(0, 95, 184));
        SetBrush(resources, "GitExtensionsNativeToggleSelectedHoverBrush", isDark ? DrawingColor.FromArgb(91, 189, 233) : DrawingColor.FromArgb(25, 110, 191));
        SetBrush(resources, "GitExtensionsNativeToggleSelectedPressedBrush", isDark ? DrawingColor.FromArgb(85, 172, 212) : DrawingColor.FromArgb(50, 126, 197));
        SetBrush(resources, "GitExtensionsNativeToggleDisabledBorderBrush",
            ResolveNativeSystemColor(isDark, isDark ? KnownColor.ButtonShadow : KnownColor.ScrollBar));
        SetBrush(resources, "GitExtensionsNativeToggleDisabledTextBrush", isDark ? DrawingColor.FromArgb(17, 17, 17) : DrawingColor.FromArgb(85, 85, 85));
        SetBrush(resources, "GitExtensionsNativeToggleDisabledFillBrush", isDark ? ResolveNativeSystemColor(isDark, KnownColor.ControlDark) : DrawingColor.FromArgb(195, 195, 195));
        SetBrush(resources, "GitExtensionsNativeToggleDisabledGlyphBrush", isDark ? ResolveNativeSystemColor(isDark, KnownColor.GrayText) : DrawingColor.White);
        SetBrush(resources, "GitExtensionsNativeRadioPressedCenterBrush", ResolveNativeSystemColor(isDark, KnownColor.HighlightText));
        SetBrush(resources, "GitExtensionsNativeRadioInactiveCenterBrush", ResolveNativeSystemColor(isDark, isDark ? KnownColor.Desktop : KnownColor.Window));
        SetBrush(resources, "GitExtensionsNativeRadioUncheckedDisabledBrush", isDark ? ResolveNativeSystemColor(true, KnownColor.AppWorkspace) : control);
        SetBrush(resources, "GitExtensionsHighlightBackgroundBrush", highlight);
        SetBrush(resources, "GitExtensionsHighlightForegroundBrush", highlightText);
        SetBrush(resources, "GitExtensionsDataGridViewSelectionBackgroundBrush", dataGridViewSelectionBackground);

        // Visual styles paint a light blue current header. The dark grid uses the theme's selection color.
        SetBrush(resources, "GitExtensionsDataGridViewCurrentHeaderBrush", isDark ? highlight : DrawingColor.FromArgb(188, 220, 244));
        SetBrush(resources, "GitExtensionsFileStatusSelectionForegroundBrush", isDark ? controlText : highlightText);
        SetBrush(resources, "GitExtensionsFileStatusSelectionDecorationBrush", isDark ? grayText : DrawingColor.Silver);
        SetBrush(resources, "GitExtensionsInactiveSelectionForegroundBrush", inactiveSelectionText);
        SetBrush(resources, "GitExtensionsSystemInactiveSelectionBackgroundBrush", inactiveSelection);
        SetBrush(resources, "GitExtensionsToolTipBackgroundBrush", info);
        SetBrush(resources, "GitExtensionsToolTipForegroundBrush", infoText);
        SetBrush(resources, "GitExtensionsPaneBorderBrush", sectionBorder);
        SetBrush(resources, "GitExtensionsSectionBorderBrush", sectionBorder);
        SetBrush(resources, "GitExtensionsFileStatusSplitterBrush", sectionBorder);
        SetBrush(resources, "GitExtensionsOtherBackgroundBrush", otherBackground);
        SetBrush(resources, "GitExtensionsMergeConflictsBackgroundBrush", mergeConflicts);
        SetBrush(resources, "GitExtensionsRebaseConflictBackgroundBrush", isDark
            ? DrawingColor.FromArgb(136, 136, 0)
            : DrawingColor.Yellow.AdaptBackColor(adaptationSettings));
        SetBrush(resources, "GitExtensionsInfoErrorForegroundBrush", DrawingColor.Red.AdaptForeColor(info));
        SetBrush(resources, "GitExtensionsMergeConflictsForegroundBrush", controlText.AdaptForeColor(mergeConflicts));
        SetBrush(resources, "GitExtensionsRefLabelBackgroundBrush", refLabelBackground);
        SetBrush(resources, "GitExtensionsBranchRefBrush", ResolveAppColor(settings, AppColor.Branch));
        SetBrush(resources, "GitExtensionsRemoteBranchRefBrush", ResolveAppColor(settings, AppColor.RemoteBranch));
        SetBrush(resources, "GitExtensionsTagRefBrush", ResolveAppColor(settings, AppColor.Tag));
        SetBrush(resources, "GitExtensionsOtherRefBrush", ResolveAppColor(settings, AppColor.OtherTag));
        SetBrush(resources, "GitExtensionsTreeConnectorBrush", treeConnector);
        resources["GitExtensionsTreeUseClassicGlyph"] = !isDark;

        // Explorer supplies separate glyphs for closed, open and hot tree buttons.
        SetBrush(resources, "GitExtensionsTreeCollapsedBrush", isDark ? DrawingColor.FromArgb(217, 217, 217) : DrawingColor.FromArgb(139, 139, 139));
        SetBrush(resources, "GitExtensionsTreeExpandedBrush", isDark ? DrawingColor.White : DrawingColor.FromArgb(27, 27, 27));
        SetBrush(resources, "GitExtensionsTreeExpandedHoverBrush", isDark ? DrawingColor.FromArgb(217, 217, 217) : DrawingColor.FromArgb(106, 106, 106));
        SetBrush(resources, "GitExtensionsInactiveSelectionBackgroundBrush", ResolveAppColor(settings, AppColor.InactiveSelectionHighlight));

        SetBrush(resources, "GitExtensionsSelectionBackgroundBrush", selection);
        SetBrush(resources, "GitExtensionsSelectionPointerOverBackgroundBrush", ColorHelper.Lerp(selection, windowText, 0.08f));
        SetBrush(resources, "GitExtensionsSelectionForegroundBrush", windowText);
        SetBrush(resources, "GitExtensionsNativeEditSelectionBackgroundBrush", DrawingColor.FromArgb(0, 120, 215));
        SetBrush(resources, "GitExtensionsNativeEditBorderBrush", isDark ? windowText : controlDark);

        // Native combo faces created with the system palette keep the system glyph and arrow well.
        DrawingColor systemComboBorder = DrawingColor.FromArgb(141, 141, 141);
        DrawingColor systemComboHover = DrawingColor.FromArgb(229, 241, 251);
        DrawingColor systemComboFocus = ResolveNativeSystemColor(false, KnownColor.Highlight);
        SetBrush(resources, "GitExtensionsNativeComboSystemEditBorderBrush", systemComboBorder);
        SetBrush(resources, "GitExtensionsNativeComboSystemHoverBackgroundBrush", systemComboHover);
        SetBrush(resources, "GitExtensionsNativeComboSystemFocusBorderBrush", systemComboFocus);
        SetBrush(resources, "GitExtensionsNativeComboSystemPressedBackgroundBrush", systemButtonPressedBackground);
        SetBrush(resources, "GitExtensionsNativeComboFaceBrush", ResolveNativeSystemColor(false, KnownColor.Window));
        SetBrush(resources, "GitExtensionsNativeComboTextBrush", ResolveNativeSystemColor(false, KnownColor.WindowText));
        SetBrush(resources, "GitExtensionsNativeComboFocusBorderBrush", isDark ? windowText : highlight);
        SetBrush(resources, "GitExtensionsNativeComboIdleBorderBrush", isDark ? ResolveNativeSystemColor(true, KnownColor.ControlDarkDark) : controlDark);
        DrawingColor comboEditBorder = isDark ? nativeButtonBorder : systemComboBorder;
        SetBrush(resources, "GitExtensionsNativeComboEditBackgroundBrush", isDark ? DrawingColor.FromArgb(56, 56, 56) : window);
        DrawingColor disabledComboBorder = isDark ? DrawingColor.FromArgb(64, 64, 64) : DrawingColor.FromArgb(200, 200, 200);
        SetBrush(resources, "GitExtensionsNativeComboDisabledEditBrush", isDark ? disabledComboBorder : window);
        SetBrush(resources, "GitExtensionsNativeComboDisabledFaceBrush", isDark ? nativeButtonDisabledBackground : DrawingColor.FromArgb(254, 254, 254));
        SetBrush(resources, "GitExtensionsNativeComboDisabledBorderBrush", disabledComboBorder);
        SetBrush(resources, "GitExtensionsNativeComboDisabledTextBrush", ResolveNativeSystemColor(false, KnownColor.GrayText));
        SetBrush(resources, "GitExtensionsNativeComboEditBorderBrush", comboEditBorder);
        SetBrush(resources, "GitExtensionsNativeComboEditHoverBorderBrush", isDark ? DrawingColor.FromArgb(200, 200, 200) : comboEditBorder);
        SetBrush(resources, "GitExtensionsNativeComboEditFocusBorderBrush", isDark ? DrawingColor.White : systemComboFocus);
        SetBrush(resources, "GitExtensionsNativeComboListBorderBrush", isDark ? nativeButtonBorder : DrawingColor.FromArgb(210, 210, 210));
        SetBrush(resources, "GitExtensionsNativeComboHoverBackgroundBrush", isDark ? DrawingColor.FromArgb(69, 69, 69) : systemComboHover);
        SetBrush(resources, "GitExtensionsNativeComboHoverBorderBrush", isDark ? nativeButtonBorder : ResolveNativeSystemColor(false, KnownColor.Highlight));
        SetBrush(resources, "GitExtensionsNativeComboOpenBorderBrush", isDark ? nativeButtonBorder : DrawingColor.FromArgb(0, 95, 183));
        SetBrush(resources, "GitExtensionsNativeEditFocusUnderlineBrush", ResolveNativeSystemColor(false, KnownColor.Highlight));
        SetBrush(resources, "GitExtensionsNativeEditSelectionForegroundBrush", ResolveNativeSystemColor(false, KnownColor.HighlightText));
        SetBrush(resources, "GitExtensionsNativeEditFocusBorderBrush", ResolveNativeSystemColor(isDark, isDark ? KnownColor.WindowText : KnownColor.ControlLight));
        SetBrush(resources, "GitExtensionsNativeSelectionBackgroundBrush", highlight);
        SetBrush(resources, "GitExtensionsNativeSelectionForegroundBrush", highlightText);
        DrawingColor nativeListBoxHighlight = DrawingColor.FromArgb(0, 120, 215);
        SetBrush(resources, "GitExtensionsNativeListBoxSelectionBackgroundBrush", nativeListBoxHighlight);
        SetBrush(resources, "GitExtensionsNativeListBoxSelectionForegroundBrush", ResolveNativeSystemColor(false, KnownColor.HighlightText));

        // CheckedListBox keeps the light LISTBOX highlight and uses the native dark system color.
        SetBrush(resources, "GitExtensionsNativeCheckedListSelectionBackgroundBrush", isDark ? ResolveNativeSystemColor(true, KnownColor.Highlight) : nativeListBoxHighlight);
        SetBrush(resources, "GitExtensionsNativeCheckedListSelectionForegroundBrush", ResolveNativeSystemColor(isDark, KnownColor.HighlightText));
        SetBrush(resources, "GitExtensionsNativeCheckedListDisabledSelectionBackgroundBrush", ResolveNativeSystemColor(isDark, KnownColor.InactiveBorder));

        // Native Explorer's image-based TREEVIEW selection is separate from CSS Highlight.
        NativeTreePaintPalette treeSelection = NativeTreePaintPalette.Resolve(isDark, ToMediaColor(panel));
        NativeTreePaintPalette treeInactiveSelection = NativeTreePaintPalette.Resolve(isDark, ToMediaColor(panel), inactive: true);

        // Dialog trees retain the standard Windows selection in light mode and the dark Explorer theme.
        SetBrush(resources, "GitExtensionsNativeDialogTreeSelectionBackgroundBrush", isDark ? treeSelection.Background : ToMediaColor(highlight));
        SetBrush(resources, "GitExtensionsNativeDialogTreeSelectionForegroundBrush", isDark ? treeSelection.Foreground : ToMediaColor(highlightText));
        SetBrush(resources, "GitExtensionsNativeTreeHotBackgroundBrush", isDark ? DrawingColor.FromArgb(77, 77, 77) : DrawingColor.FromArgb(229, 243, 255));
        SetBrush(resources, "GitExtensionsNativeTreeSelectedHotBackgroundBrush", isDark ? MediaColor.FromRgb(80, 80, 80) : treeSelection.Background);
        SetBrush(resources, "GitExtensionsNativeTreeSelectedHotBorderBrush", isDark ? DrawingColor.FromArgb(195, 195, 195) : DrawingColor.Black);
        SetBrush(resources, "GitExtensionsNativeTreeSelectionBackgroundBrush", treeSelection.Background);
        SetBrush(resources, "GitExtensionsNativeTreeSelectionForegroundBrush", treeSelection.Foreground);
        SetBrush(resources, "GitExtensionsNativeTreeSelectionBorderBrush", treeSelection.Border);
        SetBrush(resources, "GitExtensionsNativeTreeSelectionCornerBrush", treeSelection.Corner);
        SetBrush(resources, "GitExtensionsNativeTreeSelectionAdjacentEdgeBrush", treeSelection.AdjacentEdge);
        SetBrush(resources, "GitExtensionsNativeTreeSelectionInnerCornerBrush", treeSelection.InnerCorner);
        SetBrush(resources, "GitExtensionsNativeTreeInactiveSelectionBackgroundBrush", treeInactiveSelection.Background);
        SetBrush(resources, "GitExtensionsNativeTreeInactiveSelectionForegroundBrush", treeInactiveSelection.Foreground);
        SetBrush(resources, "GitExtensionsNativeTreeInactiveSelectionBorderBrush", treeInactiveSelection.Border);
        SetBrush(resources, "GitExtensionsNativeTreeInactiveSelectionCornerBrush", treeInactiveSelection.Corner);
        SetBrush(resources, "GitExtensionsNativeTreeInactiveSelectionAdjacentEdgeBrush", treeInactiveSelection.AdjacentEdge);
        SetBrush(resources, "GitExtensionsNativeTreeInactiveSelectionInnerCornerBrush", treeInactiveSelection.InnerCorner);

        // Revision nodes hidden from the grid use GrayText in dark mode and Silver otherwise.
        SetBrush(resources, "GitExtensionsRepoNodeInvisibleBrush", isDark ? ResolveSystemColor(settings, KnownColor.GrayText) : DrawingColor.Silver);

        // The Professional checked gradient is Color.Empty at both ends, preserving
        // the owner's actual backdrop. It is not Explorer/ListView selection paint.
        SetBrush(resources, "GitExtensionsToolStripCheckedBackgroundBrush", settings.UseSystemVisualStyle
            ? DrawingColor.FromArgb(204, 232, 255) : DrawingColor.FromArgb(0, 0, 0, 0));

        // The original ProfessionalColorTable consumes the application's native
        // SystemColors, not CSS pane borders or configurable editor-selection colors.
        // Its high-resolution separator blend rounds the 70/30 result to nearest.
        resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = settings.UseSystemVisualStyle;
        SetBrush(resources, "GitExtensionsToolStripSeparatorDarkBrush", separatorDark);
        SetBrush(resources, "GitExtensionsToolStripSeparatorLightBrush", ResolveNativeSystemColor(isDark, KnownColor.ButtonHighlight));
        SetBrush(resources, "GitExtensionsStatusStripTopBrush", isDark ? ResolveNativeSystemColor(true, KnownColor.ButtonHighlight) : control);
        SetBrush(resources, "GitExtensionsNativeToolStripGripDarkBrush", ResolveNativeSystemColor(isDark, KnownColor.ControlText));
        SetBrush(resources, "GitExtensionsNativeToolStripArrowBrush", ResolveNativeSystemColor(isDark, KnownColor.ControlText));
        SetBrush(resources, "GitExtensionsNativeMenuDisabledArrowBrush", ResolveNativeSystemColor(isDark, KnownColor.ControlDark));
        SetBrush(resources, "GitExtensionsNativeMenuSelectedArrowBrush", ResolveNativeSystemColor(isDark, KnownColor.HighlightText));
        SetBrush(resources, "GitExtensionsNativeToolStripGripLightBrush", ResolveNativeSystemColor(isDark, KnownColor.ButtonHighlight));
        DrawingColor nativeWindow = ResolveNativeSystemColor(isDark, KnownColor.Window);

        // WinForms reads SystemColors.Highlight for both ToolStrip renderers. Its dark color mode supplies a separate palette.
        DrawingColor nativeHighlight = !isDark && lightToolStripHighlight is { } highlightColor
            ? highlightColor
            : ResolveNativeSystemColor(isDark, KnownColor.Highlight);
        resources["GitExtensionsNativeToolStripButtonUseSystemVisualStyle"] = settings.UseSystemVisualStyle;
        SetBrush(resources, "GitExtensionsNativeToolStripButtonBorderBrush", nativeHighlight);
        SetBrush(resources, "GitExtensionsNativeToolStripButtonSelectedBrush", settings.UseSystemVisualStyle
            ? DrawingColor.FromArgb(229, 243, 255) : BlendNativeColors(nativeWindow, nativeHighlight, 30));
        SetBrush(resources, "GitExtensionsNativeToolStripButtonPressedBrush", settings.UseSystemVisualStyle
            ? DrawingColor.FromArgb(204, 232, 255) : BlendNativeColors(nativeWindow, nativeHighlight, 50));
        SetBrush(resources, "GitExtensionsNativeToolStripButtonSelectedCornerBrush", DrawingColor.FromArgb(213, 236, 255));
        SetBrush(resources, "GitExtensionsNativeToolStripButtonSelectedAdjacentBrush", DrawingColor.FromArgb(227, 242, 255));
        SetBrush(resources, "GitExtensionsNativeToolStripButtonPressedCornerBrush", DrawingColor.FromArgb(170, 217, 255));
        SetBrush(resources, "GitExtensionsNativeToolStripButtonPressedAdjacentBrush", DrawingColor.FromArgb(200, 230, 255));

        // ProfessionalColorTable's non-gradient selected and pressed branches mix
        // native Window/Highlight at 70/30 and 50/50, rounding the result to nearest.
        resources["GitExtensionsNativeToolStripSplitUseSystemVisualStyle"] = settings.UseSystemVisualStyle;
        SetBrush(resources, "GitExtensionsNativeToolStripSplitProfessionalSelectedBrush", BlendNativeColors(nativeWindow, nativeHighlight, 30));
        SetBrush(resources, "GitExtensionsNativeToolStripSplitProfessionalPressedBrush", BlendNativeColors(nativeWindow, nativeHighlight, 50));
        SetBrush(resources, "GitExtensionsNativeToolStripSplitProfessionalBorderBrush", nativeHighlight);
        SetBrush(resources, "GitExtensionsNativeToolStripSplitProfessionalSplitterBrush", isDark ? DrawingColor.Silver : nativeHighlight);

        // An opened split dropdown uses the menu-title gradient, not the pressed
        // primary-button fill: native ButtonFace contributes 23% and then 50%.
        DrawingColor nativeButtonFace = ResolveNativeSystemColor(isDark, KnownColor.ButtonFace);
        DrawingColor openBegin = BlendNativeColors(nativeWindow, nativeButtonFace, 23);
        DrawingColor openEnd = BlendNativeColors(nativeWindow, nativeButtonFace, 50);
        resources["GitExtensionsNativeToolStripSplitProfessionalOpenBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(MediaColor.FromArgb(openBegin.A, openBegin.R, openBegin.G, openBegin.B), 0),
                new GradientStop(MediaColor.FromArgb(openEnd.A, openEnd.R, openEnd.G, openEnd.B), 1),
            ],
        };
        SetBrush(resources, "GitExtensionsNativeToolStripSplitProfessionalOpenBorderBrush",
            BlendNativeColors(ResolveNativeSystemColor(isDark, KnownColor.ButtonShadow),
                ResolveNativeSystemColor(isDark, KnownColor.ControlText), 20));

        // ScriptsEngine.SplitButton clears the surface and uses SystemPens directly, independent of the toolbar renderer.
        SetBrush(resources, "GitExtensionsNativeWindowBrush", nativeWindow);
        SetBrush(resources, "GitExtensionsNativeButtonShadowBrush", separatorShadow);
        SetBrush(resources, "GitExtensionsNativeButtonFaceBrush", nativeButtonFace);

        // ThemeFix replaces System with Professional. ProfessionalColorTable.ToolStripBorder
        // uses 165 parts Window per thousand over ButtonFace in its high-resolution palette.
        SetBrush(resources, "GitExtensionsToolStripEdgeBrush", settings.UseSystemVisualStyle
            ? ResolveNativeSystemColor(isDark, KnownColor.InactiveBorder)
            : BlendNativeColors(nativeButtonFace, nativeWindow, 165, 1000));

        // MenuStrip and ContextMenuStrip default to Professional, even when a
        // neighbouring toolbar uses System. Their paint uses native system colors,
        // not configurable CSS Highlight; the item foreground still honors CSS.
        DrawingColor menuHighlight = isDark ? nativeHighlight : ResolveNativeSystemColor(false, KnownColor.MenuHighlight);
        SetBrush(resources, "GitExtensionsNativeMenuSelectedBackgroundBrush", BlendNativeColors(nativeWindow, menuHighlight, 30));
        SetBrush(resources, "GitExtensionsNativeMenuSelectedBorderBrush", menuHighlight);

        // Explicit ToolStripRenderMode.Professional uses the menu highlight even in a System toolbar theme.
        SetBrush(resources, "GitExtensionsProfessionalToolbarSplitterBrush", isDark ? DrawingColor.Silver : menuHighlight);
        SetBrush(resources, "GitExtensionsProfessionalToolbarPressedBrush", BlendNativeColors(nativeWindow, menuHighlight, 50));
        resources["GitExtensionsProfessionalToolbarBackgroundBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(ToMediaColor(openBegin), 0),
                new GradientStop(ToMediaColor(openEnd), 0.5),
                new GradientStop(ToMediaColor(nativeButtonFace), 1),
            ],
        };

        resources["GitExtensionsStandaloneToolStripBackgroundBrush"] = settings.UseSystemVisualStyle
            ? resources["GitExtensionsNativeButtonFaceBrush"]
            : resources["GitExtensionsProfessionalToolbarBackgroundBrush"];

        resources["GitExtensionsNativeMenuOpenBackgroundBrush"] = resources["GitExtensionsNativeToolStripSplitProfessionalOpenBrush"];
        resources["GitExtensionsNativeMenuOpenBorderBrush"] = resources["GitExtensionsNativeToolStripSplitProfessionalOpenBorderBrush"];

        // ProfessionalColorTable reuses the menu-title blends for ImageMarginGradientBegin
        // and Middle. FillWithDoubleGradient omits Middle when the two ramps overlap.
        MediaColor marginEnd = ToMediaColor(ResolveNativeSystemColor(isDark, KnownColor.Control));
        resources["GitExtensionsNativeContextMenuImageMarginBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(ToMediaColor(openBegin), 0),
                new GradientStop(ToMediaColor(openEnd), 0.5),
                new GradientStop(marginEnd, 1),
            ],
        };
        resources["GitExtensionsNativeContextMenuSingleGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = [new GradientStop(ToMediaColor(openBegin), 0), new GradientStop(marginEnd, 1)],
        };

        SetBrush(resources, "GitExtensionsRevisionAlternatingRowBrush", alternatingRow);
        SetBrush(resources, "GitExtensionsRevisionAuthoredBrush", ResolveAppColor(settings, AppColor.AuthoredHighlight));
        SetBrush(resources, "GitExtensionsRevisionSelectedSubjectBrush", isDark ? controlText : highlightText);
        SetBrush(resources, "GitExtensionsRevisionNonRelativeSubjectBrush", revisionNonRelativeSubject);
        SetBrush(resources, "GitExtensionsRevisionNonRelativeSelectedSubjectBrush", revisionNonRelativeSelectedSubject);
        SetBrush(resources, "GitExtensionsRevisionSelectedBodyBrush", revisionSelectedBody);
        SetBrush(resources, "GitExtensionsRevisionNonRelativeBodyBrush", revisionNonRelativeBody);
        SetBrush(resources, "GitExtensionsRevisionNonRelativeSelectedBodyBrush", revisionNonRelativeSelectedBody);

        SetBrush(resources, "GitExtensionsValidFilterBackgroundBrush", ResolveFilterBackground(isDark, isValid: true));
        SetBrush(resources, "GitExtensionsInvalidFilterBackgroundBrush", ResolveFilterBackground(isDark, isValid: false));
        SetBrush(resources, "GitExtensionsResetSoftBackgroundBrush", resetSoft);
        SetBrush(resources, "GitExtensionsResetMixedBackgroundBrush", resetMixed);
        SetBrush(resources, "GitExtensionsResetHardBackgroundBrush", resetHard);
        SetBrush(resources, "GitExtensionsValidSettingBackgroundBrush", resetSoft);
        SetBrush(resources, "GitExtensionsValidSettingForegroundBrush", ResolveThemeTextColor(resetSoft));
        SetBrush(resources, "GitExtensionsWarningSettingBackgroundBrush", resetMixed);
        SetBrush(resources, "GitExtensionsWarningSettingForegroundBrush", ResolveThemeTextColor(resetMixed));
        SetBrush(resources, "GitExtensionsInvalidSettingBackgroundBrush", resetHard);
        SetBrush(resources, "GitExtensionsInvalidSettingForegroundBrush", ResolveThemeTextColor(resetHard));
        SetBrush(resources, "GitExtensionsSettingReadOnlyBackgroundBrush", isDark ? textInputBackground : control);
        SetBrush(resources, "GitExtensionsResetSoftForegroundBrush", ResolveThemeTextColor(resetSoft));
        SetBrush(resources, "GitExtensionsResetMixedForegroundBrush", ResolveThemeTextColor(resetMixed));
        SetBrush(resources, "GitExtensionsResetHardForegroundBrush", ResolveThemeTextColor(resetHard));
        SetBrush(resources, "GitExtensionsWarningPanelBackgroundBrush", warningPanel);
        SetBrush(resources, "GitExtensionsWarningPanelForegroundBrush", ResolveThemeTextColor(warningPanel));
        SetBrush(resources, "GitExtensionsInteractiveActionBackgroundBrush", interactiveAction);
        SetBrush(resources, "GitExtensionsInteractiveActionForegroundBrush", ResolveThemeTextColor(interactiveAction));
        SetBrush(resources, "GitExtensionsInteractiveConflictBackgroundBrush", interactiveConflict);
        SetBrush(resources, "GitExtensionsInteractiveConflictForegroundBrush", ResolveThemeTextColor(interactiveConflict));
        SetBrush(resources, "GitExtensionsCommitSummaryTagsBackgroundBrush", commitSummaryTags);
        SetBrush(resources, "GitExtensionsCommitSummaryTagsForegroundBrush", ResolveThemeTextColor(commitSummaryTags));
        SetBrush(resources, "GitExtensionsCommitSummaryBranchesBackgroundBrush", commitSummaryBranches);
        SetBrush(resources, "GitExtensionsCommitSummaryBranchesForegroundBrush", ResolveThemeTextColor(commitSummaryBranches));
        SetBrush(resources, "GitExtensionsDiffEditorBackgroundBrush", editor);
        SetBrush(resources, "GitExtensionsDiffTextBrush", windowText);
        SetBrush(resources, "GitExtensionsEditorSearchResultsBrush", DrawingColor.Yellow.AdaptBackColor(adaptationSettings));
        SetBrush(resources, "GitExtensionsEditorScanRegionBrush", DrawingColor.FromArgb(160, 160, 160).AdaptBackColor(adaptationSettings).DimColor());
        SetBrush(resources, "GitExtensionsEditorValidationBrush", DrawingColor.Red.AdaptBackColor(adaptationSettings));
        SetBrush(resources, "GitExtensionsEditorCommentBrush", settings.UseSystemVisualStyle
            ? DrawingColor.DarkGreen
            : DrawingColor.DarkGreen.AdaptForeColor(editor));
        SetBrush(resources, "GitExtensionsRebaseRewordBrush", isDark ? DrawingColor.MediumPurple : DrawingColor.Purple);
        SetBrush(resources, "GitExtensionsRebaseEditBrush", isDark ? DrawingColor.LightGray : DrawingColor.DarkGray);
        SetBrush(resources, "GitExtensionsRebaseSquashBrush", isDark ? DrawingColor.CornflowerBlue : DrawingColor.DarkBlue);
        SetBrush(resources, "GitExtensionsRebaseFixupBrush", isDark ? DrawingColor.Coral : DrawingColor.LightCoral);
        SetBrush(resources, "GitExtensionsRebaseDropBrush", isDark ? DrawingColor.IndianRed : DrawingColor.Red);
        SetBrush(resources, "GitExtensionsBranchSearchBorderBrush", DrawingColor.LightGray.AdaptBackColor(adaptationSettings));

        // AvaloniaEdit shares one native brush for spaces, tabs and line endings.
        SetBrush(resources, "GitExtensionsEditorWhitespaceBrush", isDark
            ? ResolveNativeSystemColor(isDark, KnownColor.ControlDarkDark)
            : DrawingColor.FromArgb(0xB6, 0xB6, 0xC0));

        SetBrush(resources, "GitExtensionsDiffLineNumberBackgroundBrush", ResolveAppColor(settings, AppColor.LineNumberBackground));
        SetBrush(resources, "GitExtensionsDiffLineNumberBrush", grayText);
        SetBrush(resources, "GitExtensionsDiffLineNumberSelectedBrush", windowText);
        SetBrush(resources, "GitExtensionsDiffSectionBrush", ResolveAppColor(settings, AppColor.DiffSection));
        SetBrush(resources, "GitExtensionsDiffRemovedBrush", removedBackground);
        SetBrush(resources, "GitExtensionsDiffAddedBrush", addedBackground);
        SetBrush(resources, "GitExtensionsDiffRemovedDimBrush", dimmedRemovedBackground);
        SetBrush(resources, "GitExtensionsDiffAddedDimBrush", dimmedAddedBackground);
        SetBrush(resources, "GitExtensionsDiffMovedRemovedBrush", ResolveAppColor(settings, AppColor.AnsiTerminalMagentaBackNormal));
        SetBrush(resources, "GitExtensionsDiffMovedAddedBrush", ResolveAppColor(settings, AppColor.AnsiTerminalBlueBackNormal));
        SetBrush(resources, "GitExtensionsDiffRemovedForegroundBrush", removedForeground);
        SetBrush(resources, "GitExtensionsDiffAddedForegroundBrush", addedForeground);
        SetBrush(resources, "GitExtensionsDiffRemovedDimForegroundBrush", removedForeground.DimColor());
        SetBrush(resources, "GitExtensionsDiffAddedDimForegroundBrush", addedForeground.DimColor());
        SetBrush(resources, "GitExtensionsDiffMovedRemovedForegroundBrush", movedRemovedForeground);
        SetBrush(resources, "GitExtensionsDiffMovedAddedForegroundBrush", movedAddedForeground);

        SetBrush(resources, "GitExtensionsBlameHighlightBrush", blameHighlight);
        SetBrush(resources, "GitExtensionsBlameAuthorBrush", grayText);
        for (int index = 0; index < blameAges.Length; index++)
        {
            SetBrush(resources, $"GitExtensionsBlameAge{index}Brush", blameAges[index]);
        }

        DrawingColor ResolveThemeTextColor(DrawingColor background) => windowText.AdaptForeColor(background);
    }

    // The repository list can also be constructed before its dashboard owner refreshes the theme.
    internal static void ApplyRepositoryColors(UserRepositoriesList list, DashboardTheme theme)
    {
        list.MainBackColor = ResolveColor(System.Drawing.SystemColors.Window);
        list.BranchNameColor = ResolveColor(theme.SecondaryText);
        list.FavouriteColor = ResolveColor(theme.AccentedText);
        list.ForeColor = ResolveColor(theme.PrimaryText);
        list.HeaderColor = ResolveColor(theme.SecondaryHeadingText);
        list.HeaderBackColor = ResolveColor(theme.HeaderBackColor);
        list.HoverColor = ResolveColor(theme.StartBackColor);
        list.SearchBackColor = ResolveColor(theme.SearchBackColor);

        static MediaColor ResolveColor(DrawingColor color)
            => ToMediaColor(color.IsSystemColor ? ResolveSystemColor(ThemeModule.Settings, color.ToKnownColor()) : color);
    }

    // The source paints its tiled BackgroundImage in the Dashboard's client, not
    // in the scrolling child table. Keep the tile origin fixed when focus scrolls.
    internal static ImageBrush DashboardBackdrop(DashboardTheme theme)
    {
        if (Application.Current is { } app && app.TryGetResource("GitExtensionsDashboardBackdropBrush", app.ActualThemeVariant, out object? value)
            && value is ImageBrush image && ReferenceEquals(image.Source, theme.BackgroundImage))
        {
            return image;
        }

        return new ImageBrush((IImageBrushSource)theme.BackgroundImage)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            DestinationRect = new RelativeRect(new Rect(default, theme.BackgroundImage.Size), RelativeUnit.Absolute),
        };
    }

    // Publish and resolve the same role even when the Dashboard refreshes before the application resources.
    private static DrawingColor ResolveDashboardColor(ThemeSettings settings, DashboardTheme theme, string role)
    {
        DrawingColor color = role switch
        {
            "LogoBackground" => theme.LogoBackColor,
            "StartBackground" => theme.StartBackColor,
            "ContributeBackground" => theme.ContributeBackColor,
            "LinkForeground" => theme.PrimaryText,
            "LinkHoverForeground" => theme.AccentedText,
            "Heading" => theme.SecondaryHeadingText,
            "Branch" => theme.SecondaryText,
            "HeaderBackground" => theme.HeaderBackColor,
            "SearchBackground" => theme.SearchBackColor,
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };

        return color.IsSystemColor ? ResolveSystemColor(settings, color.ToKnownColor()) : color;
    }

    internal static SolidColorBrush DashboardPaletteBrush(DashboardTheme theme, string role)
        => DashboardBrush(role, ToMediaColor(ResolveDashboardColor(ThemeModule.Settings, theme, role)));

    // Detached controls can receive a palette before Application resources change. Never mutate a shared brush for a local override.
    internal static SolidColorBrush DashboardBrush(string role, MediaColor color)
    {
        string key = role == "WindowBackground" ? "GitExtensionsWindowBackgroundBrush" : "GitExtensionsDashboard" + role + "Brush";
        return ResolveBrush(key, color);
    }

    private static string BuildStatusKey(DrawingColor color)
        => "GitExtensionsBuildStatus" + color.Name + "Brush";

    internal static SolidColorBrush BuildStatusBrush(DrawingColor status, DrawingColor background)
        => ResolveBrush(BuildStatusKey(status), ToMediaColor(status.AdaptForeColor(background)));

    // A detached editor can colorize text before the application publishes the known-color brushes.
    internal static ISolidColorBrush ResolveSystemBrush(KnownColor name)
        => ResolveBrush(KnownColorPrefix + name + "Brush", ToMediaColor(ResolveSystemColor(ThemeModule.Settings, name)));

    private static SolidColorBrush ResolveBrush(string key, MediaColor color)
    {
        return Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out object? value)
            && value is SolidColorBrush brush && brush.Color == color ? brush : new SolidColorBrush(color);
    }

    // Rich text spans store a color snapshot, so resolve the active brush when the span is written.
    internal static DrawingColor GetThemeColor(string key)
    {
        MediaColor color = GetThemeBrush(key).Color;
        return DrawingColor.FromArgb(color.A, color.R, color.G, color.B);
    }

    internal static ISolidColorBrush GetThemeBrush(string key, ThemeVariant? variant = null)
    {
        Application application = Application.Current!;
        if (application.TryGetResource(key, variant ?? application.ActualThemeVariant, out object? resource) && resource is ISolidColorBrush brush)
        {
            return brush;
        }

        throw new InvalidOperationException($"Missing theme brush {key}.");
    }

    internal static DrawingColor ResolveTextColor(DrawingColor background)
        => ResolveSystemColor(ThemeModule.Settings, KnownColor.WindowText).AdaptForeColor(background);

    private static ResourceDictionary GetThemeResources(Application application, ThemeVariant variant)
    {
        if (application.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? existing)
            && existing is ResourceDictionary resources)
        {
            return resources;
        }

        ResourceDictionary created = new();
        application.Resources.ThemeDictionaries[variant] = created;
        return created;
    }

    internal static DrawingColor ResolveAppColor(ThemeSettings settings, AppColor name)
    {
        DrawingColor color = settings.Theme.GetColor(name);
        return color.IsEmpty ? settings.InvariantTheme.GetColor(name) : color;
    }

    internal static DrawingColor ResolveSystemColor(ThemeSettings settings, KnownColor name)
    {
        bool isDark = settings.Theme.SystemColorMode == GitExtensions.Shims.WinForms.SystemColorMode.Dark;
        DrawingColor color = settings.Theme.Id == ThemeId.DefaultLight
            ? DrawingColor.Empty
            : settings.Theme.GetColor(name);
        if (!color.IsEmpty)
        {
            return color;
        }

        if (isDark && TryGetDarkSystemColor(name, out color))
        {
            return color;
        }

        color = settings.InvariantTheme.GetColor(name);
        if (!color.IsEmpty)
        {
            return color;
        }

        // The portable System.Drawing fallback is host-dependent. Preserve invariant.css's
        // Windows reference colors when a partial/test theme has no invariant value.
        return TryGetLightSystemColor(name, out color) ? color : DrawingColor.FromKnownColor(name);
    }

    private static ThemeSettings CreatePortableAdaptationSettings(ThemeSettings settings)
    {
        Dictionary<AppColor, DrawingColor> appColors = Theme.AppColorNames
            .ToDictionary(name => name, name => ResolveAppColor(settings, name));
        Dictionary<KnownColor, DrawingColor> systemColors = MappedSystemColors
            .ToDictionary(name => name, name => ResolveSystemColor(settings, name));
        Theme projectedTheme = new(appColors, systemColors, settings.Theme.Id);
        return new ThemeSettings(
            projectedTheme,
            settings.InvariantTheme,
            settings.Variations,
            settings.UseSystemVisualStyle);
    }

    // The native96 TOOLBAR reference's raw Highlight is #0078D4, not invariant.css's #0078D7.
    // Do not change the separately configurable CSS/KnownColor fallback table.
    internal static DrawingColor ResolveNativeSystemColor(bool isDark, KnownColor name)
        => !isDark && name == KnownColor.Highlight ? DrawingColor.FromArgb(0, 120, 212)
            : isDark && TryGetDarkSystemColor(name, out DrawingColor dark)
            ? dark
            : TryGetLightSystemColor(name, out DrawingColor light)
                ? light
                : DrawingColor.FromKnownColor(name);

    private static DrawingColor BlendNativeColors(DrawingColor window, DrawingColor highlight, int weight, int total = 100)
        => DrawingColor.FromArgb(
            ((window.R * (total - weight)) + (highlight.R * weight) + (total / 2)) / total,
            ((window.G * (total - weight)) + (highlight.G * weight) + (total / 2)) / total,
            ((window.B * (total - weight)) + (highlight.B * weight) + (total / 2)) / total);

    private static bool TryGetLightSystemColor(KnownColor name, out DrawingColor color)
    {
        string? value = name switch
        {
            KnownColor.ActiveBorder => "#B4B4B4",
            KnownColor.ActiveCaption => "#99B4D1",
            KnownColor.ActiveCaptionText => "#000000",
            KnownColor.AppWorkspace => "#ABABAB",
            KnownColor.ButtonFace => "#F0F0F0",
            KnownColor.ButtonHighlight => "#FFFFFF",
            KnownColor.ButtonShadow => "#A0A0A0",
            KnownColor.Control => "#F0F0F0",
            KnownColor.ControlDark => "#A0A0A0",
            KnownColor.ControlDarkDark => "#696969",
            KnownColor.ControlLight => "#E3E3E3",
            KnownColor.ControlLightLight => "#FFFFFF",
            KnownColor.ControlText => "#000000",
            KnownColor.Desktop => "#000000",
            KnownColor.GradientActiveCaption => "#B9D1EA",
            KnownColor.GradientInactiveCaption => "#D7E4F2",
            KnownColor.GrayText => "#6D6D6D",
            KnownColor.Highlight => "#0078D7",
            KnownColor.HighlightText => "#FFFFFF",
            KnownColor.HotTrack => "#0066CC",
            KnownColor.InactiveBorder => "#F4F7FC",
            KnownColor.InactiveCaption => "#BFCDDB",
            KnownColor.InactiveCaptionText => "#000000",
            KnownColor.Info => "#FFFFE1",
            KnownColor.InfoText => "#000000",
            KnownColor.Menu => "#F0F0F0",
            KnownColor.MenuBar => "#F0F0F0",
            KnownColor.MenuHighlight => "#0078D7",
            KnownColor.MenuText => "#000000",
            KnownColor.ScrollBar => "#C8C8C8",
            KnownColor.Window => "#FFFFFF",
            KnownColor.WindowFrame => "#646464",
            KnownColor.WindowText => "#000000",
            _ => null,
        };

        color = value is null ? DrawingColor.Empty : System.Drawing.ColorTranslator.FromHtml(value);
        return !color.IsEmpty;
    }

    private static bool TryGetDarkSystemColor(KnownColor name, out DrawingColor color)
    {
        string? value = name switch
        {
            KnownColor.ActiveBorder => "#464646",
            KnownColor.ActiveCaption => "#3C5F78",
            KnownColor.ActiveCaptionText => "#FFFFFF",
            KnownColor.AppWorkspace => "#3C3C3C",
            KnownColor.ButtonFace => "#202020",
            KnownColor.ButtonHighlight => "#101010",
            KnownColor.ButtonShadow => "#464646",
            KnownColor.Control => "#202020",
            KnownColor.ControlDark => "#4A4A4A",
            KnownColor.ControlDarkDark => "#5A5A5A",
            KnownColor.ControlLight => "#2E2E2E",
            KnownColor.ControlLightLight => "#1F1F1F",
            KnownColor.ControlText => "#FFFFFF",
            KnownColor.Desktop => "#101010",
            KnownColor.GradientActiveCaption => "#416482",
            KnownColor.GradientInactiveCaption => "#557396",
            KnownColor.GrayText => "#969696",
            KnownColor.Highlight => "#2864B4",
            KnownColor.HighlightText => "#000000",
            KnownColor.HotTrack => "#2D5FAF",
            KnownColor.InactiveBorder => "#3C3F41",
            KnownColor.InactiveCaption => "#374B5A",
            KnownColor.InactiveCaptionText => "#BEBEBE",
            KnownColor.Info => "#50503C",
            KnownColor.InfoText => "#BEBEBE",
            KnownColor.Menu => "#373737",
            KnownColor.MenuBar => "#373737",
            KnownColor.MenuHighlight => "#2A80D2",
            KnownColor.MenuText => "#F0F0F0",
            KnownColor.ScrollBar => "#505050",
            KnownColor.Window => "#323232",
            KnownColor.WindowFrame => "#282828",
            KnownColor.WindowText => "#F0F0F0",
            _ => null,
        };

        color = value is null ? DrawingColor.Empty : System.Drawing.ColorTranslator.FromHtml(value);
        return !color.IsEmpty;
    }

    private static DrawingColor LowFlatButtonColor(DrawingColor color)
    {
        // ButtonBaseAdapter.ColorData.LowButtonFace/LowHighlight use this source rule.
        float factor = color.GetBrightness() >= 0.5f ? 0.9f : 1.2f;
        return DrawingColor.FromArgb(
            Math.Min(255, (int)(color.R * factor)),
            Math.Min(255, (int)(color.G * factor)),
            Math.Min(255, (int)(color.B * factor)));
    }

    private static void PublishColor(ResourceDictionary resources, string key, DrawingColor color)
    {
        if (color.IsEmpty)
        {
            resources.Remove(key);
            resources.Remove(key + "Brush");
            return;
        }

        MediaColor mediaColor = ToMediaColor(color);
        resources[key] = mediaColor;
        resources[key + "Brush"] = new SolidColorBrush(mediaColor);
    }

    internal static DrawingColor ResolveFilterBackground(bool isDark, bool isValid)
        => (isDark, isValid) switch
        {
            (true, true) => DrawingColor.FromArgb(0x00, 0x95, 0x00),
            (true, false) => DrawingColor.FromArgb(0x95, 0x00, 0x00),
            (false, true) => DrawingColor.FromArgb(0xC8, 0xFF, 0xC8),
            _ => DrawingColor.FromArgb(0xFF, 0xC8, 0xC8),
        };

    private static void SetBrush(IResourceDictionary resources, string key, DrawingColor color)
        => SetBrush(resources, key, ToMediaColor(color));

    private static void SetBrush(IResourceDictionary resources, string key, MediaColor color)
        => resources[key] = new SolidColorBrush(color);

    internal static MediaColor ToMediaColor(DrawingColor color)
        => MediaColor.FromArgb(color.A, color.R, color.G, color.B);
}
