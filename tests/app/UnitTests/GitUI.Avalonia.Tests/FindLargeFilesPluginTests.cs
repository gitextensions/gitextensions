using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.FindLargeFiles;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FindLargeFilesPluginTests
{
    private ServiceContainer _serviceContainer = null!;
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

        _workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.FindLargeFilesTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void Find_large_files_form_should_construct_with_original_layout_and_translation_keys()
    {
        using FindLargeFilesForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.Width.Should().Be(760);
        form.Height.Should().Be(421);
        form.FindControl<ListBox>("BranchesGrid").Should().NotBeNull();
        form.FindControl<ProgressBar>("pbRevisions")!.Height.Should().Be(27);
        form.FindControl<Button>("Delete")!.Width.Should().Be(75);
        form.FindControl<Button>("Cancel")!.Width.Should().Be(75);

        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "sHADataGridViewTextBoxColumn", "HeaderText", "SHA");
        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "pathDataGridViewTextBoxColumn", "HeaderText", "Path");
        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "CompressedSize", "HeaderText", "Compressed size");
        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "dataGridViewCheckBoxColumn1", "HeaderText", "Delete");
    }

    [AvaloniaTest]
    public void Find_large_files_plugin_should_expose_its_embedded_icon()
    {
        FindLargeFilesPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("5AE20AB1-D677-46C5-ABDB-7874FF5A9296"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public async Task Find_large_files_form_should_scan_repository_blobs()
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        form.Show();
        try
        {
            ProgressBar progress = form.FindControl<ProgressBar>("pbRevisions")!;
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (progress.IsVisible)
            {
                await Task.Delay(20, timeout.Token);
            }

            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            GitObject gitObject = grid.Items.Cast<GitObject>().Should().ContainSingle().Which;
            gitObject.Path.Should().Be("large.bin");
            gitObject.SizeInBytes.Should().Be(2048);
            gitObject.CommitCount.Should().Be(1);
            gitObject.LastCommitDate.Should().BeAfter(DateTime.MinValue);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Find_large_files_form_should_publish_rows_while_a_later_revision_is_still_scanning()
    {
        const string first = "1111111111111111111111111111111111111111";
        const string second = "2222222222222222222222222222222222222222";
        const string firstBlob = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string secondBlob = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        TaskCompletionSource<int> secondProcessMayExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondProcessStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IExecutable git = Substitute.For<IExecutable>();
        git.WorkingDir.Returns(_workingDirectory);
        git.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string args = call.ArgAt<ArgumentString>(0).ToString();
                if (args.StartsWith("rev-list", StringComparison.Ordinal))
                {
                    return CreateProcess($"{first}\n{second}\n");
                }

                if (args.StartsWith(new GitArgumentBuilder("show") { "-s" }.ToString() + " ", StringComparison.Ordinal))
                {
                    return CreateProcess("2026-01-01 00:00:00 +0000\n");
                }

                args.Should().StartWith("ls-tree");
                if (args.Contains(first, StringComparison.Ordinal))
                {
                    return CreateProcess($"100644 blob {firstBlob} 2048\tfirst.bin\0");
                }

                IProcess process = CreateProcess(
                    $"100644 blob {firstBlob} 2048\tfirst.bin\0"
                    + $"100644 blob {secondBlob} 4096\tsecond.bin\0",
                    secondProcessMayExit.Task);
                secondProcessStarted.TrySetResult();
                return process;
            });

        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(git);
        module.ResolveGitInternalPath("objects/pack/").Returns(Path.Combine(_workingDirectory, "pack"));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        form.Show();
        try
        {
            await secondProcessStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            GitObject firstItem = grid.Items.Cast<GitObject>().Should().ContainSingle().Which;
            firstItem.Path.Should().Be("first.bin");
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control firstRow = grid.ContainerFromItem(firstItem) ?? throw new AssertionException("The first scan row was not realized.");
            firstRow.GetVisualDescendants().OfType<CheckBox>().Single().IsEffectivelyEnabled.Should().BeFalse();
            grid.IsEffectivelyEnabled.Should().BeTrue();
            grid.SelectedItem = firstItem;
            grid.SelectedItem.Should().BeSameAs(firstItem);

            Button delete = form.FindControl<Button>("Delete")!;
            delete.IsEnabled.Should().BeFalse();

            secondProcessMayExit.TrySetResult(0);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (!delete.IsEnabled)
            {
                await Task.Delay(20, timeout.Token);
            }

            grid.Items.Cast<GitObject>().Select(item => item.Path).Should().Equal("first.bin", "second.bin");
            firstItem.CommitCount.Should().Be(2);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control row = grid.ContainerFromItem(firstItem) ?? throw new AssertionException("The first scan row was not realized.");
            row.GetVisualDescendants().OfType<CheckBox>().Single().IsEffectivelyEnabled.Should().BeTrue();
            row.GetVisualDescendants().OfType<TextBlock>()
                .Single(cell => Grid.GetColumn(cell) == 4 && cell.Text is not null)
                .Text.Should().Be("2");
        }
        finally
        {
            secondProcessMayExit.TrySetResult(0);
            form.Close();
        }

        static IProcess CreateProcess(string output, Task<int>? result = null)
        {
            IProcess process = Substitute.For<IProcess>();
            StreamReader reader = new(new MemoryStream(Encoding.UTF8.GetBytes(output)));
            process.StandardOutput.Returns(reader);
            process.StandardError.Returns(string.Empty);
            process.WaitForExitAsync(Arg.Any<CancellationToken>())
                .Returns(call => (result ?? Task.FromResult(0)).WaitAsync(call.ArgAt<CancellationToken>(0)));
            process.When(value => value.Dispose()).Do(_ => reader.Dispose());
            return process;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Find_large_files_form_should_keep_the_approved_paths_and_window(bool close)
    {
        GitModule module = CreateRepository();
        File.WriteAllBytes(Path.Combine(_workingDirectory, "later.bin"), Enumerable.Repeat((byte)1, 4096).ToArray());
        module.GitExecutable.RunCommand("add -- later.bin").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m later").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        int prompts = 0;
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            Button delete = form.FindControl<Button>("Delete")!;
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            while (!delete.IsEnabled)
            {
                await Task.Delay(20, deadline.Token);
            }

            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            GitObject first = grid.Items.Cast<GitObject>().Single(item => item.Path == "large.bin");
            GitObject later = grid.Items.Cast<GitObject>().Single(item => item.Path == "later.bin");
            first.Delete = true;
            messages.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Warning, Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(_ =>
            {
                if (++prompts == 1)
                {
                    if (close)
                    {
                        form.Close();
                    }
                    else
                    {
                        first.Delete = false;
                        later.Delete = true;
                        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                }

                return WinFormsShims.DialogResult.Yes;
            });

            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            prompts.Should().Be(1);
            commands.Received(close ? 0 : 1).StartBatchFileProcessDialog(Arg.Any<string>());
            if (!close)
            {
                commands.Received(1).StartBatchFileProcessDialog(Arg.Is<string>(command =>
                    command.Contains("large.bin", StringComparison.Ordinal)
                    && !command.Contains("later.bin", StringComparison.Ordinal)));
            }

            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public async Task Find_large_files_form_should_finish_the_scan_before_reporting_a_Git_error()
    {
        IExecutable git = Substitute.For<IExecutable>();
        git.WorkingDir.Returns(_workingDirectory);
        git.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new IOException("Scan result unavailable"));
        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(git);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        int errors = 0;
        bool scanFinishedWhenReported = false;
        string? reported = null;
        messages.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Error, Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(call =>
        {
            errors++;
            reported = call.ArgAt<string>(1);
            scanFinishedWhenReported = !form.FindControl<ProgressBar>("pbRevisions")!.IsVisible
                && form.FindControl<Button>("Delete")!.IsEnabled;
            Dispatcher.UIThread.Post(form.Close);
            return WinFormsShims.DialogResult.OK;
        });

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            while (form.IsVisible)
            {
                await Task.Delay(20, deadline.Token);
            }

            errors.Should().Be(1);
            reported.Should().Be("Scan result unavailable");
            scanFinishedWhenReported.Should().BeTrue();
            commands.DidNotReceive().StartBatchFileProcessDialog(Arg.Any<string>());
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public void Find_large_files_form_should_generate_native_history_rewrite_scripts()
    {
        string originalGitCommand = AppSettings.GitCommandValue;
        try
        {
            AppSettings.GitCommandValue = "/opt/Git Tools/git";
            FindLargeFilesForm.TestAccessor accessor = FindLargeFilesForm.GetTestAccessor();
            GitObject gitObject = new("sha", "folder/it's large.bin", 2048, "commit")
            {
                Delete = true,
            };

            string windowsCommand = accessor.GenerateCommand([gitObject]);
            string posixCommand = GeneratePosixCommand(null, [gitObject]);

            windowsCommand.Should().StartWith("SET gitexe=\"/opt/Git Tools/git\"");
            windowsCommand.Should().Contain("%gitexe% filter-branch");
            windowsCommand.Should().Contain("'folder/it'\\''s large.bin'");
            windowsCommand.Should().Contain("for /f \"usebackq\"");
            posixCommand.Should().StartWith("#!/bin/sh\nset -e\n");
            posixCommand.Should().Contain("gitexe='/opt/Git Tools/git'");
            posixCommand.Should().Contain("\"$gitexe\" filter-branch --index-filter");
            posixCommand.Should().Contain("while IFS= read -r ref; do");
            posixCommand.Should().NotContain("%gitexe%", "POSIX shells do not expand batch variables");
            QuoteForPosixShell(null, "folder/it's large.bin")
                .Should().Be("'folder/it'\"'\"'s large.bin'");

            if (!OperatingSystem.IsWindows())
            {
                string scriptPath = Path.Combine(_workingDirectory, "find-large-files.sh");
                File.WriteAllText(scriptPath, posixCommand);
                ProcessStartInfo startInfo = new("/bin/sh")
                {
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                startInfo.ArgumentList.Add("-n");
                startInfo.ArgumentList.Add(scriptPath);
                using Process process = Process.Start(startInfo)!;
                process.WaitForExit();
                process.ExitCode.Should().Be(0, process.StandardError.ReadToEnd());
            }
        }
        finally
        {
            AppSettings.GitCommandValue = originalGitCommand;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "GeneratePosixCommand")]
    private static extern string GeneratePosixCommand(FindLargeFilesForm? type, IEnumerable<GitObject> gitObjects);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "QuoteForPosixShell")]
    private static extern string QuoteForPosixShell(FindLargeFilesForm? type, string value);

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllBytes(Path.Combine(_workingDirectory, "large.bin"), new byte[2048]);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "large.bin" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return module;
    }
}
