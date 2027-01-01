using System.ComponentModel.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.CreateLocalBranches;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class CreateLocalBranchesPluginTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _bareRemoteDirectory = null!;
    private string _workingDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        string testId = Guid.NewGuid().ToString("N");
        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CreateLocalBranchesTests-{testId}");
        _bareRemoteDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CreateLocalBranchesTests-{testId}.git");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
        TestDirectory.Delete(_bareRemoteDirectory);
    }

    [AvaloniaTest]
    public void Create_local_branches_form_should_construct_with_original_layout_and_translation_keys()
    {
        using CreateLocalBranchesForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        // The WinForms Designer is authored at 120 DPI. Avalonia uses 96-DPI units.
        form.Width.Should().Be(414);
        form.Height.Should().Be(63);
        form.CanResize.Should().BeFalse();
        TextBox remote = form.FindControl<TextBox>("_NO_TRANSLATE_Remote")!;
        TextBlock label = form.FindControl<TextBlock>("label1")!;
        Button create = form.FindControl<Button>("button1")!;
        label.Margin.Should().Be(new Thickness(12, 9, 0, 0));
        label.Height.Should().Be(16);
        remote.Width.Should().Be(141);
        remote.Height.Should().Be(22);
        create.Width.Should().Be(302);
        create.Height.Should().Be(24);
        create.Margin.Should().Be(new Thickness(53, 32, 0, 0));

        translation.Received(1).AddTranslationItem(
            nameof(CreateLocalBranchesForm), "$this", "Text", "Create local tracking branches");
        translation.Received(1).AddTranslationItem(
            nameof(CreateLocalBranchesForm), "button1", "Text", "Create local tracking branches");
        translation.Received(1).AddTranslationItem(
            nameof(CreateLocalBranchesForm), "label1", "Text", "Remote to create tracking branches for");
        translation.DidNotReceive().AddTranslationItem(
            nameof(CreateLocalBranchesForm), "_NO_TRANSLATE_Remote", Arg.Any<string>(), Arg.Any<string>());
    }

    [AvaloniaTest]
    public void Create_local_branches_plugin_should_expose_its_embedded_icon()
    {
        CreateLocalBranchesPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("BE7BEE10-21B5-489F-9664-957945C203DC"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public void Create_local_branches_form_should_create_tracking_branches_for_the_selected_remote()
    {
        GitModule module = CreateRepositoryAndRemote();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using InitializedTestForm owner = new();
        GitUIEventArgs eventArgs = new(owner, commands);
        StubMessageBoxHost messageBoxHost = new();
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;

        try
        {
            owner.Show();
            int opens = 0;
            Exception? failure = null;
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<CreateLocalBranchesForm>((form, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        form.Owner.Should().BeSameAs(owner);
                        TextBox remote = form.FindControl<TextBox>("_NO_TRANSLATE_Remote")!;
                        form.ClickControl(remote);
                        form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                        form.KeyTextInput(++opens == 1 ? "origin" : "other");
                        if (opens == 1)
                        {
                            form.ClickControl(form.FindControl<Button>("button1")!);
                            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
                        }
                        else
                        {
                            form.CancelButton.Should().BeNull();
                            form.PressKey(Key.Escape, PhysicalKey.Escape);
                            form.IsVisible.Should().BeTrue();
                            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
                            form.Close();
                            form.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
                        }

                        form.IsVisible.Should().BeFalse();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        form.Close();
                    }
                }));
            CreateLocalBranchesPlugin plugin = new();
            plugin.Execute(eventArgs).Should().BeTrue();
            plugin.Execute(eventArgs).Should().BeTrue();
            failure.Should().BeNull();
            opens.Should().Be(2);
            owner.IsVisible.Should().BeTrue();

            string branches = module.GitExecutable.GetOutput(new GitArgumentBuilder("for-each-ref")
            {
                "--format=%(refname:short):%(upstream:short)",
                "refs/heads/feature",
                "refs/heads/main"
            });
            branches.Split(Delimiters.LineFeed, StringSplitOptions.RemoveEmptyEntries)
                .Select(branch => branch.Trim())
                .Should().BeEquivalentTo("feature:origin/feature", "main:origin/main");
            messageBoxHost.Messages.Should().ContainSingle()
                .Which.Should().EndWith("local tracking branches have been created/updated.");
        }
        finally
        {
            owner.Close();
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }
    }

    [AvaloniaTest]
    public void Create_local_branches_should_replace_the_button_result_with_cancel_when_there_are_no_refs()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using InitializedTestForm owner = new();
        using CreateLocalBranchesForm form = new(new GitUIEventArgs(owner, commands));
        StubMessageBoxHost messageBoxHost = new();
        WinFormsShims.IMessageBoxHost? original = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;
        try
        {
            owner.Show();
            Dispatcher.UIThread.Post(() => form.ClickControl(form.FindControl<Button>("button1")!));
            form.ShowDialog(owner).Should().Be(WinFormsShims.DialogResult.Cancel);
            form.IsVisible.Should().BeFalse();
            messageBoxHost.Messages.Should().Equal("No remote branches found.");
        }
        finally
        {
            owner.Close();
            WinFormsShims.ShimHost.MessageBoxHost = original ?? new StubMessageBoxHost();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Create_local_branches_should_finish_its_result_before_another_remote_can_start(bool closeWhileReporting)
    {
        GitModule module = CreateRepositoryAndRemote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "other", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("update-ref refs/remotes/other/other-topic HEAD").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using CreateLocalBranchesForm form = new(new GitUIEventArgs(ownerForm: null, commands));
        TextBox remote = form.FindControl<TextBox>("_NO_TRANSLATE_Remote")!;
        Button create = form.FindControl<Button>("button1")!;
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        WinFormsShims.IMessageBoxHost? original = TryGetMessageBoxHost();
        int messages = 0;
        host.Show(form, Arg.Any<string>(), "Information", WinFormsShims.MessageBoxButtons.OK,
                  WinFormsShims.MessageBoxIcon.Information, Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(_ =>
            {
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
                if (++messages == 1)
                {
                    using InitializedTestForm report = new();
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            remote.Text = "other";
                            form.ClickControl(create);
                        }
                        finally
                        {
                            report.Close();
                            if (closeWhileReporting)
                            {
                                form.Close();
                            }
                        }
                    }, DispatcherPriority.ApplicationIdle);
                    report.ShowDialog(form);
                }

                return WinFormsShims.DialogResult.OK;
            });
        WinFormsShims.ShimHost.MessageBoxHost = host;
        try
        {
            form.Show();
            remote.Text = "origin";
            Dispatcher.UIThread.RunJobs();

            form.ClickControl(create);

            module.GetRefs(RefsFilter.Heads).Select(reference => reference.LocalName).Should().BeEquivalentTo("trunk", "main", "feature");
            messages.Should().Be(1);
            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            form.Close();
            WinFormsShims.ShimHost.MessageBoxHost = original ?? new StubMessageBoxHost();
        }
    }

    private GitModule CreateRepositoryAndRemote()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "readme.txt"), "hello\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", _bareRemoteDirectory }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", _bareRemoteDirectory }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "--quiet", "origin", "HEAD:refs/heads/main" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "--quiet", "origin", "HEAD:refs/heads/feature" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("fetch") { "--quiet", "origin" }).Should().BeTrue();
        return module;
    }

    private static WinFormsShims.IMessageBoxHost? TryGetMessageBoxHost()
    {
        try
        {
            return WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return WinFormsShims.DialogResult.OK;
        }
    }
}
