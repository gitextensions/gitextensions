using System.Text;
using BugReporter.Serialization;
using GitUI;
using Microsoft.VisualStudio.Threading;

namespace BugReporter;

internal static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // This form created to obtain UI synchronization context only
        using (new Form())
        {
            // Store the shared JoinableTaskContext
            ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        }

        // If an error happens before we had a chance to init the environment information
        // the call to GetInformation() from BugReporter.ShowNBug() will fail.
        // There's no perf hit calling Initialise() multiple times.
        UserEnvironmentInformation.Initialise(ThisAssembly.Git.Sha, ThisAssembly.Git.IsDirty);

        SerializableException? exception = DecodePayload(Environment.GetCommandLineArgs());

        // No specific info extracted from these exceptions
        string exceptionInfo = "";
        exception ??= new(new Exception("Missing error payload"));

        new BugReportForm().ShowDialog(owner: null, exception, exceptionInfo, UserEnvironmentInformation.GetInformation(), canIgnore: true, showIgnore: false, focusDetails: false);
    }

    /// <summary>
    ///  Decodes the error payload passed by <c>BugReportInvoker</c> as the single command-line argument.
    /// </summary>
    /// <param name="commandLineArgs">The result of <see cref="Environment.GetCommandLineArgs"/>, i.e. including the executable path.</param>
    private static SerializableException? DecodePayload(string[] commandLineArgs)
    {
        SerializableException? exception = null;

        // The first element is the path to the executable, not a payload (refer to https://github.com/gitextensions/gitextensions/issues/13505).
        foreach (string arg in commandLineArgs.Skip(1))
        {
            string xml;
            try
            {
                xml = Base64Decode(arg);
            }
            catch (Exception ex)
            {
                exception = new(new Exception($"Failed to decode the error payload\r\n{arg}", ex));
                continue;
            }

            try
            {
                exception = SerializableException.FromXmlString(xml);
            }
            catch (Exception ex)
            {
                exception = new(new Exception($"Failed to decode/parse error payload\r\n{xml}", ex));
            }
        }

        return exception;
    }

    private static string Base64Decode(string base64EncodedData)
    {
        byte[] base64EncodedBytes = Convert.FromBase64String(base64EncodedData);
        return Encoding.UTF8.GetString(base64EncodedBytes);
    }

    internal static TestAccessor GetTestAccessor() => new();

    internal readonly struct TestAccessor
    {
        public SerializableException? DecodePayload(string[] commandLineArgs) => Program.DecodePayload(commandLineArgs);
    }
}
