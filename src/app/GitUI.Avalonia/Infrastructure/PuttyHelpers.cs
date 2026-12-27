using System.Runtime.InteropServices;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Ssh;

namespace GitUI.Infrastructure;

public static class PuttyHelpers
{
    // An empty working directory makes the child process inherit GE's current directory, which may be a
    // repository (e.g. GE was started from it) and may be on a removable drive (#11834).
    // The system directory always exists and is on the fixed system drive.
    private static string AgentWorkingDirectory => Environment.SystemDirectory;

    // parity-scaffolding: substitutes the external Pageant process while preserving key selection and launch wiring.
    private static Func<string, IExecutable> CreatePageantExecutable { get; set; } = path => new Executable(path, AgentWorkingDirectory);

    /// <summary>
    ///  Starts PuTTY agent.
    /// </summary>
    /// <remarks>
    ///  The agent is a long-running process, so it is started with an explicit system working
    ///  directory: neither pinning a repository directory nor inheriting GE's current directory
    ///  (e.g. on a removable drive) may keep the drive locked for the agent's lifetime (#11834).
    /// </remarks>
    /// <exception cref="UserExternalOperationException">PuTTY executable cannot be found.</exception>
    /// <exception cref="COMException">The method was not called on the UI thread.</exception>
    public static void StartPageant()
    {
        // Exceptions must be thrown from the UI thread, otherwise we'll crash the app.
        PuttyTools.StartUtility(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string path = AppSettings.Pageant;
            ThrowIfFileNotFound(path, $"'{path}'\r\n\r\n{TranslatedStrings.ErrorSshPuTTYInstalled}");
            return path;
        }, AgentWorkingDirectory);
    }

    /// <summary>
    ///  Starts PuTTY key generator for the specified working directory.
    /// </summary>
    /// <param name="workingDirectory">The working directory.</param>
    /// <exception cref="UserExternalOperationException">PuTTY executable cannot be found.</exception>
    /// <exception cref="COMException">The method was not called on the UI thread.</exception>
    public static void StartPuttygen(string workingDirectory)
    {
        // Exceptions must be thrown from the UI thread, otherwise we'll crash the app.
        PuttyTools.StartUtility(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string path = AppSettings.Puttygen;
            ThrowIfFileNotFound(path, $"'{path}'\r\n\r\n{TranslatedStrings.ErrorSshPuTTYInstalled}");
            return path;
        }, workingDirectory);
    }

    /// <summary>
    ///  Starts PuTTY agent with the specified SSH key.
    /// </summary>
    /// <param name="sshKeyFileLoader">The delegate that provides the key to load.</param>
    /// <returns><see langword="true"/> if PuTTY agent was started successfully; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="UserExternalOperationException">
    ///  <para>PuTTY isn't configured is preferred SSH client.</para>
    ///  <para>- or -</para>
    ///  <para>PuTTY executable cannot be found.</para>
    ///  <para>- or -</para>
    ///  <para>The SSH key cannot be found.</para>
    /// </exception>
    /// <exception cref="COMException">The method was not called on the UI thread.</exception>
    public static bool StartPageantIfConfigured(Func<string?> sshKeyFileLoader)
    {
        // Exceptions must be thrown from the UI thread, otherwise we'll crash the app.
        PuttyAgentMode agent = PuttyTools.GetAgentMode(() => ThreadHelper.ThrowIfNotOnUIThread());
        if (agent == PuttyAgentMode.Unavailable)
        {
            return false;
        }

        if (agent != PuttyAgentMode.Configured)
        {
            throw new UserExternalOperationException(TranslatedStrings.ErrorSshPuTTYWhereConfigure,
                new ExternalOperationException(innerException: new Exception(TranslatedStrings.ErrorSshPuTTYNotConfigured)));
        }

        ThrowIfFileNotFound(AppSettings.Pageant, $"'{AppSettings.Pageant}'\r\n\r\n{TranslatedStrings.ErrorSshPuTTYInstalled}");

        IExecutable pageantExecutable = CreatePageantExecutable(AppSettings.Pageant);

        // ensure pageant is loaded, so we can wait for loading a key in the next command
        // otherwise we'll stuck there waiting until pageant exits
        if (!IsPageantRunning())
        {
            // NOTE we leave the process to dangle here
            IProcess process = pageantExecutable.Start();

            try
            {
                process.WaitForInputIdle();
            }
            catch (InvalidOperationException)
            {
                // The agent exited before it became idle (or has no message loop), so there is nothing to wait for.
                // Carry on, so that key loading reports the actual problem instead of crashing with a generic error.
            }
        }

        string? sshKeyFile = sshKeyFileLoader();
        if (string.IsNullOrWhiteSpace(sshKeyFile))
        {
            return false;
        }

        ThrowIfFileNotFound(sshKeyFile, $"'{sshKeyFile}'", TranslatedStrings.ErrorSshKeyNotFound);

        return PuttyTools.LoadKey(pageantExecutable, sshKeyFile);

        static bool IsPageantRunning() => PuttyTools.IsAgentRunning(AppSettings.Pageant);
    }

    private static void ThrowIfFileNotFound(string filePath, string errorMessage, string? heading = null)
    {
        if (!File.Exists(filePath))
        {
            throw new UserExternalOperationException(errorMessage,
                new ExternalOperationException(innerException: new FileNotFoundException(heading ?? TranslatedStrings.ErrorFileNotFound)));
        }
    }

    internal static class TestAccessor
    {
        internal static Func<string, IExecutable> CreatePageantExecutable
        {
            get => PuttyHelpers.CreatePageantExecutable;
            set => PuttyHelpers.CreatePageantExecutable = value;
        }
    }
}
