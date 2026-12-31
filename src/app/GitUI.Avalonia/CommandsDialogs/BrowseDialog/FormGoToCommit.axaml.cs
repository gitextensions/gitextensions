using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUI.Compat;
using Control = Avalonia.Controls.Control;

namespace GitUI.CommandsDialogs.BrowseDialog;

public sealed partial class FormGoToCommit : GitModuleForm
{
    private const int _maxDropDownCount = 1_000;

    /// <summary>
    /// this will be used when Go() is called.
    /// </summary>
    private string? _selectedRevision;

    // these two are used to prepare for _selectedRevision
    private IGitRef? _selectedTag;
    private IGitRef? _selectedBranch;

    private readonly AsyncLoader _tagsLoader = new();
    private readonly AsyncLoader _branchesLoader = new();
    private IReadOnlyList<IGitRef> _tags = [];
    private IReadOnlyList<IGitRef> _branches = [];
    private bool _tagsDropDownOpened;
    private bool _branchesDropDownOpened;
    private bool _tagsSelectionChangedWhileOpen;
    private bool _branchesSelectionChangedWhileOpen;
    private bool _tagsLoaded;
    private bool _branchesLoaded;

    public FormGoToCommit()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    public FormGoToCommit(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        WireEvents();
        AcceptButton = goButton;
        InitializeComplete();
    }

    protected override void OnClosed(EventArgs e)
    {
        FormGoToCommit_Closed(this, e);
        base.OnClosed(e);
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="sender">The control whose managed resources should be disposed.</param>
    /// <param name="e">Event data.</param>
    private void FormGoToCommit_Closed(object sender, EventArgs e)
    {
        _branchesLoader.Cancel();
        _tagsLoader.Cancel();
        _tagsLoader.Dispose();
        _branchesLoader.Dispose();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormGoToCommit_Load(this, e);
        textboxCommitExpression.Focus();
    }

    private void FormGoToCommit_Load(object sender, EventArgs e)
    {
        LoadTagsAsync().FileAndForget();
        LoadBranchesAsync().FileAndForget();
        SetCommitExpressionFromClipboard();
    }

    /// <summary>
    /// returns null if revision does not exist (could not be revparsed).
    /// </summary>
    public ObjectId ValidateAndGetSelectedObjectId()
    {
        return Module.RevParse(_selectedRevision!);
    }

    private void commitExpression_TextChanged(object? sender, EventArgs e)
    {
        SetSelectedRevisionByFocusedControl();
    }

    private void Go()
    {
        DialogResult = DialogResult.OK;
        Close();
    }

    private void goButton_Click(object? sender, EventArgs e)
    {
        Go();
    }

    private void linkGitRevParse_LinkClicked(object? sender, RoutedEventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(@"https://git-scm.com/docs/git-rev-parse#_specifying_revisions");
    }

    private Task LoadTagsAsync()
    {
        comboBoxTags.Text = TranslatedStrings.LoadingData;
        return _tagsLoader.LoadAsync(
            () => Module.GetRefs(RefsFilter.Tags).Take(_maxDropDownCount).ToList(),
            list =>
            {
                comboBoxTags.Text = string.Empty;
                _tags = list;

                // Avalonia's editable ComboBox requires display strings; keep the IGitRef
                // objects beside it so selection retains the original identity semantics.
                comboBoxTags.ItemsSource = list.Select(item => item.LocalName).ToList();
                comboBoxTags.SelectedIndex = list.Count > 0 ? 0 : -1;
                _selectedTag = list.FirstOrDefault();
                _tagsLoaded = true;
                SetSelectedRevisionByFocusedControl();
            });
    }

    private Task LoadBranchesAsync()
    {
        comboBoxBranches.Text = TranslatedStrings.LoadingData;
        return _branchesLoader.LoadAsync(
            () => Module.GetRefs(RefsFilter.Heads).Take(_maxDropDownCount).ToList(),
            list =>
            {
                comboBoxBranches.Text = string.Empty;
                _branches = list;

                // Avalonia's editable ComboBox requires display strings; keep the IGitRef
                // objects beside it so selection retains the original identity semantics.
                comboBoxBranches.ItemsSource = list.Select(item => item.LocalName).ToList();
                comboBoxBranches.SelectedIndex = list.Count > 0 ? 0 : -1;
                _selectedBranch = list.FirstOrDefault();
                _branchesLoaded = true;
                SetSelectedRevisionByFocusedControl();
            });
    }

    private IReadOnlyList<IGitRef> DataSourceToGitRefs(Avalonia.Controls.ComboBox cb)
    {
        return ReferenceEquals(cb, comboBoxTags) ? _tags : _branches;
    }

    private void comboBoxTags_Enter(object? sender, RoutedEventArgs e)
    {
        SetSelectedRevisionByFocusedControl(comboBoxTags);
    }

    private void comboBoxBranches_Enter(object? sender, RoutedEventArgs e)
    {
        SetSelectedRevisionByFocusedControl(comboBoxBranches);
    }

    /// <summary>
    ///  Updates <see cref="_selectedRevision"/> from the control which supplies the revision to go to.
    /// </summary>
    /// <param name="enteredControl">
    ///  The control raising <see cref="InputElement.GotFocus"/>. Such a control may report focus through
    ///  a child, so it has to be recognised explicitly; otherwise the focus
    ///  would be moved away from it below. Pass <see langword="null"/> outside of that event.
    /// </param>
    private void SetSelectedRevisionByFocusedControl(Control? enteredControl = null)
    {
        if (IsSupplyingRevision(textboxCommitExpression))
        {
            _selectedRevision = (textboxCommitExpression.Text ?? string.Empty).Trim();
        }
        else if (IsSupplyingRevision(comboBoxTags))
        {
            _selectedRevision = _selectedTag is not null ? _selectedTag.Guid : "";
        }
        else if (IsSupplyingRevision(comboBoxBranches))
        {
            _selectedRevision = _selectedBranch is not null ? _selectedBranch.Guid : "";
        }
        else
        {
            // No control supplies a revision, e.g. when the refs have just been loaded into the
            // combo boxes: offer the commit expression for input.
            textboxCommitExpression.Focus();
        }

        return;

        bool IsSupplyingRevision(Avalonia.Controls.Control control) => control.IsKeyboardFocusWithin || ReferenceEquals(control, enteredControl);
    }

    private void comboBoxTags_TextChanged(object? sender, EventArgs e)
    {
        if (!_tagsLoaded)
        {
            return;
        }

        _selectedTag = DataSourceToGitRefs(comboBoxTags).FirstOrDefault(item => item.LocalName == comboBoxTags.Text);
        SetSelectedRevisionByFocusedControl();
    }

    private void comboBoxBranches_TextChanged(object? sender, EventArgs e)
    {
        if (!_branchesLoaded)
        {
            return;
        }

        _selectedBranch = DataSourceToGitRefs(comboBoxBranches).FirstOrDefault(item => item.LocalName == comboBoxBranches.Text);
        SetSelectedRevisionByFocusedControl();
    }

    private void comboBoxTags_SelectionChangeCommitted(object? sender, EventArgs e)
    {
        if (!_tagsDropDownOpened || !_tagsSelectionChangedWhileOpen || comboBoxTags.SelectedItem is not string selected)
        {
            return;
        }

        _tagsDropDownOpened = false;
        _selectedTag = _tags.FirstOrDefault(item => item.LocalName == selected);
        SetSelectedRevisionByFocusedControl();
        Go();
    }

    private void comboBoxBranches_SelectionChangeCommitted(object? sender, EventArgs e)
    {
        if (!_branchesDropDownOpened || !_branchesSelectionChangedWhileOpen || comboBoxBranches.SelectedItem is not string selected)
        {
            return;
        }

        _branchesDropDownOpened = false;
        _selectedBranch = _branches.FirstOrDefault(item => item.LocalName == selected);
        SetSelectedRevisionByFocusedControl();
        Go();
    }

    private void comboBoxTags_KeyUp(object? sender, KeyEventArgs e)
    {
        GoIfEnterKey(sender, e);
    }

    private void comboBoxBranches_KeyUp(object? sender, KeyEventArgs e)
    {
        GoIfEnterKey(sender, e);
    }

    private void GoIfEnterKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Go();
        }
    }

    private void SetCommitExpressionFromClipboard()
    {
        string text = GitExtensions.Shims.WinForms.Clipboard.GetText().Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        ObjectId objectId = Module.RevParse(text);
        if (!objectId.IsZero)
        {
            textboxCommitExpression.Text = text;
            textboxCommitExpression.SelectAll();
        }
    }

    private void WireEvents()
    {
        goButton.Click += goButton_Click;
        textboxCommitExpression.TextChanged += commitExpression_TextChanged;
        linkGitRevParse.Click += linkGitRevParse_LinkClicked;
        NativeComboBoxInteraction.AddEnterHandler(comboBoxTags, comboBoxTags_Enter);
        comboBoxTags.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.ComboBox.TextProperty)
            {
                comboBoxTags_TextChanged(comboBoxTags, EventArgs.Empty);
            }
        };
        comboBoxTags.KeyUp += comboBoxTags_KeyUp;
        comboBoxTags.SelectionChanged += (_, _) => _tagsSelectionChangedWhileOpen = _tagsDropDownOpened;
        comboBoxTags.DropDownOpened += (_, _) =>
        {
            _tagsDropDownOpened = true;
            _tagsSelectionChangedWhileOpen = false;
        };
        comboBoxTags.DropDownClosed += comboBoxTags_SelectionChangeCommitted;
        NativeComboBoxInteraction.AddEnterHandler(comboBoxBranches, comboBoxBranches_Enter);
        comboBoxBranches.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.ComboBox.TextProperty)
            {
                comboBoxBranches_TextChanged(comboBoxBranches, EventArgs.Empty);
            }
        };
        comboBoxBranches.KeyUp += comboBoxBranches_KeyUp;
        comboBoxBranches.SelectionChanged += (_, _) => _branchesSelectionChangedWhileOpen = _branchesDropDownOpened;
        comboBoxBranches.DropDownOpened += (_, _) =>
        {
            _branchesDropDownOpened = true;
            _branchesSelectionChangedWhileOpen = false;
        };
        comboBoxBranches.DropDownClosed += comboBoxBranches_SelectionChangeCommitted;
    }
}
