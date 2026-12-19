using System.Runtime.CompilerServices;

namespace CommonTestUtils;

internal static class TestEnvironmentInitializer
{
    // TestCaseSource can access AppSettings during discovery, before NUnit runs any setup.
    [ModuleInitializer]
    internal static void Initialize() => RuntimeHelpers.RunClassConstructor(typeof(TestAppSettingsAttribute).TypeHandle);
}
