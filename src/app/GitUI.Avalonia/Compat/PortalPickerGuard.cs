using Avalonia.Controls;
using Avalonia.Platform.Storage;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  Ensures Linux file pickers use the XDG desktop portal instead of Avalonia's managed fallback.
/// </summary>
public static class PortalPickerGuard
{
    private const string ErrorCaption = "Git Extensions";

    // Framework constraint: the native provider discards .app bundles when filtering IStorageFile results.
    internal static Task<string?> OpenApplicationPickerAsync(TopLevel owner)
    {
        using ModalDialog? modal = ModalDialog.ForPicker(owner);
        return Task.FromResult(MacApplicationPicker.Pick(owner));
    }

    // Framework constraint: Avalonia 12.1's portal provider assumes a cancelled response contains "uris" and can hang.
    public static Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(
        IStorageProvider storageProvider,
        FilePickerOpenOptions options)
        => OpenFilePickerAsync(storageProvider, options, new XdgDesktopPortal(), OperatingSystem.IsLinux);

    public static Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(
        IStorageProvider storageProvider,
        FolderPickerOpenOptions options)
        => OpenFolderPickerAsync(storageProvider, options, new XdgDesktopPortal(), OperatingSystem.IsLinux);

    public static Task<IStorageFile?> SaveFilePickerAsync(
        IStorageProvider storageProvider,
        FilePickerSaveOptions options)
        => SaveFilePickerAsync(storageProvider, options, new XdgDesktopPortal(), OperatingSystem.IsLinux);

    /// <summary>Runs the native picker with the same input blocking as other dialogs.</summary>
    public static string? PickPath(Control owner, PickerOptions options, string? initialDirectory, IXdgDesktopPortal portal)
        => DispatcherPump.Wait(() => PickPathAsync(owner, options, initialDirectory, portal));

    internal static async Task<string?> PickPathAsync(Control owner, PickerOptions options, string? initialDirectory, IXdgDesktopPortal portal)
        => (await PickPathsAsync(owner, options, initialDirectory, portal)).FirstOrDefault();

    internal static async Task<IReadOnlyList<string>> PickPathsAsync(Control owner, PickerOptions options, string? initialDirectory, IXdgDesktopPortal portal)
    {
        TopLevel? topLevel = ApplicationForms.FindTopLevel(owner);
        if (topLevel is null)
        {
            return [];
        }

        using ModalDialog? modal = ModalDialog.ForPicker(topLevel);
        using CancellationTokenSource cancellation = new();
        CancellationToken token = cancellation.Token;
        topLevel.Closed += OwnerUnavailable;
        owner.DetachedFromVisualTree += OwnerUnavailable;
        try
        {
            if (!await IsAvailableAsync(portal, OperatingSystem.IsLinux, () => ReportUnavailable(topLevel), token))
            {
                return [];
            }

            IStorageProvider storage = topLevel.StorageProvider;
            if (!string.IsNullOrEmpty(initialDirectory))
            {
                options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(initialDirectory).WaitAsync(token);
            }

            token.ThrowIfCancellationRequested();
            string[] paths = options switch
            {
                FilePickerOpenOptions file => GetPaths(await OpenFilePickerCoreAsync(storage, file, portal, OperatingSystem.IsLinux, token)),
                FolderPickerOpenOptions folder => GetPaths(await OpenFolderPickerCoreAsync(storage, folder, portal, OperatingSystem.IsLinux, token)),
                FilePickerSaveOptions save => await GetSaveFilePathAsync(storage, save, portal, OperatingSystem.IsLinux, token) is string path ? [path] : [],
                _ => throw new ArgumentException("A file or folder picker is required.", nameof(options)),
            };
            token.ThrowIfCancellationRequested();
            return paths;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return [];
        }
        finally
        {
            owner.DetachedFromVisualTree -= OwnerUnavailable;
            topLevel.Closed -= OwnerUnavailable;
        }

        // A native provider can reply after its window closes or the requesting control is replaced.
        void OwnerUnavailable(object? sender, EventArgs e) => cancellation.Cancel();

        static string[] GetPaths(IEnumerable<IStorageItem> items)
            => [.. items.Select(item => item.TryGetLocalPath()).OfType<string>()];
    }

    internal static async Task<bool> IsAvailableAsync(
        IXdgDesktopPortal portal,
        Func<bool> isLinux,
        Action reportUnavailable,
        CancellationToken cancellationToken = default)
    {
        if (!isLinux() || await portal.IsInterfaceAvailableAsync(XdgDesktopPortal.FileChooserInterface).WaitAsync(cancellationToken))
        {
            return true;
        }

        cancellationToken.ThrowIfCancellationRequested();
        reportUnavailable();
        return false;
    }

    internal static async Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(
        IStorageProvider storageProvider,
        FilePickerOpenOptions options,
        IXdgDesktopPortal portal,
        Func<bool> isLinux)
    {
        using ModalDialog? modal = ModalDialog.ForPicker();
        return await OpenFilePickerCoreAsync(storageProvider, options, portal, isLinux, CancellationToken.None);
    }

    private static async Task<IReadOnlyList<IStorageFile>> OpenFilePickerCoreAsync(
        IStorageProvider storageProvider,
        FilePickerOpenOptions options,
        IXdgDesktopPortal portal,
        Func<bool> isLinux,
        CancellationToken cancellationToken)
    {
        if (!isLinux())
        {
            return await storageProvider.OpenFilePickerAsync(options).WaitAsync(cancellationToken);
        }

        XdgFileChooserResult result = await portal.ShowFileChooserAsync(CreateRequest(options)).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.Accepted)
        {
            return [];
        }

        List<IStorageFile> files = [];
        foreach (Uri uri in result.Uris.Where(uri => uri.IsFile))
        {
            IStorageFile? file = await storageProvider.TryGetFileFromPathAsync(uri.LocalPath).WaitAsync(cancellationToken);
            if (file is not null)
            {
                files.Add(file);
            }
        }

        return files;
    }

    internal static async Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(
        IStorageProvider storageProvider,
        FolderPickerOpenOptions options,
        IXdgDesktopPortal portal,
        Func<bool> isLinux)
    {
        using ModalDialog? modal = ModalDialog.ForPicker();
        return await OpenFolderPickerCoreAsync(storageProvider, options, portal, isLinux, CancellationToken.None);
    }

    private static async Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerCoreAsync(
        IStorageProvider storageProvider,
        FolderPickerOpenOptions options,
        IXdgDesktopPortal portal,
        Func<bool> isLinux,
        CancellationToken cancellationToken)
    {
        if (!isLinux())
        {
            return await storageProvider.OpenFolderPickerAsync(options).WaitAsync(cancellationToken);
        }

        XdgFileChooserResult result = await portal.ShowFileChooserAsync(new XdgFileChooserRequest(
            options.Title ?? string.Empty,
            Directory: true,
            options.AllowMultiple,
            Save: false,
            options.SuggestedStartLocation?.TryGetLocalPath(),
            SuggestedFileName: null,
            Filters: [])).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.Accepted)
        {
            return [];
        }

        List<IStorageFolder> folders = [];
        foreach (Uri uri in result.Uris.Where(uri => uri.IsFile))
        {
            IStorageFolder? folder = await storageProvider.TryGetFolderFromPathAsync(uri.LocalPath).WaitAsync(cancellationToken);
            if (folder is not null)
            {
                folders.Add(folder);
            }
        }

        return folders;
    }

    internal static async Task<IStorageFile?> SaveFilePickerAsync(
        IStorageProvider storageProvider,
        FilePickerSaveOptions options,
        IXdgDesktopPortal portal,
        Func<bool> isLinux)
    {
        using ModalDialog? modal = ModalDialog.ForPicker();
        if (!isLinux())
        {
            return await storageProvider.SaveFilePickerAsync(options);
        }

        string? selectedPath = await GetPortalSavePathAsync(options, portal);
        if (selectedPath is null)
        {
            return null;
        }

        if (!File.Exists(selectedPath))
        {
            // Avalonia cannot materialize a non-existent portal result as IStorageFile.
            using FileStream stream = File.Open(selectedPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        }

        return await storageProvider.TryGetFileFromPathAsync(selectedPath);
    }

    // A portal save URI can designate a new file. Keep path selection separate from storage-file materialization.
    private static async Task<string?> GetSaveFilePathAsync(
        IStorageProvider storageProvider,
        FilePickerSaveOptions options,
        IXdgDesktopPortal portal,
        Func<bool> isLinux,
        CancellationToken cancellationToken)
        => isLinux()
            ? await GetPortalSavePathAsync(options, portal, cancellationToken)
            : (await storageProvider.SaveFilePickerAsync(options).WaitAsync(cancellationToken))?.TryGetLocalPath();

    private static async Task<string?> GetPortalSavePathAsync(
        FilePickerSaveOptions options,
        IXdgDesktopPortal portal,
        CancellationToken cancellationToken = default)
    {
        XdgFileChooserResult result = await portal.ShowFileChooserAsync(new XdgFileChooserRequest(
            options.Title ?? string.Empty,
            Directory: false,
            Multiple: false,
            Save: true,
            options.SuggestedStartLocation?.TryGetLocalPath(),
            options.SuggestedFileName,
            CreateFilters(options.FileTypeChoices))).WaitAsync(cancellationToken);
        return result.Accepted ? result.Uris.FirstOrDefault(uri => uri.IsFile)?.LocalPath : null;
    }

    private static XdgFileChooserRequest CreateRequest(FilePickerOpenOptions options)
        => new(
            options.Title ?? string.Empty,
            Directory: false,
            options.AllowMultiple,
            Save: false,
            options.SuggestedStartLocation?.TryGetLocalPath(),
            SuggestedFileName: null,
            CreateFilters(options.FileTypeFilter));

    private static IReadOnlyList<XdgFileChooserFilter> CreateFilters(IReadOnlyList<FilePickerFileType>? fileTypes)
        => fileTypes is null
            ? []
            : [.. fileTypes.Select(fileType => new XdgFileChooserFilter(
                fileType.Name,
                fileType.Patterns ?? [],
                fileType.MimeTypes ?? []))];

    private static void ReportUnavailable(TopLevel owner)
    {
        _ = WinFormsShims.ShimHost.MessageBoxHost.Show(
            owner as WinFormsShims.IWin32Window,
            "A file dialog could not be opened because no XDG desktop portal backend is available.",
            ErrorCaption,
            WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Error,
            WinFormsShims.MessageBoxDefaultButton.Button1);
    }
}
