using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.LogicalTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Git;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class CredentialStorageSettingsTests
{
    private Func<bool> _isFlatpak = null!;
    private Func<string, Task<int>> _store = null!;
    private Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> _query = null!;
    private Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> _hostGitQuery = null!;
    private bool _builtIn;
    private string? _storeEnvironment;
    private JoinableTaskContext? _previousContext;
    private JoinableTaskContext _context = null!;
    private readonly List<string> _requests = [];

    [SetUp]
    public void SetUp()
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        _isFlatpak = FlatpakHostGit.TestAccessor.IsFlatpak;
        _hostGitQuery = FlatpakGit.TestAccessor.Query;
        _store = CredentialStorageSettings.TestAccessor.Store;
        _query = CredentialStorageSettings.TestAccessor.Query;
        _builtIn = CredentialStorageSettings.UseBuiltInStorage.Value;
        _storeEnvironment = Environment.GetEnvironmentVariable(CredentialStorageSettings.StoreEnvironmentVariable);
        _requests.Clear();
        _previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        _context = new JoinableTaskContext();
        ThreadHelper.JoinableTaskContext = _context;
    }

    [TearDown]
    public void TearDown()
    {
        FlatpakHostGit.TestAccessor.IsFlatpak = _isFlatpak;
        FlatpakGit.TestAccessor.Query = _hostGitQuery;
        CredentialStorageSettings.TestAccessor.Store = _store;
        CredentialStorageSettings.TestAccessor.Query = _query;
        CredentialStorageSettings.UseBuiltInStorage.Value = _builtIn;
        Environment.SetEnvironmentVariable(CredentialStorageSettings.StoreEnvironmentVariable, _storeEnvironment);
        ThreadHelper.JoinableTaskContext = _previousContext!;
        _context.Dispose();
    }

    /// <summary>
    ///  Answers the host-command and package processes the way a configured Flatpak would.
    /// </summary>
    private void Answer(bool hostAccess = true, int hostHelpers = 0, int store = 0)
    {
        CredentialStorageSettings.TestAccessor.Query = request =>
        {
            string command = request.FileName == "/usr/bin/flatpak-spawn"
                ? string.Join(' ', request.ArgumentList.SkipWhile(argument => argument.StartsWith("--", StringComparison.Ordinal)))
                : $"{request.FileName} {string.Join(' ', request.ArgumentList)}";
            _requests.Add(command);
            int exitCode = command switch
            {
                "/bin/true" => hostAccess ? 0 : 1,
                _ when command.StartsWith("/bin/sh", StringComparison.Ordinal) => hostAccess ? hostHelpers : 1,
                _ => 1,
            };
            return Task.FromResult((exitCode, string.Empty, string.Empty));
        };
        CredentialStorageSettings.TestAccessor.Store = action =>
        {
            _requests.Add($"store {action}");
            return Task.FromResult(store);
        };
    }

    private static GitSettingsPage CreatePage()
    {
        GitSettingsPage page = new();
        page.LoadSettings();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return page;
    }

    /// <summary>
    ///  Runs UI jobs until the page's background host probes have applied their answer.
    /// </summary>
    private static void WaitFor(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the page should apply the host probe answers");
            Thread.Sleep(10);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    private static T Find<T>(GitSettingsPage page, string name)
        where T : Control
        => page.GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);

    [AvaloniaTest]
    public void Credential_choice_should_use_the_system_keyring_on_unconfined_Linux()
    {
        FlatpakHostGit.TestAccessor.IsFlatpak = () => false;
        Answer(store: 4);
        using GitSettingsPage page = CreatePage();
        if (OperatingSystem.IsLinux())
        {
            RadioButton helpers = Find<RadioButton>(page, "_NO_TRANSLATE_rbHostCredentials");
            RadioButton builtIn = Find<RadioButton>(page, "_NO_TRANSLATE_rbBuiltInCredentials");
            helpers.Content.Should().Be("Git's own credential helpers");
            builtIn.Content.Should().Be("Built-in storage (system keyring)");
            builtIn.IsChecked = true;
            TextBlock status = Find<TextBlock>(page, "_NO_TRANSLATE_lblCredentialStatus");
            WaitFor(() => status.IsVisible);
            status.Text.Should().Be("The system keyring library (libsecret) is not installed; credentials are not saved.");
            _requests.Should().Contain("store probe").And.NotContain(request => request.StartsWith("/bin/", StringComparison.Ordinal));
        }
        else
        {
            page.GetLogicalDescendants().OfType<RadioButton>().Select(control => control.Name).OfType<string>()
                .Should().NotContain(name => name.Contains("Credentials"));
            _requests.Should().BeEmpty();
        }
    }

    [Test]
    public void Built_in_storage_should_use_the_new_key_without_migrating_the_old_one()
    {
        using AppSettingsTestScope scope = new();
        BooleanSetting legacy = new(new AppSettingsPath("FlatpakCredentials"), nameof(CredentialStorageSettings.UseBuiltInStorage), defaultValue: false);
        legacy.Value = true;

        CredentialStorageSettings.UseBuiltInStorage.Value.Should().BeFalse();
        CredentialStorageSettings.UseBuiltInStorage.Value = true;
        legacy.Value = false;

        CredentialStorageSettings.UseBuiltInStorage.Value.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Credential_choice_should_save_the_app_setting_and_reach_the_Git_wrappers()
    {
        FlatpakHostGit.TestAccessor.IsFlatpak = () => true;
        CredentialStorageSettings.UseBuiltInStorage.Value = false;
        Answer();
        using GitSettingsPage page = CreatePage();
        RadioButton host = Find<RadioButton>(page, "_NO_TRANSLATE_rbHostCredentials");
        RadioButton builtIn = Find<RadioButton>(page, "_NO_TRANSLATE_rbBuiltInCredentials");
        Button forget = Find<Button>(page, "_NO_TRANSLATE_btnForgetCredentials");
        host.IsChecked.Should().BeTrue();
        forget.IsVisible.Should().BeFalse();

        builtIn.IsChecked = true;
        forget.IsVisible.Should().BeTrue();
        CredentialStorageSettings.UseBuiltInStorage.Value.Should().BeFalse("the choice applies only when the page is saved");
        page.SaveSettings();
        CredentialStorageSettings.UseBuiltInStorage.Value.Should().BeTrue();
        FlatpakHostGit.InitializeEnvironment();
        Environment.GetEnvironmentVariable(CredentialStorageSettings.StoreEnvironmentVariable).Should().Be("builtin");

        page.LoadSettings();
        builtIn.IsChecked.Should().BeTrue();
        host.IsChecked = true;
        page.SaveSettings();
        FlatpakHostGit.InitializeEnvironment();
        Environment.GetEnvironmentVariable(CredentialStorageSettings.StoreEnvironmentVariable).Should().Be("host");
    }

    [AvaloniaTest]
    public void Forget_should_follow_sandbox_entries_even_when_host_helpers_are_selected()
    {
        CredentialStorageSettings.UseBuiltInStorage.Value = false;
        using HostGitMessages messages = new();
        Grid grid = new();
        bool saved = true;
        CredentialOptions options = new(grid, grid, messages, 0, messages.HostCredentialHelpers,
            messages.SandboxKeyring, null, CredentialStorageSettings.UseBuiltInStorage,
            _ => Task.FromResult<string?>(null), () => Task.FromResult(true), () => Task.FromResult(saved));
        Button forget = grid.GetLogicalDescendants().OfType<Button>().Single(button => button.Name == "_NO_TRANSLATE_btnForgetCredentials");

        options.SettingsToPage();
        WaitFor(() => forget.IsVisible);
        saved = false;
        options.SettingsToPage();
        WaitFor(() => !forget.IsVisible);
        CredentialStorageSettings.UseBuiltInStorage.Value.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Missing_host_permission_should_disable_the_host_choices_and_name_the_override()
    {
        FlatpakHostGit.TestAccessor.IsFlatpak = () => true;
        CredentialStorageSettings.UseBuiltInStorage.Value = false;
        Answer(hostAccess: false);
        using GitSettingsPage page = CreatePage();
        using HostGitMessages messages = new();

        TextBlock access = Find<TextBlock>(page, "_NO_TRANSLATE_lblHostAccess");
        TextBlock status = Find<TextBlock>(page, "_NO_TRANSLATE_lblCredentialStatus");
        WaitFor(() => access.IsVisible && status.IsVisible);
        Find<CheckBox>(page, "_NO_TRANSLATE_chkUseHostGit").IsEnabled.Should().BeFalse();
        Find<RadioButton>(page, "_NO_TRANSLATE_rbHostCredentials").IsEnabled.Should().BeFalse();
        access.Text.Should().Contain("flatpak override --user --talk-name=org.freedesktop.Flatpak");
        status.Text.Should().Be(messages.HostCredentialsUnavailable);
    }

    [TestCase(true, 0, 0, false, null)]
    [TestCase(true, 45, 0, false, "noHelper")]
    [TestCase(true, 44, 0, false, "noHelper")]
    [TestCase(true, 1, 0, false, "unavailable")]
    [TestCase(false, 0, 0, false, "unavailable")]
    [TestCase(true, 45, 3, false, "noHelper+keyring")]
    [TestCase(true, 0, 3, false, null)]
    [TestCase(true, 0, 0, true, null)]
    [TestCase(true, 0, 3, true, "keyring")]
    [TestCase(false, 0, 3, true, "keyring")]
    public async Task Status_should_describe_the_storage_that_actually_answers(
        bool hostAccess, int hostHelpers, int store, bool builtIn, string? expected)
    {
        Answer(hostAccess, hostHelpers, store);
        using HostGitMessages messages = new();
        // The fixture installs the UI synchronization context, which no dispatcher pumps in a plain test.
        string? status = await Task.Run(() => CredentialStorageSettings.GetStatusAsync(builtIn, messages.CredentialStatus)).ConfigureAwait(false);
        status.Should().Be(expected switch
        {
            "noHelper" => messages.NoHostCredentialHelper,
            "unavailable" => messages.HostCredentialsUnavailable,
            "keyring" => messages.KeyringUnavailable,
            "noHelper+keyring" => $"{messages.NoHostCredentialHelper} {messages.KeyringUnavailable}",
            _ => null,
        });
        if (builtIn)
        {
            _requests.Should().NotContain(request => request == "/bin/true" || request.StartsWith("/bin/sh", StringComparison.Ordinal),
                "the built-in storage never asks the host");
        }
    }

    [Test]
    public async Task Forget_should_erase_only_the_built_in_storage()
    {
        Answer();
        (await Task.Run(CredentialStorageSettings.ForgetBuiltInCredentialsAsync).ConfigureAwait(false)).Should().BeTrue();
        _requests.Should().Equal("store forget");
        Answer(store: 1);
        (await Task.Run(CredentialStorageSettings.ForgetBuiltInCredentialsAsync).ConfigureAwait(false)).Should().BeFalse();
    }
}
