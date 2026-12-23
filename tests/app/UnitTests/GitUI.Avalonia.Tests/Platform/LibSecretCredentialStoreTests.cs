using System.Diagnostics;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Git;

namespace GitExtensionsTests;

[TestFixture]
[Platform("Linux")]
public sealed class LibSecretCredentialStoreTests
{
    private const string Query = "protocol=https\nhost=example.test:8443\npath=repo.git\n";
    private const string Account = Query + "username=user\n";
    private string _directory = null!;

    [SetUp]
    public void SetUp()
        => _directory = Directory.CreateTempSubdirectory("GitExtensions.LibSecret-").FullName;

    [TearDown]
    public void TearDown() => TestDirectory.Delete(_directory);

    [Test]
    public async Task Helper_should_round_trip_replace_and_erase_through_the_encrypted_file_keyring()
    {
        (int code, _) = await RunAsync("probe");
        code.Should().Be(0, "Ubuntu must have libsecret-1-0 with the encrypted file backend");

        await SendAsync("store", Account + "password=fixture-native-credential\npassword_expiry_utc=4102444800\noauth_refresh_token=refresh\n");
        (await SendAsync("get", Query)).Should().Be("username=user\npassword=fixture-native-credential\npassword_expiry_utc=4102444800\noauth_refresh_token=refresh\n\n");
        (await SendAsync("get", Query.Replace("8443", "443", StringComparison.Ordinal))).Should().BeEmpty();
        (await SendAsync("get", Query.Replace("repo.git", "other.git", StringComparison.Ordinal))).Should().BeEmpty();
        (await SendAsync("get", Query + "username=other\n")).Should().BeEmpty();

        string path = Path.Combine(_directory, "test.keyring");
        (await LibSecretCredentialStore.TestAccessor.HasMarkedItemsAsync(path)).Should().BeTrue();
        byte[] bytes = File.ReadAllBytes(path);
        bytes.AsSpan().IndexOf("fixture-native-credential"u8).Should().Be(-1);

        await SendAsync("store", Account + "password=replacement\n");
        await SendAsync("erase", Account + "password=fixture-native-credential\n");
        (await SendAsync("get", Query)).Should().Contain("password=replacement\n");

        await SendAsync("erase", string.Empty);
        (await SendAsync("get", Query)).Should().Contain("password=replacement\n");

        await SendAsync("erase", Account + "password=replacement\n");
        (await LibSecretCredentialStore.TestAccessor.HasMarkedItemsAsync(path)).Should().BeFalse();
        (await SendAsync("get", Query)).Should().BeEmpty();
    }

    [Test]
    public async Task Helper_should_ignore_expired_credentials_and_never_unlock_for_a_background_store()
    {
        await SendAsync("store", Account + "password=expired\npassword_expiry_utc=1\n");
        (await SendAsync("get", Query)).Should().BeEmpty();
        await SendAsync("store", Account + "password=background\n", mayUnlock: false);
        (await SendAsync("get", Query)).Should().BeEmpty();
        await SendAsync("store", Account + "password=interactive\n");
        (await SendAsync("get", Query, mayUnlock: false)).Should().Contain("password=interactive\n");
    }

    [Test]
    public async Task Helper_should_keep_all_concurrent_stores()
    {
        int[] accounts = Enumerable.Range(0, 8).ToArray();
        await Task.WhenAll(accounts.Select(index => SendAsync("store", Query + $"username=user{index}\npassword=password{index}\n")));

        foreach (int index in accounts)
        {
            (await SendAsync("get", Query + $"username=user{index}\n")).Should().Contain($"password=password{index}\n");
        }

        await SendAsync("forget", string.Empty);
        (await SendAsync("get", Query)).Should().BeEmpty();
    }

    [Test]
    public async Task Helper_should_read_unmarked_items_and_forget_only_its_own()
    {
        if (!PathUtil.TryFindFullPath("secret-tool", out string? toolPath))
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITEXTENSIONS_GATE_RESULTS")))
            {
                Assert.Fail("The Linux gate requires secret-tool to verify libsecret interoperability.");
            }

            Assert.Ignore("The optional secret-tool CLI seeds an external record for this interoperability test.");
            return;
        }

        ProcessStartInfo seed = new(toolPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        string[] arguments = ["store", "--label=Git: https://example.test:8443/repo.git",
            "user", "external", "protocol", "https", "server", "example.test", "port", "8443", "object", "repo.git"];
        foreach (string argument in arguments)
        {
            seed.ArgumentList.Add(argument);
        }

        ConfigureEnvironment(seed, mayUnlock: true);
        (int code, _) = await ExecuteAsync(seed, "external-pass");
        code.Should().Be(0);
        await SendAsync("store", Account + "password=owned\n");

        const string externalAccount = Query + "username=external\n";
        (await SendAsync("get", externalAccount)).Should().Contain("password=external-pass\n");
        await SendAsync("forget", string.Empty);

        (await SendAsync("get", Account)).Should().BeEmpty();
        (await SendAsync("get", externalAccount)).Should().Contain("password=external-pass\n");
    }

    [Test]
    public void Probe_should_report_an_unavailable_library_without_falling_back()
    {
        using LibSecretCredentialStore store = LibSecretCredentialStore.TestAccessor.CreateWithLibrary("libsecret-ge-missing-fixture.so.0");
        store.Probe().Should().Be(CredentialStoreStatus.LibraryUnavailable);
        store.Get(new("https", "example.test"), mayUnlock: true).Should().BeEmpty();
        store.ForgetOwn().Should().BeFalse();
    }

    [Test]
    public void Erase_should_refuse_an_empty_native_filter()
    {
        Action clear = () => LibSecretCredentialStore.TestAccessor.ClearEmptyFilter();
        clear.Should().Throw<ArgumentException>().WithMessage("*non-empty filter*");
    }

    private async Task<string> SendAsync(string action, string input, bool mayUnlock = true)
    {
        (int code, string output) = await RunAsync(action, input, mayUnlock);
        code.Should().Be(0);
        return output;
    }

    private async Task<(int Code, string Output)> RunAsync(string action, string input = "", bool mayUnlock = true)
    {
        ProcessStartInfo request = new("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        request.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "GitExtensions.Avalonia.dll"));
        request.ArgumentList.Add(CredentialService.Command);
        request.ArgumentList.Add(action);
        ConfigureEnvironment(request, mayUnlock);
        return await ExecuteAsync(request, input);
    }

    private void ConfigureEnvironment(ProcessStartInfo request, bool mayUnlock)
    {
        request.Environment["XDG_CACHE_HOME"] = _directory;
        request.Environment["XDG_DATA_HOME"] = _directory;
        request.Environment["SECRET_BACKEND"] = "file";
        request.Environment["SECRET_FILE_TEST_PATH"] = Path.Combine(_directory, "test.keyring");
        request.Environment["SECRET_FILE_TEST_PASSWORD"] = "disposable-keyring";
        if (mayUnlock)
        {
            request.Environment.Remove(GitProcessEnvironment.MayUnlockKeyring);
        }
        else
        {
            request.Environment[GitProcessEnvironment.MayUnlockKeyring] = "0";
        }
    }

    private static async Task<(int Code, string Output)> ExecuteAsync(ProcessStartInfo request, string input)
    {
        using Process process = Process.Start(request)!;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(35));
        Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.StandardInput.WriteAsync(input + "\n");
        process.StandardInput.Close();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }

        string diagnostics = await error;
        if (diagnostics.Length > 0)
        {
            await TestContext.Progress.WriteLineAsync(diagnostics);
        }

        return (process.ExitCode, await output);
    }
}
