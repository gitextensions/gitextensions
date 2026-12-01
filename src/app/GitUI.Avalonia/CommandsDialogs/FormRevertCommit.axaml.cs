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
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// The parent ListView is represented by translated headers and one typed ListBox.
public partial class FormRevertCommit : GitExtensionsDialog
{
    private readonly TranslationString _noneParentSelectedText = new("None parent is selected!");

    private bool _isMerge;

    // The process and conflict dialogs pump the native dispatcher while this operation runs.
    private bool _operationInProgress;
    private int _parentsLabelControlHeight = 15;
    private int _lvParentsListControlHeight = 54;

    private const int _parentsListItemHeight = 18;

    public GitRevision Revision { get; } = null!;

    public FormRevertCommit()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormRevertCommit(IGitUICommands commands, GitRevision revision)
        : base(commands, enablePositionRestore: false)
    {
        Revision = revision;

        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        lvParentsList.ItemTemplate = new FuncDataTemplate<RevertParentRow>(CreateParentRow, supportsRecycling: false);
        lvParentsList.SizeChanged += lvParentsList_Resize;
        Revert.Click += Revert_Click;
        btnAbort.Click += btnAbort_Click;
        AcceptButton = Revert;
        EventHandler? shown = null;
        shown = (_, _) =>
        {
            Activated -= shown;
            Form_Shown(this, EventArgs.Empty);
        };
        Activated += shown;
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

    private void Form_Load(object? sender, EventArgs e)
    {
        _parentsLabelControlHeight = Math.Max(_parentsLabelControlHeight, (int)Math.Round(ParentsLabel.Bounds.Height));
        _lvParentsListControlHeight = Math.Max(_lvParentsListControlHeight, (int)Math.Round(lvParentsList.Bounds.Height));
        LoadRevisionInfo();
    }

    private void Form_Shown(object? sender, EventArgs e)
    {
        if (lvParentsList.IsVisible)
        {
            lvParentsList.Focus();
        }
        else
        {
            AutoCommit.Focus();
        }
    }

    private void LoadRevisionInfo()
    {
        commitSummaryUserControl1.Revision = Revision;
        _isMerge = Module.IsMerge(Revision.ObjectId);

        // We need to hide these optional components first to get a correct base value of PreferredMinimumHeight
        parentsPanel.IsVisible = false;
        lvParentsList.ItemsSource = null;
        double preferredMinimumHeight = Math.Max(MinHeight, PreferredMinimumHeight);

        if (_isMerge)
        {
            IReadOnlyList<GitRevision> parents = Module.GetParentRevisions(Revision.ObjectId);
            RevertParentRow[] rows = parents
                .Select((parent, index) => new RevertParentRow(index + 1, parent))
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

    private Control CreateParentRow(RevertParentRow? parentRow, INameScope? nameScope)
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

    private void Revert_Click(object? sender, EventArgs e)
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

        ArgumentString? command = BuildRevertCommand();
        if (command is null)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        bool autoCommit = AutoCommit.IsChecked == true;
        const string operationHead = "REVERT_HEAD";
        _operationInProgress = true;
        try
        {
            using WinFormsShims.Control commitMessageManagerOwner = new();
            CommitMessageManager commitMessageManager = new(
                commitMessageManagerOwner,
                module.WorkingDirGitDir,
                module.CommitEncoding);
            string existingCommitMessage = ThreadHelper.JoinableTaskFactory.Run(
                () => commitMessageManager.GetMergeOrCommitMessageAsync());

            bool wasPending = IsOperationPending();

            // Don't require the command to succeed.
            // If it fails, likely there is a conflict that needs to be resolved.
            bool succeeded = FormProcess.ShowDialog(this, commands, arguments: command.Value, module.WorkingDir, input: null, useDialogSettings: true);
            if (!OwnsOperation() || (!succeeded && (wasPending || !IsOperationPending())))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(existingCommitMessage))
            {
                ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    try
                    {
                        await TaskScheduler.Default;

                        string message = await commitMessageManager.GetMergeOrCommitMessageAsync();
                        string newCommitMessageContent = $"{existingCommitMessage}\n\n{message}";
                        await commitMessageManager.WriteCommitMessageToFileAsync(
                            newCommitMessageContent,
                            CommitMessageType.Merge,
                            usingCommitTemplate: false,
                            ensureCommitMessageSecondLineEmpty: false);
                    }
                    catch (Exception)
                    {
                    }
                });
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

    private ArgumentString? BuildRevertCommand()
    {
        if (Revision is null)
        {
            return null;
        }

        int parentIndex = 0;
        if (_isMerge)
        {
            if (lvParentsList.SelectedItem is not RevertParentRow parent)
            {
                return null;
            }

            parentIndex = parent.Number;
        }

        return Commands.Revert(Revision.ObjectId, AutoCommit.IsChecked == true, parentIndex);
    }

    private void lvParentsList_Resize(object? sender, EventArgs e)
        => lvParentsList.InvalidateMeasure();

    private void btnAbort_Click(object? sender, EventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.Cancel;
    }
}

internal sealed record RevertParentRow(int Number, GitRevision Revision);
