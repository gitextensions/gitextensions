using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using GitExtensions.Platform.Desktop;
using IShimClipboard = GitExtensions.Shims.WinForms.IClipboard;

namespace GitUI.Compat;

/// <summary>
///  Implements the shim <see cref="IShimClipboard"/> over the application's Avalonia clipboard.
/// </summary>
public sealed class AvaloniaClipboard(IClassicDesktopStyleApplicationLifetime desktop) : IShimClipboard
{
    // Startup commands can show a modal dialog before the application creates a main window.
    private IClipboard? PlatformClipboard => (desktop.MainWindow ?? ApplicationForms.FindShownWindow())?.Clipboard;

    internal static void SetRow(Control owner, string?[] cells)
    {
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard)
        {
            return;
        }

        (string text, string csv, string html) = ClipboardTable.CreateRow(cells);
        DataTransferItem item = new();
        item.SetText(text);
        if (ClipboardHtml.Data.Format == ClipboardHtmlFormat.Text)
        {
            item.Set(DataFormat.CreateStringPlatformFormat(ClipboardHtml.Data.Identifier), html);
            item.Set(DataFormat.CreateStringPlatformFormat(ClipboardTable.CsvIdentifier), csv);
        }
        else
        {
            // Native CF_HTML and Linux MIME transfers both require UTF-8 bytes.
            item.Set(DataFormat.CreateBytesPlatformFormat(ClipboardHtml.Data.Identifier), Encoding.UTF8.GetBytes(html));
            item.Set(DataFormat.CreateBytesPlatformFormat(ClipboardTable.CsvIdentifier), Encoding.UTF8.GetBytes(csv));
        }

        try
        {
            DispatcherPump.Wait(async () =>
            {
                await SetDataAndFlushAsync(clipboard, item);
                return true;
            });
        }
        catch (ExternalException)
        {
            // Another process has locked the clipboard.
        }
    }

    internal static async Task SetTextAsync(IClipboard clipboard, string text)
    {
        // ClipboardUtil and BugReportForm both use SetDataObject(copy: true, retryTimes: 5, retryDelay: 100).
        for (int retry = 0; ; retry++)
        {
            try
            {
                await SetDataAndFlushAsync(clipboard, DataTransferItem.CreateText(text));
                return;
            }
            catch (ExternalException) when (retry < 5)
            {
                await Task.Delay(100);
            }
        }
    }

    private static async Task SetDataAndFlushAsync(IClipboard clipboard, DataTransferItem item)
    {
        // SetDataAsync takes ownership. FlushAsync keeps the data available after the application exits.
        DataTransfer data = new();
        data.Add(item);
        await clipboard.SetDataAsync(data);
        await clipboard.FlushAsync();
    }

    public void SetText(string text)
        => DispatcherPump.Wait(async () =>
        {
            if (PlatformClipboard is { } clipboard)
            {
                await SetTextAsync(clipboard, text);
            }

            return true;
        });

    public string GetText()
        => DispatcherPump.Wait(async () =>
        {
            if (PlatformClipboard is { } clipboard)
            {
                return await clipboard.TryGetTextAsync() ?? string.Empty;
            }

            return string.Empty;
        });

    public bool ContainsText()
        => GetText().Length > 0;
}
