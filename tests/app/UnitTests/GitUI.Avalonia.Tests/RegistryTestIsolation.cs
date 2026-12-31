using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reactive.Disposables;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using GitCommands;
using GitExtensions.WindowsRuntimeIsolation;
using Microsoft.Win32;

internal static class RegistryTestIsolation
{
    internal const string TestRoot = @"Software\GitExtensions.Avalonia.Tests";
    private const string OwnerPath = @"Software\GitExtensions";
    private static RegistryKey? _testRoot;
    private static RegistryKey? _settings;
    private static string? _path;
    private static IReadOnlyDictionary<string, string>? _ownerSnapshot;

    internal static string? SettingsKeyName => OperatingSystem.IsWindows() ? _settings?.Name : null;

    [SupportedOSPlatform("windows")]
    internal static IDisposable UseInstallDirectory(string path)
    {
        const string valueName = "InstallDir";
        RegistryKey settings = _settings ?? throw new InvalidOperationException("The Windows test registry was not initialized.");
        object? original = settings.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        RegistryValueKind originalKind = original is null ? RegistryValueKind.Unknown : settings.GetValueKind(valueName);
        AppSettings.SetInstallDir(path);
        return Disposable.Create(() =>
        {
            if (original is null)
            {
                settings.DeleteValue(valueName, throwOnMissingValue: false);
            }
            else
            {
                settings.SetValue(valueName, original, originalKind);
            }
        });
    }

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (OperatingSystem.IsWindows())
        {
            InitializeWindows();
        }
    }

    internal static void VerifyAndDispose()
    {
        if (!OperatingSystem.IsWindows() || _testRoot is null)
        {
            return;
        }

        try
        {
            using RegistryKey? owner = Registry.CurrentUser.OpenSubKey(OwnerPath, writable: false);
            Capture(owner).Should().BeEquivalentTo(_ownerSnapshot,
                "tests must never modify the owner's registry settings");
            TestContext.Progress.WriteLine("Owner registry values unchanged (including subkeys).");
        }
        finally
        {
            _settings?.Dispose();
            _testRoot.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(_path!, throwOnMissingSubKey: false);
            _testRoot = null;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void RemoveStaleRoots()
    {
        using RegistryKey? root = Registry.CurrentUser.OpenSubKey(TestRoot, writable: true);
        if (root is null)
        {
            return;
        }

        foreach (string name in root.GetSubKeyNames())
        {
            int separator = name.IndexOf('-');
            if (separator < 1
                || !int.TryParse(name.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int processId)
                || processId <= 0
                || !Guid.TryParseExact(name.AsSpan(separator + 1), "N", out _))
            {
                continue;
            }

            bool exited;
            try
            {
                using Process process = Process.GetProcessById(processId);
                exited = process.HasExited;
            }
            catch (ArgumentException)
            {
                exited = true;
            }
            catch (Win32Exception)
            {
                // An inaccessible process may still be alive and owns its registry root.
                continue;
            }

            if (exited)
            {
                try
                {
                    using RegistryKey? candidate = root.OpenSubKey(name, writable: false);
                    if (candidate is null || ManagedProcessProof.Read(candidate).Any(ManagedProcessProof.IsAlive))
                    {
                        continue;
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
                {
                    // Preserve an unreadable proof because an inherited process may still own the hive.
                    continue;
                }

                try
                {
                    root.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                }
                catch (IOException)
                {
                    // Parallel test hosts start together. Another host is already removing this root,
                    // so its keys disappear or are marked for deletion during the recursive delete.
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    internal static IReadOnlyDictionary<string, string> Capture(RegistryKey? root)
    {
        Dictionary<string, string> snapshot = new(StringComparer.OrdinalIgnoreCase);
        if (root is not null)
        {
            CaptureKey(root, string.Empty, snapshot);
        }

        return snapshot;
    }

    [SupportedOSPlatform("windows")]
    private static void CaptureKey(RegistryKey key, string path, Dictionary<string, string> snapshot)
    {
        snapshot.Add($"key:{path}", string.Empty);
        foreach (string name in key.GetValueNames())
        {
            object? value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            snapshot.Add($"value:{path}\\{name}", $"{key.GetValueKind(name)}:{JsonSerializer.Serialize(value)}");
        }

        foreach (string name in key.GetSubKeyNames())
        {
            using RegistryKey child = key.OpenSubKey(name, writable: false)!;
            CaptureKey(child, $"{path}\\{name}", snapshot);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void InitializeWindows()
    {
        using (RegistryKey? owner = Registry.CurrentUser.OpenSubKey(OwnerPath, writable: false))
        {
            _ownerSnapshot = Capture(owner);
        }

        RemoveStaleRoots();
        _path = $"{TestRoot}\\{Environment.ProcessId}-{Guid.NewGuid():N}";
        _testRoot = Registry.CurrentUser.CreateSubKey(_path, writable: true);
        // AppSettings migrates SSH settings in its static constructor, before a SetUpFixture
        // or reflected field assignment can redirect its cached registry handle. Confine that
        // first initialization too, before NUnit evaluates any test-case sources.
        nint currentUser = unchecked((nint)(int)0x80000001);
        ThrowIfFailed(RegOverridePredefKey(currentUser, _testRoot.Handle.DangerousGetHandle()));
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(AppSettings).TypeHandle);
        }
        finally
        {
            ThrowIfFailed(RegOverridePredefKey(currentUser, nint.Zero));
        }

        FieldInfo field = typeof(AppSettings).GetField("_versionIndependentRegKey", BindingFlags.NonPublic | BindingFlags.Static)!;
        ((RegistryKey?)field.GetValue(null))?.Dispose();
        _settings = _testRoot.CreateSubKey("Settings", writable: true);
        field.SetValue(null, _settings);
    }

    private static void ThrowIfFailed(int error)
    {
        if (error != 0)
        {
            throw new Win32Exception(error);
        }
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegOverridePredefKey(nint key, nint replacement);
}
