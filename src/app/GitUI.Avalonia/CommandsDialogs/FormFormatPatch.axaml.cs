using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUIPluginInterfaces;
using ResourceManager;

namespace GitUI.CommandsDialogs;

public partial class FormFormatPatch : GitModuleForm
{
    private readonly TranslationString _currentBranchText = new("Current branch:");
    private readonly TranslationString _noOutputPathEnteredText =
        new("You need to enter an output path.");
    private readonly TranslationString _revisionsNeededText =
        new("You need to select at least one revision");
    private readonly TranslationString _revisionsNeededCaption =
        new("Patch error");
    private readonly TranslationString _patchResultCaption =
        new("Patch result");
    private readonly TranslationString _failCreatePatch =
        new("Unable to create patch file(s)");
    private long _browseRequestVersion;
    private bool _formatting;

    public FormFormatPatch(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        WireEvents();
        RevisionGrid.ShowUncommittedChangesIfPossible = false;
        InitializeComplete();
    }

    private void Browse_Click(object sender, EventArgs e)
    {
        if (_formatting)
        {
            return;
        }

        // The native picker can return after another browse, a typed path or closing.
        long request = ++_browseRequestVersion;
        bool wasVisible = IsVisible;
        string? previousPath = OutputPath.Text;
        TryGetUICommands(out IGitUICommands? commands);
        string? userSelectedPath = OsShellUtil.PickFolder(this);
        TryGetUICommands(out IGitUICommands? current);

        if (userSelectedPath is not null && request == _browseRequestVersion
            && (!wasVisible || IsVisible) && ReferenceEquals(commands, current)
            && OutputPath.Text == previousPath)
        {
            OutputPath.Text = userSelectedPath;
        }
    }

    private void FormFormatPath_Load(object sender, EventArgs e)
    {
        OutputPath.Text = AppSettings.LastFormatPatchDir;
        string selectedHead = Module.GetSelectedBranch();

        // Avalonia Label exposes its text through Content instead of WinForms Label.Text.
        SelectedBranch.Content = _currentBranchText.Text + " " + selectedHead;

        OutputPath.TextChanged += OutputPath_TextChanged;

        // Avalonia's revision grid owns an explicit portable reload boundary instead of WinForms Load().
        RevisionGrid.ReloadRevisions(Module);
    }

    private void OutputPath_TextChanged(object? sender, EventArgs e)
    {
        if (Directory.Exists(OutputPath.Text))
        {
            AppSettings.LastFormatPatchDir = OutputPath.Text;
        }
    }

    private void FormatPatch_Click(object sender, EventArgs e)
    {
        if (_formatting)
        {
            return;
        }

        // The native result and error dialogs pump the dispatcher while the export is active.
        _formatting = true;
        _browseRequestVersion++;
        try
        {
            FormatSelectedRevisions();
        }
        finally
        {
            _formatting = false;
        }
    }

    private void FormatSelectedRevisions()
    {
        string? outputPath = OutputPath.Text;
        if (string.IsNullOrEmpty(outputPath))
        {
            MessageBoxes.Show(this, _noOutputPathEnteredText.Text, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        string rev1;
        string rev2;
        string result = "";
        bool wasVisible = IsVisible;

        IReadOnlyList<GitRevision> revisions = RevisionGrid.GetSelectedRevisions(SortDirection.Descending);
        if (revisions.Count == 0)
        {
            MessageBoxes.Show(this, _revisionsNeededText.Text, _revisionsNeededCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        IGitModule module = Module;
        try
        {
            if (revisions.Count == 1)
            {
                IReadOnlyList<ObjectId>? parents = revisions[0].ParentIds;
                rev1 = parents?.Count > 0 ? parents[0].ToString() : "";
                rev2 = revisions[0].Guid;
                result = module.FormatPatch(rev1, rev2, outputPath);
            }
            else if (revisions.Count == 2)
            {
                IReadOnlyList<ObjectId>? parents = revisions[0].ParentIds;
                rev1 = parents?.Count > 0 ? parents[0].ToString() : "";
                rev2 = revisions[1].Guid;
                result = module.FormatPatch(rev1, rev2, outputPath);
            }
            else
            {
                int n = 0;
                foreach (GitRevision revision in revisions)
                {
                    n++;
                    IReadOnlyList<ObjectId>? parents = revision.ParentIds;
                    rev1 = parents?.Count > 0 ? parents[0].ToString() : "";
                    rev2 = revision.Guid;
                    result += module.FormatPatch(rev1, rev2, outputPath, n);
                }
            }
        }
        catch (ExternalOperationException ex)
        {
            // Report Git's native error while keeping the output path and selected revisions available.
            string error = $"{_failCreatePatch.Text}{Environment.NewLine}{ex.Message}";
            if (!string.IsNullOrEmpty(result))
            {
                error += Environment.NewLine + result;
            }

            if (!wasVisible || IsVisible)
            {
                MessageBoxes.Show(this, error, _revisionsNeededCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return;
        }

        if (wasVisible && !IsVisible)
        {
            return;
        }

        if (string.IsNullOrEmpty(result))
        {
            MessageBoxes.Show(this, _failCreatePatch.Text, _revisionsNeededCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        else
        {
            MessageBoxes.Show(this, result, _patchResultCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (!wasVisible || IsVisible)
            {
                Close();
            }
        }
    }

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormFormatPatch()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        if (TryGetUICommands(out _))
        {
            // Avalonia exposes the WinForms Load event through the portable runtime-load boundary.
            FormFormatPath_Load(this, e);
        }
    }

    private void WireEvents()
    {
        Closed += (_, _) => ((IDisposable)RevisionGrid).Dispose();
        EventHandler? focusInitialControl = null;
        focusInitialControl = (_, _) =>
        {
            Activated -= focusInitialControl;
            OutputPath.Focus();
        };
        Activated += focusInitialControl;
        Browse.Click += Browse_Click;
        FormatPatch.Click += FormatPatch_Click;
    }
}
