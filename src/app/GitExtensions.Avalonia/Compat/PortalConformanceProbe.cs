using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;
using GitExtensions.Shims.WinForms;
using GitUI.Compat;
using Tmds.DBus.Protocol;

namespace GitExtensions.Compat;

// parity-scaffolding: records real XDG portal transport evidence until the platform gate closes.
internal sealed class PortalConformanceProbe
{
    internal const string ReportPathEnvironmentVariable = "GITEXTENSIONS_PORTAL_CONFORMANCE_REPORT";
    internal const string ExpectedModeEnvironmentVariable = "GITEXTENSIONS_PORTAL_CONFORMANCE_EXPECTED";
    internal const string FixturePathEnvironmentVariable = "GITEXTENSIONS_PORTAL_CONFORMANCE_FIXTURE";

    private readonly string _reportPath;
    private readonly string _expectedMode;
    private readonly string _fixturePath;
    private readonly Window _mainWindow;
    private bool? _clipboardRoundTrip;
    private string _stage = "starting";
    private bool? _fileChooserAvailable;
    private bool? _openUriAvailable;
    private bool? _openAsAccepted;
    private bool? _openFileAccepted;
    private bool? _openDirectoryAccepted;
    private bool? _showInDirectoryAccepted;
    private bool? _openUriAccepted;
    private bool? _openFilePickerCompleted;
    private bool? _openFolderPickerCompleted;
    private bool? _saveFilePickerCompleted;
    private bool? _cancelFilePickerCompleted;
    private string? _error;

    private PortalConformanceProbe(string reportPath, string expectedMode, string fixturePath, Window mainWindow)
    {
        _reportPath = reportPath;
        _expectedMode = expectedMode;
        _fixturePath = fixturePath;
        _mainWindow = mainWindow;
    }

    internal static bool IsSupportedRequest(string? reportPath, string? expectedMode, string? fixturePath, bool isLinux)
        => !string.IsNullOrWhiteSpace(reportPath)
            && (expectedMode is "present" or "absent")
            && !string.IsNullOrWhiteSpace(fixturePath)
            && isLinux;

    internal static void StartIfRequested(IClassicDesktopStyleApplicationLifetime desktop)
    {
        string? reportPath = Environment.GetEnvironmentVariable(ReportPathEnvironmentVariable);
        string? expectedMode = Environment.GetEnvironmentVariable(ExpectedModeEnvironmentVariable);
        string? fixturePath = Environment.GetEnvironmentVariable(FixturePathEnvironmentVariable);
        if (!IsSupportedRequest(reportPath, expectedMode, fixturePath, AppPlatform.IsLinux)
            || desktop.MainWindow is not { } mainWindow)
        {
            return;
        }

        PortalConformanceProbe probe = new(
            Path.GetFullPath(reportPath!),
            expectedMode!,
            Path.GetFullPath(fixturePath!),
            mainWindow);
        Dispatcher.UIThread.Post(() => _ = probe.RunAsync(), DispatcherPriority.Background);
    }

    private async Task RunAsync()
    {
        try
        {
            WriteReport();
            _fileChooserAvailable = await IsInterfaceAvailableAsync("org.freedesktop.portal.FileChooser");
            _openUriAvailable = await IsInterfaceAvailableAsync(XdgDesktopPortal.OpenUriInterface);
            WriteReport();

            IOsShell shell = ShimHost.OsShell;
            if (shell is not AvaloniaOsShell)
            {
                throw new InvalidOperationException("Desktop shell was not installed.");
            }

            if (_expectedMode == "present")
            {
                RunPickers();
            }

            string directory = Path.GetDirectoryName(_fixturePath)!;
            _stage = "openAsAction";
            WriteReport();
            _openAsAccepted = shell.TryLaunch(_fixturePath, OsShellLaunchKind.OpenAs);
            _stage = "openFileAction";
            WriteReport();
            _openFileAccepted = shell.TryLaunch(_fixturePath, OsShellLaunchKind.Open);
            _stage = "openDirectoryAction";
            WriteReport();
            _openDirectoryAccepted = shell.TryLaunch(directory, OsShellLaunchKind.OpenDirectory);
            _stage = "showInDirectoryAction";
            WriteReport();
            _showInDirectoryAccepted = shell.TryLaunch(_fixturePath, OsShellLaunchKind.ShowInDirectory);
            _stage = "openUriAction";
            WriteReport();
            _openUriAccepted = shell.TryLaunch("https://portal-p82.example.invalid/", OsShellLaunchKind.OpenUri);
            if (AppPlatform.IsFlatpak && _expectedMode == "present")
            {
                await CheckClipboardAsync();
            }

            _stage = "completed";
        }
        catch (Exception exception)
        {
            _error = exception.ToString();
            _stage = "failed";
        }

        WriteReport();
    }

    // parity-scaffolding: the portal probe reports backend availability before driving the desktop.
    private static async Task<bool> IsInterfaceAvailableAsync(string interfaceName)
    {
        try
        {
            if (DBusAddress.Session is not { } address)
            {
                return false;
            }

            TimeSpan timeout = TimeSpan.FromSeconds(8);
            using DBusConnection connection = new(new DBusConnectionOptions(address)
            {
                AutoConnect = false,
            });
            await connection.ConnectAsync().AsTask().WaitAsync(timeout);
            MessageWriter writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.DBus.Properties",
                "Get",
                "ss");
            writer.WriteString(interfaceName);
            writer.WriteString("version");
            VariantValue version = await connection.CallMethodAsync(
                writer.CreateMessage(),
                static (message, _) => message.GetBodyReader().ReadVariantValue(),
                null).WaitAsync(timeout);
            return version.GetUInt32() > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // parity-scaffolding: Wayland needs the serial of a real input event to publish a selection.
    private async Task CheckClipboardAsync()
    {
        TaskCompletionSource pressed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _mainWindow.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        try
        {
            _stage = "clipboard";
            WriteReport();
            await pressed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            _mainWindow.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        }

        return;

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.F12)
            {
                return;
            }

            e.Handled = true;
            try
            {
                if (ShimHost.Clipboard is not AvaloniaClipboard clipboard)
                {
                    throw new InvalidOperationException("Desktop clipboard was not installed.");
                }

                clipboard.SetText(_fixturePath);
                _clipboardRoundTrip = clipboard.ContainsText() && clipboard.GetText() == _fixturePath;
                pressed.TrySetResult();
            }
            catch (Exception exception)
            {
                pressed.TrySetException(exception);
            }
        }
    }

    private void RunPickers()
    {
        _stage = "openFilePicker";
        WriteReport();
        _openFilePickerCompleted = NativePicker.PickPath(_mainWindow, new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "P8.2 Open file",
        }, initialDirectory: null) is not null;

        _stage = "openFolderPicker";
        WriteReport();
        _openFolderPickerCompleted = NativePicker.PickPath(_mainWindow, new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "P8.2 Open folder",
        }, initialDirectory: null) is not null;

        _stage = "saveFilePicker";
        WriteReport();
        string? savePath = NativePicker.PickPath(_mainWindow, new FilePickerSaveOptions
        {
            SuggestedFileName = "p82-portal",
            DefaultExtension = "txt",
            Title = "P8.2 Save file",
        }, initialDirectory: null);
        _saveFilePickerCompleted = Path.GetExtension(savePath) == ".txt";

        _stage = "cancelFilePicker";
        WriteReport();
        _cancelFilePickerCompleted = NativePicker.PickPath(_mainWindow, new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "P8.3 Cancel file",
        }, initialDirectory: null) is null;
    }

    private void WriteReport()
    {
        object report = new
        {
            schemaVersion = 1,
            expectedMode = _expectedMode,
            stage = _stage,
            backend = "xdgDesktopPortal",
            confined = AppPlatform.IsFlatpak,
            clipboardRoundTrip = _clipboardRoundTrip,
            shell = ShimHost.OsShell.GetType().FullName,
            interfaces = new
            {
                fileChooser = _fileChooserAvailable,
                openUri = _openUriAvailable,
            },
            pickers = new
            {
                openFileCompleted = _openFilePickerCompleted,
                openFolderCompleted = _openFolderPickerCompleted,
                saveFileCompleted = _saveFilePickerCompleted,
                cancelFileCompleted = _cancelFilePickerCompleted,
            },
            shellActions = new
            {
                openAsAccepted = _openAsAccepted,
                openFileAccepted = _openFileAccepted,
                openDirectoryAccepted = _openDirectoryAccepted,
                showInDirectoryAccepted = _showInDirectoryAccepted,
                openUriAccepted = _openUriAccepted,
            },
            error = _error,
        };

        string? parentDirectory = Path.GetDirectoryName(_reportPath);
        if (!string.IsNullOrEmpty(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        string temporaryPath = $"{_reportPath}.tmp";
        File.WriteAllText(
            temporaryPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        File.Move(temporaryPath, _reportPath, overwrite: true);
    }
}
