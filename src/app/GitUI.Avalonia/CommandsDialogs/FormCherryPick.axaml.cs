using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// The parent ListView is represented by translated headers and one typed ListBox.
public partial class FormCherryPick : GitExtensionsDialog
{
    #region Translation
    private readonly TranslationString _noneParentSelectedText =
        new("None parent is selected!");
    #endregion

    private bool _isMerge;

    // The process and conflict dialogs pump the native dispatcher while this operation runs.
    private bool _operationInProgress;
    private int _lblParentsControlHeight = 15;
    private int _lvParentsListControlHeight = 54;

    private const int _parentsListItemHeight = 18;

    private double _minimumHeightWithoutParents;

    public GitRevision? Revision { get; set; }

    public FormCherryPick()
    {
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "cherry-pick-commit";
        ManualSectionSubfolder = "modify_history";
        WireControls();
        InitializeComplete();
    }

    public FormCherryPick(IGitUICommands commands, GitRevision? revision)
        : base(commands, enablePositionRestore: false)
    {
        Revision = revision;

        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "cherry-pick-commit";
        ManualSectionSubfolder = "modify_history";
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        lvParentsList.AddColumns(columnHeader1, columnHeader2, columnHeader3, columnHeader4);
        lvParentsList.ItemTemplate = new FuncDataTemplate<CherryPickParentRow>(CreateParentRow, supportsRecycling: false);
        lvParentsList.SizeChanged += lvParentsList_Resize;
        btnPick.Click += btnPick_Click;
        btnAbort.Click += btnAbort_Click;
        btnChooseRevision.Click += btnChooseRevision_Click;
        AcceptButton = btnPick;

        EventHandler? focusInitialControl = null;
        focusInitialControl = (_, _) =>
        {
            Activated -= focusInitialControl;
            Form_Shown(this, EventArgs.Empty);
        };
        Activated += focusInitialControl;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        if (!TryGetUICommands(out _))
        {
            return;
        }

        Form_Load(this, EventArgs.Empty);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        Form_Closing(this, e);
        base.OnClosing(e);
    }

    private void Form_Load(object? sender, EventArgs e)
    {
        _lblParentsControlHeight = Math.Max(_lblParentsControlHeight, (int)Math.Round(lblParents.Bounds.Height));
        _lvParentsListControlHeight = Math.Max(_lvParentsListControlHeight, (int)Math.Round(lvParentsList.Bounds.Height));
        _minimumHeightWithoutParents = MinHeight;
        LoadSettings();
        OnRevisionChanged();
    }

    private void Form_Shown(object? sender, EventArgs e)
    {
        if (lvParentsList.IsVisible)
        {
            lvParentsList.Focus();
        }
        else
        {
            cbxAutoCommit.Focus();
        }
    }

    private void Form_Closing(object? sender, WindowClosingEventArgs e)
        => SaveSettings();

    private void LoadSettings()
    {
        cbxAutoCommit.IsChecked = AppSettings.CommitAutomaticallyAfterCherryPick;
        cbxAddReference.IsChecked = AppSettings.AddCommitReferenceToCherryPick;
    }

    private void SaveSettings()
    {
        if (DialogResult == WinFormsShims.DialogResult.OK)
        {
            AppSettings.CommitAutomaticallyAfterCherryPick = cbxAutoCommit.IsChecked == true;
            AppSettings.AddCommitReferenceToCherryPick = cbxAddReference.IsChecked == true;
        }
    }

    private void OnRevisionChanged()
    {
        commitSummaryUserControl1.Revision = Revision;
        _isMerge = Revision is not null && Module.IsMerge(Revision.ObjectId);

        // We need to hide these optional components first to get a correct base value of PreferredMinimumHeight
        parentsPanel.IsVisible = false;
        lvParentsList.ItemsSource = null;
        double preferredMinimumHeight = Math.Max(_minimumHeightWithoutParents, PreferredMinimumHeight);

        if (_isMerge && Revision is not null)
        {
            IReadOnlyList<GitRevision> parents = Module.GetParentRevisions(Revision.ObjectId);
            CherryPickParentRow[] rows = parents
                .Select((parent, index) => new CherryPickParentRow(index + 1, parent))
                .ToArray();
            lvParentsList.Height = _lvParentsListControlHeight + (_parentsListItemHeight * rows.Length);
            lvParentsList.ItemsSource = rows;
            lvParentsList.SelectedIndex = rows.Length == 0 ? -1 : 0;
            parentsPanel.IsVisible = true;

            // Avalonia measures the updated content including the native list header and rows.
            tlPnlMain.InvalidateMeasure();
            MainPanel.InvalidateMeasure();
            preferredMinimumHeight = Math.Max(preferredMinimumHeight, PreferredMinimumHeight);
        }

        MinHeight = preferredMinimumHeight;
    }

    private Control CreateParentRow(CherryPickParentRow? parentRow, INameScope? nameScope)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("43,*,120,80") };
        if (parentRow is null)
        {
            return row;
        }

        row.Children.Add(CreateCell(parentRow.Number.ToString(), column: 0));
        row.Children.Add(CreateCell(parentRow.Revision.Subject, column: 1));
        row.Children.Add(CreateCell(parentRow.Revision.Author, column: 2));
        row.Children.Add(CreateCell(parentRow.Revision.CommitDate.ToShortDateString(), column: 3));
        return row;

        static TextBlock CreateCell(string? text, int column)
        {
            TextBlock cell = new()
            {
                Text = text,
                Margin = new Avalonia.Thickness(6, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    private void btnAbort_Click(object? sender, EventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.Cancel;
    }

    private void btnPick_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || _operationInProgress)
        {
            return;
        }

        if (_isMerge && lvParentsList.SelectedItem is null)
        {
            MessageBoxes.Show(
                this,
                _noneParentSelectedText.Text,
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        ArgumentString? command = BuildCherryPickCommand();
        if (command is null)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        bool autoCommit = cbxAutoCommit.IsChecked == true;
        const string operationHead = "CHERRY_PICK_HEAD";
        _operationInProgress = true;
        try
        {
            bool wasPending = IsOperationPending();

            // Don't require the command to succeed.
            // If it fails, likely there is a conflict that needs to be resolved.
            bool succeeded = FormProcess.ShowDialog(this, commands, arguments: command.Value, module.WorkingDir, input: null, useDialogSettings: true);
            if (!OwnsOperation() || (!succeeded && (wasPending || !IsOperationPending())))
            {
                return;
            }

            MergeConflictHandler.HandleMergeConflicts(commands, this, autoCommit);
            if (!OwnsOperation())
            {
                return;
            }

            DialogResult = WinFormsShims.DialogResult.OK;
            Close();
        }
        finally
        {
            _operationInProgress = false;
        }

        bool OwnsOperation() => IsVisible && ReferenceEquals(Module, module);

        bool IsOperationPending()

            => module.InTheMiddleOfConflictedMerge(throwOnErrorExit: false)
                || module.GitExecutable.Execute(
                    $"-c core.warnAmbiguousRefs=false rev-parse --symbolic-full-name --verify {operationHead}",
                    throwOnErrorExit: false).StandardOutput.Trim() == operationHead;
    }

    private ArgumentString? BuildCherryPickCommand()
    {
        if (Revision is null)
        {
            return null;
        }

        ArgumentBuilder arguments = [];
        if (_isMerge)
        {
            if (lvParentsList.SelectedItem is not CherryPickParentRow parent)
            {
                return null;
            }

            arguments.Add("-m " + parent.Number);
        }

        if (cbxAddReference.IsChecked == true)
        {
            arguments.Add("-x");
        }

        return Commands.CherryPick(Revision.ObjectId, cbxAutoCommit.IsChecked == true, arguments.ToString());
    }

    public void CopyOptions(FormCherryPick source)
    {
        cbxAutoCommit.IsChecked = source.cbxAutoCommit.IsChecked;
        cbxAddReference.IsChecked = source.cbxAddReference.IsChecked;
    }

    private void btnChooseRevision_Click(object? sender, EventArgs e)
    {
        using (FormChooseCommit chooseForm = new(UICommands, Revision?.Guid))
        {
            if (chooseForm.ShowDialog(this) == WinFormsShims.DialogResult.OK && chooseForm.SelectedRevision is not null)
            {
                Revision = chooseForm.SelectedRevision;
            }
        }

        OnRevisionChanged();
    }

    private void lvParentsList_Resize(object? sender, EventArgs e)
    {
        double fixedWidth = columnHeader1.SourceWidth + columnHeader3.SourceWidth + columnHeader4.SourceWidth;
        columnHeader2.SourceWidth = Math.Max(0, lvParentsList.Bounds.Width - fixedWidth);
    }
}

internal sealed record CherryPickParentRow(int Number, GitRevision Revision);
