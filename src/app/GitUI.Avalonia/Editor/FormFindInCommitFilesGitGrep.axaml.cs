using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;

namespace GitUI;

internal partial class FormFindInCommitFilesGitGrep : GitExtensionsDialog
{
    private bool _hasLoaded = false;

    /// <summary>
    ///  Action to search for files in the commit using git grep.
    /// </summary>
    public Action<string> FilesGitGrepLocator = null!;

    /// <summary>
    /// Action to toggle the visibility of the "find in commit files" filter control.
    /// </summary>
    public Action<bool> FindInCommitFilesGitGrepToggle = null!;

    public FormFindInCommitFilesGitGrep()
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormFindInCommitFilesGitGrep(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();

        btnSearch.Click += btnSearch_Click;
        chkMatchCase.IsCheckedChanged += chkMatchCase_CheckedChanged;
        chkMatchWholeWord.IsCheckedChanged += chkMatchWholeWord_CheckedChanged;
        chkShowSearchBox.IsCheckedChanged += chkShowSearchBox_CheckedChanged;
        txtOptions.TextChanged += txtOptions_TextChanged;
        Closing += FormFindInCommitFilesGitGrep_FormClosing;
        AddHandler(KeyDownEvent, HandleKeyDown, RoutingStrategies.Tunnel);
        AcceptButton = btnSearch;
        ManualSectionAnchorName = "diff";
        ManualSectionSubfolder = "browse_repository";

        InitializeComplete();
        ShowInTaskbar = false;
    }

    public string? GitGrepExpressionText
    {
        get => cboFindInCommitFilesGitGrep.Text;
        set
        {
            if (value is not null)
            {
                cboFindInCommitFilesGitGrep.Text = value;
            }

            cboFindInCommitFilesGitGrep.Focus();
        }
    }

    /// <summary>
    /// Set the search items in the search combobox dropdown,
    /// without changing the current search text.
    /// </summary>
    /// <param name="items">items to change</param>
    public void SetSearchItems(IEnumerable<object?> items)
    {
        string? search = cboFindInCommitFilesGitGrep.Text;
        TextBox? textBox = cboFindInCommitFilesGitGrep.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
        int selectionStart = textBox?.SelectionStart ?? 0;
        int selectionEnd = textBox?.SelectionEnd ?? selectionStart;

        cboFindInCommitFilesGitGrep.ItemsSource = items.ToArray();
        cboFindInCommitFilesGitGrep.Text = search;
        if (textBox is not null)
        {
            textBox.SelectionStart = Math.Min(selectionStart, search?.Length ?? 0);
            textBox.SelectionEnd = Math.Min(selectionEnd, search?.Length ?? 0);
        }
    }

    internal void SetShowFindInCommitFilesGitGrep(bool visible)
    {
        chkShowSearchBox.IsChecked = visible;
    }

    protected bool ProcessCmdKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            Close();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    // Avalonia supplies OnClosed for both window close and native disposal.
    protected override void OnClosed(EventArgs e)
    {
        btnSearch.Click -= btnSearch_Click;
        chkMatchCase.IsCheckedChanged -= chkMatchCase_CheckedChanged;
        chkMatchWholeWord.IsCheckedChanged -= chkMatchWholeWord_CheckedChanged;
        chkShowSearchBox.IsCheckedChanged -= chkShowSearchBox_CheckedChanged;
        txtOptions.TextChanged -= txtOptions_TextChanged;
        Closing -= FormFindInCommitFilesGitGrep_FormClosing;
        RemoveHandler(KeyDownEvent, HandleKeyDown);
        FilesGitGrepLocator = null!;
        FindInCommitFilesGitGrepToggle = null!;
        base.OnClosed(e);
    }

    private void FormFindInCommitFilesGitGrep_FormClosing(object? sender, WindowClosingEventArgs e)
    {
        // Close the search if search is not visible (or user has cleared input)
        if (string.IsNullOrEmpty(GitGrepExpressionText) || chkShowSearchBox.IsChecked != true)
        {
            FilesGitGrepLocator?.Invoke("");
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        txtOptions.Text = AppSettings.GitGrepUserArguments;
        chkMatchCase.IsChecked = !AppSettings.GitGrepIgnoreCase;
        chkMatchWholeWord.IsChecked = AppSettings.GitGrepMatchWholeWord;
        cboFindInCommitFilesGitGrep.Focus();
        _hasLoaded = true;
    }

    private void Search()
        => FilesGitGrepLocator?.Invoke(GitGrepExpressionText!);

    private void btnSearch_Click(object sender, EventArgs e)
    {
        Search();
    }

    private void chkMatchCase_CheckedChanged(object sender, EventArgs e)
    {
        AppSettings.GitGrepIgnoreCase.Value = chkMatchCase.IsChecked != true;
    }

    private void chkMatchWholeWord_CheckedChanged(object sender, EventArgs e)
    {
        AppSettings.GitGrepMatchWholeWord.Value = chkMatchWholeWord.IsChecked == true;
    }

    private void chkShowSearchBox_CheckedChanged(object sender, EventArgs e)
    {
        AppSettings.ShowFindInCommitFilesGitGrep.Value = chkShowSearchBox.IsChecked == true;
        if (!_hasLoaded)
        {
            return;
        }

        FindInCommitFilesGitGrepToggle?.Invoke(chkShowSearchBox.IsChecked == true);
    }

    private void txtOptions_TextChanged(object sender, EventArgs e)
    {
        AppSettings.GitGrepUserArguments.Value = txtOptions.Text ?? string.Empty;
    }

    private void HandleKeyDown(object? sender, KeyEventArgs e) => e.Handled = ProcessCmdKey(e);
}
