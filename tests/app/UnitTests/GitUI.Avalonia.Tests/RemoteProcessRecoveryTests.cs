using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.HelperDialogs;
using GitUI.Infrastructure;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class RemoteProcessRecoveryTests
{
    private ServiceContainer _services = null!;
    private string _directory = null!;
    private string? _globalConfig;
    private string _sshPath = null!;
    private bool _closeProcess;
    private bool _confirmBranch;
    private bool _confirmTracking;
    private WinFormsShims.IMessageBoxHost? _messageBoxes;
    private Func<string, bool> _connectHost = null!;
    private Func<string, IExecutable> _createPageant = null!;
    private string _pageantPath = null!;
    private readonly List<FailureOnceRunner> _runners = [];
    private FormRemoteProcess? _process;
    private string? _remote;
    private bool _timedOut;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _directory = Path.Combine(Path.GetTempPath(), $"GitExtensions.RemoteRecovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _globalConfig = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        string config = Path.Combine(_directory, "global.config");
        File.WriteAllText(config, string.Empty);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        _sshPath = AppSettings.SshPath;
        _closeProcess = AppSettings.CloseProcessDialog;
        _confirmBranch = AppSettings.DontConfirmPushNewBranch.Value;
        _confirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        try
        {
            _messageBoxes = WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            _messageBoxes = null;
        }

        _connectHost = FormRemoteProcess.TestAccessor.ConnectHost;
        _createPageant = PuttyHelpers.TestAccessor.CreatePageantExecutable;
        _pageantPath = AppSettings.Pageant;
        AppSettings.SshPath = "plink.exe";
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontConfirmPushNewBranch.Value = true;
        AppSettings.DontConfirmAddTrackingRef.Value = true;
        _services = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_services);
        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver resolver = new(fileSystem);
        _services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _services.AddService<IGitDirectoryResolver>(resolver);
        _services.AddService<IRepositoryDescriptionProvider>(new RepositoryDescriptionProvider(resolver));
        GitCommands.ServiceContainerRegistry.RegisterServices(_services);
        GitUI.ServiceContainerRegistry.RegisterServices(_services);
        _runners.Clear();
        _process = null;
        _remote = null;
        _timedOut = false;
    }

    [TearDown]
    public void TearDown()
    {
        _process?.Close();
        foreach (FailureOnceRunner runner in _runners)
        {
            runner.Dispose();
        }

        FormRemoteProcess.TestAccessor.ConnectHost = _connectHost;
        PuttyHelpers.TestAccessor.CreatePageantExecutable = _createPageant;
        AppSettings.Pageant = _pageantPath;
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes!;
        AppSettings.SshPath = _sshPath;
        AppSettings.CloseProcessDialog.Value = _closeProcess;
        AppSettings.DontConfirmPushNewBranch.Value = _confirmBranch;
        AppSettings.DontConfirmAddTrackingRef.Value = _confirmTracking;
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", _globalConfig);
        _services.Dispose();
        TestDirectory.Delete(_directory);
    }

    [AvaloniaTest]
    public async Task Remote_process_should_validate_the_configured_plink_before_resolving_the_command()
    {
        using AppSettingsTestScope settings = new();
        string path = Path.Combine(_directory, "missing-plink");
        AppSettings.Plink = path;
        Action connect = () => FormRemoteProcess.TestAccessor.ConnectHost("example.invalid");
        UserExternalOperationException error = connect.Should().Throw<UserExternalOperationException>().Which;
        error.Context.Should().Contain(path);
        error.InnerException.Should().BeOfType<FileNotFoundException>();

        File.WriteAllText(path, string.Empty);
        InvalidOperationException missing = new("Missing command interpreter");
        Plink plink = new(new Executable(() => throw missing));
        Func<Task> invoke = () => plink.ConnectAsync("example.invalid");
        (await invoke.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(missing);
    }

    [AvaloniaTest]
    [TestCase("ssh.exe", false)]
    [TestCase("TortoisePlink.exe", true)]
    public void StartPageantIfConfigured_should_validate_the_client_and_agent_before_requesting_a_key(string client, bool plink)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.SshPath = client;
        string path = Path.Combine(_directory, "missing agent.exe");
        AppSettings.Pageant = path;
        PuttyHelpers.TestAccessor.CreatePageantExecutable = _ => throw new InvalidOperationException("Unexpected agent creation");
        bool loaded = false;
        Action start = () => loaded = PuttyHelpers.StartPageantIfConfigured(() => throw new InvalidOperationException("Unexpected key request"));

        if (!OperatingSystem.IsWindows())
        {
            start();
            loaded.Should().BeFalse();
            return;
        }

        UserExternalOperationException error = start.Should().Throw<UserExternalOperationException>().Which;
        if (plink)
        {
            error.Message.Should().Be(TranslatedStrings.ErrorFileNotFound);
            error.InnerException.Should().BeOfType<FileNotFoundException>();
            error.Context.Should().Be($"'{path}'\r\n\r\n{TranslatedStrings.ErrorSshPuTTYInstalled}");
        }
        else
        {
            error.Message.Should().Be(TranslatedStrings.ErrorSshPuTTYNotConfigured);
            error.Context.Should().Be(TranslatedStrings.ErrorSshPuTTYWhereConfigure);
        }
    }

    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("")]
    [TestCase("\t")]
    public void StartPageantIfConfigured_should_wait_for_the_agent_before_rejecting_a_blank_key(string? key)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.SshPath = "plink.exe";
        string path = Path.Combine(_directory, $"pageant-{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, string.Empty);
        AppSettings.Pageant = path;
        IExecutable executable = Substitute.For<IExecutable>();
        IProcess agent = Substitute.For<IProcess>();
        executable.Start().Returns(agent);
        PuttyHelpers.TestAccessor.CreatePageantExecutable = _ => executable;
        int requests = 0;

        bool loaded = PuttyHelpers.StartPageantIfConfigured(() =>
        {
            requests++;
            agent.Received(1).WaitForInputIdle();
            return key;
        });

        loaded.Should().BeFalse();
        int expected = OperatingSystem.IsWindows() ? 1 : 0;
        requests.Should().Be(expected);
        executable.ReceivedWithAnyArgs(expected).Start();
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    public void StartPageantIfConfigured_should_reuse_a_running_agent_and_report_a_missing_key()
    {
        using AppSettingsTestScope settings = new();
        // Process lookup uses the configured file's stem. Match the test host with an empty file.
        using Process host = Process.GetCurrentProcess();
        string path = Path.Combine(_directory, host.ProcessName + ".exe");
        File.WriteAllText(path, string.Empty);
        AppSettings.Pageant = path;
        IExecutable executable = Substitute.For<IExecutable>();
        PuttyHelpers.TestAccessor.CreatePageantExecutable = _ => executable;
        string key = Path.Combine(_directory, "missing key.ppk");
        int requests = 0;
        Action start = () => PuttyHelpers.StartPageantIfConfigured(() =>
        {
            requests++;
            return key;
        });

        UserExternalOperationException error = start.Should().Throw<UserExternalOperationException>().Which;
        error.Message.Should().Be(TranslatedStrings.ErrorSshKeyNotFound);
        error.InnerException.Should().BeOfType<FileNotFoundException>();
        error.Context.Should().Be($"'{key}'");
        requests.Should().Be(1);
        executable.DidNotReceiveWithAnyArgs().Start();
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase(0, true)]
    [TestCase(1, false)]
    public void StartPageantIfConfigured_should_use_the_system_directory_and_load_the_key_after_an_early_agent_exit(int keyExitCode, bool expected)
    {
        string pageantPath = Path.Combine(_directory, $"pageant-{Guid.NewGuid():N}.exe");
        string keyPath = Path.Combine(_directory, "chosen key.ppk");
        File.WriteAllText(pageantPath, string.Empty);
        File.WriteAllText(keyPath, "external test key");
        AppSettings.Pageant = pageantPath;

        IExecutable executable = Substitute.For<IExecutable>();
        IProcess agent = Substitute.For<IProcess>();
        agent.When(process => process.WaitForInputIdle()).Do(_ => throw new InvalidOperationException());
        IProcess keyLoader = Substitute.For<IProcess>();
        keyLoader.WaitForExitAsync().Returns(Task.FromResult(keyExitCode));
        List<string> starts = [];
        executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                starts.Add(call.Arg<ArgumentString>().ToString());
                return starts.Count == 1 ? agent : keyLoader;
            });
        PuttyHelpers.TestAccessor.CreatePageantExecutable = path =>
        {
            IExecutable actual = _createPageant(path);
            actual.Command.Should().Be(pageantPath);
            actual.WorkingDir.Should().Be(Environment.SystemDirectory);
            return executable;
        };

        PuttyHelpers.StartPageantIfConfigured(() => keyPath).Should().Be(expected);

        agent.Received(1).WaitForInputIdle();
        starts.Should().Equal(string.Empty, keyPath.Quote());
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase("accepted then canceled")]
    [TestCase("blocked source edit")]
    [TestCase("closed")]
    public void Clone_should_block_source_input_and_handle_key_selection_cancel_and_close(string change)
    {
        GitModule module = CreateRepository();
        string keyPath = Path.Combine(_directory, "chosen key.ppk");
        string pageantPath = Path.Combine(_directory, "test-pageant.exe");
        File.WriteAllText(keyPath, "external test key");
        File.WriteAllText(pageantPath, string.Empty);
        AppSettings.Pageant = pageantPath;
        IProcess process = Substitute.For<IProcess>();
        process.WaitForExitAsync().Returns(Task.FromResult(0));
        IExecutable executable = Substitute.For<IExecutable>();
        executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(process);
        int launches = 0;
        PuttyHelpers.TestAccessor.CreatePageantExecutable = _ =>
        {
            launches++;
            return executable;
        };

        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(new Uri(keyPath));
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = InstallStorageFactory(factory);
        using FormClone form = new(new GitUICommands(_services, module), url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        int picks = 0;
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
        {
            if (change == "blocked source edit")
            {
                ComboBox source = form.GetCloneTestAccessor().Source;
                string? original = source.Text;
                form.TypeText(source, "blocked");
                source.Text.Should().Be(original);
            }
            else if (change == "closed")
            {
                form.Close();
            }

            return Task.FromResult<IReadOnlyList<IStorageFile>>(++picks == 1 ? [file] : []);
        });

        FieldInfo selectedKey = typeof(FormClone).GetField("_puttySshKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            form.Show();
            Button load = form.FindControl<Button>("LoadSSHKey")!;
            load.IsVisible.Should().BeTrue();
            load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            if (change == "accepted then canceled")
            {
                selectedKey.GetValue(form).Should().Be(keyPath);
                load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }

            picks.Should().Be(change == "accepted then canceled" ? 2 : 1);
            launches.Should().Be(change == "closed" ? 0 : 1);
            selectedKey.GetValue(form).Should().Be(change == "blocked source edit" ? keyPath : null);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Key_picker_cancellation_should_leave_the_authentication_dialog_open_for_retry_or_cancel([Values] bool retry)
    {
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        FilePickerOpenOptions? options = null;
        storage.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(request => options = request))
            .Returns(Task.FromResult<IReadOnlyList<IStorageFile>>([]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = InstallStorageFactory(factory);
        using InitializedTestForm owner = new();
        owner.Show();
        Exception? failure = null;
        bool exercised = false;
        using IDisposable opened = ObserveWindows(window =>
        {
            if (window is FormPuttyError form)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        form.Owner.Should().BeSameAs(owner);
                        form.ClickControl(form.FindControl<Button>("LoadSSHKey")!);
                        options.Should().NotBeNull();
                        options!.Title.Should().Be("Browse for key");
                        options.FileTypeFilter!.Should().ContainSingle().Which.Patterns.Should().Equal("*.ppk");
                        form.IsVisible.Should().BeTrue();
                        form.KeyPath.Should().BeNull();
                        form.ClickControl(form.FindControl<Button>(retry ? "Retry" : "Cancel")!);
                        form.IsVisible.Should().BeFalse();
                        exercised = true;
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        form.Close();
                    }
                });
            }
        });

        bool accepted = FormPuttyError.AskForKey(owner, out string? keyPath);
        failure.Should().BeNull();
        exercised.Should().BeTrue();
        accepted.Should().Be(retry);
        keyPath.Should().BeNull();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Push_should_load_and_persist_the_chosen_key_before_retrying(bool loadKey)
    {
        GitModule module = CreateRepository();
        string bare = Path.Combine(_directory, "remote.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", bare }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", bare }).Should().BeTrue();
        InstallRunner("FATAL ERROR: authentication failed\n", livePrompt: false);
        WinFormsShims.ShimHost.MessageBoxHost = new ConfirmationHost(confirm: true);
        string keyPath = Path.Combine(_directory, "chosen.ppk");
        File.WriteAllText(keyPath, "external test key");
        int loads = 0;
        string pageantPath = Path.Combine(_directory, "test-pageant.exe");
        File.WriteAllText(pageantPath, string.Empty);
        AppSettings.Pageant = pageantPath;
        IExecutable executable = Substitute.For<IExecutable>();
        IProcess process = Substitute.For<IProcess>();
        process.WaitForExitAsync().Returns(Task.FromResult(loadKey ? 0 : 1));
        executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                ArgumentString arguments = call.Arg<ArgumentString>();
                if (!string.IsNullOrEmpty(arguments.ToString()))
                {
                    arguments.ToString().Should().Be(keyPath.Quote());
                    loads++;
                }

                return process;
            });
        PuttyHelpers.TestAccessor.CreatePageantExecutable = path =>
        {
            path.Should().Be(pageantPath);
            return executable;
        };
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(new Uri(keyPath));
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(Task.FromResult<IReadOnlyList<IStorageFile>>([file]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = InstallStorageFactory(factory);
        int prompts = 0;
        using IDisposable opened = ObserveWindows(window =>
        {
            if (window is FormPuttyError)
            {
                prompts++;
                Dispatcher.UIThread.Post(() =>
                {
                    window.FindControl<Button>("LoadSSHKey")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!loadKey)
                    {
                        window.FindControl<Button>("Cancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                });
            }
        });
        using IDisposable closeErrors = CloseFinishedErrors();
        using FormPush form = new(new GitUICommands(_services, module));
        form.Show();
        try
        {
            form.FindControl<Button>("Push")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => _process is not null && !_process.IsVisible);
            _timedOut.Should().BeFalse("the injected external command must terminate or accept cancellation");
            bool recovered = OperatingSystem.IsWindows() && loadKey;
            _remote.Should().Be("origin");
            prompts.Should().Be(OperatingSystem.IsWindows() ? 1 : 0);
            loads.Should().Be(OperatingSystem.IsWindows() ? 1 : 0);
            _runners.Should().ContainSingle().Which.Starts.Should().Be(recovered ? 2 : 1);
            module.GetSetting("remote.origin.puttykeyfile").Should().Be(recovered ? keyPath.Replace('\\', '/') : string.Empty);
            GitModule remoteModule = new(_services.GetRequiredService<IGitExecutorProvider>(), bare);
            remoteModule.RevParse($"refs/heads/{module.GetSelectedBranch()}").Should().Be(recovered ? module.GetCurrentCheckout() : default(ObjectId));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Clone_should_confirm_the_source_host_and_retry_only_when_accepted(bool confirm, bool livePrompt)
    {
        GitModule source = CreateRepository();
        string destination = Path.Combine(_directory, "destination");
        Directory.CreateDirectory(destination);
        string failure = !OperatingSystem.IsWindows()
            ? "Permission denied (publickey).\n"
            : livePrompt
                ? "If you trust this host, enter \"y\" to add the key to"
                : "The server's host key is not cached in the registry\n";
        InstallRunner(failure, livePrompt && OperatingSystem.IsWindows());
        ConfirmationHost messages = new(confirm);
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        List<string> connections = [];
        FormRemoteProcess.TestAccessor.ConnectHost = url =>
        {
            connections.Add(url);
            return true;
        };
        using IDisposable opened = ObserveWindows(_ => { });
        using IDisposable closeErrors = CloseFinishedErrors();
        using FormClone form = new(new GitUICommands(_services, source), url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        try
        {
            form.FindControl<ComboBox>("_NO_TRANSLATE_From")!.Text = source.WorkingDir;
            form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text = destination;
            form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!.Text = "cloned";
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => _process is not null && !_process.IsVisible);
            _timedOut.Should().BeFalse("the injected external command must terminate or accept cancellation");
            bool recovered = OperatingSystem.IsWindows() && confirm;
            messages.Confirmations.Should().Be(OperatingSystem.IsWindows() ? 1 : 0);
            connections.Should().Equal(recovered ? [source.GetPathForGitExecution(source.WorkingDir)] : []);
            _runners.Should().ContainSingle().Which.Starts.Should().Be(recovered ? 2 : 1);
            File.Exists(Path.Combine(destination, "cloned", "tracked.txt")).Should().Be(recovered);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase(true)]
    [TestCase(false)]
    public void Fetch_should_retry_with_noninteractive_plink_only_after_trust(bool trust)
    {
        GitModule source = CreateRepository();
        string path = Path.Combine(_directory, "destination");
        Directory.CreateDirectory(path);
        GitModule destination = new(_services.GetRequiredService<IGitExecutorProvider>(), path);
        destination.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        destination.SetSetting("remote.ssh.url", "git@fixture.invalid:source");
        destination.SetSetting("remote.ssh.fetch", "+refs/heads/*:refs/remotes/ssh/*");
        string trusted = Path.Combine(path, "trusted");
        File.WriteAllText(Path.Combine(path, "fake-plink"), """
            echo "$*" >> launches
            if ! test -f trusted; then
                echo "The server's host key is not cached in the registry." >&2
                exit 1
            fi
            # An interactive retry waits for console input while Git waits for the advertised refs.
            if test "$1" != -batch; then
                read -r -t 5 answer
                exit 1
            fi
            exec git upload-pack ../source
            """.ReplaceLineEndings("\n"));

        ConfirmationHost messages = new(trust);
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        FormRemoteProcess.TestAccessor.ConnectHost = url =>
        {
            File.WriteAllText(trusted, url);
            return true;
        };

        _services.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _services.AddService<IConsoleEmulatorsRegistry>(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormRemoteProcess form = new(new GitUICommands(_services, destination), "fetch ssh") { Remote = "ssh" };
        form.ProcessEnvVariables["GIT_SSH_COMMAND"] = "sh ./fake-plink";
        form.ProcessEnvVariables["GIT_SSH_VARIANT"] = "plink";
        _process = form;
        using IDisposable closeErrors = CloseFinishedErrors();
        form.ShowDialog(owner: null);

        string[] launches = File.ReadAllLines(Path.Combine(path, "launches"));
        _timedOut.Should().BeFalse();
        messages.Confirmations.Should().Be(1);
        launches.Should().HaveCount(trust ? 2 : 1);
        launches[0].Should().NotContain("-batch");
        form.ErrorOccurred().Should().Be(!trust);
        File.Exists(trusted).Should().Be(trust);
        if (trust)
        {
            launches[1].Should().StartWith("-batch ");
            destination.RevParse("refs/remotes/ssh/main").Should().Be(source.RevParse("HEAD"));
        }
    }

    private GitModule CreateRepository()
    {
        string path = Path.Combine(_directory, "source");
        Directory.CreateDirectory(path);
        GitModule module = new(_services.GetRequiredService<IGitExecutorProvider>(), path);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(path, "tracked.txt"), "initial\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return module;
    }

    private void InstallRunner(string failure, bool livePrompt)
    {
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(_ =>
        {
            FailureOnceRunner runner = new(failure, livePrompt);
            _runners.Add(runner);
            return runner;
        });
        _services.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _services.AddService(registry);
    }

    private static IDisposable InstallStorageFactory(IStorageProviderFactory factory)
    {
        // Avalonia hides the locator registration API from its reference assembly.
        // Replace the external picker factory through its runtime scope, leaving window initialization intact.
        Type locator = typeof(AvaloniaLocator);
        IDisposable scope = (IDisposable)locator.GetMethod("EnterScope")!.Invoke(null, null)!;
        try
        {
            object current = locator.GetProperty("CurrentMutable")!.GetValue(null)!;
            object binding = locator.GetMethod("Bind")!.MakeGenericMethod(typeof(IStorageProviderFactory)).Invoke(current, null)!;
            binding.GetType().GetMethod("ToConstant")!.MakeGenericMethod(typeof(IStorageProviderFactory)).Invoke(binding, [factory]);
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    private IDisposable ObserveWindows(Action<Window> observe)
        => Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormRemoteProcess process)
            {
                _process = process;
                _remote = process.Remote;
            }

            observe(window);
        });

    private IDisposable CloseFinishedErrors()
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        return DispatcherTimer.Run(() =>
        {
            if (_process is { IsVisible: true } process)
            {
                if (!process.GetOkButton().IsEnabled && stopwatch.Elapsed > TimeSpan.FromSeconds(30))
                {
                    _timedOut = true;
                    process.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                if (process.GetOkButton().IsEnabled && process.ErrorOccurred())
                {
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(25));
    }

    private static void PumpUntil(Func<bool> done)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!done() && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        done().Should().BeTrue("the production dialog should finish its command");
    }

    private sealed class ConfirmationHost(bool confirm) : WinFormsShims.IMessageBoxHost
    {
        public int Confirmations { get; private set; }

        public WinFormsShims.DialogResult Show(WinFormsShims.IWin32Window? owner, string? text, string? caption,
            WinFormsShims.MessageBoxButtons buttons, WinFormsShims.MessageBoxIcon icon, WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            if (owner is FormRemoteProcess && buttons == WinFormsShims.MessageBoxButtons.YesNo)
            {
                Confirmations++;
                return confirm ? WinFormsShims.DialogResult.Yes : WinFormsShims.DialogResult.No;
            }

            return WinFormsShims.DialogResult.OK;
        }
    }

    private sealed class FailureOnceRunner : IPlainTextConsoleCommandRunner, IDisposable
    {
        private readonly PlainTextConsoleCommandRunner _inner = new();
        private readonly string _failure;
        private readonly bool _livePrompt;
        private bool _fakeActive;

        public FailureOnceRunner(string failure, bool livePrompt)
        {
            _failure = failure;
            _livePrompt = livePrompt;
            _inner.CommandOutputReceived += (sender, args) => CommandOutputReceived?.Invoke(sender, args);
            _inner.CommandProcessExited += (sender, args) => CommandProcessExited?.Invoke(sender, args);
            _inner.ConsoleHostTerminated += (sender, args) => ConsoleHostTerminated?.Invoke(sender, args);
        }

        public event EventHandler<ConsoleOutputEventArgs>? CommandOutputReceived;
        public event EventHandler<ConsoleProcessExitEventArgs>? CommandProcessExited;
        public event EventHandler? ConsoleHostTerminated;
        public Control Control => _inner.Control;
        public int Starts { get; private set; }

        public void StartCommand(string command, string arguments, string workDir, Dictionary<string, string> envVariables)
        {
            Starts++;
            if (Starts > 1)
            {
                _inner.StartCommand(command, arguments, workDir, envVariables);
                return;
            }

            _fakeActive = true;
            Dispatcher.UIThread.Post(() =>
            {
                CommandOutputReceived?.Invoke(this, new ConsoleOutputEventArgs(_failure));
                if (!_livePrompt)
                {
                    _fakeActive = false;
                    CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(1));
                }
            });
        }

        public void KillCommandProcess()
        {
            _inner.KillCommandProcess();
            if (_fakeActive)
            {
                _fakeActive = false;
                CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(-1));
            }
        }

        public void ResetConsole()
        {
            _inner.ResetConsole();
            KillCommandProcess();
        }

        public void WriteCommandProcessInput(string text) => _inner.WriteCommandProcessInput(text);
        public void WriteOutputText(string text) => _inner.WriteOutputText(text);
        public void Dispose() => _inner.Dispose();
    }
}
