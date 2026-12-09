using System.Runtime.InteropServices;
using NWayland.Interop;
using NWayland.Protocols.Wayland;

namespace GitExtensions.Platform.Desktop;

/// <summary>
///  Chooses a desktop backend before Avalonia initializes its platform services.
/// </summary>
internal static partial class LinuxDesktopBackend
{
    internal static bool SupportsProgrammaticPositioning
        => SupportsProgrammaticPositioningFor(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    internal static bool SupportsProgrammaticPositioningFor(bool isLinux, string? waylandDisplay)
        => !isLinux || string.IsNullOrWhiteSpace(waylandDisplay);

    internal enum Backend
    {
        Wayland,
        X11,
        Unavailable,
    }

    /// <summary>
    ///  Checks the current Linux display connections.
    /// </summary>
    internal static (Backend Backend, string? Diagnostic) Select()
        => Select(
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("DISPLAY"),
            CheckWayland,
            CanOpenX11,
            AppPlatform.IsFlatpak ? Environment.GetEnvironmentVariable("FLATPAK_ID") : null);

    /// <summary>
    ///  Prefers a usable Wayland compositor and falls back to a usable X11 display.
    /// </summary>
    internal static (Backend Backend, string? Diagnostic) Select(
        string? waylandDisplay,
        string? x11Display,
        Func<string, string?> checkWayland,
        Func<string, bool> canOpenX11,
        string? flatpakId = null)
    {
        string? waylandFailure = null;
        if (!string.IsNullOrWhiteSpace(waylandDisplay))
        {
            waylandFailure = checkWayland(waylandDisplay);
            if (waylandFailure is null)
            {
                return (Backend.Wayland, null);
            }
        }

        if (!string.IsNullOrWhiteSpace(x11Display) && canOpenX11(x11Display))
        {
            return (Backend.X11, waylandFailure is null ? null : $"{waylandFailure} Using X11 instead.");
        }

        string diagnostic = $"{waylandFailure ?? "WAYLAND_DISPLAY is unset."} "
            + (string.IsNullOrWhiteSpace(x11Display) ? "DISPLAY is unset." : "The X11 display could not be opened.");
        if (waylandFailure is not null && string.IsNullOrWhiteSpace(x11Display) && !string.IsNullOrWhiteSpace(flatpakId))
        {
            // The package's fallback-x11 socket hides X11 whenever the session has a Wayland socket.
            diagnostic += $" To use X11 instead, run: flatpak override --user --socket=x11 {flatpakId}";
        }

        return (Backend.Unavailable, diagnostic);
    }

    private static string? CheckWayland(string displayName)
    {
        try
        {
            using WlDisplay display = WlDisplay.Connect(displayName);
            RequiredGlobals globals = new();
            using WlRegistry registry = display.GetRegistry(globals);
            if (display.Roundtrip() < 0)
            {
                return "The Wayland compositor did not complete its registry round trip.";
            }

            return globals.GetFailure();
        }
        catch (Exception ex) when (ex is NWaylandException or DllNotFoundException or EntryPointNotFoundException)
        {
            return "The Wayland display could not be opened.";
        }
    }

    private static bool CanOpenX11(string displayName)
    {
        try
        {
            nint display = XOpenDisplay(displayName);
            if (display == 0)
            {
                return false;
            }

            XCloseDisplay(display);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("libX11.so.6", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string displayName);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    private sealed class RequiredGlobals : WlRegistry.Listener
    {
        private readonly Dictionary<string, uint> _versions = new(StringComparer.Ordinal);

        // These are the three required bindings in Avalonia.Wayland's WaylandGlobals constructor.
        public string? GetFailure()
        {
            foreach ((string name, uint minimum) in new (string, uint)[] { ("wl_shm", 1), ("wl_compositor", 4), ("xdg_wm_base", 3) })
            {
                uint advertised = _versions.GetValueOrDefault(name);
                if (advertised < minimum)
                {
                    return $"Wayland requires {name} version {minimum} or later (advertised {advertised}).";
                }
            }

            return null;
        }

        protected override void Global(WlRegistry eventSender, uint name, string @interface, uint version)
            => _versions[@interface] = version;
    }
}
