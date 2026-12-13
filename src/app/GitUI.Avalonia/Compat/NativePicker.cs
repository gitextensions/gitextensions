using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace GitUI.Compat;

/// <summary>
///  Runs the platform storage provider inside the shared modal scope.
/// </summary>
public static class NativePicker
{
    // Framework constraint: the native provider discards .app bundles when filtering IStorageFile results.
    internal static Task<string?> OpenApplicationPickerAsync(TopLevel owner)
    {
        using ModalDialog? modal = ModalDialog.ForPicker(owner);
        return Task.FromResult(MacApplicationPicker.Pick(owner));
    }

    /// <summary>Runs the native picker with the same input blocking as other dialogs.</summary>
    public static string? PickPath(Control owner, PickerOptions options, string? initialDirectory)
        => DispatcherPump.Wait(() => PickPathAsync(owner, options, initialDirectory));

    internal static async Task<string?> PickPathAsync(Control owner, PickerOptions options, string? initialDirectory)
        => (await PickPathsAsync(owner, options, initialDirectory)).FirstOrDefault();

    internal static async Task<IReadOnlyList<string>> PickPathsAsync(Control owner, PickerOptions options, string? initialDirectory)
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
            IStorageProvider storage = topLevel.StorageProvider;
            if (!string.IsNullOrEmpty(initialDirectory))
            {
                options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(initialDirectory).WaitAsync(token);
            }

            IReadOnlyList<string> paths = await GetPickerPathsAsync(storage, options, token);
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

    private static async Task<IReadOnlyList<string>> GetPickerPathsAsync(
        IStorageProvider storage,
        PickerOptions options,
        CancellationToken cancellationToken)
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
}
