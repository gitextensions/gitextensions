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
            bool isLinux = OperatingSystem.IsLinux();
            if (!await IsAvailableAsync(portal, () => isLinux, () => ReportUnavailable(topLevel), token))
            {
                return [];
            }

            IStorageProvider storage = topLevel.StorageProvider;
            if (!string.IsNullOrEmpty(initialDirectory))
            {
                options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(initialDirectory).WaitAsync(token);
            }

            (string parentWindow, IAsyncDisposable? lease) = isLinux
                ? await AvaloniaModalInput.AcquirePortalParentAsync(topLevel)
                : (string.Empty, null);
            await using IAsyncDisposable? portalParent = lease;
            token.ThrowIfCancellationRequested();
            IReadOnlyList<string> paths = await GetPickerPathsAsync(storage, options, portal, isLinux, parentWindow, token);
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

    internal static async Task<IReadOnlyList<string>> GetPickerPathsAsync(
        IStorageProvider storage,
        PickerOptions options,
        IXdgDesktopPortal portal,
        bool isLinux,
        string parentWindow = "",
        CancellationToken cancellationToken = default)
    {
        if (!isLinux)
        {
            IEnumerable<IStorageItem> items = options switch
            {
                FilePickerOpenOptions file => await storage.OpenFilePickerAsync(file).WaitAsync(cancellationToken),
                FolderPickerOpenOptions folder => await storage.OpenFolderPickerAsync(folder).WaitAsync(cancellationToken),
                FilePickerSaveOptions save => await storage.SaveFilePickerAsync(save).WaitAsync(cancellationToken) is { } item ? [item] : [],
                _ => throw new ArgumentException("A file or folder picker is required.", nameof(options)),
            };
            return [.. items.Select(item => item.TryGetLocalPath()).OfType<string>()];
        }

        // Avalonia 12.1's portal provider assumes every response contains "uris", including cancellation.
        XdgFileChooserRequest request = CreateRequest(options) with { ParentWindow = parentWindow };
        XdgFileChooserResult result = await portal.ShowFileChooserAsync(request).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.Accepted)
        {
            return [];
        }

        IEnumerable<string> paths = result.Uris.Where(uri => uri.IsFile).Select(uri => uri.LocalPath);
        if (options is FilePickerSaveOptions)
        {
            // The selected save destination can be a file which the caller has yet to write.
            return [.. paths.Take(1)];
        }

        List<string> selected = [];
        foreach (string path in paths)
        {
            IStorageItem? item = options is FolderPickerOpenOptions
                ? await storage.TryGetFolderFromPathAsync(path).WaitAsync(cancellationToken)
                : await storage.TryGetFileFromPathAsync(path).WaitAsync(cancellationToken);
            if (item?.TryGetLocalPath() is string localPath)
            {
                selected.Add(localPath);
            }
        }

        return selected;
    }

    private static XdgFileChooserRequest CreateRequest(PickerOptions options)
        => options switch
        {
            FilePickerOpenOptions file => new(
                file.Title ?? string.Empty, Directory: false, file.AllowMultiple, Save: false,
                file.SuggestedStartLocation?.TryGetLocalPath(), SuggestedFileName: null, CreateFilters(file.FileTypeFilter)),
            FolderPickerOpenOptions folder => new(
                folder.Title ?? string.Empty, Directory: true, folder.AllowMultiple, Save: false,
                folder.SuggestedStartLocation?.TryGetLocalPath(), SuggestedFileName: null, Filters: []),
            FilePickerSaveOptions save => new(
                save.Title ?? string.Empty, Directory: false, Multiple: false, Save: true,
                save.SuggestedStartLocation?.TryGetLocalPath(), save.SuggestedFileName, CreateFilters(save.FileTypeChoices)),
            _ => throw new ArgumentException("A file or folder picker is required.", nameof(options)),
        };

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
