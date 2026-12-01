using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitExtUtils;

namespace GitUI.CommandsDialogs;

public partial class FormCompareToBranch : GitModuleForm
{
    public FormCompareToBranch(IGitUICommands commands, ObjectId selectedCommit)
        : base(commands, enablePositionRestore: true)
    {
        // Avalonia exposes the original window-button policy through one resize boundary.
        CanResize = false;
        ShowInTaskbar = false;
        InitializeComponent();
        WireEvents();
        InitializeComplete();

        branchSelector.Initialize(remote: true, containObjectIds: null);
        branchSelector.CommitToCompare = selectedCommit;
        Activated += OnActivated;
    }

    private void OnActivated(object? sender, EventArgs eventArgs)
    {
        branchSelector.Focus();
    }

    public string? BranchName { get; private set; }

    // Preserve the short display name separately from the commit selected by its exact ref.
    internal ObjectId BranchCommit { get; private set; }

    private void btnCompare_Click(object sender, EventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(branchSelector.SelectedBranchName))
        {
            BranchName = branchSelector.SelectedBranchName;
            if (branchSelector.SelectedBranchReference is string branchReference)
            {
                // A full ref from Git can exceed the shared free-form revision length limit.
                GitArgumentBuilder arguments = new("rev-parse") { "--quiet", "--verify", $"{branchReference}~0".Quote() };
                ExecutionResult result = Module.GitExecutable.Execute(arguments, throwOnErrorExit: false);
                BranchCommit = result.ExitedSuccessfully && ObjectId.TryParse(result.StandardOutput, offset: 0, out ObjectId commit)
                    ? commit
                    : default;
            }
            else
            {
                BranchCommit = Module.RevParse(BranchName);
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        branchSelector.Focus();
    }

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormCompareToBranch()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    private void WireEvents()
    {
        btnCompare.Click += btnCompare_Click;
    }
}
