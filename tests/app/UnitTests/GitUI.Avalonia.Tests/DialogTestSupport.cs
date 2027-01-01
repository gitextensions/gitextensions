using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

// parity-scaffolding: Existing fixtures use the native controls and the original dialog entry points.
internal static class DialogTestSupport
{
    public static IDisposable OnMessageBoxOpened(Action<Window> action)
        => Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
        {
            if (dialog.Classes.Contains("gitextensions-message-box"))
            {
                Dispatcher.UIThread.Post(() => action(dialog));
            }
        });

    public static IDisposable UseNativeMessageBoxes() => new MessageBoxHostScope();

    public static IDisposable UseNativeClipboard(Window owner)
    {
        FieldInfo clipboard = typeof(WinFormsShims.ShimHost).GetField("_clipboard", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previous = clipboard.GetValue(null);
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        desktop.MainWindow.Returns(owner);
        WinFormsShims.ShimHost.Clipboard = new AvaloniaClipboard(desktop);
        return System.Reactive.Disposables.Disposable.Create(() => clipboard.SetValue(null, previous));
    }

    public static void AnswerMessageBox(this Window dialog, bool accept)
    {
        string caption = accept ? "Yes" : "No";
        Button button = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, caption));
        dialog.ClickControl(button);
    }

    public static void ClickControl(this Window window, Control control)
    {
        Point point = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    public static void RaiseNativeActivation(this Window window, bool active)
    {
        object impl = window.PlatformImpl!;
        PropertyInfo callback = impl.GetType().GetInterfaces()
            .Select(contract => contract.GetProperty(active ? "Activated" : "Deactivated"))
            .First(property => property?.PropertyType == typeof(Action))!;
        ((Action)callback.GetValue(impl)!).Invoke();
    }

    public static void PressKey(this TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None, string? symbol = null)
    {
        window.KeyPress(key, modifiers, physical, keySymbol: symbol);
        if (window.IsVisible)
        {
            window.KeyRelease(key, modifiers, physical, keySymbol: symbol);
        }
    }

    public static void TypeText(this Window window, Control input, string text)
    {
        TextBox editor = input as TextBox ?? input.GetVisualDescendants().OfType<TextBox>().Single();
        editor.Focus().Should().BeTrue();
        window.KeyTextInput(text);
    }

    public static IDisposable UseNativeFolderPicker(Window owner, Func<string?, string?> selectPath)
        => new NativeFolderPickerScope(owner, selectPath);

    private sealed class MessageBoxHostScope : IDisposable
    {
        private static readonly FieldInfo _hostField = typeof(WinFormsShims.ShimHost)
            .GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;

        private readonly object? _previous = _hostField.GetValue(null);

        public MessageBoxHostScope()
        {
            WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(new ClassicDesktopStyleApplicationLifetime());
        }

        public void Dispose() => _hostField.SetValue(null, _previous);
    }

    public static FormatPatchAccessor GetTestAccessor(this FormFormatPatch form) => new(form);

    public static GitAttributesAccessor GetTestAccessor(this FormGitAttributes form) => new(form);

    public static GitIgnoreAccessor GetTestAccessor(this FormGitIgnore form) => new(form);

    public static LogAccessor GetTestAccessor(this FormLog form) => new(form);

    public static MailMapAccessor GetTestAccessor(this FormMailMap form) => new(form);

    public static RevertAccessor GetTestAccessor(this FormRevertCommit form) => new(form);

    public static SparseWorkingCopyAccessor GetTestAccessor(this FormSparseWorkingCopy form) => new(form);

    public static ViewPatchAccessor GetTestAccessor(this FormViewPatch form) => new(form);

    internal readonly struct FormatPatchAccessor(FormFormatPatch form)
    {
        public TextBox OutputPath => form.FindControl<TextBox>("OutputPath")!;
        public Button Browse => form.FindControl<Button>("Browse")!;
        public Button FormatPatch => form.FindControl<Button>("FormatPatch")!;
        public RevisionGridControl RevisionGrid => form.FindControl<RevisionGridControl>("RevisionGrid")!;
        public Label SelectedBranch => form.FindControl<Label>("SelectedBranch")!;
    }

    internal readonly struct GitAttributesAccessor(FormGitAttributes form)
    {
        public FileViewer Editor => form.FindControl<FileViewer>("_NO_TRANSLATE_GitAttributesText")!;
        public Button Save => form.FindControl<Button>("Save")!;
        public TextBlock Help => form.FindControl<TextBlock>("label1")!;
    }

    internal readonly struct GitIgnoreAccessor(FormGitIgnore form)
    {
        public FileViewer Editor => form.FindControl<FileViewer>("_NO_TRANSLATE_GitIgnoreEdit")!;
        public Button Save => form.FindControl<Button>("Save")!;
        public Button AddDefault => form.FindControl<Button>("AddDefault")!;
        public Button AddPattern => form.FindControl<Button>("AddPattern")!;
        public Button Cancel => form.FindControl<Button>("btnCancel")!;
    }

    internal readonly struct LogAccessor(FormLog form)
    {
        public RevisionGridControl RevisionGrid => form.FindControl<RevisionGridControl>("RevisionGrid")!;
        public FileStatusList DiffFiles => form.FindControl<FileStatusList>("DiffFiles")!;
        public FileViewer DiffViewer => form.FindControl<FileViewer>("diffViewer")!;
    }

    internal readonly struct MailMapAccessor(FormMailMap form)
    {
        public FileViewer Editor => form.FindControl<FileViewer>("_NO_TRANSLATE_MailMapText")!;
        public Button Save => form.FindControl<Button>("Save")!;
        public TextBlock Help => form.FindControl<TextBlock>("label1")!;
    }

    internal readonly struct RevertAccessor(FormRevertCommit form)
    {
        public Button Abort => form.FindControl<Button>("btnAbort")!;
        public CheckBox AutoCommit => form.FindControl<CheckBox>("AutoCommit")!;
        public ListBox Parents => form.FindControl<ListBox>("lvParentsList")!;
        public bool ParentsVisible => form.FindControl<Control>("parentsPanel")!.IsVisible;
        public Button Revert => form.FindControl<Button>("Revert")!;

        public ArgumentString? BuildRevertCommand() => DialogTestSupport.BuildRevertCommand(form);

        public void Load() => LoadRevisionInfo(form);
    }

    internal readonly struct SparseWorkingCopyAccessor(FormSparseWorkingCopy form)
    {
        public Grid Root => (Grid)form.Content!;

        public Control SeparatorAfterHeader => Root.Children[1];

        public FileViewer Editor => Root.GetLogicalDescendants().OfType<FileViewer>().Single();
    }

    internal readonly struct ViewPatchAccessor(FormViewPatch form)
    {
        public IReadOnlyList<Patch> Patches => form.GridChangedFiles.Items.Cast<Patch>().ToArray();

        public void LoadPatchText(string text)
        {
            TextBox pathEdit = form.FindControl<TextBox>("PatchFileNameEdit")!;
            string? oldPath = pathEdit.Text;
            string tempPath = Path.GetTempFileName();
            try
            {
                File.WriteAllText(tempPath, text);
                form.LoadPatch(tempPath);
            }
            finally
            {
                pathEdit.Text = oldPath;
                File.Delete(tempPath);
            }
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "BuildRevertCommand")]
    private static extern ArgumentString? BuildRevertCommand(FormRevertCommit form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadRevisionInfo")]
    private static extern void LoadRevisionInfo(FormRevertCommit form);

    private sealed class NativeFolderPickerScope : IDisposable
    {
        private static readonly FieldInfo PickerField = typeof(WinFormsShims.ShimHost)
            .GetField("_folderPicker", BindingFlags.Static | BindingFlags.NonPublic)!;

        private readonly object? _previousPicker = PickerField.GetValue(null);
        private readonly IDisposable _storageScope;

        public NativeFolderPickerScope(Window owner, Func<string?, string?> selectPath)
        {
            IStorageProvider storage = Substitute.For<IStorageProvider>();
            storage.TryGetFolderFromPathAsync(Arg.Any<Uri>()).Returns(call =>
                CreateFolder(new Uri(Path.TrimEndingDirectorySeparator(call.Arg<Uri>().LocalPath))));
            storage.OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>()).Returns(call =>
            {
                string? selected = selectPath(call.Arg<FolderPickerOpenOptions>().SuggestedStartLocation?.TryGetLocalPath());
                return Task.FromResult<IReadOnlyList<IStorageFolder>>(selected is null ? [] : [CreateFolder(new Uri(selected))]);
            });

            IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
            factory.CreateProvider(owner).Returns(storage);
            _storageScope = FileRevealTests.InstallStorageFactory(factory);
            IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
            desktop.MainWindow.Returns(owner);
            WinFormsShims.ShimHost.FolderPicker = new AvaloniaFolderPicker(desktop);
        }

        public void Dispose()
        {
            PickerField.SetValue(null, _previousPicker);
            _storageScope.Dispose();
        }

        private static IStorageFolder CreateFolder(Uri path)
        {
            IStorageFolder folder = Substitute.For<IStorageFolder>();
            folder.Path.Returns(path);
            return folder;
        }
    }
}
