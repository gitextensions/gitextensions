namespace GitExtensionsTests;

internal static class TestTimeouts
{
    // Hang guards for asynchronous work under parallel build and test load.
    internal static readonly TimeSpan Operation = TimeSpan.FromSeconds(90);
    internal static readonly TimeSpan LongOperation = TimeSpan.FromMinutes(4);
}
