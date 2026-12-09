using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static unsafe partial class MacDockNative
{
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";

    internal static void SetApplicationIconImage(byte[]? image)
    {
        nint pool = Send(GetClass("NSAutoreleasePool"), GetSelector("new"));
        try
        {
            nint application = Send(GetClass("NSApplication"), GetSelector("sharedApplication"));
            nint nativeImage = 0;
            if (image is not null)
            {
                fixed (byte* bytes = image)
                {
                    nint data = SendBytes(GetClass("NSData"), GetSelector("dataWithBytes:length:"), bytes, (nuint)image.Length);
                    nativeImage = SendObject(Send(GetClass("NSImage"), GetSelector("alloc")), GetSelector("initWithData:"), data);
                }
            }

            // A nil image restores the application's bundle icon.
            SetObject(application, GetSelector("setApplicationIconImage:"), nativeImage);
            if (nativeImage != 0)
            {
                Send(nativeImage, GetSelector("release"));
            }
        }
        finally
        {
            if (pool != 0)
            {
                Send(pool, GetSelector("drain"));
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
    private static partial nint SendBytes(nint receiver, nint selector, byte* bytes, nuint length);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SetObject(nint receiver, nint selector, nint value);
}
