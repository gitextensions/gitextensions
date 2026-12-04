using System.ComponentModel;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.HelperDialogs;
using Microsoft;
using ResourceManager;

namespace GitUI;

public partial class BranchComboBox : GitExtensionsControl
{
    private readonly TranslationString _branchCheckoutError = new("Branch '{0}' is not selectable, this branch has been removed from the selection.");

    public BranchComboBox()
    {
        InitializeComponent();
        InitializeComplete();

        branches.DisplayMember = nameof(IGitRef.Name);
    }

    /// <summary>
    /// Occurs whenever the branch selection has changed.
    /// </summary>
    [Browsable(true)]
    [Category("Action")]
    [Description("Occurs whenever the branch selection has changed.")]
    public event EventHandler? SelectedValueChanged;

    private IReadOnlyList<IGitRef>? _branchesToSelect;
    public IReadOnlyList<IGitRef>? BranchesToSelect
    {
        get
        {
            return _branchesToSelect;
        }
        set
        {
            _branchesToSelect = value;
            LoadBranches();
        }
    }

    private void LoadBranches()
    {
        if (_branchesToSelect is not null)
        {
            branches.Items.AddRange(_branchesToSelect.ToArray());
        }
    }

    public IEnumerable<IGitRef> GetSelectedBranches()
    {
        if (_branchesToSelect is null)
        {
            yield break;
        }

        foreach (string branch in branches.Text.LazySplit(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            IGitRef? gitHead = _branchesToSelect.FirstOrDefault(g => g.Name == branch);
            if (gitHead is null)
            {
                MessageBoxes.Show(string.Format(_branchCheckoutError.Text, branch), TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else
            {
                yield return gitHead;
            }
        }
    }

    public string GetSelectedText() => branches.Text;

    /// <summary>
    ///  Returns the selected text (possibly several space separated names) with each purely numeric
    ///  name that matches a known ref replaced by that ref's <see cref="IGitRef.CompleteName"/>
    ///  (e.g. "refs/heads/13435", "refs/tags/13435"), so git does not report it as ambiguous.
    /// </summary>
    public string GetSelectedTextQualifiedIfNumeric()
        => QualifyNumericRefNames(branches.Text, _branchesToSelect);

    /// <summary>
    ///  Qualifies each purely numeric, space separated token of <paramref name="text"/> that matches a ref in
    ///  <paramref name="refs"/>. A local branch wins over a same-named tag or remote ref.
    ///  Unknown numeric tokens (e.g. a short commit id) and non-numeric tokens are left unchanged.
    /// </summary>
    internal static string QualifyNumericRefNames(string text, IEnumerable<IGitRef>? refs)
    {
        if (refs is null || text.Length == 0)
        {
            return text;
        }

        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!tokens.Any(t => t.All(char.IsDigit)))
        {
            return text;
        }

        IGitRef[] candidates = [.. refs];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!tokens[i].All(char.IsDigit))
            {
                continue;
            }

            IGitRef[] matches = [.. candidates.Where(r => r.Name == tokens[i])];
            IGitRef? match = matches.FirstOrDefault(r => r.IsHead) ?? matches.FirstOrDefault();
            if (match is not null)
            {
                tokens[i] = match.CompleteName;
            }
        }

        return string.Join(' ', tokens);
    }

    public void SetSelectedText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        branches.Text = text;
    }

    private void selectMultipleBranchesButton_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_branchesToSelect);

        using FormSelectMultipleBranches formSelectMultipleBranches = new(_branchesToSelect);
        foreach (IGitRef branch in GetSelectedBranches())
        {
            formSelectMultipleBranches.SelectBranch(branch.Name);
        }

        formSelectMultipleBranches.ShowDialog(this);
        string branchesText = string.Empty;
        foreach (GitRef branch in formSelectMultipleBranches.GetSelectedBranches().Cast<GitRef>())
        {
            if (!string.IsNullOrEmpty(branchesText))
            {
                branchesText += " ";
            }

            branchesText += branch.Name;
        }

        branches.Text = branchesText;

        OnSelectedValueChanged();
    }

    private void branches_SelectedValueChanged(object sender, EventArgs e)
        => OnSelectedValueChanged();

    private void OnSelectedValueChanged() => SelectedValueChanged?.Invoke(this, EventArgs.Empty);
}
