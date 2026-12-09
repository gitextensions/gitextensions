using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static partial class MacApplicationPanel
{
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";

    internal static string? ShowPanel(nint parent)
    {
        nint pool = Send(GetClass("NSAutoreleasePool"), GetSelector("new"));
        try
        {
            return ShowPanelCore(parent);
        }
        finally
        {
            if (pool != 0)
            {
                Send(pool, GetSelector("drain"));
            }
        }
    }

    private static string? ShowPanelCore(nint parent)
    {
        nint panel = Send(GetClass("NSOpenPanel"), GetSelector("openPanel"));
        if (panel == 0)
        {
            throw new InvalidOperationException("The macOS application chooser is unavailable.");
        }

        nint extension = SendUtf8(GetClass("NSString"), GetSelector("stringWithUTF8String:"), "app");
        nint types = SendObject(GetClass("NSArray"), GetSelector("arrayWithObject:"), extension);
        SetObject(panel, GetSelector("setAllowedFileTypes:"), types);
        SendBoolean(panel, GetSelector("setAllowsOtherFileTypes:"), 0);
        SendBoolean(panel, GetSelector("setCanChooseFiles:"), 1);
        SendBoolean(panel, GetSelector("setCanChooseDirectories:"), 0);
        SendBoolean(panel, GetSelector("setTreatsFilePackagesAsDirectories:"), 0);
        SendBoolean(panel, GetSelector("setAllowsMultipleSelection:"), 0);

        if (parent != 0)
        {
            SetTwoObjects(parent, GetSelector("addChildWindow:ordered:"), panel, 1);
        }

        try
        {
            if (Send(panel, GetSelector("runModal")) != 1)
            {
                return null;
            }

            nint urls = Send(panel, GetSelector("URLs"));
            nint url = Send(urls, GetSelector("firstObject"));
            nint path = Send(url, GetSelector("path"));
            return Marshal.PtrToStringUTF8(Send(path, GetSelector("UTF8String")))
                ?? throw new IOException("The application chooser returned no path.");
        }
        finally
        {
            SetObject(panel, GetSelector("orderOut:"), 0);
            if (parent != 0)
            {
                SetObject(parent, GetSelector("removeChildWindow:"), panel);
            }
        }
    }

    [LibraryImport(ObjectiveC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport(ObjectiveC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetSelector(string name);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector, nint value);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SetObject(nint receiver, nint selector, nint value);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SetTwoObjects(nint receiver, nint selector, nint value, nint secondValue);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SendBoolean(nint receiver, nint selector, byte value);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SendUtf8(nint receiver, nint selector, string value);
}
