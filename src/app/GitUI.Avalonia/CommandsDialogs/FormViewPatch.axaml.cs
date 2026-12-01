using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using GitCommands;
using GitCommands.Patches;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;
using GitUIPluginInterfaces;
using ResourceManager;

namespace GitUI.CommandsDialogs;

public partial class FormViewPatch : GitModuleForm
{
    private sealed class SortablePatchesList : SortableBindingList<Patch>
    {
        static SortablePatchesList()
        {
            AddSortableProperty(patch => patch.FileNameA, (x, y) => string.Compare(x.FileNameA, y.FileNameA, StringComparison.Ordinal));
            AddSortableProperty(patch => patch.ChangeType, (x, y) => string.Compare(x.ChangeType.ToString(), y.ChangeType.ToString(), StringComparison.Ordinal));
            AddSortableProperty(patch => patch.FileType, (x, y) => string.Compare(x.FileType.ToString(), y.FileType.ToString(), StringComparison.Ordinal));
        }
    }

    private readonly TranslationString _patchFileFilterString = new("Patch file (*.Patch)");
    private readonly TranslationString _patchFileFilterTitle = new("Select patch file");
    private IReadOnlyList<Patch> _patches = [];
    private string? _sortColumn;
    private bool _sortAscending = true;
    private long _patchPickerRequestVersion;

    public FormViewPatch()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormViewPatch(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireControls();
        ChangesList.UICommandsSource = this;
        InitializeComplete();
    }

    private void WireControls()
    {
        GridChangedFiles.ItemTemplate = new FuncDataTemplate<Patch>(
            (_, _) => new PatchRow(),
            supportsRecycling: true);
        GridChangedFiles.SelectionChanged += GridChangedFiles_SelectionChanged;
        ChangesList.ExtraDiffArgumentsChanged += GridChangedFiles_SelectionChanged;
        BrowsePatch.Click += BrowsePatch_Click;
        FileNameA.PointerReleased += Header_PointerReleased;
        typeDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        File.PointerReleased += Header_PointerReleased;
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddHeaderTranslationItem(translation, nameof(FileNameA), "Filename");
        AddHeaderTranslationItem(translation, nameof(typeDataGridViewTextBoxColumn), "Change");
        AddHeaderTranslationItem(translation, nameof(File), "Type");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, nameof(FileNameA), FileNameA, "Filename");
        TranslateHeader(translation, nameof(typeDataGridViewTextBoxColumn), typeDataGridViewTextBoxColumn, "Change");
        TranslateHeader(translation, nameof(File), File, "Type");
    }

    public void LoadPatch(string patch)
    {
        _patchPickerRequestVersion++;
        PatchFileNameEdit.Text = patch;
        LoadPatchFile();
    }

    private void GridChangedFiles_SelectionChanged(object? sender, EventArgs e)
    {
        if (GridChangedFiles.SelectedItem is not Patch patch)
        {
            return;
        }

        ChangesList.ViewFixedPatch(patch.FileNameB, patch.Text ?? string.Empty);
    }

    private void BrowsePatch_Click(object? sender, EventArgs e)
    {
        this.InvokeAndForget(BrowsePatchAsync);
    }

    private async Task BrowsePatchAsync()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || !IsVisible)
        {
            return;
        }

        long request = ++_patchPickerRequestVersion;
        string? previous = PatchFileNameEdit.Text;
        TryGetUICommands(out IGitUICommands? commands);
        IXdgDesktopPortal portal = commands?.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal))
        {
            return;
        }

        IStorageProvider storageProvider = topLevel.StorageProvider;
        IReadOnlyList<IStorageFile> files = await PortalPickerGuard.OpenFilePickerAsync(storageProvider,
            new FilePickerOpenOptions
            {
                AllowMultiple = false,
                SuggestedStartLocation = await storageProvider.TryGetFolderFromPathAsync(Environment.CurrentDirectory),
                Title = _patchFileFilterTitle.Text,
                FileTypeFilter =
                [
                    new FilePickerFileType(_patchFileFilterString.Text)
                    {
                        Patterns = ["*.patch"],
                    },
                ],
            },
            portal,
            OperatingSystem.IsLinux);
        TryGetUICommands(out IGitUICommands? current);

        // A native patch can be opened through another route while the chooser is pending.
        if (request != _patchPickerRequestVersion || !IsVisible || !ReferenceEquals(commands, current)
            || PatchFileNameEdit.Text != previous)
        {
            return;
        }

        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            PatchFileNameEdit.Text = path;
        }

        LoadPatchFile();
    }

    private void LoadPatchFile()
    {
        try
        {
            string text = System.IO.File.ReadAllText(PatchFileNameEdit.Text ?? string.Empty, GitModule.LosslessEncoding);
            SortablePatchesList patches = new();
            patches.AddRange(PatchProcessor.CreatePatchesFromString(text, new Lazy<Encoding>(() => Module.FilesEncoding)));
            _patches = patches;
            _sortColumn = null;
            _sortAscending = true;
            SetPatchItems(patches, selectedPatch: null);
        }
        catch
        {
        }
    }

    private void Header_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        string column = ReferenceEquals(sender, FileNameA)
            ? nameof(Patch.FileNameA)
            : ReferenceEquals(sender, typeDataGridViewTextBoxColumn)
                ? nameof(Patch.ChangeType)
                : nameof(Patch.FileType);
        _sortAscending = _sortColumn != column || !_sortAscending;
        _sortColumn = column;

        Patch? selectedPatch = GridChangedFiles.SelectedItem as Patch;
        SortablePatchesList sorted = new();
        sorted.AddRange(_patches);
        System.ComponentModel.PropertyDescriptor property = System.ComponentModel.TypeDescriptor.GetProperties(typeof(Patch))[column]!;
        ((System.ComponentModel.IBindingList)sorted).ApplySort(
            property,
            _sortAscending ? System.ComponentModel.ListSortDirection.Ascending : System.ComponentModel.ListSortDirection.Descending);
        SetPatchItems(sorted, selectedPatch);
        e.Handled = true;
    }

    private void SetPatchItems(IReadOnlyList<Patch> patches, Patch? selectedPatch)
    {
        GridChangedFiles.ItemsSource = patches;
        GridChangedFiles.SelectedItem = selectedPatch ?? patches.FirstOrDefault();
    }

    private static void AddHeaderTranslationItem(ITranslation translation, string fieldName, string text)
    {
        translation.AddTranslationItem(nameof(FormViewPatch), fieldName, "HeaderText", text);
    }

    private static void TranslateHeader(ITranslation translation, string fieldName, Border header, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormViewPatch), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }
}
