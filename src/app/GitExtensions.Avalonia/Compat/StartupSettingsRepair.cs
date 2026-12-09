using System.ComponentModel;
using System.Configuration;
using System.Diagnostics;
using System.Xml;
using GitCommands;
using GitExtensions.Platform.Git;
using GitExtensions.Shims.WinForms;

namespace GitExtensions.Compat;

internal sealed class StartupSettingsRepair
{
    private const string ApplicationId = "GitExtensions";
    private const string SettingsFileName = ApplicationId + ".settings";
    private const string Caption = "Configuration Error";

    private readonly string _settingsFile;
    private readonly string? _installedDirectory;
    private readonly string _error;

    private StartupSettingsRepair(string settingsFile, string? installedDirectory, string error)
    {
        _settingsFile = settingsFile;
        _installedDirectory = installedDirectory;
        _error = error;
    }

    internal static StartupSettingsRepair? Detect()
    {
        bool isPortable;
        try
        {
            // The mode must be read before AppSettings can load and schedule a rewrite of a damaged file.
            isPortable = GitCommands.Properties.Settings.Default.IsPortable;
        }
        catch (ConfigurationErrorsException exception) when (ContainsXmlError(exception))
        {
            string file = string.IsNullOrEmpty(exception.Filename)
                ? Path.Join(AppContext.BaseDirectory, "GitExtensions.Avalonia.dll.config")
                : exception.Filename;
            return new StartupSettingsRepair(file, installedDirectory: null, exception.Message);
        }

        // Match the shared settings path before triggering its static constructor.
        string directory = isPortable
            ? Path.GetDirectoryName(Application.ExecutablePath) ?? AppContext.BaseDirectory
            : Application.UserAppDataPath.Replace(Application.ProductVersion, string.Empty)
                                         .Replace("Git Extensions", ApplicationId);
        return Detect(Path.Join(directory, SettingsFileName), isPortable);
    }

    internal static StartupSettingsRepair? Detect(string settingsFile, bool isPortable)
    {
        XmlException? error = ReadXmlError(settingsFile);
        if (error is null)
        {
            return null;
        }

        // An installed copy can offer to delete its settings directory.
        string? directory = !isPortable && Path.IsPathFullyQualified(settingsFile)
            ? Path.GetDirectoryName(settingsFile)
            : null;
        return new StartupSettingsRepair(settingsFile, directory, error.Message);
    }

    internal void Show(IMessageBoxHost messages, Action restart)
    {
        string diagnostic = string.Join(
            Environment.NewLine + Environment.NewLine,
            $"There is a problem with the application settings XML configuration file.{Environment.NewLine}{_settingsFile}",
            $"The error message was: {_error}");

        // When there is no installed settings directory to delete, show the portable repair guidance.
        if (_installedDirectory is null)
        {
            ShowError($"{diagnostic}{Environment.NewLine}{Environment.NewLine}Problems with configuration can usually be solved by deleting the configuration file.");
            return;
        }

        if (messages.Show(
                owner: null,
                $"{diagnostic}{Environment.NewLine}{Environment.NewLine}Would you like to delete the settings directory and all files and folders in it?{Environment.NewLine}{_installedDirectory}",
                Caption,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Error,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        if (ReadXmlError(_settingsFile) is null)
        {
            ShowError("The settings file changed while the repair prompt was open. Restart Git Extensions to read the current settings.");
            return;
        }

        if (!_installedDirectory.TryDeleteDirectory(out string? errorMessage))
        {
            ShowError($"Could not delete all files and folders in {_installedDirectory}!{Environment.NewLine}{errorMessage}");
            return;
        }

        // Restart Git Extensions with the same arguments after old config is deleted?
        if (messages.Show(
                owner: null,
                $"Files have been deleted.{Environment.NewLine}{Environment.NewLine}Would you like to attempt to restart Git Extensions?",
                Caption,
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1) == DialogResult.OK)
        {
            try
            {
                restart();
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                ShowError(exception.Message);
            }
        }

        return;

        void ShowError(string text)
            => messages.Show(owner: null, text, Caption, MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1);
    }

    internal static void Restart()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not find the Git Extensions executable.");
        ProcessStartInfo start = CreateRestartStartInfo(executable, Environment.GetCommandLineArgs());
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not restart Git Extensions.");
    }

    internal static ProcessStartInfo CreateRestartStartInfo(string executable, string[] commandLine)
    {
        ProcessStartInfo start = new(executable) { UseShellExecute = false };
        GitAskPass.RestoreInheritedEnvironment(start.Environment);

        // The managed entry assembly is argv[0] when the executable is the .NET host.
        int firstArgument = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        foreach (string argument in commandLine.Skip(firstArgument))
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static XmlException? ReadXmlError(string file)
    {
        try
        {
            using StreamReader stream = new(file);
            using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { CheckCharacters = false });
            while (reader.Read())
            {
            }
        }
        catch (XmlException exception)
        {
            return exception;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The shared settings cache already handles missing and unreadable files.
        }

        return null;
    }

    private static bool ContainsXmlError(Exception exception)
    {
        // Each nested cause can be null.
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is XmlException)
            {
                return true;
            }
        }

        return false;
    }
}
