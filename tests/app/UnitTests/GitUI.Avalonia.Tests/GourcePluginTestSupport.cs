using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Plugins.Gource;
using GitUI.Avatars;

namespace GitExtensionsTests;

// parity-scaffolding: Exercises the original Gource settings, archive and network paths without external services.
internal static class GourcePluginTestSupport
{
    public static Accessor GetTestAccessor(this GourcePlugin plugin) => new(plugin);

    internal readonly struct Accessor(GourcePlugin plugin)
    {
        public StringSetting GourcePath => GetGourcePath(plugin);

        public StringSetting GourceArguments => GetGourceArguments(plugin);

        public string ResetMissingConfiguredPath(IWin32Window? owner, string pathToGource)
            => ResetMissingConfiguredPathCore(plugin, owner, pathToGource);

        public static Task<int> DownloadFileAsync(
            IWin32Window? owner,
            string remoteFilename,
            string localFilename,
            HttpClient httpClient)
            => DownloadFileCoreAsync(null, owner, remoteFilename, localFilename, httpClient);

        public static Task<string> SearchForGourceUrlAsync(IWin32Window? owner, HttpClient httpClient)
            => SearchForGourceUrlCoreAsync(null, owner, httpClient);

        public static void UnZipFiles(IWin32Window? owner, string zipPathAndFile, string outputFolder, bool deleteZipFile)
            => UnZipFilesCore(null, owner, zipPathAndFile, outputFolder, deleteZipFile);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_gourcePath")]
    private static extern ref readonly StringSetting GetGourcePath(GourcePlugin plugin);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_gourceArguments")]
    private static extern ref readonly StringSetting GetGourceArguments(GourcePlugin plugin);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ResetMissingConfiguredPath")]
    private static extern string ResetMissingConfiguredPathCore(GourcePlugin plugin, IWin32Window? owner, string pathToGource);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "DownloadFileAsync")]
    private static extern Task<int> DownloadFileCoreAsync(
        GourcePlugin? target,
        IWin32Window? owner,
        string remoteFilename,
        string localFilename,
        HttpClient httpClient);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "SearchForGourceUrlAsync")]
    private static extern Task<string> SearchForGourceUrlCoreAsync(GourcePlugin? target, IWin32Window? owner, HttpClient httpClient);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "UnZipFiles")]
    private static extern void UnZipFilesCore(
        GourcePlugin? target,
        IWin32Window? owner,
        string zipPathAndFile,
        string outputFolder,
        bool deleteZipFile);
}

// parity-scaffolding: Drives the real Gource dialog controls and its native picker and launch boundaries.
internal static class GourceStartTestSupport
{
    public static Accessor GetTestAccessor(this GourceStart form) => new(form);

    internal readonly struct Accessor(GourceStart form)
    {
        public TextBox Arguments => form.FindControl<TextBox>("Arguments")!;

        public Button Button1 => form.FindControl<Button>("button1")!;

        public TextBox GourcePath => form.FindControl<TextBox>("GourcePath")!;

        public TextBox WorkingDir => form.FindControl<TextBox>("WorkingDir")!;

        public Task<FilePickerOpenOptions> CreateGourcePickerOptionsAsync(IStorageProvider storageProvider)
            => CreateGourcePickerOptionsCoreAsync(form, storageProvider);

        public Task<FolderPickerOpenOptions> CreateWorkingDirectoryPickerOptionsAsync(IStorageProvider storageProvider)
            => CreateWorkingDirectoryPickerOptionsCoreAsync(form, storageProvider);

        public void ApplyGourceSelection(string? selectedPath) => ApplyGourceSelectionCore(form, selectedPath);

        public void ApplyWorkingDirectorySelection(string? selectedPath) => ApplyWorkingDirectorySelectionCore(form, selectedPath);

        public Task<string> LoadAvatarsAsync(IAvatarProvider avatarProvider) => LoadAvatarsCoreAsync(form, avatarProvider);

        public void OpenProjectLink() => form.FindControl<Button>("linkLabel1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void OpenCommandLineLink() => form.FindControl<Button>("linkLabel2")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void StartGource(Func<ProcessStartInfo, Process?> startProcess, IAvatarProvider avatarProvider)
            => StartGourceCore(form, startProcess, avatarProvider);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateGourcePickerOptionsAsync")]
    private static extern Task<FilePickerOpenOptions> CreateGourcePickerOptionsCoreAsync(GourceStart form, IStorageProvider storageProvider);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateWorkingDirectoryPickerOptionsAsync")]
    private static extern Task<FolderPickerOpenOptions> CreateWorkingDirectoryPickerOptionsCoreAsync(
        GourceStart form,
        IStorageProvider storageProvider);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyGourceSelection")]
    private static extern void ApplyGourceSelectionCore(GourceStart form, string? selectedPath);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyWorkingDirectorySelection")]
    private static extern void ApplyWorkingDirectorySelectionCore(GourceStart form, string? selectedPath);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadAvatarsAsync")]
    private static extern Task<string> LoadAvatarsCoreAsync(GourceStart form, IAvatarProvider avatarProvider);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StartGource")]
    private static extern void StartGourceCore(GourceStart form, Func<ProcessStartInfo, Process?> startProcess, IAvatarProvider avatarProvider);
}
