using System.Text;
using CommonTestUtils;
using GitUI.Compat;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FlatpakCredentialStoreTests
{
    private const string Request = "protocol=https\nhost=example.com\n";
    private Func<Task<byte[]?>> _retrieveSecret = null!;
    private Func<string> _directory = null!;
    private Func<string, string, TextWriter, Task<int>> _credentialCache = null!;
    private string _root = null!;
    private byte[]? _secret;
    private int _secretRequests;
    private readonly List<string> _cacheCalls = [];

    private string StorePath => Path.Combine(_root, "GitExtensions", "credentials");

    [SetUp]
    public void SetUp()
    {
        _retrieveSecret = FlatpakCredentialStore.TestAccessor.RetrieveSecret;
        _directory = FlatpakCredentialStore.TestAccessor.Directory;
        _credentialCache = FlatpakCredentialStore.TestAccessor.CredentialCache;
        _root = Path.Combine(Path.GetTempPath(), "GitExtensions.CredentialStore-" + Guid.NewGuid().ToString("N"));
        _secret = [.. Enumerable.Range(1, 64).Select(value => (byte)value)];
        _secretRequests = 0;
        _cacheCalls.Clear();
        FlatpakCredentialStore.TestAccessor.RetrieveSecret = () =>
        {
            _secretRequests++;

            // The store clears the secret after use, so each request gets its own copy.
            return Task.FromResult(_secret?.ToArray());
        };
        FlatpakCredentialStore.TestAccessor.Directory = () => Path.Combine(_root, "GitExtensions");
        FlatpakCredentialStore.TestAccessor.CredentialCache = async (action, request, output) =>
        {
            _cacheCalls.Add($"{action}\n{request}");
            if (action == "get")
            {
                await output.WriteAsync("username=cached\npassword=cached-pass\n");
            }

            return 0;
        };
    }

    [TearDown]
    public void TearDown()
    {
        FlatpakCredentialStore.TestAccessor.RetrieveSecret = _retrieveSecret;
        FlatpakCredentialStore.TestAccessor.Directory = _directory;
        FlatpakCredentialStore.TestAccessor.CredentialCache = _credentialCache;
        if (Directory.Exists(_root))
        {
            TestDirectory.Delete(_root);
        }
    }

    /// <summary>
    ///  Runs one helper action the way Git does: the request on standard input, ended by a blank line.
    /// </summary>
    private static async Task<(int ExitCode, string Output)> RunAsync(string action, string request = "")
    {
        StringWriter output = new() { NewLine = "\n" };
        int exitCode = await Task.Run(() => FlatpakCredentialStore.RunAsync(action, new StringReader(request + "\n"), output)).ConfigureAwait(false);
        return (exitCode, output.ToString());
    }

    private static Task StoreAsync(string username, string password, string extra = "")
        => RunAsync("store", $"{Request}username={username}\npassword={password}\n{extra}");

    [Test]
    public async Task Stored_credentials_should_be_returned_and_encrypted_at_rest()
    {
        await StoreAsync("user", "secret-token-1234");

        (await RunAsync("get", Request)).Should().Be((0, "username=user\npassword=secret-token-1234\n"));
        byte[] data = await File.ReadAllBytesAsync(StorePath);
        Encoding.ASCII.GetString(data, 0, 4).Should().Be("GECS");
        string text = Encoding.Latin1.GetString(data);
        text.Should().NotContain("secret-token-1234").And.NotContain("example.com").And.NotContain("user");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(StorePath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(Path.GetDirectoryName(StorePath)!).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.GetFiles(Path.GetDirectoryName(StorePath)!).Select(Path.GetFileName).Should().BeEquivalentTo("credentials", "credentials.lock");
    }

    [Test]
    public async Task Get_should_match_every_field_the_request_names()
    {
        await StoreAsync("user", "pass", "path=owner/repository.git\n");

        (await RunAsync("get", Request)).Output.Should().Contain("password=pass");
        (await RunAsync("get", $"{Request}username=user\n")).Output.Should().Contain("password=pass");
        (await RunAsync("get", $"{Request}path=owner/repository.git\n")).Output.Should().Contain("password=pass");
        (await RunAsync("get", $"{Request}username=other\n")).Output.Should().BeEmpty();
        (await RunAsync("get", $"{Request}path=owner/other.git\n")).Output.Should().BeEmpty();
        (await RunAsync("get", "protocol=https\nhost=example.org\n")).Output.Should().BeEmpty();
        (await RunAsync("get", "protocol=http\nhost=example.com\n")).Output.Should().BeEmpty();
        (await RunAsync("get", "host=example.com\n")).Output.Should().BeEmpty("a request without a protocol cannot be looked up");
    }

    [Test]
    public async Task Store_should_replace_the_same_account_and_keep_others()
    {
        await StoreAsync("user", "old");
        await StoreAsync("other", "other-pass");
        await StoreAsync("user", "new");

        (await RunAsync("get", $"{Request}username=user\n")).Output.Should().Be("username=user\npassword=new\n");
        (await RunAsync("get", $"{Request}username=other\n")).Output.Should().Be("username=other\npassword=other-pass\n");
        (await RunAsync("get", Request)).Output.Should().Contain("username=user", "the latest stored account answers first");
    }

    [Test]
    public async Task Store_should_ignore_incomplete_credentials()
    {
        await RunAsync("store", $"{Request}username=user\n");
        await RunAsync("store", "protocol=https\nusername=user\npassword=pass\n");

        File.Exists(StorePath).Should().BeFalse();
    }

    [Test]
    public async Task Expired_credentials_should_not_be_returned_and_should_be_dropped()
    {
        long past = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds();
        long future = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        await StoreAsync("expired", "old", $"password_expiry_utc={past}\n");
        await StoreAsync("valid", "token", $"password_expiry_utc={future}\noauth_refresh_token=refresh\n");

        (await RunAsync("get", $"{Request}username=expired\n")).Output.Should().BeEmpty();
        (await RunAsync("get", Request)).Output.Should().Be($"username=valid\npassword=token\npassword_expiry_utc={future}\noauth_refresh_token=refresh\n");
    }

    [Test]
    public async Task Erase_should_remove_matching_credentials_honouring_a_given_password()
    {
        await StoreAsync("user", "pass");
        await StoreAsync("other", "other-pass");

        await RunAsync("erase", $"{Request}username=user\npassword=wrong\n");
        (await RunAsync("get", $"{Request}username=user\n")).Output.Should().Contain("password=pass", "Git erases only the password it rejected");

        await RunAsync("erase", $"{Request}username=user\npassword=pass\n");
        (await RunAsync("get", $"{Request}username=user\n")).Output.Should().BeEmpty();
        (await RunAsync("get", $"{Request}username=other\n")).Output.Should().Contain("password=other-pass");

        await RunAsync("erase", Request);
        (await RunAsync("get", Request)).Output.Should().BeEmpty();
    }

    [Test]
    public async Task A_different_key_should_not_read_the_storage_and_store_should_replace_it()
    {
        await StoreAsync("user", "pass");
        _secret = [.. Enumerable.Repeat((byte)7, 64)];

        (await RunAsync("get", Request)).Should().Be((0, string.Empty));
        await StoreAsync("user", "new");
        (await RunAsync("get", Request)).Output.Should().Be("username=user\npassword=new\n");
    }

    [Test]
    public async Task A_damaged_storage_should_answer_nothing()
    {
        await StoreAsync("user", "pass");
        byte[] data = await File.ReadAllBytesAsync(StorePath);
        data[^1] ^= 1;
        await File.WriteAllBytesAsync(StorePath, data);

        (await RunAsync("get", Request)).Should().Be((0, string.Empty));
    }

    [Test]
    public async Task Without_a_Secret_portal_the_in_memory_cache_should_answer_and_nothing_should_be_written()
    {
        _secret = null;

        (await RunAsync("probe")).ExitCode.Should().Be(FlatpakCredentialStore.UnavailableExitCode);
        await StoreAsync("user", "pass");
        (await RunAsync("get", Request)).Should().Be((0, "username=cached\npassword=cached-pass\n"));

        _cacheCalls.Should().Equal($"store\n{Request}username=user\npassword=pass\n", $"get\n{Request}");
        Directory.Exists(_root).Should().BeFalse();
    }

    [Test]
    public async Task Probe_should_succeed_with_a_Secret_portal_without_touching_the_disk()
    {
        (await RunAsync("probe")).ExitCode.Should().Be(0);
        Directory.Exists(_root).Should().BeFalse();
    }

    [Test]
    public async Task Forget_should_delete_the_storage_and_stop_the_in_memory_cache()
    {
        await StoreAsync("user", "pass");
        int requests = _secretRequests;

        (await RunAsync("forget")).ExitCode.Should().Be(0);

        File.Exists(StorePath).Should().BeFalse();
        _cacheCalls.Should().Equal("exit\n");
        _secretRequests.Should().Be(requests, "forgetting needs no key");
        (await RunAsync("get", Request)).Output.Should().BeEmpty();
    }

    [Test]
    public async Task Unknown_actions_should_be_ignored()
    {
        (await RunAsync("list", Request)).Should().Be((0, string.Empty));
        _secretRequests.Should().Be(0);
        _cacheCalls.Should().BeEmpty();
    }

    [Test]
    public async Task Concurrent_stores_should_all_be_kept()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => StoreAsync($"user{index}", $"pass{index}")));

        for (int index = 0; index < 8; index++)
        {
            (await RunAsync("get", $"{Request}username=user{index}\n")).Output.Should().Contain($"password=pass{index}");
        }
    }
}
