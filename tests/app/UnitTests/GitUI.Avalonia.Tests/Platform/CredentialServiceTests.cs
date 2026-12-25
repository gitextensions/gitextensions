using GitExtensions.Platform.Credentials;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CredentialServiceTests
{
    private const string Query = "protocol=https\nhost=example.test\n";
    private const string Account = Query + "username=user\n";
    private ICredentialStore _store = null!;
    private CredentialService _service = null!;
    private int _transactions;
    private bool _storedInTransaction;

    [SetUp]
    public void SetUp()
    {
        _store = Substitute.For<ICredentialStore>();
        _service = new(_store);
        _transactions = 0;
        _storedInTransaction = false;
        _store.When(store => store.Store(Arg.Any<GitCredential>(), Arg.Any<bool>())).Do(_ => _storedInTransaction = _transactions > 0);
    }

    [Test]
    public void Run_should_preserve_git_fields_and_ignore_capabilities()
    {
        var account = new GitCredential("https", "example.test:8443", "repo.git", "user", "a=b", "4102444800", "refresh");
        _store.Get(new("https", "example.test:8443", "repo.git"), true).Returns([account]);

        string output = Run("get", "protocol=https\r\nhost=example.test:8443\r\npath=repo.git\r\ncapability[]=state\r\n\r\nhost=ignored\r\n");

        output.Should().Be("username=user\npassword=a=b\npassword_expiry_utc=4102444800\noauth_refresh_token=refresh\n\n");
        Run("store", "protocol=https\nhost=example.test:8443\npath=repo.git\nusername=user\npassword=a=b\npassword_expiry_utc=4102444800\noauth_refresh_token=refresh\n");
        _store.Received(1).Store(account, true);
    }

    [TestCase("get", "host=example.test\n")]
    [TestCase("get", "protocol=https\n")]
    [TestCase("store", Account)]
    [TestCase("erase", Account + "not-a-field\n")]
    [TestCase("erase", Account + "password=abc\0def\n")]
    [TestCase("erase", "")]
    [TestCase("list", Account)]
    public void Run_should_ignore_incomplete_or_invalid_requests(string action, string request)
    {
        Run(action, request).Should().BeEmpty();
        _store.ReceivedCalls().Should().BeEmpty();
    }

    [Test]
    public void Run_should_erase_expired_items_before_returning_a_valid_match()
    {
        var request = new GitCredential("https", "example.test");
        var expired = request with { Username = "old", Password = "expired", PasswordExpiryUtc = "1" };
        var valid = request with { Username = "user", Password = "current" };
        _store.Get(request, false).Returns([expired, valid]);

        Run("get", Query, mayUnlock: false).Should().Be("username=user\npassword=current\n\n");
        _store.Received(1).Erase(expired, false);
        _store.DidNotReceive().Erase(valid, false);
    }

    [Test]
    public void Run_should_pass_the_supplied_password_and_the_unlock_policy_to_erase()
    {
        Run("erase", Account + "password=stale\n", mayUnlock: false).Should().BeEmpty();
        _store.Received(1).Erase(new("https", "example.test", Username: "user", Password: "stale"), false);
    }

    [Test]
    public void Run_should_report_the_store_status_and_forget_only_owned_items()
    {
        _store.Probe().Returns(CredentialStoreStatus.LibraryUnavailable);
        _store.ForgetOwn().Returns(true);

        _service.Run("probe", TextReader.Null, TextWriter.Null, mayUnlock: false).Should().Be(4);
        _service.Run("forget", TextReader.Null, TextWriter.Null, mayUnlock: true).Should().Be(0);
        _store.Received(1).ForgetOwn();
    }

    [Test]
    public void RunFallback_should_mark_a_returned_credential_and_not_store_it_again()
    {
        var account = new GitCredential("https", "example.test", Username: "user", Password: "secret");
        _store.Get(new("https", "example.test"), true).Returns([account]);
        int asked = 0;

        string answer = RunFallback("get", Query + "capability[]=authtype\ncapability[]=state\n", () => ++asked > 0);
        answer.Should().Be("capability[]=state\nstate[]=gitextensions.fallback:returned\nusername=user\npassword=secret\n\n");
        _store.ClearReceivedCalls();

        RunFallback("store", "capability[]=state\n" + Query + "username=user\npassword=secret\nstate[]=gitextensions.fallback:returned\n", () => ++asked > 0)
            .Should().BeEmpty();
        asked.Should().Be(0);
        _store.ReceivedCalls().Should().BeEmpty();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RunFallback_should_ask_before_any_keyring_access_when_git_returns_helper_state(bool accepted)
    {
        var account = new GitCredential("https", "example.test", Username: "user", Password: "typed");
        bool asked = false;

        RunFallback("store", "capability[]=state\n" + Query + "username=user\npassword=typed\n", () =>
        {
            _store.ReceivedCalls().Should().BeEmpty();
            _transactions.Should().Be(0);
            asked = true;
            return accepted;
        }).Should().BeEmpty();

        asked.Should().BeTrue();
        _store.DidNotReceiveWithAnyArgs().Get(default!, default);
        if (accepted)
        {
            _store.Received(1).Store(account, true);
            _storedInTransaction.Should().BeTrue();
        }
        else
        {
            _store.ReceivedCalls().Should().BeEmpty();
        }
    }

    [Test]
    public void RunFallback_should_compare_with_the_stored_entry_when_git_has_no_helper_state()
    {
        var account = new GitCredential("https", "example.test", Username: "user", Password: "secret");
        _store.Get(account, true).Returns([account]);
        int asked = 0;

        RunFallback("get", Query, () => ++asked > 0).Should().BeEmpty();
        RunFallback("store", Account + "password=secret\n", () => ++asked > 0).Should().BeEmpty();
        RunFallback("store", Account + "password=changed\n", () => ++asked > 0).Should().BeEmpty();

        asked.Should().Be(1);
        _store.Received(1).Store(account with { Password = "changed" }, true);
        _store.DidNotReceive().Store(account, Arg.Any<bool>());
    }

    [Test]
    public void RunFallback_should_not_store_without_unlock_permission()
    {
        RunFallback("store", "capability[]=state\n" + Account + "password=typed\n", () => true, mayUnlock: false).Should().BeEmpty();

        _store.ReceivedCalls().Should().BeEmpty();
    }

    private string RunFallback(string action, string request, Func<bool> confirmStore, bool mayUnlock = true)
    {
        using StringReader input = new(request);
        using StringWriter output = new();
        _service.RunFallback(action, input, output, mayUnlock, confirmStore, () =>
        {
            _transactions++;
            return new Transaction(() => _transactions--);
        }).Should().Be(0);
        _transactions.Should().Be(0);
        return output.ToString();
    }

    private sealed class Transaction(Action close) : IDisposable
    {
        public void Dispose() => close();
    }

    private string Run(string action, string request, bool mayUnlock = true)
    {
        using StringReader input = new(request);
        using StringWriter output = new();
        _service.Run(action, input, output, mayUnlock).Should().Be(0);
        return output.ToString();
    }
}
