using CommonTestUtils;

[SetUpFixture]
// No namespace, so it runs for all tests.
#pragma warning disable CA1050 // Declare types in namespaces
public class GlobalSetupOnce
#pragma warning restore CA1050 // Declare types in namespaces
{
    private readonly Dictionary<string, string?> _originalEnvironment = [];

    [OneTimeSetUp]
    public void RunBeforeAnyTests()
    {
        // Some forms create temp files by display name. Keep those and any child git processes inside this run.
        string profile = TestAppSettingsAttribute.DataDirectory;
        string temp = Directory.CreateDirectory(Path.Combine(profile, "tmp")).FullName;
        string gitConfig = Path.Combine(profile, ".gitconfig");
        File.WriteAllText(gitConfig, string.Empty);
        SetVariable("TEMP", temp);
        SetVariable("TMP", temp);
        SetVariable("GIT_CONFIG_GLOBAL", gitConfig);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        return;

        void SetVariable(string name, string value)
        {
            _originalEnvironment.Add(name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    [OneTimeTearDown]
    public void RunAfterAnyTests()
    {
        foreach ((string name, string? value) in _originalEnvironment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
