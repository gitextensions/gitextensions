using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace GitExtensions.Platform.Desktop;

/// <summary>
/// The state a Linux launcher shows for the application.
/// </summary>
internal readonly record struct LauncherEntryUpdate(double Progress, bool ProgressVisible, bool Urgent);

/// <summary>
/// Sends launcher updates on the session bus, in order and without blocking the caller.
/// </summary>
internal static class LauncherEntrySignal
{
    private const string ObjectPath = "/com/canonical/unity/launcherentry/gitextensions";
    private const string Interface = "com.canonical.Unity.LauncherEntry";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(8);
    private static readonly object Gate = new();
    private static Task _tail = Task.CompletedTask;
    private static DBusConnection? _connection;

    internal static void Send(string applicationUri, LauncherEntryUpdate update)
    {
        lock (Gate)
        {
            _tail = _tail.ContinueWith(_ => SendAsync(applicationUri, update), TaskScheduler.Default).Unwrap();
        }
    }

    private static async Task SendAsync(string applicationUri, LauncherEntryUpdate update)
    {
        try
        {
            _connection ??= await ConnectAsync();
            MessageWriter writer = _connection.GetMessageWriter();
            writer.WriteSignalHeader(null, ObjectPath, Interface, "Update", "sa{sv}");
            writer.WriteString(applicationUri);
            writer.WriteDictionary(new Dictionary<string, VariantValue>
            {
                ["progress"] = update.Progress,
                ["progress-visible"] = update.ProgressVisible,
                ["urgent"] = update.Urgent,
            });
            _connection.TrySendMessage(writer.CreateMessage());
        }
        catch (Exception exception)
        {
            // A session without a bus or launcher keeps working without launcher state.
            Trace.WriteLine(exception.Message, nameof(LauncherEntrySignal));
            _connection?.Dispose();
            _connection = null;
        }
    }

    private static async Task<DBusConnection> ConnectAsync()
    {
        string address = DBusAddress.Session
            ?? throw new InvalidOperationException("No D-Bus session address is available.");
        DBusConnection connection = new(new DBusConnectionOptions(address) { AutoConnect = false });
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(ConnectTimeout);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
