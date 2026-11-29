using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using GitExtensions.Extensibility.Git;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.HelperDialogs;

public partial class FormSelectMultipleBranches : GitExtensionsForm
{
    private readonly IReadOnlyList<IGitRef> _branchesToSelect = [];
    private readonly bool[] _checkedBranches = [];

    // only for translation
    public FormSelectMultipleBranches()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    public FormSelectMultipleBranches(IReadOnlyList<IGitRef> branchesToSelect)
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();

        if (branchesToSelect.Count > 350)
        {
            // Avalonia ListBox has no MultiColumn property. A vertical wrap fills each column before starting the next.
            Branches.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Vertical, ItemWidth = 250 });
            ScrollViewer.SetVerticalScrollBarVisibility(Branches, ScrollBarVisibility.Disabled);
            ScrollViewer.SetHorizontalScrollBarVisibility(Branches, ScrollBarVisibility.Auto);
        }

        // Avalonia ListBox selection tracks the focused row. Check state belongs to each original item index.
        _branchesToSelect = branchesToSelect.ToArray();
        _checkedBranches = new bool[_branchesToSelect.Count];
        Branches.ItemTemplate = new FuncDataTemplate<int>((index, _) => CreateBranchItem(index), supportsRecycling: false);
        Branches.ItemsSource = Enumerable.Range(0, _branchesToSelect.Count);
    }

    public void SelectBranch(string name)
    {
        int shortNameIndex = -1;
        for (int index = 0; index < _branchesToSelect.Count; index++)
        {
            IGitRef branch = _branchesToSelect[index];
            if (branch.CompleteName == name)
            {
                SetItemChecked(index, value: true);
                return;
            }

            if (shortNameIndex < 0 && branch.Name == name)
            {
                shortNameIndex = index;
            }
        }

        if (shortNameIndex >= 0)
        {
            SetItemChecked(shortNameIndex, value: true);
        }
    }

    public IReadOnlyList<IGitRef> GetSelectedBranches()
    {
        List<IGitRef> branches = [];
        for (int index = 0; index < _branchesToSelect.Count; index++)
        {
            if (_checkedBranches[index])
            {
                branches.Add(_branchesToSelect[index]);
            }
        }

        return branches;
    }

    private void WireEvents()
    {
        // Avalonia distinguishes the second tap from the first. The original toggles on both clicks.
        Branches.Tapped += Branches_Tapped;
        Branches.DoubleTapped += Branches_Tapped;
        Branches.AddHandler(KeyDownEvent, Branches_KeyDown, RoutingStrategies.Tunnel);
        okButton.Click += okButton_Click;
        AcceptButton = okButton;
    }

    private void okButton_Click(object? sender, EventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.OK;
        Close();
    }

    private Grid CreateBranchItem(int index)
    {
        CheckBox checkBox = new()
        {
            Focusable = false,
            IsHitTestVisible = false,
            IsChecked = _checkedBranches[index],
        };
        string branchName = _branchesToSelect[index].Name;
        AutomationProperties.SetName(checkBox, branchName);
        checkBox.IsCheckedChanged += (_, _) => _checkedBranches[index] = checkBox.IsChecked is true;

        TextBlock branchNameLabel = new() { Text = branchName, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(branchNameLabel, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Children = { checkBox, branchNameLabel },
        };
    }

    private void SetItemChecked(int index, bool value)
    {
        _checkedBranches[index] = value;
        if (Branches.ContainerFromIndex(index)?.FindDescendantOfType<CheckBox>() is { } checkBox)
        {
            checkBox.IsChecked = value;
        }
    }

    private void Branches_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } row
            && Branches.IndexFromContainer(row) is >= 0 and var index)
        {
            SetItemChecked(index, !_checkedBranches[index]);
        }
    }

    private void Branches_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Branches.SelectedIndex is >= 0 and var index)
        {
            SetItemChecked(index, !_checkedBranches[index]);
            e.Handled = true;
        }
    }
}
