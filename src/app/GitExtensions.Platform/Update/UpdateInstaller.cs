using System.Diagnostics;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform.Update;

internal static class UpdateInstaller
{
    internal static Version? DesktopRuntimePrerequisite(Version? version) => AppPlatform.IsWindows ? version : null;

    // The release feed supplies the Windows MSI. Other installations use the existing release link.
    internal static bool CanInstallUpdate(bool isPortable) => CanInstallUpdate(OperatingSystem.IsWindows(), isPortable);

    internal static bool CanInstallUpdate(bool isWindows, bool isPortable) => isWindows && !isPortable;

    internal static async Task DownloadAndInstallUpdateAsync(
        HttpClient client,
        Uri updateUri,
        Action<ProcessStartInfo> startInstaller,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(updateUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        using TemporaryFileExport installer = new(Path.GetFileName(updateUri.LocalPath));

        // HttpClient leaves the output stream to its caller. Close it before Windows Installer opens the file.
        await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (FileStream destination = File.Create(installer.FileName))
        {
            await source.CopyToAsync(destination, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        string msiexecPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
        ProcessStartInfo startInfo = new(msiexecPath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("/i");
        startInfo.ArgumentList.Add(installer.FileName);
        startInfo.ArgumentList.Add("/qb");
        startInfo.ArgumentList.Add("LAUNCH=1");
        startInstaller(startInfo);
        _ = installer.Retain();
    }
}
