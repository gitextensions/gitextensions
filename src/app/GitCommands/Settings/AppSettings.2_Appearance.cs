using GitCommands.Settings;

namespace GitCommands;

public static partial class AppSettings
{
    // Currently not configurable in UI (Set manually in settings file)
    // Names from here: https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.brushes?view=windowsdesktop-7.0
    // or #AARRGGBB code
    public static TextSetting AvatarAuthorInitialsPalette { get; } = new(AppearanceSettingsPath, nameof(AvatarAuthorInitialsPalette), defaultValue: "SlateGray,RoyalBlue,Purple,OrangeRed,Teal,OliveDrab");

    public static IntegerSetting AvatarCacheSize { get; } = new(AppearanceSettingsPath, nameof(AvatarCacheSize), defaultValue: 200);

    public static EnumSetting<AvatarProvider> AvatarProvider { get; } = new(AppearanceSettingsPath, nameof(AvatarProvider), defaultValue: GitCommands.AvatarProvider.None);

    /// <summary>
    ///  Controls whether the seconds are omitted from the date in the revision grid (issue #11812).
    ///  Off by default to keep the full timestamp; the omission is opt-in.
    /// </summary>
    public static BooleanSetting OmitSecondsInRevisionGridDate { get; } = new(AppearanceSettingsPath, nameof(OmitSecondsInRevisionGridDate), defaultValue: false);

    /// <summary>
    ///  Gets or sets whether to remember the preference for diff appearance.
    /// </summary>
    public static BooleanSetting RememberDiffDisplayAppearance { get; } = new(AppearanceSettingsPath, nameof(RememberDiffDisplayAppearance), defaultValue: false);

    /// <summary>
    ///  Color the background at changes (invert colors).
    /// </summary>
    public static BooleanSetting ReverseGitColoring { get; } = new(AppearanceSettingsPath, nameof(ReverseGitColoring), defaultValue: true);

    /// <summary>
    ///  Additional refs filters to be applied when listing refs for the revision grid in dependency on <see cref="ShowSessionRefs"/>.
    /// </summary>
    public static TextSetting SessionRefsFilters { get; } = new(AppearanceSettingsPath, nameof(SessionRefsFilters),
        defaultValue: "--exclude=refs/agents/** --exclude=refs/sessions/** --exclude=refs/*/checkpoints/** --exclude=refs/copilot/** --exclude=refs/jj/keep/**");

    /// <summary>
    ///  Controls whether the Find in Commit Files (git grep) box is shown.
    /// </summary>
    public static BooleanSetting ShowFindInCommitFilesGitGrep { get; } = new(AppearanceSettingsPath, nameof(ShowFindInCommitFilesGitGrep), defaultValue: false);

    /// <summary>
    ///  Controls whether the Git Notes column is shown.
    /// </summary>
    public static BooleanSetting ShowGitNotesColumn { get; } = new(AppearanceSettingsPath, nameof(ShowGitNotesColumn), defaultValue: false);

    /// <summary>
    ///  Controls whether tooltips are shown in the revision grid.
    /// </summary>
    public static BooleanSetting ShowRevisionGridTooltips { get; } = new(AppearanceSettingsPath, nameof(ShowRevisionGridTooltips), defaultValue: true);

    /// <summary>
    ///  Use Git coloring for selected commands.
    /// </summary>
    public static BooleanSetting UseGitColoring { get; } = new(AppearanceSettingsPath, nameof(UseGitColoring), defaultValue: true);
}
