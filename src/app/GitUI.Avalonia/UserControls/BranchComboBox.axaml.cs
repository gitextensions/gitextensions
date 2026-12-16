using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI;

// Avalonia's editable ComboBox replaces WinForms autocomplete; the adjacent dialog preserves
// multi-head merge selection.
public partial class BranchComboBox : GitExtensionsControl
{
    private readonly TranslationString _branchCheckoutError = new("Branch '{0}' is not selectable, this branch has been removed from the selection.");

    public BranchComboBox()
    {
        InitializeComponent();

        branches.ItemTemplate = new FuncDataTemplate<IGitRef>(
            (branch, _) => new TextBlock { Text = branch?.Name ?? string.Empty },
            supportsRecycling: false);
        branches.SelectionChanged += branches_SelectedValueChanged;
        branches.PropertyChanged += branches_PropertyChanged;
        selectMultipleBranchesButton.Click += selectMultipleBranchesButton_Click;

        InitializeComplete();
    }

    private bool _settingSelectedText;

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
        get => _branchesToSelect;
        set
        {
            _branchesToSelect = value;
            LoadBranches();
        }
    }

    private void LoadBranches()
    {
        // Avalonia replaces the item source so repeated assignments cannot retain stale references.
        branches.ItemsSource = _branchesToSelect;
    }

    public IEnumerable<IGitRef> GetSelectedBranches()
    {
        if (_branchesToSelect is null)
        {
            yield break;
        }

        foreach (string branch in GetSelectedText().LazySplit(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            IGitRef? gitHead = _branchesToSelect.FirstOrDefault(gitRef => gitRef.CompleteName == branch)
                ?? _branchesToSelect.FirstOrDefault(gitRef => gitRef.Name == branch);
            if (gitHead is null)
            {
                MessageBoxes.Show(
                    string.Format(_branchCheckoutError.Text, branch),
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
            else
            {
                yield return gitHead;
            }
        }
    }

    public string GetSelectedText()
    {
        string text = branches.Text ?? string.Empty;
        return !string.IsNullOrWhiteSpace(text)
            ? text
            : (branches.SelectedItem as IGitRef)?.Name ?? string.Empty;
    }

    public void SetSelectedText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Avalonia constraint: selecting an editable ComboBox item raises SelectionChanged
        // before its text is updated; expose only the final WinForms-shaped notification.
        _settingSelectedText = true;
        try
        {
            branches.SelectedItem = _branchesToSelect?.FirstOrDefault(branch => branch.CompleteName == text)
                ?? _branchesToSelect?.FirstOrDefault(branch => branch.Name == text);
            branches.Text = text;
        }
        finally
        {
            _settingSelectedText = false;
        }

        OnSelectedValueChanged();
    }

    public void Select() => Focus();

    // Avalonia UserControl does not forward WinForms Focus to the nested editable combo.
    public bool Focus() => branches.Focus(NavigationMethod.Tab);

    private void selectMultipleBranchesButton_Click(object? sender, EventArgs e)
    {
        if (_branchesToSelect is null)
        {
            return;
        }

        using FormSelectMultipleBranches formSelectMultipleBranches = new(_branchesToSelect);
        foreach (IGitRef branch in GetSelectedBranches())
        {
            formSelectMultipleBranches.SelectBranch(branch.CompleteName ?? branch.Name);
        }

        WinFormsShims.IWin32Window? owner = ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window;
        formSelectMultipleBranches.ShowDialog(owner);
        branches.SelectedItem = null;

        // Preserve the selected Git ref when its short name identifies more than one available choice.
        HashSet<string> ambiguousNames = _branchesToSelect.GroupBy(branch => branch.Name, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        HashSet<string> fullNames = _branchesToSelect.Select(branch => branch.CompleteName).ToHashSet(StringComparer.Ordinal);
        branches.Text = string.Join(' ', formSelectMultipleBranches.GetSelectedBranches().Select(branch =>
            ambiguousNames.Contains(branch.Name) || fullNames.Contains(branch.Name) ? branch.CompleteName : branch.Name));
        OnSelectedValueChanged();
    }

    private void branches_SelectedValueChanged(object? sender, EventArgs e)
    {
        if (!_settingSelectedText)
        {
            OnSelectedValueChanged();
        }
    }

    private void branches_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // WinForms promotes an exact typed autocomplete match to SelectedItem on validation.
        // Avalonia updates only Text when leaving its editable part.
        if (e.Property != IsKeyboardFocusWithinProperty || e.GetNewValue<bool>()
            || branches.IsDropDownOpen || branches.Text is not { Length: > 0 } text)
        {
            return;
        }

        IGitRef? branch = _branchesToSelect?.FirstOrDefault(candidate => candidate.Name == text)
            ?? _branchesToSelect?.FirstOrDefault(candidate => candidate.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (branch is not null && (!ReferenceEquals(branches.SelectedItem, branch) || text != branch.Name))
        {
            SetSelectedText(branch.Name);
        }
    }

    private void OnSelectedValueChanged() => SelectedValueChanged?.Invoke(this, EventArgs.Empty);
}
