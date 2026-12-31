using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Desktop;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FileRevealTests
{
    private bool _previousDesktopLifetime;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _previousDesktopLifetime = TestAppBuilder.UseDesktopLifetime;
        TestAppBuilder.UseDesktopLifetime = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => TestAppBuilder.UseDesktopLifetime = _previousDesktopLifetime;

    [TestCase(true)]
    [TestCase(false)]
    public void Browse_reveal_should_select_a_file_or_open_the_requested_directory(bool parent)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        string folder = directory.CreateSubdirectory("two words").FullName;
        string file = Path.Join(folder, "file.txt");
        File.WriteAllText(file, string.Empty);
        Action<string> reveal = parent ? FormBrowseUtil.ShowFileOrParentFolderInFileExplorer : FormBrowseUtil.ShowFileOrFolderInFileExplorer;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            reveal(Path.Join(folder, "absent"));
            shell.ReceivedCalls().Should().BeEmpty();
            reveal(file);
            reveal(folder);
            shell.Received(1).TryLaunch(file, WinFormsShims.OsShellLaunchKind.ShowInDirectory);
            shell.Received(1).TryLaunch(parent ? directory.FullName : folder, WinFormsShims.OsShellLaunchKind.OpenDirectory);
        }
        finally
        {
            shellField.SetValue(null, previousShell);
            directory.Delete(recursive: true);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OpenWithFileExplorer_should_preserve_raw_Windows_arguments_and_native_path_launches(bool quote)
    {
        string path = Path.Combine(Path.GetTempPath(), "repository with spaces");
        bool useWindowsArguments = OperatingSystem.IsWindows() && !quote;
        string target = useWindowsArguments ? $"/select, {path.Quote()}" : path;
        IExecutable executable = Substitute.For<IExecutable>();
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        IExecutable? previousExecutable = OsShellUtil.TestAccessor.MockExecutable;
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            OsShellUtil.TestAccessor.MockExecutable = useWindowsArguments ? executable : null;

            OsShellUtil.OpenWithFileExplorer(target, quote);

            if (useWindowsArguments)
            {
                executable.Received(1).Start(target);
                shell.ReceivedCalls().Should().BeEmpty();
            }
            else
            {
                shell.Received(1).TryLaunch(path, WinFormsShims.OsShellLaunchKind.OpenDirectory);
            }
        }
        finally
        {
            OsShellUtil.TestAccessor.MockExecutable = previousExecutable;
            shellField.SetValue(null, previousShell);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    [Platform(Include = "Win")]
    public async Task OpenDirectory_should_quote_the_folder_for_Explorer_even_before_a_main_window_exists(bool accepted)
    {
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
        AvaloniaOsShell shell = new(desktop, portal, () => false);
        string path = Path.Combine(Path.GetTempPath(), "repository with spaces");
        Func<ProcessStartInfo, bool, Task<bool>> previous = NativeFileReveal.TestAccessor.StartProcess;
        ProcessStartInfo? request = null;
        bool? waitForExit = null;
        try
        {
            NativeFileReveal.TestAccessor.StartProcess = (start, wait) =>
            {
                request = start;
                waitForExit = wait;
                return Task.FromResult(accepted);
            };

            bool launched = await shell.TryLaunchAsync(path, WinFormsShims.OsShellLaunchKind.OpenDirectory);

            launched.Should().Be(accepted);
            request.Should().NotBeNull();
            request!.FileName.Should().Be("explorer.exe");
            request.Arguments.Should().Be($"\"{path}\"");
            request.ArgumentList.Should().BeEmpty();
            request.UseShellExecute.Should().BeFalse();
            waitForExit.Should().BeFalse();
        }
        finally
        {
            NativeFileReveal.TestAccessor.StartProcess = previous;
        }
    }

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public async Task Native_reveal_should_select_the_complete_path_and_report_the_launch_result(bool windows, bool accepted)
    {
        Func<ProcessStartInfo, bool, Task<bool>> previous = NativeFileReveal.TestAccessor.StartProcess;
        string target = Path.Combine(Path.GetTempPath(), "parent folder", "chosen, file ž.txt");
        ProcessStartInfo? request = null;
        bool? wait = null;
        try
        {
            NativeFileReveal.TestAccessor.StartProcess = (info, waitForExit) =>
            {
                request = info;
                wait = waitForExit;
                return Task.FromResult(accepted);
            };

            bool result = windows
                ? await NativeFileReveal.RevealOnWindowsAsync(target)
                : await NativeFileReveal.RevealOnMacOSAsync(target);

            result.Should().Be(accepted);
            request.Should().NotBeNull();
            request!.UseShellExecute.Should().BeFalse();
            wait.Should().Be(!windows);
            if (windows)
            {
                request.FileName.Should().Be("explorer.exe");
                request.Arguments.Should().Be($"/select, {target.Quote()}");
                request.ArgumentList.Should().BeEmpty();
            }
            else
            {
                request.FileName.Should().Be("/usr/bin/open");
                request.ArgumentList.Should().Equal("-R", target);
            }
        }
        finally
        {
            NativeFileReveal.TestAccessor.StartProcess = previous;
        }
    }

    [AvaloniaTest]
    [TestCase("openFolderToolStripMenuItem", WinFormsShims.OsShellLaunchKind.ShowInDirectory)]
    [TestCase("openWithToolStripMenuItem", WinFormsShims.OsShellLaunchKind.OpenAs)]
    public async Task Conflict_actions_should_pass_the_real_selected_path_to_the_installed_shell(string actionName, WinFormsShims.OsShellLaunchKind kind)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using AppSettingsTestScope settings = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        string directory = Path.Combine(Path.GetTempPath(), $"GitExtensions.RevealConflict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string name = "chosen file ž.txt";
        string target = Path.Combine(directory, name);
        FieldInfo[] fields = typeof(WinFormsShims.ShimHost).GetFields(BindingFlags.Static | BindingFlags.NonPublic);
        object?[] previousServices = fields.Select(field => field.GetValue(null)).ToArray();
        var previousExecutable = OsShellUtil.TestAccessor.MockExecutable;
        FormResolveConflicts? form = null;
        try
        {
            OsShellUtil.TestAccessor.MockExecutable = null;
            GitModule module = new(services.GetRequiredService<IGitExecutorProvider>(), directory);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--initial-branch=main" }).Should().BeTrue();
            module.SetSetting("user.name", "Avalonia Test");
            module.SetSetting("user.email", "avalonia@example.com");
            Commit("base\n", "initial");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "-b", "side" }).Should().BeTrue();
            Commit("side\n", "side");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "main" }).Should().BeTrue();
            Commit("main\n", "main");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("merge") { "--no-edit", "side" }, throwOnErrorExit: false).Should().BeFalse();
            IClassicDesktopStyleApplicationLifetime desktop = TestAppBuilder.DesktopLifetime;
            IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
            bool? popupAtLaunch = null;
            portal.TryLaunchAsync(target, kind).Returns(_ =>
            {
                popupAtLaunch = form?.ConflictedFiles.ContextMenu?.IsOpen;
                return true;
            });
            ShimServices.Install(desktop, portal, () => true);
            WinFormsShims.ShimHost.MessageBoxHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
            GitUICommands commands = new(services, module);
            form = new FormResolveConflicts(commands, offerCommit: false);
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.ConflictedFiles.ItemCount.Should().Be(1);
            form.ConflictedFiles.SelectedIndex.Should().Be(0);
            ContextMenu menu = form.ConflictedFiles.ContextMenu!;
            menu.Open(form.ConflictedFiles);
            Dispatcher.UIThread.RunJobs();
            MenuItem action = form.FindControl<MenuItem>(actionName)!;
            action.IsEnabled.Should().BeTrue();

            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            await portal.Received(1).TryLaunchAsync(target, kind);
            if (kind == WinFormsShims.OsShellLaunchKind.OpenAs)
            {
                popupAtLaunch.Should().BeFalse("the external chooser must not run behind its still-open menu");
            }

            portal.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(IXdgDesktopPortal.TryLaunchAsync))
                .Should().ContainSingle();
            return;

            void Commit(string content, string message)
            {
                File.WriteAllText(target, content);
                module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", name.Quote() }).Should().BeTrue();
                module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", message }).Should().BeTrue();
            }
        }
        finally
        {
            form?.Close();
            (form as IDisposable)?.Dispose();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            OsShellUtil.TestAccessor.MockExecutable = previousExecutable;
            for (int index = 0; index < fields.Length; index++)
            {
                fields[index].SetValue(null, previousServices[index]);
            }

            TestDirectory.Delete(directory);
        }
    }

    [AvaloniaTest]
    public async Task File_context_reveal_should_select_the_production_path_through_the_installed_shell()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using AppSettingsTestScope settings = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        services.RemoveService(typeof(IUpdateCheckService));
        services.AddService<IUpdateCheckService>(Substitute.For<IUpdateCheckService>());
        string directory = Path.Combine(Path.GetTempPath(), $"GitExtensions.OpenWith-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string name = "chosen file ž.txt";
        string target = Path.Combine(directory, name);
        IClassicDesktopStyleApplicationLifetime desktop = TestAppBuilder.DesktopLifetime;
        FieldInfo[] fields = typeof(WinFormsShims.ShimHost).GetFields(BindingFlags.Static | BindingFlags.NonPublic);
        object?[] previousServices = fields.Select(field => field.GetValue(null)).ToArray();
        Func<ProcessStartInfo, bool, Task<bool>> previousReveal = NativeFileReveal.TestAccessor.StartProcess;
        var previousExecutable = OsShellUtil.TestAccessor.MockExecutable;
        FormBrowse? browse = null;
        try
        {
            OsShellUtil.TestAccessor.MockExecutable = null;
            GitModule module = new(services.GetRequiredService<IGitExecutorProvider>(), directory);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
            module.SetSetting("user.name", "Avalonia Test");
            module.SetSetting("user.email", "avalonia@example.com");
            File.WriteAllText(target, "content\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", name.Quote() }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
            IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
            portal.TryLaunchAsync(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.ShowInDirectory).Returns(true);
            ShimServices.Install(desktop, portal);
            WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            IStorageProvider storage = Substitute.For<IStorageProvider>();
            storage.TryGetFileFromPathAsync(Arg.Any<Uri>()).Returns(Task.FromResult<IStorageFile?>(null));
            IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
            factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
            using IDisposable locator = InstallStorageFactory(factory);
            desktop.MainWindow.Should().BeNull();
            GitUICommands commands = new(services, module);
            commands.StartBrowseDialog(owner: null).Should().BeTrue();
            browse = desktop.MainWindow.Should().BeOfType<FormBrowse>().Subject;
            WinFormsShims.ShimHost.OsShell.Should().BeOfType<AvaloniaOsShell>();
            await WaitUntilAsync(() => browse.RevisionGrid.SelectedRevision?.ObjectId == module.GetCurrentCheckout()
                && browse.RevisionGrid.FindControl<TextBlock>("lblLoadingStatus")!.Text!.EndsWith(" revisions", StringComparison.Ordinal));
            browse.CommitInfoTabControl.SelectedItem = browse.TreeTabPage;
            FileStatusList list = browse.fileTree.FileStatusList;
            TreeView tree = await WaitForFileTreeAsync(list, name);
            list.SelectFileOrFolder(RelativePath.From(name)).Should().BeTrue();
            list.TryGetUICommandsDirect(out IGitUICommands? actualCommands).Should().BeTrue();
            actualCommands.Should().BeSameAs(commands);
            using (var frame = browse.CaptureRenderedFrame())
            {
                frame.Should().NotBeNull();
            }

            ContextMenu menu = tree.ContextMenu!;
            list.FindControl<ContextMenu>("ItemContextMenu").Should().BeSameAs(menu);
            ProcessStartInfo? reveal = null;
            bool? waitForExit = null;
            NativeFileReveal.TestAccessor.StartProcess = (request, wait) =>
            {
                reveal = request;
                waitForExit = wait;
                return Task.FromResult(true);
            };
            menu.Open(tree);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            using (var frame = browse.CaptureRenderedFrame())
            {
                frame.Should().NotBeNull();
            }

            MenuItem action = list.FindControl<MenuItem>("tsmiShowInFolder")!;
            action.IsVisible.Should().BeTrue();
            action.IsEnabled.Should().BeTrue();
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            if (OperatingSystem.IsLinux())
            {
                await portal.Received(1).TryLaunchAsync(target, WinFormsShims.OsShellLaunchKind.ShowInDirectory);
                reveal.Should().BeNull();
            }
            else
            {
                reveal.Should().NotBeNull();
                reveal!.UseShellExecute.Should().BeFalse();
                if (OperatingSystem.IsWindows())
                {
                    reveal.FileName.Should().Be("explorer.exe");
                    reveal.Arguments.Should().Be($"/select, {target.Quote()}");
                    waitForExit.Should().BeFalse();
                }
                else
                {
                    reveal.FileName.Should().Be("/usr/bin/open");
                    reveal.ArgumentList.Should().Equal("-R", target);
                    waitForExit.Should().BeTrue();
                }

                await portal.DidNotReceiveWithAnyArgs().TryLaunchAsync(default!, default);
            }

            messages.DidNotReceiveWithAnyArgs().Show(default, default, default, default, default, default);
            await storage.DidNotReceiveWithAnyArgs().TryGetFileFromPathAsync(default!);
        }
        finally
        {
            browse?.Close();
            (browse as IDisposable)?.Dispose();
            NativeFileReveal.TestAccessor.StartProcess = previousReveal;
            OsShellUtil.TestAccessor.MockExecutable = previousExecutable;
            for (int index = 0; index < fields.Length; index++)
            {
                fields[index].SetValue(null, previousServices[index]);
            }

            TestDirectory.Delete(directory);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, deadline.Token);
        }
    }

    internal static async Task<TreeView> WaitForFileTreeAsync(FileStatusList list, string fileName)
    {
        TreeView tree = list.FindControl<TreeView>("tvFiles")!;
        TextBlock loading = list.FindControl<TextBlock>("LoadingFiles")!;
        await WaitUntilAsync(() => tree.IsEffectivelyVisible && !loading.IsVisible && tree.ItemCount > 0
            && list.GitItemFilteredStatuses.Any(item => item.Name == fileName));
        return tree;
    }

    [AvaloniaTest]
    [TestCase("owned")]
    [TestCase("owned before main")]
    [TestCase("fallback")]
    public void Native_folder_picker_should_use_the_requested_window_storage_provider(string route)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        string start = Path.Combine(Path.GetTempPath(), "folder-picker-start");
        string selected = Path.Combine(Path.GetTempPath(), "folder-picker-selected");
        IStorageFolder suggested = Substitute.For<IStorageFolder>();
        suggested.Path.Returns(new Uri(start));
        IStorageFolder result = Substitute.For<IStorageFolder>();
        result.Path.Returns(new Uri(selected));
        IStorageProvider ownerStorage = Substitute.For<IStorageProvider>();
        IStorageProvider mainStorage = Substitute.For<IStorageProvider>();
        IStorageProvider expected = route == "fallback" ? mainStorage : ownerStorage;
        IStorageProvider unexpected = route == "fallback" ? ownerStorage : mainStorage;
        expected.TryGetFolderFromPathAsync(start).Returns(suggested);
        expected.TryGetFolderFromPathAsync(selected).Returns(result);
        expected.OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>()).Returns(Task.FromResult<IReadOnlyList<IStorageFolder>>([result]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        using IDisposable locator = InstallStorageFactory(factory);
        Window main = new();
        using FormInit owner = new();
        factory.CreateProvider(main).Returns(mainStorage);
        factory.CreateProvider(owner).Returns(ownerStorage);
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        desktop.MainWindow.Returns(route == "owned before main" ? (Window?)null : main);
        try
        {
            if (route != "owned before main")
            {
                main.Show();
            }

            owner.Show();
            AvaloniaFolderPicker picker = new(desktop);

            picker.PickFolder(route == "fallback" ? null : owner, start).Should().Be(selected);

            expected.Received(1).TryGetFolderFromPathAsync(start);
            unexpected.DidNotReceive().TryGetFolderFromPathAsync(Arg.Any<Uri>());
        }
        finally
        {
            owner.Close();
            main.Close();
        }
    }

    internal static IDisposable InstallStorageFactory(IStorageProviderFactory factory)
    {
        Type locator = typeof(Avalonia.AvaloniaLocator);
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
}
